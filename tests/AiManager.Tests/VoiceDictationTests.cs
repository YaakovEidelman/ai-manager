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
        public short[] LiveSamples { get; set; } = [];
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

        public short[] GetSamplesSnapshot() => LiveSamples;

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
        public Func<short[], bool, string>? OnTranscribe { get; set; }
        public int DownloadCalls { get; private set; }
        public int WarmUpCalls { get; private set; }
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

        public Task WarmUpModelAsync(string modelId, CancellationToken ct)
        {
            WarmUpCalls++;
            return Task.CompletedTask;
        }

        public Task<string> TranscribeAsync(
            short[] pcm16kMono,
            string modelId,
            string? contextPrompt,
            CancellationToken ct,
            bool fastLivePass = false)
        {
            TranscribeCalls++;
            LastModelId = modelId;
            LastContextPrompt = contextPrompt;
            var result = OnTranscribe is not null ? OnTranscribe(pcm16kMono, fastLivePass) : TranscriptToReturn;
            return Task.FromResult(result);
        }

        public void Dispose() { }
    }

    private static short[] CreateSpeechBuffer(int sampleCount, short amplitude = 4000)
    {
        var samples = new short[sampleCount];
        for (var i = 0; i < sampleCount; i++)
        {
            samples[i] = (short)(Math.Sin(i * 0.08) * amplitude);
        }

        return samples;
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
    public void ApplyLiveTranscript_UpdatesSpanInPlaceAndRevertsOnEmpty()
    {
        var anchor = LiveDictationAnchor.FromTextAndSelection("please fix ", 11, 11);

        var (first, caret1) = VoiceDictationController.ApplyLiveTranscript(anchor, "the login");
        Assert.Equal("please fix the login", first);
        Assert.Equal(20, caret1);

        var (second, caret2) = VoiceDictationController.ApplyLiveTranscript(anchor, "the login button bug");
        Assert.Equal("please fix the login button bug", second);
        Assert.Equal(31, caret2);

        var (reverted, caret3) = VoiceDictationController.ApplyLiveTranscript(anchor, string.Empty);
        Assert.Equal("please fix ", reverted);
        Assert.Equal(11, caret3);
    }

    [Fact]
    public void HasSpeechEnergy_AndFindTailSilenceSplitIndex_WorkCorrectly()
    {
        Assert.False(WhisperVoiceService.HasSpeechEnergy(new short[2000], 4000));
        Assert.False(WhisperVoiceService.HasSpeechEnergy(new short[8000], 4000));
        Assert.True(WhisperVoiceService.HasSpeechEnergy(CreateSpeechBuffer(8000, 3000), 4000));

        var buffer = CreateSpeechBuffer(180000, 4000);
        for (var i = 140000; i < 146000; i++)
        {
            buffer[i] = 10;
        }

        var split = WhisperVoiceService.FindTailSilenceSplitIndex(buffer, 0, 160000, 224000);
        Assert.InRange(split, 140000, 146000);
    }

    [Fact]
    public async Task VoiceDictationController_StreamsLiveTextWhileRecordingAndFinalizesOnStop()
    {
        var mic = new FakeMicRecorder();
        var transcriber = new FakeVoiceTranscriber
        {
            ModelDownloaded = false,
            OnTranscribe = (samples, fast) =>
            {
                if (fast)
                {
                    return samples.Length < 20000 ? "check the" : "check the build";
                }

                return "check the build please";
            }
        };

        var liveUpdates = new List<string>();
        await using var controller = new VoiceDictationController(
            mic,
            transcriber,
            dispatchToUi: a => a(),
            errorClearDelay: TimeSpan.Zero,
            livePollInterval: TimeSpan.FromMilliseconds(25));

        await controller.StartAsync(
            "base.en",
            "ai-manager",
            holdMode: true,
            onLiveTranscript: text => liveUpdates.Add(text));

        Assert.Equal(1, transcriber.DownloadCalls);
        Assert.True(controller.IsRecording);
        Assert.True(controller.IsVoiceBannerVisible);
        Assert.True(controller.ShowLevelBars);

        mic.EmitLevel(0.8f);
        Assert.True(controller.VoiceBar3Height > 10);

        mic.LiveSamples = CreateSpeechBuffer(12000);
        await Task.Delay(90);
        Assert.Contains("check the", liveUpdates);

        mic.LiveSamples = CreateSpeechBuffer(24000);
        mic.SamplesToReturn = CreateSpeechBuffer(24000);
        await Task.Delay(90);
        Assert.Contains("check the build", liveUpdates);

        string? finalDelivered = null;
        await controller.StopAndTranscribeAsync(text => finalDelivered = text);

        Assert.False(controller.IsRecording);
        Assert.False(controller.IsTranscribing);
        Assert.False(controller.IsDownloadingModel);
        Assert.True(transcriber.WarmUpCalls >= 1);
        Assert.Equal("base.en", transcriber.LastModelId);
        Assert.Equal("ai-manager", transcriber.LastContextPrompt);
        Assert.Equal("check the build please", finalDelivered);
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
            errorClearDelay: TimeSpan.Zero,
            livePollInterval: TimeSpan.FromMilliseconds(20));

        await controller.StartAsync("base.en", null, holdMode: false);
        Assert.False(controller.IsRecording);
        Assert.True(controller.HasError);
        Assert.Contains("no microphone", controller.ErrorText, StringComparison.OrdinalIgnoreCase);

        mic.StartException = null;
        var cancelledCalled = false;
        await controller.StartAsync("base.en", null, holdMode: false, onLiveTranscript: _ => { }, onCancelled: () => cancelledCalled = true);
        Assert.True(controller.IsRecording);

        await controller.CancelAsync();
        Assert.True(cancelledCalled);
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

    [Fact]
    public void WhisperVoiceService_ResolveNativeLibraryPath_FindsSingleFileAndFallbackDirs()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-whisper-path-{Guid.NewGuid():N}");
        var extractDir = Path.Combine(root, "extract");
        var baseDir = Path.Combine(root, "base");
        Directory.CreateDirectory(extractDir);
        Directory.CreateDirectory(baseDir);

        try
        {
            var winCpuDir = Path.Combine(extractDir, "runtimes", "win-x64");
            Directory.CreateDirectory(winCpuDir);
            File.WriteAllText(Path.Combine(winCpuDir, "whisper.dll"), string.Empty);

            var winResolved = WhisperVoiceService.ResolveNativeLibraryPath(
                $"{extractDir};{baseDir}",
                baseDir,
                Path.Combine(baseDir, "ai-manager.exe"),
                null,
                "win",
                "x64",
                "whisper.dll",
                ';');
            Assert.NotNull(winResolved);
            Assert.Equal(extractDir, Path.GetDirectoryName(winResolved));

            var linuxExtract = Path.Combine(root, "linux-extract");
            var linuxCpuDir = Path.Combine(linuxExtract, "runtimes", "linux-x64");
            Directory.CreateDirectory(linuxCpuDir);
            File.WriteAllText(Path.Combine(linuxCpuDir, "libwhisper.so"), string.Empty);

            var linuxResolved = WhisperVoiceService.ResolveNativeLibraryPath(
                $"{linuxExtract}{Path.PathSeparator}{baseDir}",
                baseDir,
                Path.Combine(baseDir, "ai-manager"),
                null,
                "linux",
                "x64",
                "libwhisper.so",
                Path.PathSeparator);
            Assert.NotNull(linuxResolved);
            Assert.Equal(linuxExtract, Path.GetDirectoryName(linuxResolved));

            var noAvxExtract = Path.Combine(root, "noavx-extract");
            var noAvxDir = Path.Combine(noAvxExtract, "runtimes", "noavx", "linux-x64");
            Directory.CreateDirectory(noAvxDir);
            File.WriteAllText(Path.Combine(noAvxDir, "libwhisper.so"), string.Empty);

            var noAvxResolved = WhisperVoiceService.ResolveNativeLibraryPath(
                $"{noAvxExtract}{Path.PathSeparator}{baseDir}",
                baseDir,
                Path.Combine(baseDir, "ai-manager"),
                null,
                "linux",
                "x64",
                "libwhisper.so",
                Path.PathSeparator);
            Assert.NotNull(noAvxResolved);
            Assert.Equal(noAvxExtract, Path.GetDirectoryName(noAvxResolved));

            var regularBaseDir = Path.Combine(root, "regular-base");
            var regularWinDir = Path.Combine(regularBaseDir, "runtimes", "win-x64");
            Directory.CreateDirectory(regularWinDir);
            File.WriteAllText(Path.Combine(regularWinDir, "whisper.dll"), string.Empty);

            var regularResolved = WhisperVoiceService.ResolveNativeLibraryPath(
                null,
                regularBaseDir,
                Path.Combine(regularBaseDir, "ai-manager.exe"),
                null,
                "win",
                "x64",
                "whisper.dll",
                Path.PathSeparator);
            Assert.NotNull(regularResolved);
            Assert.Equal(regularBaseDir, Path.GetDirectoryName(regularResolved));

            var emptyDir = Path.Combine(root, "empty");
            Directory.CreateDirectory(emptyDir);
            Assert.Null(WhisperVoiceService.ResolveNativeLibraryPath(
                null,
                emptyDir,
                Path.Combine(emptyDir, "ai-manager.exe"),
                null,
                "win",
                "x64",
                "whisper.dll",
                Path.PathSeparator));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
