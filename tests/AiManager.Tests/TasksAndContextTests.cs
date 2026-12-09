using System.Text.Json;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class TasksAndContextTests
{
    [Fact]
    public void BuildsStopTaskAndParsesShellMonitorAndUsageEvents()
    {
        var stopJson = ClaudeProtocol.BuildStopTaskRequest("req_stop_1", "bqctufm4u");
        using var stopDoc = JsonDocument.Parse(stopJson);
        Assert.Equal("control_request", stopDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("stop_task", stopDoc.RootElement.GetProperty("request").GetProperty("subtype").GetString());
        Assert.Equal("bqctufm4u", stopDoc.RootElement.GetProperty("request").GetProperty("task_id").GetString());

        var shellStarted = """{"type":"system","subtype":"task_started","task_id":"t_sh1","tool_use_id":"tu_1","task_type":"local_bash","description":"Watch build"}""";
        var bgEv = Assert.IsType<BackgroundTaskStartedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(shellStarted)));
        Assert.Equal("t_sh1", bgEv.TaskId);
        Assert.Equal("local_bash", bgEv.TaskType);

        var monitorStarted = """{"type":"system","subtype":"task_started","task_id":"t_mon1","tool_use_id":"tu_2","task_type":"monitor","description":"Watch log"}""";
        var monEv = Assert.IsType<BackgroundTaskStartedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(monitorStarted)));
        Assert.Equal("monitor", monEv.TaskType);

        var changedLine = """{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"t_sh1","task_type":"local_bash","description":"Watch build","start_time":1796764004468}]}""";
        var changedEv = Assert.IsType<BackgroundTasksChangedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(changedLine)));
        Assert.Single(changedEv.Tasks);

        var assistantUsage = """
            {
              "type":"assistant",
              "uuid":"a1",
              "parent_tool_use_id":null,
              "message":{
                "model":"claude-opus-5-5",
                "role":"assistant",
                "usage":{"input_tokens":10,"cache_creation_input_tokens":2000,"cache_read_input_tokens":30000,"output_tokens":90},
                "content":[{"type":"text","text":"Hi"}]
              }
            }
            """;
        var events = ClaudeProtocol.ParseStreamLine(assistantUsage);
        var usageEv = Assert.Single(events.OfType<UsageUpdateEvent>());
        Assert.Equal(10, usageEv.InputTokens);
        Assert.Equal(2000, usageEv.CacheCreationTokens);
        Assert.Equal(30000, usageEv.CacheReadTokens);
        Assert.Equal(90, usageEv.OutputTokens);
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-opus-5-5"));
        Assert.Equal(200_000, ClaudeProtocol.InferContextWindowFromModel("claude-sonnet-4-5"));
    }

    [Fact]
    public void AgentManagesBackgroundTasksContextAndUserMessageDots()
    {
        var tempOut = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tempOut, ["line 1", "line 2", "line 3"]);

            var record = new AgentRecord { Id = "ag1", Name = "main", WorkingDirectory = "/repo" };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());

            agent.Items.Add(new UserMessageItem { Text = "First question" });
            agent.Items.Add(new UserMessageItem { Text = "[Request interrupted by user]", IsSystemNotice = true });
            agent.Items.Add(new UserMessageItem { Text = "Second question" });

            Assert.Equal(2, agent.UserMessageDots.Count);
            Assert.Equal("1. First question", agent.UserMessageDots[0].TooltipText);
            Assert.Equal("2. Second question", agent.UserMessageDots[1].TooltipText);
            Assert.True(agent.UserMessageDots[1].IsActive);

            agent.SetActiveUserMessageIndex(1);
            Assert.True(agent.UserMessageDots[0].IsActive);
            Assert.False(agent.UserMessageDots[1].IsActive);

            agent.ApplyStreamEventForTesting(new ToolUseEvent("u_mon", new ToolCallEntry
            {
                ToolUseId = "tu_mon",
                ToolName = "Monitor",
                Category = ToolCategory.Command,
                Target = "tail -f app.log"
            }, DateTimeOffset.UtcNow));

            agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent(
                "task_m1",
                "tu_mon",
                "local_bash",
                "Watch app log",
                null,
                tempOut,
                DateTimeOffset.UtcNow));

            Assert.Empty(agent.Subagents);
            var task = Assert.Single(agent.BackgroundTasks);
            Assert.Equal("monitor", task.KindLabel);
            Assert.Equal("tail -f app.log", task.Command);
            Assert.True(task.IsRunning);
            Assert.Equal("1", agent.ShellCountText);

            task.ToggleExpanded();
            Assert.Contains("line 3", task.OutputPreview);

            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("task_m1", "tu_mon", "completed", "Log finished", tempOut));
            Assert.False(task.IsRunning);
            Assert.Equal("completed", task.Status);
            Assert.Equal("completed", task.StatusLabel);

            agent.ApplyStreamEventForTesting(new UsageUpdateEvent(100, 50_000, 700_000, 900, 1_000_000, "claude-opus-5-5", 0.42));
            Assert.Equal(751_000, agent.ContextUsedTokens);
            Assert.Equal(249_000, agent.ContextRemainingTokens);
            Assert.Equal(75, agent.ContextUsedPercent);
            Assert.True(agent.IsContextHigh);
            Assert.Equal("opus-5-5", agent.ShortModelLabel);
            Assert.Contains("249k left", agent.ContextShortText);
        }
        finally
        {
            File.Delete(tempOut);
        }
    }

    [Fact]
    public void LiveToolResultAttachesOutputFileAndBackgroundWakeupTogglesStatus()
    {
        var tempOut = Path.GetTempFileName();
        try
        {
            File.WriteAllText(tempOut, "timer output\n");

            var record = new AgentRecord { Id = "ag_wake", Name = "main", WorkingDirectory = "/repo", Status = AgentStatus.Done };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());

            agent.ApplyStreamEventForTesting(new ToolUseEvent("u_sh", new ToolCallEntry
            {
                ToolUseId = "tu_sh",
                ToolName = "Bash",
                Category = ToolCategory.Command,
                Target = "sleep 5 && echo hi"
            }, DateTimeOffset.UtcNow));

            agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent(
                "task_sh1",
                "tu_sh",
                "local_bash",
                "Sleep 5s",
                null,
                null,
                DateTimeOffset.UtcNow));

            var toolResultJson = $$$"""{"type":"user","uuid":"u_tr","parent_tool_use_id":null,"message":{"role":"user","content":[{"tool_use_id":"tu_sh","type":"tool_result","content":"Command running in background with ID: task_sh1. Output is being written to: {{{tempOut.Replace("\\", "\\\\")}}}. You will be notified when it completes.","is_error":false}]}}""";
            foreach (var ev in ClaudeProtocol.ParseStreamLine(toolResultJson))
            {
                agent.ApplyStreamEventForTesting(ev);
            }

            Assert.Empty(agent.Subagents);
            var bg = Assert.Single(agent.BackgroundTasks);
            Assert.Equal(tempOut, bg.OutputFile);

            agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "completed", null));
            Assert.Equal(AgentStatus.Done, agent.Status);

            agent.ApplyStreamEventForTesting(new AssistantTextEvent("u_wake_1", "Timer finished!", null, DateTimeOffset.UtcNow));
            Assert.Equal(AgentStatus.Working, agent.Status);

            agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "completed", null));
            Assert.Equal(AgentStatus.Done, agent.Status);
        }
        finally
        {
            File.Delete(tempOut);
        }
    }

    [Fact]
    public void TranscriptReplayFiltersTaskNotificationAndRestoresShellHistory()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-tr-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var outFile = Path.Combine(tempDir, "bg.output");
            File.WriteAllText(outFile, "hello from shell\n");
            var transcriptPath = Path.Combine(tempDir, "sess.jsonl");

            var escapedOut = outFile.Replace("\\", "\\\\");
            File.WriteAllLines(transcriptPath,
            [
                """{"type":"user","uuid":"u1","message":{"role":"user","content":"Start a timer"}}""",
                """{"type":"assistant","uuid":"a1","message":{"role":"assistant","content":[{"type":"tool_use","id":"tu_bg1","name":"Bash","input":{"command":"sleep 3 && echo hi","description":"Timer shell","run_in_background":true}}]}}""",
                $$$"""{"type":"user","uuid":"u2","message":{"role":"user","content":[{"tool_use_id":"tu_bg1","type":"tool_result","content":"Command running in background with ID: b123. Output is being written to: {{{escapedOut}}}. You will be notified when it completes.","is_error":false}]}}""",
                $$$"""{"type":"user","uuid":"u3","message":{"role":"user","content":"<task-notification>\n<task-id>b123</task-id>\n<tool-use-id>tu_bg1</tool-use-id>\n<output-file>{{{escapedOut}}}</output-file>\n<status>killed</status>\n<summary>Background command stopped</summary>\n</task-notification>"}}"""
            ]);

            var agent = new AgentViewModel(new AgentRecord { Id = "ag_hist", Name = "hist", WorkingDirectory = tempDir }, _ => { }, _ => { }, a => a());
            agent.LoadTranscriptFromPath(transcriptPath);

            Assert.Empty(agent.Subagents);
            var userMsgs = agent.Items.OfType<UserMessageItem>().ToList();
            Assert.Single(userMsgs);
            Assert.Equal("Start a timer", userMsgs[0].Text);

            var shell = Assert.Single(agent.BackgroundTasks);
            Assert.Equal("b123", shell.TaskId);
            Assert.Equal(outFile, shell.OutputFile);
            Assert.Equal("killed", shell.Status);
            Assert.Equal("stopped", shell.StatusLabel);
            shell.RefreshOutput();
            Assert.Contains("hello from shell", shell.OutputPreview);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task MainViewModelManagesShellsModalAndAgentCloseArchiveDeleteAndFork()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-mvm-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var workDir = Path.Combine(root, "repo");
        var projDir = Path.Combine(claudeRoot, "projects", PlatformPaths.EncodeClaudeProjectPath(workDir));
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "sessions-meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var agentsPath = Path.Combine(root, "agents.json");
        var configPath = Path.Combine(root, "config.json");

        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(projDir);

        try
        {
            var s1File = Path.Combine(projDir, "sess-one.jsonl");
            var s2File = Path.Combine(projDir, "sess-two.jsonl");
            await File.WriteAllTextAsync(s1File, JsonSerializer.Serialize(new { type = "user", cwd = workDir, message = new { role = "user", content = "One" } }) + "\n");
            await File.WriteAllTextAsync(s2File, JsonSerializer.Serialize(new { type = "user", cwd = workDir, message = new { role = "user", content = "Two" } }) + "\n");

            var outA = Path.Combine(root, "a.out");
            var outB = Path.Combine(root, "b.out");
            await File.WriteAllTextAsync(outA, "output alpha\n");
            await File.WriteAllTextAsync(outB, "output beta\n");

            var store = new AgentStore(agentsPath, configPath);
            store.SaveAgents(
            [
                new AgentRecord { Id = "id1", Name = "agent-one", WorkingDirectory = workDir, SessionId = "sess-one", Status = AgentStatus.Done },
                new AgentRecord { Id = "id2", Name = "agent-two", WorkingDirectory = workDir, SessionId = "sess-two", Status = AgentStatus.Done }
            ]);

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            Assert.Equal(2, vm.DoneAgents.Count);
            var first = vm.DoneAgents.First(a => a.Id == "id1");
            var second = vm.DoneAgents.First(a => a.Id == "id2");

            first.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("t1", "tu1", "local_bash", "First shell", "echo a", outA, DateTimeOffset.UtcNow));
            first.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("t2", "tu2", "monitor", "Second monitor", "tail b", outB, DateTimeOffset.UtcNow));

            vm.OpenShellsModal(first);
            Assert.True(vm.IsShellsModalOpen);
            Assert.Equal(first, vm.ShellsModalAgent);
            Assert.NotNull(vm.SelectedShellTask);
            var firstTab = vm.SelectedShellTask!;
            Assert.Contains("output beta", firstTab.OutputPreview);

            vm.SelectAdjacentShellTask(1);
            Assert.NotSame(firstTab, vm.SelectedShellTask);
            Assert.True(vm.SelectedShellTask!.IsSelected);
            Assert.False(firstTab.IsSelected);

            vm.CloseShellsModal();
            Assert.False(vm.IsShellsModalOpen);

            await vm.CloseAgentAsync(first);
            Assert.Single(vm.DoneAgents);
            Assert.True(File.Exists(s1File));

            await vm.ArchiveAgentAsync(second);
            Assert.Empty(vm.DoneAgents);
            Assert.False(File.Exists(s2File));
            Assert.Single(catalog.ScanAllSessions(), s => s.SessionId == "sess-two" && s.IsArchived);

            var draft = new AgentViewModel(new AgentRecord { Id = "no-sess", Name = "draft", WorkingDirectory = workDir }, _ => { }, _ => { });
            await vm.ForkAgentAsync(draft);
            Assert.Equal("send a message before forking", draft.ErrorMessage);

            var delAgent = new AgentViewModel(new AgentRecord { Id = "id3", Name = "agent-three", WorkingDirectory = workDir, SessionId = "sess-one" }, _ => { }, _ => { });
            vm.RequestDeleteAgent(delAgent);
            Assert.True(vm.IsDeleteAgentConfirmOpen);
            await vm.ConfirmDeleteAgentAsync();
            Assert.False(vm.IsDeleteAgentConfirmOpen);
            Assert.False(File.Exists(s1File));

            vm.InputText = "/fork";
            Assert.True(vm.IsSlashPopupOpen);
            Assert.Contains(vm.FilteredSlashCommands, c => c.Name == "fork");
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MonitorUpdatesTaskTypeAfterSnapshotAndParsesToolResult()
    {
        var agent = new AgentViewModel(new AgentRecord { Id = "m1", Name = "mon", WorkingDirectory = "/repo" }, _ => { }, _ => { }, a => a());

        agent.ApplyStreamEventForTesting(new ToolUseEvent("u_mon", new ToolCallEntry
        {
            ToolUseId = "tu_mon1",
            ToolName = "Monitor",
            Category = ToolCategory.Command,
            Target = "tail -f dev.log"
        }, DateTimeOffset.UtcNow));

        agent.ApplyStreamEventForTesting(new BackgroundTasksChangedEvent([
            new BackgroundTaskSnapshot("t_mon1", "local_bash", "Watch dev log", DateTimeOffset.UtcNow)
        ]));

        var task = Assert.Single(agent.BackgroundTasks);
        Assert.Equal("shell", task.KindLabel);

        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent(
            "t_mon1",
            "tu_mon1",
            "local_bash",
            "Watch dev log",
            null,
            null,
            DateTimeOffset.UtcNow));

        Assert.Equal("monitor", task.KindLabel);
        Assert.Equal("$ tail -f dev.log", task.PromptLine);
        Assert.Equal("\u25d0 1 monitor", agent.TasksBadgeText);

        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent(
            "t_sh1",
            "tu_sh1",
            "local_bash",
            "Build server",
            "npm run dev",
            null,
            DateTimeOffset.UtcNow));

        Assert.Equal("\u25d0 1 shell \u00b7 1 monitor", agent.TasksBadgeText);

        var monitorToolResult = """{"type":"user","uuid":"u_mr","message":{"role":"user","content":[{"tool_use_id":"tu_mon2","type":"tool_result","content":"Monitor started (task t_mon2, expires in 30s). You will be notified on each event."}]}}""";
        var resEv = Assert.Single(ClaudeProtocol.ParseStreamLine(monitorToolResult).OfType<ToolResultEvent>());
        Assert.Equal("t_mon2", resEv.BackgroundTaskId);
    }

    [Fact]
    public void ParsesPermissionModeEventsAndBuildsSetPermissionModeRequest()
    {
        var reqJson = ClaudeProtocol.BuildSetPermissionModeRequest("pm_1", "auto");
        using var reqDoc = JsonDocument.Parse(reqJson);
        Assert.Equal("set_permission_mode", reqDoc.RootElement.GetProperty("request").GetProperty("subtype").GetString());
        Assert.Equal("auto", reqDoc.RootElement.GetProperty("request").GetProperty("mode").GetString());

        var initLine = """{"type":"system","subtype":"init","session_id":"s1","model":"claude-opus-5-5","cwd":"/repo","permissionMode":"auto"}""";
        var initEv = Assert.Single(ClaudeProtocol.ParseStreamLine(initLine).OfType<SessionInitEvent>());
        Assert.Equal("auto", initEv.PermissionMode);

        var statusLine = """{"type":"system","subtype":"status","status":null,"permissionMode":"acceptEdits"}""";
        var statusEv = Assert.Single(ClaudeProtocol.ParseStreamLine(statusLine).OfType<PermissionModeChangedEvent>());
        Assert.Equal("acceptEdits", statusEv.Mode);

        var ctrlLine = """{"type":"control_response","response":{"subtype":"success","request_id":"pm_1","response":{"mode":"auto"}}}""";
        var ctrlEv = Assert.Single(ClaudeProtocol.ParseStreamLine(ctrlLine).OfType<PermissionModeChangedEvent>());
        Assert.Equal("auto", ctrlEv.Mode);

        var agent = new AgentViewModel(new AgentRecord { Id = "pm", Name = "pm", WorkingDirectory = "/repo" }, _ => { }, _ => { }, a => a());
        agent.ApplyStreamEventForTesting(initEv);
        Assert.Equal("mode: auto", agent.PermissionModeLabel);

        agent.ApplyStreamEventForTesting(statusEv);
        Assert.Equal("mode: accept edits", agent.PermissionModeLabel);
    }

    [Fact]
    public void EnvVarParserParsesFormatsMergesAndStripsApiKey()
    {
        var parsed = EnvVarParser.Parse(
            """
            # comment
            FOO=bar
            export BAZ="hello world"
            ANTHROPIC_API_KEY=sk-should-be-dropped
            anthropic_api_key=sk-lower
            QUOTED='single'
            """);

        Assert.Equal(3, parsed.Count);
        Assert.Equal("bar", parsed["FOO"]);
        Assert.Equal("hello world", parsed["BAZ"]);
        Assert.Equal("single", parsed["QUOTED"]);
        Assert.False(parsed.ContainsKey("ANTHROPIC_API_KEY"));

        var merged = EnvVarParser.Merge(
            new Dictionary<string, string> { ["A"] = "1", ["SHARED"] = "global", ["ANTHROPIC_API_KEY"] = "nope" },
            new Dictionary<string, string> { ["B"] = "2", ["SHARED"] = "agent" });

        Assert.Equal("1", merged["A"]);
        Assert.Equal("2", merged["B"]);
        Assert.Equal("agent", merged["SHARED"]);
        Assert.False(merged.ContainsKey("ANTHROPIC_API_KEY"));

        var formatted = EnvVarParser.Format(merged);
        Assert.Contains("A=1", formatted);
        Assert.Contains("SHARED=agent", formatted);
    }

    [Fact]
    public void GitBranchReaderReadsRegularDetachedAndWorktreeBranches()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-git-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var regularRepo = Path.Combine(root, "regular");
            var subDir = Path.Combine(regularRepo, "src", "app");
            Directory.CreateDirectory(Path.Combine(regularRepo, ".git"));
            Directory.CreateDirectory(subDir);
            File.WriteAllText(Path.Combine(regularRepo, ".git", "HEAD"), "ref: refs/heads/feat/forks-and-env\n");
            Assert.Equal("feat/forks-and-env", GitBranchReader.ReadBranch(subDir));

            File.WriteAllText(Path.Combine(regularRepo, ".git", "HEAD"), "0123456789abcdef0123456789abcdef01234567\n");
            Assert.Equal("0123456", GitBranchReader.ReadBranch(regularRepo));

            var wtRepo = Path.Combine(root, "wt");
            var linkedGitDir = Path.Combine(root, "realgit", "worktrees", "wt1");
            Directory.CreateDirectory(wtRepo);
            Directory.CreateDirectory(linkedGitDir);
            File.WriteAllText(Path.Combine(wtRepo, ".git"), "gitdir: ../realgit/worktrees/wt1\n");
            File.WriteAllText(Path.Combine(linkedGitDir, "HEAD"), "ref: refs/heads/wt-branch\n");
            Assert.Equal("wt-branch", GitBranchReader.ReadBranch(wtRepo));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task MainViewModelNestsForksJumpsToNeedsYouPromotesOrphansAndSavesSettings()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-fork-set-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var workDir = Path.Combine(root, "repo");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "sessions-meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var agentsPath = Path.Combine(root, "agents.json");
        var configPath = Path.Combine(root, "config.json");

        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(Path.Combine(claudeRoot, "projects"));

        try
        {
            var now = DateTimeOffset.UtcNow;
            var store = new AgentStore(agentsPath, configPath);
            store.SaveAgents(
            [
                new AgentRecord { Id = "parent1", Name = "main-task", WorkingDirectory = workDir, Status = AgentStatus.Done, UpdatedAtUtc = now.AddMinutes(-2) },
                new AgentRecord { Id = "fork1", Name = "main-task (fork)", ParentAgentId = "parent1", WorkingDirectory = workDir, Status = AgentStatus.NeedsYou, UpdatedAtUtc = now }
            ]);

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            var rootAgent = Assert.Single(vm.DoneAgents);
            Assert.Equal("parent1", rootAgent.Id);
            Assert.Empty(vm.NeedsYouAgents);

            var forkAgent = Assert.Single(rootAgent.Forks);
            Assert.Equal("fork1", forkAgent.Id);
            Assert.Same(rootAgent, forkAgent.ParentAgent);
            Assert.True(forkAgent.IsFork);

            vm.JumpToNextNeedsYou();
            Assert.Same(forkAgent, vm.SelectedAgent);

            vm.JumpToForkParent();
            Assert.Same(rootAgent, vm.SelectedAgent);

            vm.OpenSettings();
            Assert.True(vm.IsSettingsOpen);
            vm.SetSettingsPermissionMode("auto");
            vm.SettingsGlobalEnvText = "MY_VAR=123\nNODE_ENV=test";
            vm.SaveSettings();
            Assert.False(vm.IsSettingsOpen);

            var reloadedConfig = store.LoadConfig();
            Assert.Equal("auto", reloadedConfig.PermissionMode);
            Assert.Equal("123", reloadedConfig.Environment?["MY_VAR"]);
            Assert.Equal("test", reloadedConfig.Environment?["NODE_ENV"]);

            await vm.CloseAgentAsync(rootAgent);
            Assert.Single(vm.NeedsYouAgents);
            Assert.False(forkAgent.IsFork);
            Assert.Null(forkAgent.ParentAgent);
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task AgentTracksViewedVsUnviewedDoneStateAndPersistsIt()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-view-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var workDir = Path.Combine(root, "repo");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "sessions-meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var agentsPath = Path.Combine(root, "agents.json");
        var configPath = Path.Combine(root, "config.json");

        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(Path.Combine(claudeRoot, "projects"));

        try
        {
            var now = DateTimeOffset.UtcNow;
            var store = new AgentStore(agentsPath, configPath);
            store.SaveAgents(
            [
                new AgentRecord { Id = "a1", Name = "agent-one", WorkingDirectory = workDir, Status = AgentStatus.Done, IsViewed = true, UpdatedAtUtc = now },
                new AgentRecord { Id = "a2", Name = "agent-two", WorkingDirectory = workDir, Status = AgentStatus.Done, IsViewed = true, UpdatedAtUtc = now.AddMinutes(-1) }
            ]);

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            var a1 = vm.DoneAgents.First(a => a.Id == "a1");
            var a2 = vm.DoneAgents.First(a => a.Id == "a2");

            vm.SelectAgent(a1);
            Assert.True(a1.IsSelected);
            Assert.False(a2.IsSelected);

            a2.ApplyStreamEventForTesting(new ToolUseEvent("u_bg", new ToolCallEntry
            {
                ToolUseId = "tu_bg",
                ToolName = "Bash",
                Category = ToolCategory.Command,
                Target = "echo hi"
            }, DateTimeOffset.UtcNow));
            Assert.False(a2.IsViewed);

            a2.ApplyStreamEventForTesting(new TurnResultEvent("s2", false, "success", "end_turn", null));
            Assert.Equal(AgentStatus.Done, a2.Status);
            Assert.False(a2.IsViewed);
            Assert.True(a2.IsDoneUnviewed);
            Assert.False(a2.IsDoneViewed);
            Assert.Equal("\u2713", a2.StatusSymbol);

            var updatedBeforeView = a2.Record.UpdatedAtUtc;

            a2.Record.UpdatedAtUtc = now.AddMinutes(-1);
            await vm.ShutdownAllAsync();
            var a2ReloadUnviewed = store.LoadAgents().First(r => r.Id == "a2");
            Assert.False(a2ReloadUnviewed.IsViewed);

            var freshVm = new MainViewModel(store, catalog);
            var freshA2 = freshVm.DoneAgents.First(a => a.Id == "a2");
            Assert.False(freshA2.IsViewed);
            Assert.Equal("\u2713", freshA2.StatusSymbol);
            await freshVm.ShutdownAllAsync();

            a2.Record.UpdatedAtUtc = updatedBeforeView;
            vm.SelectAgent(a2);
            Assert.True(a2.IsViewed);
            Assert.True(a2.IsDoneViewed);
            Assert.False(a2.IsDoneUnviewed);
            Assert.Equal("\u25cb", a2.StatusSymbol);
            Assert.Equal(updatedBeforeView, a2.Record.UpdatedAtUtc);

            a2.ApplyStreamEventForTesting(new ToolUseEvent("u_sel", new ToolCallEntry
            {
                ToolUseId = "tu_sel",
                ToolName = "Bash",
                Category = ToolCategory.Command,
                Target = "echo sel"
            }, DateTimeOffset.UtcNow));
            a2.ApplyStreamEventForTesting(new TurnResultEvent("s2", false, "success", "end_turn", null));
            Assert.True(a2.IsViewed);
            Assert.Equal("\u25cb", a2.StatusSymbol);
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }
}
