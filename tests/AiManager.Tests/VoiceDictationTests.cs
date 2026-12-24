using AiManager.Services;
using AiManager.ViewModels;
using Avalonia.Input;
using Xunit;

namespace AiManager.Tests;

public sealed class VoiceDictationTests
{
    private sealed class FakeMicRecorder : IMicrophoneRecorder
    {
        public bool IsRecording { get; private set; }
        public short[] SamplesToReturn { get; set; } = new short[8000];
        public Exception? StartException { get; set; }
        public event Action<float>? LevelChanged;

        public Task StartAsync(CancellationToken ct = default)
        {
            if (StartException is not null)
            {
                throw StartException;
            }

            IsRecording = true;
            return Task.CompletedTask;
        }

        public void EmitLevel(float level) => LevelChanged?.Invoke(level);

        public Task<short[]> StopAsync(CancellationToken ct = default)
        {
            IsRecording = false;
            return Task.FromResult(SamplesToReturn);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeVoiceTranscriber : IVoiceTranscriptionService
    {
        public bool ModelDownloaded { get; set; } = true;
        public string TranscriptToReturn { get; set; } = "hello from whisper";
        public int DownloadCalls { get; private set; }
        public int TranscribeCalls { get; private set; }
        public string? LastModelId { get; private set; }
        public string? LastContextPrompt { get; private set; }

        public bool IsModelDownloaded(string modelId) => ModelDownloaded;

        public string GetModelPath(string modelId) => Path.Combine(Path.GetTempPath(), $"{modelId}.bin");

        public Task EnsureModelDownloadedAsync(string modelId, IProgress<double>? progress, CancellationToken ct)
        {
            DownloadCalls++;
            progress?.Report(50);
            progress?.Report(100);
            ModelDownloaded = true;
            return Task.CompletedTask;
        }

        public Task<string> TranscribeAsync(short[] pcm16kMono, string modelId, string? contextPrompt, CancellationToken ct)
        {
            TranscribeCalls++;
            LastModelId = modelId;
            LastContextPrompt = contextPrompt;
            return Task.FromResult(TranscriptToReturn);
        }

        public void Dispose() { }
    }

    [Theory]
    [InlineData("[BLANK_AUDIO]", "")]
    [InlineData("Hello world [MUSIC]  how are   you (silence)", "Hello world how are you")]
    [InlineData("  Refactor src/App.cs and run git status.  ", "Refactor src/App.cs and run git status.")]
    [InlineData("(inaudible) [Silence]", "")]
    public void CleanTranscript_StripsArtifactsAndNormalizesWhitespace(string raw, string expected)
    {
        Assert.Equal(expected, WhisperVoiceService.CleanTranscript(raw));
    }

    [Theory]
    [InlineData("", 0, "hello world", "hello world", 11)]
    [InlineData("fix bug", 7, "now", "fix bug now", 11)]
    [InlineData("fix bug ", 8, "now", "fix bug now", 11)]
    [InlineData("hello world", 5, "there", "hello there world", 11)]
    [InlineData("hello  world", 6, "there", "hello there world", 11)]
    public void InsertTranscriptAtCaret_HandlesSpacingCleanly(
        string current,
        int caret,
        string transcript,
        string expectedText,
        int expectedCaret)
    {
        var (newText, newCaret) = VoiceDictationController.InsertTranscriptAtCaret(current, caret, transcript);
        Assert.Equal(expectedText, newText);
        Assert.Equal(expectedCaret, newCaret);
    }

    [Fact]
    public async Task VoiceDictationController_RecordsDownloadsTranscribesAndEmitsCallback()
    {
        var mic = new FakeMicRecorder { SamplesToReturn = new short[16000] };
        var transcriber = new FakeVoiceTranscriber
        {
            ModelDownloaded = false,
            TranscriptToReturn = "check the tests please"
        };

        await using var controller = new VoiceDictationController(
            mic,
            transcriber,
            dispatchToUi: a => a(),
            errorClearDelay: TimeSpan.Zero);

        await controller.StartAsync("base.en", "ai-manager", holdMode: true);
        Assert.True(controller.IsRecording);
        Assert.True(controller.IsVoiceBannerVisible);
        Assert.True(controller.ShowLevelBars);

        mic.EmitLevel(0.8f);
        Assert.True(controller.VoiceBar3Height > 10);

        string? delivered = null;
        await controller.StopAndTranscribeAsync(text => delivered = text);

        Assert.False(controller.IsRecording);
        Assert.False(controller.IsTranscribing);
        Assert.False(controller.IsDownloadingModel);
        Assert.Equal(1, transcriber.DownloadCalls);
        Assert.Equal(1, transcriber.TranscribeCalls);
        Assert.Equal("base.en", transcriber.LastModelId);
        Assert.Equal("ai-manager", transcriber.LastContextPrompt);
        Assert.Equal("check the tests please", delivered);
    }

    [Fact]
    public async Task VoiceDictationController_HandlesMissingMicGracefullyAndCancelsCleanly()
    {
        var mic = new FakeMicRecorder { StartException = new InvalidOperationException("no microphone input device found") };
        var transcriber = new FakeVoiceTranscriber();

        await using var controller = new VoiceDictationController(
            mic,
            transcriber,
            dispatchToUi: a => a(),
            errorClearDelay: TimeSpan.Zero);

        await controller.StartAsync("base.en", null, holdMode: false);
        Assert.False(controller.IsRecording);
        Assert.True(controller.HasError);
        Assert.Contains("no microphone", controller.ErrorText, StringComparison.OrdinalIgnoreCase);

        mic.StartException = null;
        await controller.StartAsync("base.en", null, holdMode: false);
        Assert.True(controller.IsRecording);

        await controller.CancelAsync();
        Assert.False(controller.IsRecording);
        Assert.False(controller.IsActive);
        Assert.Equal(0, transcriber.TranscribeCalls);
    }

    [Fact]
    public void ClaudeSettingsReader_ParsesVoiceModeFromSettingsJson()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ai-manager-voice-settings-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            File.WriteAllText(
                Path.Combine(tempDir, "settings.json"),
                """{"voice":{"enabled":true,"mode":"toggle"}}""");

            var settings = ClaudeSettingsReader.Read(null, tempDir);
            Assert.Equal("toggle", settings.VoiceMode);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void KeybindRegistryAndShortcutsCatalog_IncludeSideChatAndVoiceDictation()
    {
        var registry = new KeybindRegistry();
        Assert.Equal("Ctrl+Shift+B", registry.GetDisplayShortcut(AppAction.OpenSideChat));
        Assert.Equal("Ctrl+M", registry.GetDisplayShortcut(AppAction.VoiceDictation));

        Assert.True(registry.TryMatch(Key.B, KeyModifiers.Control | KeyModifiers.Shift, KeybindScope.Global, out var sideChatAction));
        Assert.Equal(AppAction.OpenSideChat, sideChatAction);

        Assert.True(registry.TryMatch(Key.M, KeyModifiers.Control, KeybindScope.Global, out var voiceAction));
        Assert.Equal(AppAction.VoiceDictation, voiceAction);

        var custom = new KeybindRegistry(new Dictionary<string, string>
        {
            ["open_side_chat"] = "Alt+B",
            ["voice_dictation"] = "Ctrl+Shift+V"
        });
        Assert.Equal("Alt+B", custom.GetDisplayShortcut(AppAction.OpenSideChat));
        Assert.Equal("Ctrl+Shift+V", custom.GetDisplayShortcut(AppAction.VoiceDictation));

        var groups = ShortcutsCatalogService.BuildGroups(registry);
        var allItems = groups.SelectMany(g => g.Items).ToList();
        Assert.Contains(allItems, i => i.Action == AppAction.OpenSideChat);
        Assert.Contains(allItems, i => i.Action == AppAction.VoiceDictation);
    }
}
