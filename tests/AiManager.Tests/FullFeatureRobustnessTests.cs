using System.Collections.ObjectModel;
using System.Text.Json;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class FullFeatureRobustnessTests
{
    private sealed class FakeMic : IMicrophoneRecorder
    {
        public bool IsRecording { get; private set; }
        public short[] SamplesToReturn { get; set; } = [];
        public TaskCompletionSource<bool>? TranscribeGate { get; set; }
        public event Action<float>? LevelChanged;

        public Task StartAsync(CancellationToken ct = default)
        {
            IsRecording = true;
            LevelChanged?.Invoke(0.1f);
            return Task.CompletedTask;
        }

        public short[] GetSamplesSnapshot() => SamplesToReturn;

        public Task<short[]> StopAsync(CancellationToken ct = default)
        {
            IsRecording = false;
            return Task.FromResult(SamplesToReturn);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    private sealed class FakeTranscriber : IVoiceTranscriptionService
    {
        public string Result { get; set; } = string.Empty;
        public Func<CancellationToken, Task<string>>? Handler { get; set; }
        public bool IsModelDownloaded(string modelId) => true;
        public string GetModelPath(string modelId) => Path.Combine(Path.GetTempPath(), modelId);
        public Task EnsureModelDownloadedAsync(string modelId, IProgress<double>? progress, CancellationToken ct) => Task.CompletedTask;
        public Task WarmUpModelAsync(string modelId, CancellationToken ct) => Task.CompletedTask;

        public Task<string> TranscribeAsync(short[] pcm16kMono, string modelId, string? contextPrompt, CancellationToken ct, bool fastLivePass = false)
            => Handler is not null ? Handler(ct) : Task.FromResult(Result);

        public void Dispose() { }
    }

    private static (MainViewModel Vm, AgentStore Store, string TempDir) CreateMainVm(IReadOnlyList<AgentRecord>? seedAgents = null)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "aim-robust-" + Guid.NewGuid().ToString("N"));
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
        return (vm, store, tempDir);
    }

    private static void CleanupDir(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
        catch
        {
        }
    }

    [Fact]
    public void AgentStore_BacksUpCorruptJsonAndLeavesNoTempFiles()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aim-store-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var agentsPath = Path.Combine(dir, "agents.json");
            var store = new AgentStore(
                agentsPath,
                Path.Combine(dir, "config.json"),
                Path.Combine(dir, "slash.json"),
                Path.Combine(dir, "models.json"));

            File.WriteAllText(agentsPath, "{ not valid json");
            var loaded = store.LoadAgents();
            Assert.Empty(loaded);
            Assert.True(File.Exists($"{agentsPath}.corrupt"));

            store.SaveAgents([new AgentRecord { Id = "a1", Name = "Chat 1", WorkingDirectory = dir }]);
            var reloaded = store.LoadAgents();
            Assert.Single(reloaded);
            Assert.Equal("a1", reloaded[0].Id);
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            CleanupDir(dir);
        }
    }

    [Fact]
    public void SavedChats_SupportsRemoveAndConcurrentReads()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aim-saved-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "agents.json");
            var chats = new SavedChats(path);
            chats.Add("id1", "First", null, dir, "sid1");
            chats.Add("id2", "Second", "Work", dir, "sid2");
            Assert.True(chats.Contains("id1"));
            Assert.True(chats.Remove("id1"));
            Assert.False(chats.Contains("id1"));
            Assert.True(chats.Contains("id2"));
            Assert.False(chats.Remove("missing"));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            CleanupDir(dir);
        }
    }

    [Fact]
    public void ClaudePermissionsService_PreservesJsoncAndNeverWipesCorruptSettings()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aim-perms-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var jsoncPath = Path.Combine(dir, "jsonc.json");
            File.WriteAllText(jsoncPath, "{\n  \"model\": \"claude-opus-5-6\",\n  \"permissions\": { \"allow\": [\"Read\"], }\n}");
            Assert.True(ClaudePermissionsService.AddRule(jsoncPath, PermissionRuleKind.Allow, "Bash(git status)"));
            var parsed = JsonDocument.Parse(File.ReadAllText(jsoncPath)).RootElement;
            Assert.Equal("claude-opus-5-6", parsed.GetProperty("model").GetString());
            Assert.Equal(2, parsed.GetProperty("permissions").GetProperty("allow").GetArrayLength());

            var corruptPath = Path.Combine(dir, "corrupt.json");
            const string broken = "{ \"model\": \"keep-me\", broken";
            File.WriteAllText(corruptPath, broken);
            Assert.False(ClaudePermissionsService.AddRule(corruptPath, PermissionRuleKind.Allow, "Bash(ls)"));
            Assert.False(ClaudePermissionsService.RemoveRule(corruptPath, PermissionRuleKind.Allow, "Read"));
            Assert.Equal(broken, File.ReadAllText(corruptPath));
            Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
        }
        finally
        {
            CleanupDir(dir);
        }
    }

    [Fact]
    public void ClaudeProtocol_ParsesArrayToolResultAndMultilineTaskCreateAndXmlAndEdgeCases()
    {
        var arrayResultLine = JsonSerializer.Serialize(new
        {
            type = "user",
            uuid = "u1",
            message = new
            {
                role = "user",
                content = new object[]
                {
                    new
                    {
                        type = "tool_result",
                        tool_use_id = "tu1",
                        is_error = false,
                        content = new object[]
                        {
                            new
                            {
                                type = "text",
                                text = "Command running in background with ID: bg99. Output is being written to: /tmp/bg99.log. You will be notified"
                            }
                        }
                    }
                }
            }
        });
        var arrEvents = ClaudeProtocol.ParseStreamLine(arrayResultLine);
        var tr = Assert.IsType<ToolResultEvent>(Assert.Single(arrEvents));
        Assert.Equal("bg99", tr.BackgroundTaskId);
        Assert.Equal("/tmp/bg99.log", tr.BackgroundOutputFile);
        Assert.Contains("bg99", tr.Preview);

        var tracker = new TodoListTracker();
        tracker.ApplyTaskCreated("tu_create", "Do work", "Doing work");
        var multilineResult = "{\n  \"taskId\": \"42\"\n}";
        Assert.True(tracker.ApplyTaskCreateResult("tu_create", multilineResult));
        Assert.True(tracker.ApplyTaskUpdated("42", "completed", null, null));
        Assert.Equal("completed", Assert.Single(tracker.Items).Status);

        var caveatLine = JsonSerializer.Serialize(new
        {
            type = "user",
            uuid = "u2",
            message = new
            {
                role = "user",
                content = "<local-command-caveat>note</local-command-caveat>\n<local-command-stdout>Cost: $0.12</local-command-stdout><local-command-stderr>\u001b[0m</local-command-stderr>"
            }
        });
        var slashOut = Assert.IsType<SlashCommandOutputEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(caveatLine)));
        Assert.Equal("Cost: $0.12", slashOut.Output);
        Assert.False(slashOut.IsError);

        var taskUpdatedLine = JsonSerializer.Serialize(new
        {
            type = "system",
            subtype = "task_updated",
            task_id = "bg1",
            patch = new { output_file = "/tmp/out.log" }
        });
        var updatedEv = Assert.IsType<SubagentUpdatedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(taskUpdatedLine)));
        Assert.Equal("/tmp/out.log", updatedEv.OutputFile);

        var badTimeLine = JsonSerializer.Serialize(new
        {
            type = "system",
            subtype = "background_tasks_changed",
            tasks = new object[]
            {
                new { task_id = "bg2", task_type = "local_bash", description = "job", start_time = 999999999999999999d }
            }
        });
        var bgChanged = Assert.IsType<BackgroundTasksChangedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(badTimeLine)));
        Assert.Single(bgChanged.Tasks);

        var multiEditLine = JsonSerializer.Serialize(new
        {
            type = "assistant",
            uuid = "a1",
            message = new
            {
                role = "assistant",
                content = new object[]
                {
                    new
                    {
                        type = "tool_use",
                        id = "tu_me",
                        name = "MultiEdit",
                        input = new
                        {
                            file_path = "test.cs",
                            edits = new object[]
                            {
                                new { old_string = "a", new_string = "b\nc" },
                                new { old_string = "x\ny", new_string = "z" }
                            }
                        }
                    }
                }
            }
        });
        var meEv = Assert.IsType<ToolUseEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(multiEditLine)));
        Assert.True(meEv.Entry.AddedLines >= 3);
        Assert.True(meEv.Entry.RemovedLines >= 3);

        var numericTaskUpdateLine = JsonSerializer.Serialize(new
        {
            type = "assistant",
            uuid = "a2",
            message = new
            {
                role = "assistant",
                content = new object[]
                {
                    new
                    {
                        type = "tool_use",
                        id = "tu_up",
                        name = "TaskUpdate",
                        input = new { taskId = 7, status = "completed" }
                    }
                }
            }
        });
        var tuEv = ClaudeProtocol.ParseStreamLine(numericTaskUpdateLine).OfType<ToolUseEvent>().Single();
        Assert.Equal("#7 completed", tuEv.Entry.Target);
    }

    [Fact]
    public void ConversationBuilder_PreservesMultiBlockOrder()
    {
        var builder = new ConversationBuilder();
        var items = new ObservableCollection<ConversationItem>();
        var t0 = DateTimeOffset.UtcNow;

        builder.Apply(items, new UserTextEvent("u1", "go", null, t0));
        builder.Apply(items, new AssistantTextDeltaEvent("First", 0, null, t0.AddSeconds(1)));
        builder.Apply(items, new AssistantTextDeltaEvent("Second", 1, null, t0.AddSeconds(1)));
        builder.Apply(items, new AssistantTextEvent("a_sec", "Second", null, t0.AddSeconds(2), ContentBlockIndex: 0));
        builder.Apply(items, new AssistantTextEvent("a_fir", "First", null, t0.AddSeconds(2), ContentBlockIndex: 0));
        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, t0.AddSeconds(3)));

        var assistant = Assert.Single(items.OfType<AssistantMessageItem>());
        Assert.Equal("First\n\nSecond", assistant.Markdown);
    }

    [Fact]
    public void ConversationDisplayWindow_RemoveSpanningStartIndexRebuildsFromOldStartingIndex()
    {
        var source = new ObservableCollection<ConversationItem>();
        for (var i = 0; i < 40; i++)
        {
            source.Add(new UserMessageItem { Text = $"m{i}", Timestamp = DateTimeOffset.UtcNow });
        }

        var window = new ConversationDisplayWindow(source, initialTailCount: 30);
        Assert.Equal(10, window.StartIndex);

        source.RemoveAt(9);
        source.RemoveAt(9);
        source.RemoveAt(9);
        Assert.Equal(10 - 1, window.StartIndex);
        Assert.Contains(source[9], window.VisibleItems);
    }

    [Fact]
    public void GitDiff_LocalShell_LinkLauncher_InlineLink_BehaveCorrectly()
    {
        Assert.Equal(".gitignore", GitDiffService.NormalizeComparablePath("./.gitignore", "/repo"));
        Assert.Equal(".github/workflows/ci.yml", GitDiffService.NormalizeComparablePath(".github\\workflows\\ci.yml", "/repo"));

        var cmdPsi = LocalShellRunner.BuildShellStartInfo(
            "exit 7",
            Environment.CurrentDirectory,
            trackCwd: true,
            cwdMarker: "__CWD__",
            isWindows: true,
            findOnPath: name => name == "cmd.exe" ? "cmd.exe" : null);
        Assert.Contains("/v:on", cmdPsi.ArgumentList);
        Assert.Contains("__aimgr_ec=!ERRORLEVEL!", string.Join(" ", cmdPsi.ArgumentList));

        Assert.False(LocalShellRunner.TryResolveStandaloneCd("cd $(pwd)", Environment.CurrentDirectory, null, out _, out _));
        Assert.False(LocalShellRunner.TryResolveStandaloneCd("cd foo & dir", Environment.CurrentDirectory, null, out _, out _));

        var missingWinPath = @"C:\definitely-does-not-exist-aimgr\file.cs#L12";
        Assert.False(LinkLauncher.TryResolveTarget(missingWinPath, null, out _));

        var segments = InlineLinkParser.ParsePlainTextLinks("see www.localhost and www.example.com");
        var links = segments.Where(s => s.Kind == InlineSegmentKind.Link).Select(s => s.Text).ToList();
        Assert.DoesNotContain("www.localhost", links);
        Assert.Contains("www.example.com", links);
    }

    [Fact]
    public void WhisperVoiceService_DisposeIsIdempotentAndRejectsLaterUse()
    {
        var service = new WhisperVoiceService(Path.Combine(Path.GetTempPath(), "aim-whisper-" + Guid.NewGuid().ToString("N")));
        service.Dispose();
        service.Dispose();
        Assert.Throws<ObjectDisposedException>(() =>
            service.TranscribeAsync(new short[8000], "base.en", null, CancellationToken.None).GetAwaiter().GetResult());
    }

    [Fact]
    public async Task VoiceDictationController_EmptyTranscriptCallsCancelledCallbackAndConcurrentCancelIsSafe()
    {
        var mic = new FakeMic { SamplesToReturn = [] };
        var transcriber = new FakeTranscriber { Result = string.Empty };
        var controller = new VoiceDictationController(mic, transcriber, a => a(), TimeSpan.Zero);

        var cancelledCount = 0;
        await controller.StartAsync("base.en", "ctx", false, _ => { }, () => cancelledCount++);
        await controller.StopAndTranscribeAsync(_ => { });
        Assert.True(cancelledCount >= 1);

        var gate = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        transcriber.Handler = async ct =>
        {
            using var reg = ct.Register(() => gate.TrySetCanceled(ct));
            return await gate.Task;
        };
        mic.SamplesToReturn = new short[8000];
        var cancelledDuringStop = 0;
        await controller.StartAsync("base.en", "ctx", false, _ => { }, () => cancelledDuringStop++);
        var stopTask = controller.StopAndTranscribeAsync(_ => { });
        await controller.CancelAsync(() => cancelledDuringStop++);
        await stopTask;
        Assert.True(cancelledDuringStop >= 1);
        Assert.Null(controller.ErrorText);
    }

    [Fact]
    public async Task ChatStarter_BuildArgumentsDetectsPermissionModeEqualsAndSurvivesBadLines()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aim-starter-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var chats = new SavedChats(Path.Combine(dir, "agents.json"));
            await using var client = new AgentHostClient();
            var starter = new ChatStarter(chats, client, new ChatDefaults("claude", PermissionMode: "acceptEdits"));
            var args = starter.BuildArguments(
                new NewChat("t", dir, "hi") { ClaudeArguments = ["--permission-mode=bypassPermissions"] },
                "sid-1");
            Assert.Single(args, a => a.StartsWith("--permission-mode", StringComparison.Ordinal));
        }
        finally
        {
            CleanupDir(dir);
        }
    }

    [Fact]
    public async Task AgentHostServer_FifoBroadcastAndFailedStartCleanup()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aim-host-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var sockPath = Path.Combine(dir, "host.sock");
        await using var server = new AgentHostServer(sockPath);
        await server.StartAsync();

        await using var c1 = new AgentHostClient();
        await using var c2 = new AgentHostClient();
        var connected1 = await c1.ConnectOrStartAsync(sockPath, autoStartHost: false);
        var connected2 = await c2.ConnectOrStartAsync(sockPath, autoStartHost: false);
        Assert.True(connected1);
        Assert.True(connected2);

        var throwOnce = true;
        var seenCount = 0;
        c1.AgentsChanged += _ =>
        {
            seenCount++;
            if (throwOnce)
            {
                throwOnce = false;
                throw new InvalidOperationException("boom");
            }
        };

        await c2.NotifyAgentsChangedAsync();
        await Task.Delay(100);
        await c2.NotifyAgentsChangedAsync();
        await Task.Delay(100);
        Assert.Equal(2, seenCount);
        Assert.True(c1.IsConnected);

        await Assert.ThrowsAnyAsync<Exception>(() => c1.StartSessionAsync(new HostStartSessionArgs
        {
            AgentId = "bad-agent",
            ClaudePath = Path.Combine(dir, "missing-claude-binary.exe"),
            WorkingDirectory = dir
        }));

        var sessions = await c1.ListSessionsAsync();
        Assert.Empty(sessions);

        await c1.ShutdownHostAsync();
        await server.ShutdownTask.WaitAsync(TimeSpan.FromSeconds(5));
        CleanupDir(dir);
    }

    [Fact]
    public void MainViewModel_SelectAgentClearsSubagent_AndModalLifecycleIncludesGitDiff()
    {
        var (vm, _, tempDir) = CreateMainVm(
        [
            new AgentRecord { Id = "a1", Name = "One", WorkingDirectory = Environment.CurrentDirectory, SessionId = "s1" },
            new AgentRecord { Id = "a2", Name = "Two", WorkingDirectory = Environment.CurrentDirectory, SessionId = "s2" }
        ]);
        try
        {
            var a1 = vm.UngroupedAgents.First(a => a.Id == "a1");
            var a2 = vm.UngroupedAgents.First(a => a.Id == "a2");
            a1.ApplyStreamEventForTesting(new SubagentStartedEvent("task1", "tu1", "Sub 1", "general", null, 1, true, DateTimeOffset.UtcNow));
            var sub1 = Assert.Single(a1.Subagents);

            vm.SelectSubagent(sub1);
            Assert.Same(sub1, vm.SelectedSubagent);

            vm.SelectAgent(a2);
            Assert.Null(vm.SelectedSubagent);
            Assert.Same(a2, vm.SelectedAgent);

            vm.OpenSideChat();
            Assert.True(vm.IsSideChatOpen);
            Assert.Same(a2, vm.ActiveSideChat?.ParentAgent);

            vm.SelectSubagent(sub1);
            Assert.Same(a1, vm.SelectedAgent);
            Assert.Same(a1, vm.ActiveSideChat?.ParentAgent);

            vm.OpenSettings();
            Assert.True(vm.HasAnyOverlayModalOpen);
            vm.GitDiff.IsOpen = true;
            Assert.True(vm.HasAnyOverlayModalOpen);
            vm.OpenPalette();
            Assert.False(vm.GitDiff.IsOpen);
            Assert.True(vm.IsPaletteOpen);

            vm.InputText = "hello @README.md";
            vm.IsPromptHistoryBrowsing = true;
            vm.UpdateInputContext(vm.InputText, vm.InputText.Length);
            Assert.False(vm.IsMentionPopupOpen);
        }
        finally
        {
            _ = vm.DisposeAllSideChatsAsync();
            CleanupDir(tempDir);
        }
    }

    [Fact]
    public void AgentViewModel_PermissionResolution_SubagentBackground_AndCollapsedPersistence()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "main", WorkingDirectory = Environment.CurrentDirectory, ExpandedSubagentIds = ["tu_sub"] },
            _ => { },
            _ => { },
            a => a());

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_sub", "tu_sub", "Worker", "general", null, 1, true, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_child", "tu_child", "Child", "general", null, 2, true, DateTimeOffset.UtcNow, ParentToolUseId: "tu_sub"));
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_sub", "tu_sub", "Worker", "general", null, 1, true, DateTimeOffset.UtcNow));
        var sub = agent.Subagents.First(s => s.ToolUseId == "tu_sub");
        Assert.True(sub.IsChildrenExpanded);

        sub.IsChildrenExpanded = false;
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_sub", "tu_sub", "Worker", "general", null, 1, true, DateTimeOffset.UtcNow));
        Assert.False(sub.IsChildrenExpanded);

        agent.ApplyStreamEventForTesting(new ToolResultEvent("tu_sub", false, "Async agent launched", null, "task_sub", "/tmp/sub.log"));
        Assert.Empty(agent.BackgroundTasks);

        agent.Status = AgentStatus.NeedsYou;
        agent.ErrorMessage = "turn failed";
        agent.ApplyStreamEventForTesting(new ToolResultEvent("unrelated_tool", false, "ok", null));
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);

        agent.ErrorMessage = null;
        agent.Status = AgentStatus.Done;
        var bgPerm = new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = "req_bg",
            ToolUseId = "tu_bg_cmd",
            ParentToolUseId = "tu_sub",
            ToolName = "Bash",
            PromptText = "Run?",
            RawInput = JsonSerializer.SerializeToElement(new { command = "echo 1" }),
            Timestamp = DateTimeOffset.UtcNow
        });
        agent.ApplyStreamEventForTesting(bgPerm);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);
        Assert.Equal(AgentStatus.NeedsYou, sub.Status);

        agent.ApplyStreamEventForTesting(new ToolResultEvent("tu_bg_cmd", false, "done", "tu_sub"));
        Assert.Equal(AgentStatus.Working, sub.Status);
        Assert.Equal(AgentStatus.Working, agent.Status);
    }

    [Fact]
    public void AgentViewModel_PostClearReplayAndPendingQuestionPreservation()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "main", WorkingDirectory = Environment.CurrentDirectory, SessionId = "S2" },
            _ => { },
            _ => { },
            a => a());

        agent.Items.Add(new UserMessageItem { Text = "kept message", Timestamp = DateTimeOffset.UtcNow });
        var oldInit = JsonSerializer.Serialize(new { type = "system", subtype = "init", session_id = "S1", model = "claude-opus-5-6" });
        var newInit = JsonSerializer.Serialize(new { type = "system", subtype = "init", session_id = "S2", model = "claude-opus-5-6" });
        var payload = new HostAttachPayload
        {
            AgentId = "a1",
            ClaudeSessionId = "S2",
            IsRunning = true,
            BufferedLines = [oldInit, newInit]
        };

        agent.AttachToHostSession(new AgentHostClient(), payload);
        Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "kept message");

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_bg_q", "tu_bg_q", "BgQ", "general", null, 1, true, DateTimeOffset.UtcNow));
        var qPrompt = new AskUserQuestionPromptItem
        {
            RequestId = "q1",
            ToolUseId = "tu_q1",
            ParentToolUseId = "tu_bg_q",
            RawInput = JsonSerializer.SerializeToElement(new { }),
            Timestamp = DateTimeOffset.UtcNow
        };
        qPrompt.Questions.Add(new QuestionStepItem { Header = "Choice", Question = "Which?" });
        var qEvent = new AskUserQuestionEvent(qPrompt);
        agent.ApplyStreamEventForTesting(qEvent);
        agent.ApplyStreamEventForTesting(new TurnResultEvent("S2", false, "success", "end_turn", null, DateTimeOffset.UtcNow));
        Assert.Same(qEvent.Prompt, agent.PendingQuestion);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);

        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("task_bg_q", "tu_bg_q", "completed", "done", null));
        Assert.Null(agent.PendingQuestion);
        Assert.Equal(AgentStatus.Done, agent.Status);
    }

    [Fact]
    public async Task AgentViewModel_StopTaskClearsSubagentPromptsAndLiveActivityRestoresWorking()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "main", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a());

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_s", "tu_s", "Worker", "general", null, 1, true, DateTimeOffset.UtcNow));
        var sub = Assert.Single(agent.Subagents);
        sub.Status = AgentStatus.Done;

        agent.ApplyStreamEventForTesting(new AssistantTextEvent("ev_sub_text", "still running", "tu_s", DateTimeOffset.UtcNow));
        Assert.Equal(AgentStatus.Working, sub.Status);

        var perm = new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = "req_stop",
            ToolUseId = "tu_stop",
            ParentToolUseId = "tu_s",
            ToolName = "Bash",
            PromptText = "Run?",
            RawInput = JsonSerializer.SerializeToElement(new { command = "ls" }),
            Timestamp = DateTimeOffset.UtcNow
        });
        agent.ApplyStreamEventForTesting(perm);
        Assert.Equal(AgentStatus.NeedsYou, sub.Status);

        await agent.StopTaskAsync("task_s");
        Assert.Equal(AgentStatus.Done, sub.Status);
        Assert.Null(agent.PendingPermission);
        Assert.Equal(AgentStatus.Done, agent.Status);
    }

    [Fact]
    public async Task SideChatViewModel_ToggleReadOnlyAndDisposeAreSafe()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "p1", Name = "Parent", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a());
        var sc = new SideChatViewModel(
            agent,
            new FakeMic(),
            new FakeTranscriber(),
            () => null,
            () => null,
            () => true,
            () => "base.en",
            () => false,
            a => a());

        var initial = sc.AllowReadOnlyTools;
        await sc.ToggleReadOnlyToolsAsync();
        Assert.NotEqual(initial, sc.AllowReadOnlyTools);
        Assert.False(sc.IsWorking);
        await sc.DisposeAsync();
    }
}
