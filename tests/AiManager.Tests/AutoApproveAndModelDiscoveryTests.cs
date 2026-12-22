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
        var permLine = """{"type":"control_request","request_id":"perm_replay_1","request":{"subtype":"can_use_tool","tool_name":"Bash","input":{"command":"ls"}}}""";

        await using var hostClient = new AgentHostClient();
        agent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a3",
            IsRunning = true,
            BufferedLines = [modelsLine, permLine],
            BufferedStdinEvents = []
        });

        await Task.Delay(40);
        Assert.False(modelEventReceived);
        var prompt = Assert.Single(agent.Items.OfType<PermissionPromptItem>());
        Assert.False(prompt.IsResolved);
    }

    [Fact]
    public void Opus56_DefaultsContextWindowAndShortLabelWork()
    {
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-opus-5-6"));
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-opus-6-0"));
        Assert.Equal("opus 5.6", AgentViewModel.FormatShortModel("claude-opus-5-6"));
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
}
