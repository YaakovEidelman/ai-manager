using AiManager.Controls;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class BugFixesRegressionTests
{
    private sealed class SlowStartMic : IMicrophoneRecorder
    {
        private readonly TaskCompletionSource _startGate = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsRecording { get; private set; }
        public int StopCalls { get; private set; }
        public event Action<float>? LevelChanged;

        public void ReleaseStart() => _startGate.TrySetResult();

        public async Task StartAsync(CancellationToken ct = default)
        {
            await _startGate.Task.ConfigureAwait(false);
            IsRecording = true;
            LevelChanged?.Invoke(0.1f);
        }

        public short[] GetSamplesSnapshot() => [];

        public Task<short[]> StopAsync(CancellationToken ct = default)
        {
            StopCalls++;
            IsRecording = false;
            return Task.FromResult(Array.Empty<short>());
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class StubTranscriber : IVoiceTranscriptionService
    {
        public bool IsModelDownloaded(string modelId) => true;
        public string GetModelPath(string modelId) => Path.Combine(Path.GetTempPath(), modelId);
        public Task EnsureModelDownloadedAsync(string modelId, IProgress<double>? progress, CancellationToken ct) => Task.CompletedTask;
        public Task WarmUpModelAsync(string modelId, CancellationToken ct) => Task.CompletedTask;
        public Task<string> TranscribeAsync(short[] pcm16kMono, string modelId, string? contextPrompt, CancellationToken ct, bool fastLivePass = false) => Task.FromResult(string.Empty);
        public void Dispose() { }
    }

    [Fact]
    public void AttachToHostSession_PreservesReadStateWhenReplayingDeltasAndTrailingTimestamp()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ai-mgr-replay-read-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var projectDir = Path.Combine(tempDir, "projects", PlatformPaths.EncodeClaudeProjectPath(tempDir));
            Directory.CreateDirectory(projectDir);
            var transcriptPath = Path.Combine(projectDir, "sess-read-1.jsonl");
            var t0 = DateTimeOffset.UtcNow.AddMinutes(-5);
            var t1 = DateTimeOffset.UtcNow.AddMinutes(-4);
            var lines = new[]
            {
                $$$"""{"type":"user","uuid":"u1","timestamp":"{{{t0:O}}}","message":{"role":"user","content":"Say hello"}}""",
                $$$"""{"type":"assistant","uuid":"a1","timestamp":"{{{t1:O}}}","message":{"role":"assistant","content":[{"type":"text","text":"Hello there!"}]}}"""
            };
            File.WriteAllLines(transcriptPath, lines);

            var record = new AgentRecord
            {
                Id = "ag-read",
                Name = "Read Agent",
                WorkingDirectory = tempDir,
                SessionId = "sess-read-1",
                Status = AgentStatus.Done,
                IsViewed = true,
                UpdatedAtUtc = t1,
                LastViewedAtUtc = t1.AddSeconds(10)
            };

            var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());
            agent.LoadTranscriptFromDisk(Path.Combine(tempDir, "projects"));
            agent.IsSelected = false;

            var payload = new HostAttachPayload
            {
                AgentId = "ag-read",
                ClaudeSessionId = "sess-read-1",
                IsRunning = true,
                BufferedStdinEvents =
                [
                    new HostBufferedStdinEvent
                    {
                        Kind = "user",
                        UserMessageText = "Say hello",
                        TimestampUtc = t0
                    }
                ],
                BufferedLines =
                [
                    """{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"Hello "}}}""",
                    """{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"there!"}}}""",
                    $$$"""{"type":"assistant","uuid":"a1","timestamp":"{{{t1:O}}}","message":{"role":"assistant","content":[{"type":"text","text":"Hello there!"}]}}""",
                    $$$"""{"type":"result","subtype":"success","is_error":false,"session_id":"sess-read-1","timestamp":"{{{t1:O}}}"}"""
                ]
            };

            var client = new AgentHostClient();
            agent.AttachToHostSession(client, payload);

            Assert.Equal(AgentStatus.Done, agent.Status);
            Assert.True(agent.IsViewed);
            var assistant = Assert.Single(agent.Items.OfType<AssistantMessageItem>());
            Assert.Equal("Hello there!", assistant.Markdown);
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
    public async Task SaveAgents_PersistsEffortLevelAndLastViewedAtUtc()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "ai-mgr-effort-save-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(
                Path.Combine(tempDir, "agents.json"),
                Path.Combine(tempDir, "config.json"),
                Path.Combine(tempDir, "slash.json"),
                Path.Combine(tempDir, "models.json"));

            var originalUpdatedAt = DateTimeOffset.UtcNow.AddHours(-1);
            store.SaveAgents(
            [
                new AgentRecord
                {
                    Id = "ag-eff",
                    Name = "Effort Chat",
                    WorkingDirectory = tempDir,
                    Status = AgentStatus.Done,
                    IsViewed = false,
                    EffortLevel = "high",
                    UpdatedAtUtc = originalUpdatedAt
                }
            ]);

            var vm = new MainViewModel(
                store,
                new ClaudeSessionCatalog(Path.Combine(tempDir, "projects")),
                userProfileOverride: tempDir,
                microphoneRecorder: new SlowStartMic(),
                voiceTranscriber: new StubTranscriber(),
                sideChatMicFactory: () => new SlowStartMic());

            var agent = Assert.Single(vm.DoneAgents);
            await agent.SetEffortLevelAsync("max");
            var beforeMark = agent.Record.UpdatedAtUtc;
            agent.MarkViewed();
            Assert.NotNull(agent.Record.LastViewedAtUtc);
            Assert.Equal(beforeMark, agent.Record.UpdatedAtUtc);

            await vm.DisconnectWindowAsync();
            var reloaded = Assert.Single(store.LoadAgents());
            Assert.Equal("max", reloaded.EffortLevel);
            Assert.True(reloaded.IsViewed);
            Assert.NotNull(reloaded.LastViewedAtUtc);
            await vm.DisposeAllSideChatsAsync();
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
    public async Task VoiceDictationController_QuickReleaseDuringStartDoesNotStayStuckRecording()
    {
        var mic = new SlowStartMic();
        await using var controller = new VoiceDictationController(
            mic,
            new StubTranscriber(),
            dispatchToUi: a => a(),
            errorClearDelay: TimeSpan.Zero,
            livePollInterval: TimeSpan.FromMilliseconds(20));

        var startTask = controller.StartAsync("base.en", "test", holdMode: true);
        await Task.Delay(25);
        await controller.StopAndTranscribeAsync(_ => { });
        mic.ReleaseStart();
        await startTask;

        Assert.False(controller.IsRecording);
        Assert.False(mic.IsRecording);
        Assert.True(mic.StopCalls >= 1);
    }

    [Fact]
    public void SimpleMarkdownBlock_ClearsStaleLiveRevealWithoutClipping()
    {
        var block = new SimpleMarkdownBlock();
        var item = new AssistantMessageItem
        {
            Markdown = "All finished long ago.",
            IsStreaming = false,
            IsLiveReveal = true,
            RevealedLength = 4,
            LastUpdatedUtc = DateTimeOffset.UtcNow.AddSeconds(-10)
        };

        block.DataContext = item;
        block.Markdown = item.Markdown;
        block.SmoothReveal = true;

        Assert.False(block.ClipToBounds);
        Assert.Null(block.OpacityMask);
    }
}
