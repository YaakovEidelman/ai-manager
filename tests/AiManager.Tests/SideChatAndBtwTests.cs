using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SideChatAndBtwTests
{
    private sealed class FakeMic : IMicrophoneRecorder
    {
        public bool IsRecording { get; private set; }
        public event Action<float>? LevelChanged;
        public Task StartAsync(CancellationToken ct = default) { IsRecording = true; LevelChanged?.Invoke(0.2f); return Task.CompletedTask; }
        public Task<short[]> StopAsync(CancellationToken ct = default) { IsRecording = false; return Task.FromResult(Array.Empty<short>()); }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTranscriber : IVoiceTranscriptionService
    {
        public bool IsModelDownloaded(string modelId) => true;
        public string GetModelPath(string modelId) => Path.Combine(Path.GetTempPath(), modelId);
        public Task EnsureModelDownloadedAsync(string modelId, IProgress<double>? progress, CancellationToken ct) => Task.CompletedTask;
        public Task<string> TranscribeAsync(short[] pcm16kMono, string modelId, string? contextPrompt, CancellationToken ct) => Task.FromResult(string.Empty);
        public void Dispose() { }
    }

    private static (MainViewModel Vm, string TempDir) CreateMainVm(IReadOnlyList<AgentRecord>? seedAgents = null)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ai-manager-btw-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        var store = new AgentStore(
            Path.Combine(tempDir, "agents.json"),
            Path.Combine(tempDir, "config.json"),
            Path.Combine(tempDir, "slash.json"),
            Path.Combine(tempDir, "models.json"));
        if (seedAgents is { Count: > 0 })
        {
            store.SaveAgents(seedAgents);
        }

        var vm = new MainViewModel(
            store,
            new ClaudeSessionCatalog(Path.Combine(tempDir, "projects")),
            userProfileOverride: tempDir,
            microphoneRecorder: new FakeMic(),
            voiceTranscriber: new FakeTranscriber(),
            sideChatMicFactory: () => new FakeMic());
        return (vm, tempDir);
    }

    [Theory]
    [InlineData("/btw hello world", true, "hello world")]
    [InlineData("/BTW   what does this do?  ", true, "what does this do?")]
    [InlineData("/btw", true, "")]
    [InlineData("  /btw   ", true, "")]
    [InlineData("/btw\nsecond line", true, "second line")]
    [InlineData("/btwx nope", false, "")]
    [InlineData("hello /btw", false, "")]
    [InlineData("", false, "")]
    public void TryParseBtwSlashCommand_ParsesCorrectly(string input, bool expectedMatch, string expectedQuestion)
    {
        var matched = MainViewModel.TryParseBtwSlashCommand(input, out var question);
        Assert.Equal(expectedMatch, matched);
        Assert.Equal(expectedQuestion, question);
    }

    [Fact]
    public void BtwSlashCommand_IsIncludedInAutocompletePopup()
    {
        var (vm, tempDir) = CreateMainVm();
        try
        {
            vm.InputText = "/btw";
            Assert.True(vm.IsSlashPopupOpen);
            Assert.Contains(vm.FilteredSlashCommands, c => string.Equals(c.Name, "btw", StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _ = vm.DisposeAllSideChatsAsync();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SendInputAsync_InterceptsBtwWithoutModifyingMainConversationEvenWhileWorking()
    {
        var workDir = Environment.CurrentDirectory;
        var (vm, tempDir) = CreateMainVm(
        [
            new AgentRecord
            {
                Id = "parent-1",
                Name = "Main Chat",
                WorkingDirectory = workDir,
                SessionId = "sess-parent-1",
                Status = AgentStatus.Working
            }
        ]);
        try
        {
            var parent = vm.SelectedAgent!;
            parent.Status = AgentStatus.Working;
            Assert.True(parent.IsWorking);
            Assert.Empty(parent.Items);
            Assert.Empty(parent.GetPromptHistory());

            SideChatViewModel? openedSideChat = null;
            string? openedQuestion = null;
            vm.OpenSideChatRequested += (sc, q) =>
            {
                openedSideChat = sc;
                openedQuestion = q;
            };

            vm.InputText = "/btw why is this function async?";
            await vm.SendInputAsync();

            Assert.Equal(string.Empty, vm.InputText);
            Assert.False(vm.IsSlashPopupOpen);
            Assert.Empty(parent.Items);
            Assert.Empty(parent.GetPromptHistory());
            Assert.NotNull(openedSideChat);
            Assert.Equal("parent-1", openedSideChat!.ParentAgentId);
            Assert.Equal("why is this function async?", openedQuestion);

            vm.InputText = "/btw";
            await vm.SendInputAsync();
            Assert.Same(openedSideChat, vm.GetOrCreateSideChat(parent));
            Assert.Null(openedQuestion);
            Assert.Empty(parent.Items);
        }
        finally
        {
            await vm.DisposeAllSideChatsAsync();
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SideChatViewModel_ClearSyncAndToggleReadOnlyDoNotMutateParent()
    {
        var parent = new AgentViewModel(
            new AgentRecord
            {
                Id = "p-side",
                Name = "Feature Branch",
                WorkingDirectory = Environment.CurrentDirectory,
                SessionId = "sess-1"
            },
            _ => { },
            _ => { },
            a => a());

        await using var sideChat = new SideChatViewModel(
            parent,
            new FakeMic(),
            new FakeTranscriber(),
            () => null,
            () => null,
            () => true,
            () => WhisperVoiceService.DefaultModelId,
            () => true,
            a => a());

        Assert.True(sideChat.IsEmpty);
        Assert.False(sideChat.AllowReadOnlyTools);
        Assert.Equal("context only", sideChat.ModeButtonLabel);

        await sideChat.ToggleReadOnlyToolsAsync();
        Assert.True(sideChat.AllowReadOnlyTools);
        Assert.Equal("read files: on", sideChat.ModeButtonLabel);

        await sideChat.SyncWithMainChatAsync();
        Assert.True(sideChat.HasItems);
        Assert.Single(sideChat.Items);
        Assert.True(Assert.IsType<UserMessageItem>(sideChat.Items[0]).IsSystemNotice);
        Assert.Empty(parent.Items);

        await sideChat.ClearChatAsync();
        Assert.True(sideChat.IsEmpty);
        Assert.Null(sideChat.ForkedFromSessionId);
        Assert.Empty(parent.Items);
    }
}
