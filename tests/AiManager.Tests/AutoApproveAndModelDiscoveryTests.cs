using System.Text.Json;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class AutoApproveAndModelDiscoveryTests
{
    private static PermissionControlRequestEvent CreatePermissionEvent(string reqId, string? parentToolUseId = null)
    {
        return new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = reqId,
            ToolUseId = $"tu_{reqId}",
            ParentToolUseId = parentToolUseId,
            ToolName = "Bash",
            PromptText = "Allow echo hi?",
            RawInput = JsonSerializer.SerializeToElement(new { command = "echo hi" }),
            Timestamp = DateTimeOffset.UtcNow
        });
    }

    [Fact]
    public void Settings_PersistsAutoApproveAndClampsDelayToZeroThroughSixty()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-autoapprove-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        Directory.CreateDirectory(claudeRoot);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            Assert.False(vm.AutoApprovePermissions);
            Assert.Equal(5, vm.AutoApprovePermissionDelaySeconds);

            vm.OpenSettings();
            vm.SetSettingsAutoApprovePermissions("true");
            vm.SettingsAutoApproveDelayText = "-5";
            vm.SaveSettings();
            Assert.True(vm.AutoApprovePermissions);
            Assert.Equal(0, vm.AutoApprovePermissionDelaySeconds);
            Assert.Equal("0", vm.SettingsAutoApproveDelayText);

            vm.OpenSettings();
            vm.StepSettingsAutoApproveDelay("-1");
            Assert.Equal("0", vm.SettingsAutoApproveDelayText);
            vm.SettingsAutoApproveDelayText = "999";
            vm.SaveSettings();
            Assert.Equal(60, vm.AutoApprovePermissionDelaySeconds);
            Assert.Equal("60", vm.SettingsAutoApproveDelayText);

            vm.OpenSettings();
            vm.StepSettingsAutoApproveDelay("1");
            Assert.Equal("60", vm.SettingsAutoApproveDelayText);
            vm.SettingsAutoApproveDelayText = "abc";
            vm.SaveSettings();
            Assert.Equal(5, vm.AutoApprovePermissionDelaySeconds);

            var reloaded = new MainViewModel(store, catalog);
            Assert.True(reloaded.AutoApprovePermissions);
            Assert.Equal(5, reloaded.AutoApprovePermissionDelaySeconds);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task AgentViewModel_AutoApprovesImmediatelyAtZeroAndHandlesSubagentPrompts()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 0));

        var parentEv = CreatePermissionEvent("req_parent");
        agent.ApplyStreamEventForTesting(parentEv);
        await Task.Delay(30);

        Assert.True(parentEv.Prompt.IsResolved);
        Assert.Equal("auto-allowed", parentEv.Prompt.ResolutionText);
        Assert.Equal(AgentStatus.Working, agent.Status);

        agent.ApplyStreamEventForTesting(new ToolUseEvent("toolu_sub_start", new ToolCallEntry
        {
            ToolUseId = "sub_1",
            ToolName = "Agent",
            Category = ToolCategory.Subagent,
            Target = "research",
            SubagentType = "Explore"
        }, DateTimeOffset.UtcNow));

        var subEv = CreatePermissionEvent("req_sub", "sub_1");
        agent.ApplyStreamEventForTesting(subEv);
        await Task.Delay(30);

        Assert.True(subEv.Prompt.IsResolved);
        Assert.Equal("auto-allowed", subEv.Prompt.ResolutionText);
        Assert.Equal(AgentStatus.Working, agent.Status);
        var sub = Assert.Single(agent.Subagents);
        Assert.Equal(AgentStatus.Working, sub.Status);
    }

    [Fact]
    public async Task AgentViewModel_CountsDownAndCancelsWhenManuallyResolvedOrDisabled()
    {
        var enabled = true;
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a2", Name = "countdown", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (enabled, 2))
        {
            AutoApproveTickInterval = TimeSpan.FromMilliseconds(35)
        };

        var ev1 = CreatePermissionEvent("req_cd");
        agent.ApplyStreamEventForTesting(ev1);
        Assert.False(ev1.Prompt.IsResolved);
        Assert.Equal(2, ev1.Prompt.AutoApproveRemainingSeconds);
        Assert.Equal("Allow (2s)", ev1.Prompt.AllowButtonLabel);

        await Task.Delay(160);
        Assert.True(ev1.Prompt.IsResolved);
        Assert.Equal("auto-allowed", ev1.Prompt.ResolutionText);
        Assert.Equal("Allow", ev1.Prompt.AllowButtonLabel);
        Assert.Null(ev1.Prompt.AutoApproveRemainingSeconds);

        var ev2 = CreatePermissionEvent("req_deny");
        agent.ApplyStreamEventForTesting(ev2);
        Assert.False(ev2.Prompt.IsResolved);
        ev2.Prompt.DenyCommand.Execute(null);
        await Task.Delay(140);
        Assert.True(ev2.Prompt.IsResolved);
        Assert.Equal("denied", ev2.Prompt.ResolutionText);

        enabled = false;
        var ev3 = CreatePermissionEvent("req_off");
        agent.ApplyStreamEventForTesting(ev3);
        await Task.Delay(120);
        Assert.False(ev3.Prompt.IsResolved);
        Assert.Null(ev3.Prompt.AutoApproveRemainingSeconds);
    }

    [Fact]
    public async Task AttachToHostSession_DoesNotAutoApproveOrOverwriteModelsDuringReplay()
    {
        var modelEventReceived = false;
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a3", Name = "replay", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            onAvailableModels: _ => modelEventReceived = true,
            getAutoApproveSettings: () => (true, 0));

        var modelsLine = """{"type":"control_response","response":{"subtype":"success","request_id":"init_1","response":{"models":[{"value":"opus","resolvedModel":"claude-opus-5-5","displayName":"Opus 5.5","description":"older"}]}}}""";
        var permResolvedLine = """{"type":"control_request","request_id":"perm_replay_resolved","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"ls"}}}""";
        var permStoppedLine = """{"type":"control_request","request_id":"perm_replay_stopped","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"pwd"}}}""";

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a3",
            IsRunning = false,
            BufferedLines = [modelsLine, permResolvedLine, permStoppedLine],
            BufferedStdinEvents = [new HostBufferedStdinEvent { Kind = "perm", ResolvedRequestId = "perm_replay_resolved" }]
        });

        await Task.Delay(40);
        Assert.False(modelEventReceived);
        var prompt = Assert.Single(agent.Items.OfType<PermissionPromptItem>());
        Assert.Equal("perm_replay_stopped", prompt.RequestId);
        Assert.False(prompt.IsResolved);

        var runningAgent = new AgentViewModel(
            new AgentRecord { Id = "a3-run", Name = "replay-run", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 0));

        var permLiveLine = """{"type":"control_request","request_id":"perm_replay_live","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"echo ok"}}}""";
        runningAgent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a3-run",
            IsRunning = true,
            BufferedLines = [permResolvedLine, permLiveLine],
            BufferedStdinEvents = [new HostBufferedStdinEvent { Kind = "perm", ResolvedRequestId = "perm_replay_resolved" }]
        });

        await Task.Delay(40);
        var livePrompt = Assert.Single(runningAgent.Items.OfType<PermissionPromptItem>());
        Assert.Equal("perm_replay_live", livePrompt.RequestId);
        Assert.True(livePrompt.IsResolved);
        Assert.Equal("auto-allowed", livePrompt.ResolutionText);
    }

    [Fact]
    public async Task AttachToHostSession_SkipsCompletedOrDismissedGhostPermissionsWhenStdinResolutionsEvicted()
    {
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-ghost",
                Name = "ghost-parent",
                WorkingDirectory = Environment.CurrentDirectory,
                Status = AgentStatus.Done,
                IsViewed = true,
                DismissedSubagentIds = ["sub_dismissed"]
            },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 0));

        var parentPermLine = """{"type":"control_request","request_id":"req_parent_done","request":{"subtype":"can_use_tool","tool_name":"Bash","tool_use_id":"toolu_p1","input":{"command":"echo done"}}}""";
        var parentResultLine = """{"type":"user","uuid":"u_p1","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_p1","content":"done","is_error":false}]}}""";
        var dismissedPermLine = """{"type":"control_request","request_id":"req_sub_dismissed","request":{"subtype":"can_use_tool","tool_name":"Bash","parent_tool_use_id":"sub_dismissed","tool_use_id":"toolu_sd1","input":{"command":"ls"}}}""";
        var dismissedResultLine = """{"type":"user","uuid":"u_sd1","message":{"content":[{"type":"tool_result","tool_use_id":"toolu_sd1","content":"ok","is_error":false}]}}""";
        var completedSubPermLine = """{"type":"control_request","request_id":"req_sub_done","request":{"subtype":"can_use_tool","tool_name":"Bash","parent_tool_use_id":"sub_finished","tool_use_id":"toolu_sf1","input":{"command":"pwd"}}}""";
        var completedSubNotifyLine = """{"type":"system","subtype":"task_notification","task_id":"sub_finished","status":"completed"}""";
        var oldTurnPermLine = """{"type":"control_request","request_id":"req_old_turn","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"date"}}}""";
        var finalResultLine = """{"type":"result","subtype":"success","is_error":false,"session_id":"sess-ghost","terminal_reason":"completed","result":"all done"}""";

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-ghost",
            ClaudeSessionId = "sess-ghost",
            IsRunning = true,
            BufferedLines =
            [
                parentPermLine,
                parentResultLine,
                dismissedPermLine,
                dismissedResultLine,
                completedSubPermLine,
                completedSubNotifyLine,
                oldTurnPermLine,
                finalResultLine
            ],
            BufferedStdinEvents = []
        });

        await Task.Delay(60);
        Assert.Empty(agent.Items.OfType<PermissionPromptItem>());
        Assert.Null(agent.PendingPermission);
        Assert.Equal(AgentStatus.Done, agent.Status);
        Assert.True(agent.IsViewed);
    }

    [Fact]
    public void ToolResultEvent_ResolvesPendingPermissionAndCancelsAutoApprove()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-tr-perm", Name = "tr-perm", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 2))
        {
            AutoApproveTickInterval = TimeSpan.FromMilliseconds(50)
        };

        var prompt = new PermissionPromptItem
        {
            RequestId = "req_live_tr",
            ToolUseId = "toolu_live_tr",
            ToolName = "Bash",
            PromptText = "echo hi"
        };
        agent.ApplyStreamEventForTesting(new PermissionControlRequestEvent(prompt));
        Assert.Same(prompt, agent.PendingPermission);
        Assert.False(prompt.IsResolved);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);

        agent.ApplyStreamEventForTesting(new ToolResultEvent("toolu_live_tr", false, "ok", null));
        Assert.True(prompt.IsResolved);
        Assert.Null(agent.PendingPermission);
        Assert.Equal(AgentStatus.Working, agent.Status);
    }

    [Fact]
    public async Task AgentViewModel_TurnResultDoesNotCancelBackgroundSubagentAutoApprove()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-bg", Name = "bg-parent", SessionId = "s-bg", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 1))
        {
            AutoApproveTickInterval = TimeSpan.FromMilliseconds(35)
        };

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task-bg-1", "sub_bg_1", "bg worker", "Explore", "work", 1, true, DateTimeOffset.UtcNow));
        var bgPerm = CreatePermissionEvent("req_bg_1", "sub_bg_1");
        agent.ApplyStreamEventForTesting(bgPerm);

        Assert.False(bgPerm.Prompt.IsResolved);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s-bg", false, "success", null, "done", DateTimeOffset.UtcNow));
        Assert.False(bgPerm.Prompt.IsResolved);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);

        await Task.Delay(120);
        Assert.True(bgPerm.Prompt.IsResolved);
        Assert.Equal("auto-allowed", bgPerm.Prompt.ResolutionText);
        Assert.Equal(AgentStatus.Done, agent.Status);
        Assert.Equal(AgentStatus.Working, Assert.Single(agent.Subagents).Status);
    }

    [Fact]
    public async Task AgentViewModel_TracksMultipleSimultaneousSubagentPermissions()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-multi", Name = "multi-parent", SessionId = "s-m", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 1))
        {
            AutoApproveTickInterval = TimeSpan.FromMilliseconds(35)
        };

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t-1", "sub_1", "worker 1", "Explore", "p1", 1, true, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t-2", "sub_2", "worker 2", "Explore", "p2", 1, true, DateTimeOffset.UtcNow));

        var perm1 = CreatePermissionEvent("req_m1", "sub_1");
        var perm2 = CreatePermissionEvent("req_m2", "sub_2");
        agent.ApplyStreamEventForTesting(perm1);
        agent.ApplyStreamEventForTesting(perm2);

        await agent.RespondPermissionAsync(perm1.Prompt, allow: true, always: false);
        Assert.True(perm1.Prompt.IsResolved);
        Assert.False(perm2.Prompt.IsResolved);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);
        Assert.Same(perm2.Prompt, agent.PendingPermission);

        await Task.Delay(120);
        Assert.True(perm2.Prompt.IsResolved);
        Assert.Equal("auto-allowed", perm2.Prompt.ResolutionText);
        Assert.Null(agent.PendingPermission);
        Assert.Equal(AgentStatus.Done, agent.Status);
        Assert.All(agent.Subagents, s => Assert.Equal(AgentStatus.Working, s.Status));
    }

    [Fact]
    public async Task AgentViewModel_CancellingAutoApproveDuringCountdownDoesNotThrow()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-cancel", Name = "cancel-race", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 1))
        {
            AutoApproveTickInterval = TimeSpan.FromMilliseconds(40)
        };

        var ev = CreatePermissionEvent("req_race");
        agent.ApplyStreamEventForTesting(ev);
        await Task.Delay(25);
        agent.CancelPendingAutoApprove();
        await Task.Delay(90);

        Assert.False(ev.Prompt.IsResolved);
        Assert.Null(ev.Prompt.AutoApproveRemainingSeconds);
    }

    [Fact]
    public void Opus56_DefaultsContextWindowAndShortLabelWork()
    {
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-opus-5-6"));
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-sonnet-5-6"));
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-opus-6-0"));
        Assert.Equal("opus 5.6", AgentViewModel.FormatShortModel("claude-opus-5-6"));
        Assert.Equal("sonnet 5.6", AgentViewModel.FormatShortModel("claude-sonnet-5-6"));

        var root = Path.Combine(Path.GetTempPath(), $"aim-defaults-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        Directory.CreateDirectory(claudeRoot);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            Assert.Contains(vm.AvailableModels, m => m.DisplayName == "Opus 5.6" && m.ResolvedModel == "claude-opus-5-6");
            Assert.Contains(vm.AvailableModels, m => m.DisplayName == "Sonnet 5.6" && m.ResolvedModel == "claude-sonnet-5-6");
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void MergeAvailableModels_OlderSessionCannotOverwriteAuthoritativeDiscovery()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-merge-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        Directory.CreateDirectory(claudeRoot);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            var fresh = new List<ModelOptionInfo>
            {
                new("opus", "claude-opus-5-6", "Opus 5.6", "Latest Opus"),
                new("sonnet", "claude-sonnet-5-6", "Sonnet 5.6", "Latest Sonnet"),
                new("claude-opus-5-5", "claude-opus-5-5", "Opus 5.5", "Previous Opus")
            };
            var older = new List<ModelOptionInfo>
            {
                new("opus", "claude-opus-5-5", "Opus 5.5", "Older Opus")
            };

            vm.MergeAvailableModels(fresh, fromAuthoritativeDiscovery: true, claudeWriteUtc: DateTime.UtcNow);
            vm.MergeAvailableModels(older, fromAuthoritativeDiscovery: false);

            Assert.Contains(vm.AvailableModels, m => m.ResolvedModel == "claude-opus-5-6");
            Assert.Contains(vm.AvailableModels, m => m.ResolvedModel == "claude-sonnet-5-6");
            Assert.Equal(3, vm.AvailableModels.Count);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void SyncModelsCacheFromDiskAndCheckIfStale_ReloadsCacheAndDetectsCliUpdate()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-stale-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var fakeClaude = Path.Combine(root, "claude.exe");
        var modelsPath = Path.Combine(root, "models.json");
        Directory.CreateDirectory(claudeRoot);
        File.WriteAllText(fakeClaude, "v1");
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                modelsPath);
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            var t1 = DateTime.UtcNow.AddMinutes(-5);
            File.SetLastWriteTimeUtc(fakeClaude, t1);

            Assert.True(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));

            var diskModels = new List<ModelOptionInfo>
            {
                new("opus", "claude-opus-5-6", "Opus 5.6", "Latest Opus"),
                new("sonnet", "claude-sonnet-5-6", "Sonnet 5.6", "Latest Sonnet")
            };
            store.SaveCachedModels(diskModels);
            File.SetLastWriteTimeUtc(modelsPath, DateTime.UtcNow.AddSeconds(2));

            Assert.True(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));
            Assert.Equal(2, vm.AvailableModels.Count);
            Assert.Contains(vm.AvailableModels, m => m.ResolvedModel == "claude-sonnet-5-6");

            vm.MergeAvailableModels(diskModels, fromAuthoritativeDiscovery: true, claudeWriteUtc: t1);
            Assert.False(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));

            File.SetLastWriteTimeUtc(fakeClaude, t1.AddMinutes(2));
            Assert.True(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshAvailableModelsAsync_FreshCacheMarksRefreshTimestampSoStaleCheckTurnsFalse()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-fresh-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var fakeClaude = Path.Combine(root, "claude.exe");
        var modelsPath = Path.Combine(root, "models.json");
        Directory.CreateDirectory(claudeRoot);
        File.WriteAllText(fakeClaude, "v1");
        var claudeTime = DateTime.UtcNow.AddMinutes(-10);
        File.SetLastWriteTimeUtc(fakeClaude, claudeTime);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                modelsPath);
            store.SaveConfig(new AppConfig { ClaudePath = fakeClaude });
            var diskModels = new List<ModelOptionInfo>
            {
                new("opus", "claude-opus-5-6", "Opus 5.6", "Latest Opus"),
                new("sonnet", "claude-sonnet-5-6", "Sonnet 5.6", "Latest Sonnet")
            };
            store.SaveCachedModels(diskModels);
            File.SetLastWriteTimeUtc(modelsPath, DateTime.UtcNow.AddMinutes(-1));

            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);

            Assert.True(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));

            await vm.RefreshAvailableModelsAsync(force: false);

            Assert.False(vm.IsRefreshingModels);
            Assert.False(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));

            File.SetLastWriteTimeUtc(fakeClaude, DateTime.UtcNow.AddMinutes(1));
            Assert.True(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task RefreshAvailableModelsAsync_UpdatesModelsAndClearsRefreshingFlagBeforeReturning()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-refresh-sync-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var modelsPath = Path.Combine(root, "models.json");
        Directory.CreateDirectory(claudeRoot);

        var payload = """{"type":"control_response","response":{"subtype":"success","request_id":"init_probe","response":{"models":[{"value":"opus","resolvedModel":"claude-opus-5-9","displayName":"Opus 5.9","description":"Newest Opus"}]}}}""";
        string fakeClaude;
        if (OperatingSystem.IsWindows())
        {
            fakeClaude = Path.Combine(root, "claude.cmd");
            File.WriteAllText(fakeClaude, $"@echo off\r\nset /p _=\r\necho {payload}\r\n");
        }
        else
        {
            fakeClaude = Path.Combine(root, "claude");
            File.WriteAllText(fakeClaude, $"#!/bin/sh\nIFS= read -r _\nprintf '%s\\n' '{payload}'\n");
            File.SetUnixFileMode(fakeClaude, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                modelsPath);
            store.SaveConfig(new AppConfig { ClaudePath = fakeClaude });

            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);

            await vm.RefreshAvailableModelsAsync(force: true);

            Assert.False(vm.IsRefreshingModels);
            Assert.Contains(vm.AvailableModels, m => m.ResolvedModel == "claude-opus-5-9");
            Assert.False(vm.SyncModelsCacheFromDiskAndCheckIfStale(fakeClaude));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void ControlsAndMarkdown_RegistersContextMenuRowOnModernButtonTheme()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "AiManager.sln")))
        {
            dir = dir.Parent;
        }

        Assert.NotNull(dir);
        var stylesPath = Path.Combine(dir!.FullName, "src", "AiManager", "Styles", "ControlsAndMarkdown.axaml");
        var xaml = File.ReadAllText(stylesPath);
        var marker = "<Setter Property=\"Theme\" Value=\"{StaticResource ModernButtonTheme}\" />";
        var idx = xaml.IndexOf(marker, StringComparison.Ordinal);
        Assert.True(idx > 0);
        var selectorStart = xaml.LastIndexOf("<Style Selector=\"", idx, StringComparison.Ordinal);
        Assert.True(selectorStart >= 0);
        var selectorBlock = xaml[selectorStart..idx];
        Assert.Contains("Button.context-menu-row", selectorBlock, StringComparison.Ordinal);
    }

    [Fact]
    public void ClaudeProtocol_ParsesModelChangeErrorIntoModelChangeFailedEvent()
    {
        var line = """{"type":"control_response","response":{"subtype":"error","request_id":"mdl_123","error":"Unknown model"}}""";
        var events = ClaudeProtocol.ParseStreamLine(line);
        var failed = Assert.Single(events.OfType<ModelChangeFailedEvent>());
        Assert.Equal("mdl_123", failed.RequestId);
        Assert.Equal("Unknown model", failed.Error);
    }

    [Fact]
    public async Task AgentViewModel_RestartsOnModelMismatchOrFailureOnlyWhenIdle()
    {
        var restartCount = 0;
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-mdl", Name = "model-test", SessionId = "sess-1", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a(),
            onModelSwitchNeedsRestart: _ =>
            {
                restartCount++;
                return Task.CompletedTask;
            });

        await agent.SetModelAsync("opus", "claude-opus-5-6");
        agent.ApplyStreamEventForTesting(new ModelChangedEvent("claude-opus-5-5"));
        Assert.Equal(0, restartCount);

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-mdl",
            IsRunning = true,
            BufferedLines = [],
            BufferedStdinEvents = []
        });

        agent.Status = AgentStatus.Working;
        await agent.SetModelAsync("opus", "claude-opus-5-6");
        agent.ApplyStreamEventForTesting(new ModelChangedEvent("claude-opus-5-5"));
        Assert.Equal(0, restartCount);

        agent.Status = AgentStatus.Done;
        await agent.SetModelAsync("opus", "claude-opus-5-6");
        agent.ApplyStreamEventForTesting(new ModelChangedEvent("claude-opus-5-6"));
        Assert.Equal(0, restartCount);

        await agent.SetModelAsync("opus", "claude-opus-5-6");
        agent.ApplyStreamEventForTesting(new ModelChangedEvent("claude-opus-5-5"));
        Assert.Equal(1, restartCount);

        await agent.SetModelAsync("sonnet", "claude-sonnet-5-6");
        agent.ApplyStreamEventForTesting(new ModelChangeFailedEvent("mdl_9", "Unsupported model"));
        Assert.Equal(2, restartCount);
    }

    [Fact]
    public async Task ClaudeModelDiscoveryService_FetchesModelsFromMockProcess()
    {
        string exe;
        string[] args;
        var payload = """{"type":"control_response","response":{"subtype":"success","request_id":"init_probe","response":{"models":[{"value":"default","resolvedModel":"claude-opus-5-6","displayName":"Default (recommended)","description":"Opus 5.6"},{"value":"opus","resolvedModel":"claude-opus-5-6","displayName":"Opus 5.6","description":"Latest Opus"}]}}}""";

        if (OperatingSystem.IsWindows())
        {
            exe = "powershell.exe";
            args = ["-NoLogo", "-NoProfile", "-Command", $"[Console]::In.ReadLine() | Out-Null; [Console]::WriteLine('{payload}')"];
        }
        else
        {
            exe = "/bin/sh";
            args = ["-c", $"IFS= read -r _; printf '%s\\n' '{payload}'"];
        }

        var models = await ClaudeModelDiscoveryService.FetchModelsFromCommandAsync(
            exe,
            args,
            timeout: TimeSpan.FromSeconds(5));

        Assert.Equal(2, models.Count);
        Assert.Equal("claude-opus-5-6", models[0].ResolvedModel);
        Assert.Equal("Opus 5.6", models[1].DisplayName);
    }

    [Fact]
    public void ClaudeSettingsReader_ReadsEffortLevelAcrossLayers()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-effort-settings-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var workDir = Path.Combine(root, "proj");
        var projClaude = Path.Combine(workDir, ".claude");
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(projClaude);
        try
        {
            File.WriteAllText(Path.Combine(claudeRoot, "settings.json"), """{"effortLevel":"medium"}""");
            var userOnly = ClaudeSettingsReader.Read(workDir, claudeRoot);
            Assert.Equal("medium", userOnly.EffortLevel);

            File.WriteAllText(Path.Combine(projClaude, "settings.json"), """{"effortLevel":"high"}""");
            var projOverride = ClaudeSettingsReader.Read(workDir, claudeRoot);
            Assert.Equal("high", projOverride.EffortLevel);

            File.WriteAllText(Path.Combine(projClaude, "settings.local.json"), """{"effortLevel":"low"}""");
            var localOverride = ClaudeSettingsReader.Read(workDir, claudeRoot);
            Assert.Equal("low", localOverride.EffortLevel);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public void ClaudeProtocol_ParsesModelEffortCapabilitiesAndSyntheticEffortReplies()
    {
        var initLine = """{"type":"control_response","response":{"subtype":"success","request_id":"init_1","response":{"models":[{"value":"opus","resolvedModel":"claude-opus-5-6","displayName":"Opus 5.6","description":"Latest","supportsEffort":true,"supportedEffortLevels":["low","medium","high","xhigh","max"]},{"value":"haiku-old","resolvedModel":"claude-haiku-4-5","displayName":"Haiku 4.5","description":"Fast","supportsThinkingOff":true}]}}}""";
        var modelsEv = Assert.Single(ClaudeProtocol.ParseStreamLine(initLine).OfType<AvailableModelsEvent>());
        Assert.True(modelsEv.Models[0].SupportsEffort);
        Assert.Equal(["low", "medium", "high", "xhigh", "max"], modelsEv.Models[0].SupportedEffortLevels);
        Assert.False(modelsEv.Models[1].SupportsEffort);
        Assert.Null(modelsEv.Models[1].SupportedEffortLevels);

        var setHigh = """{"type":"assistant","message":{"model":"<synthetic>","content":[{"type":"text","text":"Set effort level to high (this session only): Comprehensive implementation"}]}}""";
        var highEv = Assert.Single(ClaudeProtocol.ParseStreamLine(setHigh).OfType<EffortLevelChangedEvent>());
        Assert.Equal("high", highEv.EffortLevel);

        var setAuto = """{"type":"assistant","message":{"model":"<synthetic>","content":[{"type":"text","text":"Effort level set to auto (this session only)"}]}}""";
        var autoEv = Assert.Single(ClaudeProtocol.ParseStreamLine(setAuto).OfType<EffortLevelChangedEvent>());
        Assert.Equal("auto", autoEv.EffortLevel);

        var nonSynthetic = """{"type":"assistant","message":{"model":"claude-opus-5-6","content":[{"type":"text","text":"Set effort level to low"}]}}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(nonSynthetic).OfType<EffortLevelChangedEvent>());
    }

    [Fact]
    public void AgentViewModel_ResolvesEffortPrecedenceAndFormatsLabel()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-effort-prec-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        Directory.CreateDirectory(claudeRoot);
        try
        {
            File.WriteAllText(Path.Combine(claudeRoot, "settings.json"), """{"effortLevel":"medium"}""");

            var fromSettings = new AgentViewModel(
                new AgentRecord { Id = "e1", Name = "s", WorkingDirectory = root },
                _ => { },
                _ => { },
                a => a());
            fromSettings.ApplyStartupInfo(null, null, null, claudeRoot, getProcessEnv: _ => null);
            Assert.Equal("medium", fromSettings.EffortLevel);
            Assert.Equal("thinking: medium", fromSettings.EffortLevelLabel);

            var fromEnv = new AgentViewModel(
                new AgentRecord { Id = "e2", Name = "e", WorkingDirectory = root },
                _ => { },
                _ => { },
                a => a());
            fromEnv.ApplyStartupInfo(new Dictionary<string, string> { ["CLAUDE_CODE_EFFORT_LEVEL"] = "low" }, null, null, claudeRoot, getProcessEnv: _ => null);
            Assert.Equal("low", fromEnv.EffortLevel);
            Assert.Equal("thinking: low", fromEnv.EffortLevelLabel);

            var fromRecord = new AgentViewModel(
                new AgentRecord { Id = "e3", Name = "r", EffortLevel = "high", WorkingDirectory = root },
                _ => { },
                _ => { },
                a => a());
            fromRecord.ApplyStartupInfo(new Dictionary<string, string> { ["CLAUDE_CODE_EFFORT_LEVEL"] = "low" }, null, null, claudeRoot, getProcessEnv: _ => null);
            Assert.Equal("high", fromRecord.EffortLevel);
            Assert.Equal("thinking: high", fromRecord.EffortLevelLabel);

            File.Delete(Path.Combine(claudeRoot, "settings.json"));
            var defaultAuto = new AgentViewModel(
                new AgentRecord { Id = "e4", Name = "a", WorkingDirectory = root },
                _ => { },
                _ => { },
                a => a());
            defaultAuto.ApplyStartupInfo(null, null, null, claudeRoot, getProcessEnv: _ => null);
            Assert.Equal("auto", defaultAuto.EffortLevel);
            Assert.Equal("thinking: auto", defaultAuto.EffortLevelLabel);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    [Fact]
    public async Task AgentViewModel_SetEffortLevelUpdatesStateAndPersistsChanges()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "e-live", Name = "live-effort", SessionId = "sess-e", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a());

        await agent.SetEffortLevelAsync("high");
        Assert.Equal("high", agent.EffortLevel);
        Assert.Equal("high", agent.Record.EffortLevel);
        Assert.Equal("thinking: high", agent.EffortLevelLabel);

        agent.ApplyStreamEventForTesting(new EffortLevelChangedEvent("low"));
        Assert.Equal("low", agent.EffortLevel);
        Assert.Equal("low", agent.Record.EffortLevel);
        Assert.Equal("thinking: low", agent.EffortLevelLabel);

        Assert.Contains("thinking: low", agent.ContextTooltip);
    }

    [Fact]
    public async Task AttachToHostSession_DoesNotLeakSubagentToolsOrMarkFinishedChatUnread()
    {
        var changedCount = 0;
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-sub-leak",
                Name = "finished",
                SessionId = "sess-leak",
                WorkingDirectory = Environment.CurrentDirectory,
                Status = AgentStatus.Done,
                IsViewed = true
            },
            _ => changedCount++,
            _ => { },
            a => a());

        var existingUser = new UserMessageItem { Text = "Start", Timestamp = DateTimeOffset.UtcNow.AddMinutes(-5) };
        var existingReply = new AssistantMessageItem { Markdown = "All done.", Timestamp = DateTimeOffset.UtcNow.AddMinutes(-4) };
        agent.Items.Add(existingUser);
        agent.Items.Add(existingReply);

        var initLine = """{"type":"system","subtype":"init","session_id":"sess-leak"}""";
        var subToolLine = """{"type":"assistant","uuid":"a_sub_tool","parent_tool_use_id":"toolu_sub_parent","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_sub_read","name":"Read","input":{"file_path":"secret.cs"}}]}}""";
        var resultLine = """{"type":"result","subtype":"success","is_error":false,"session_id":"sess-leak","terminal_reason":"completed","result":"All done."}""";

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-sub-leak",
            ClaudeSessionId = "sess-leak",
            IsRunning = true,
            BufferedLines = [initLine, subToolLine, resultLine],
            BufferedStdinEvents = []
        });

        Assert.Equal(2, agent.Items.Count);
        Assert.DoesNotContain(agent.Items, i => i is ToolActivityGroupItem);
        Assert.Equal(AgentStatus.Done, agent.Status);
        Assert.True(agent.IsViewed);
        Assert.Equal(0, changedCount);
    }

    [Fact]
    public async Task AttachToHostSession_DoesNotAutoApproveReplayedPromptBeforeLastTurnResult()
    {
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-stale-turn",
                Name = "migrations",
                WorkingDirectory = Environment.CurrentDirectory,
                Status = AgentStatus.Done,
                IsViewed = true
            },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 0));

        var bgSubStartLine = """{"type":"system","subtype":"task_started","task_id":"sub_bg_1","tool_use_id":"sub_bg_1","description":"bg worker","subagent_type":"general-purpose","is_backgrounded":true,"spawn_depth":1}""";
        var subPermLine = """{"type":"control_request","request_id":"req_sub_before_result","request":{"subtype":"can_use_tool","tool_name":"Bash","parent_tool_use_id":"sub_bg_1","tool_use_id":"toolu_sub_bg_1","input":{"command":"git status"}}}""";
        var resultLine = """{"type":"result","subtype":"success","is_error":false,"session_id":"sess-stale-turn","terminal_reason":"completed","result":"finished main turn"}""";

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-stale-turn",
            ClaudeSessionId = "sess-stale-turn",
            IsRunning = true,
            BufferedLines = [bgSubStartLine, subPermLine, resultLine],
            BufferedStdinEvents = []
        });

        await Task.Delay(50);
        var prompt = Assert.Single(agent.Items.OfType<PermissionPromptItem>());
        Assert.Equal("req_sub_before_result", prompt.RequestId);
        Assert.False(prompt.IsResolved);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);
    }

    [Fact]
    public async Task AttachToHostSession_DoesNotAutoApproveStalePermissionByWrittenAtTimestamp()
    {
        var now = new DateTimeOffset(2026, 12, 29, 14, 41, 30, TimeSpan.Zero);
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-stale-ts",
                Name = "old-prompt",
                WorkingDirectory = Environment.CurrentDirectory,
                Status = AgentStatus.Working
            },
            _ => { },
            _ => { },
            a => a(),
            getAutoApproveSettings: () => (true, 0))
        {
            UtcNowProvider = () => now
        };

        var oldNeighborLine = """{"type":"system","subtype":"status","status":"requesting","written_at":"2026-12-28T22:07:00Z"}""";
        var stalePermLine = """{"type":"control_request","request_id":"req_stale_ts","request":{"subtype":"can_use_tool","tool_name":"Bash","parent_tool_use_id":"sub_bg_old","tool_use_id":"toolu_stale_ts","input":{"command":"git push"}}}""";

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-stale-ts",
            IsRunning = true,
            BufferedLines = [oldNeighborLine, stalePermLine],
            BufferedStdinEvents = []
        });

        await Task.Delay(50);
        var prompt = Assert.Single(agent.Items.OfType<PermissionPromptItem>());
        Assert.Equal("req_stale_ts", prompt.RequestId);
        Assert.False(prompt.IsResolved);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);
    }

    [Fact]
    public async Task ResolvingBackgroundSubagentPromptOnDoneParent_KeepsParentDoneAndViewed()
    {
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-bg-done",
                Name = "bg-parent",
                WorkingDirectory = Environment.CurrentDirectory,
                Status = AgentStatus.Done,
                IsViewed = true
            },
            _ => { },
            _ => { },
            a => a());

        agent.ApplyStreamEventForTesting(new ToolUseEvent("tu_sub", new ToolCallEntry
        {
            ToolUseId = "sub_bg_perm",
            ToolName = "Agent",
            Category = ToolCategory.Subagent,
            Target = "background worker",
            SubagentType = "Explore",
            SubagentRunInBackground = true
        }, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new TurnResultEvent("sess-bg", false, "success", "end_turn", "done"));
        agent.IsViewed = true;
        Assert.Equal(AgentStatus.Done, agent.Status);

        var subEv = CreatePermissionEvent("req_bg_sub", "sub_bg_perm");
        agent.ApplyStreamEventForTesting(subEv);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);
        var sub = Assert.Single(agent.Subagents);
        Assert.Equal(AgentStatus.NeedsYou, sub.Status);

        await agent.RespondPermissionCoreAsync(subEv.Prompt, allow: true, always: false, isAutoApproved: false);
        Assert.True(subEv.Prompt.IsResolved);
        Assert.Equal(AgentStatus.Working, sub.Status);
        Assert.Equal(AgentStatus.Done, agent.Status);
        Assert.True(agent.IsViewed);
    }

    [Fact]
    public async Task AttachToHostSession_DoesNotEnableRemoteControlDuringReplay()
    {
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-rc-replay",
                Name = "rc-replay",
                WorkingDirectory = Environment.CurrentDirectory,
                Status = AgentStatus.Done,
                IsViewed = true
            },
            _ => { },
            _ => { },
            a => a());

        var rcCapLine = """{"type":"control_response","response":{"subtype":"success","request_id":"init_rc","response":{"remote_control_available":true,"remote_control_auto_enable":true}}}""";
        var resultLine = """{"type":"result","subtype":"success","is_error":false,"session_id":"sess-rc","terminal_reason":"completed","result":"ok"}""";

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-rc-replay",
            ClaudeSessionId = "sess-rc",
            IsRunning = true,
            BufferedLines = [rcCapLine, resultLine],
            BufferedStdinEvents = []
        });

        Assert.False(agent.IsRemoteControlConnecting);
        Assert.False(agent.IsRemoteControlConnected);
    }
}
