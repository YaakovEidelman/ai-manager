using System.Text.Json;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class PermissionsDashboardTests
{
    [Fact]
    public void ParseStreamLine_ResultWithPermissionDenials_EmitsDenialsEvent()
    {
        var line = """
            {"type":"result","subtype":"success","session_id":"sess-1","is_error":false,"permission_denials":[{"tool_name":"Bash","tool_use_id":"toolu_b1","tool_input":{"command":"git push origin main"},"reason":"auto-denied"}]}
            """;

        var events = ClaudeProtocol.ParseStreamLine(line);
        var denialEvent = Assert.Single(events.OfType<PermissionDenialsEvent>());
        var denial = Assert.Single(denialEvent.Denials);

        Assert.Equal("Bash", denial.ToolName);
        Assert.Equal("toolu_b1", denial.ToolUseId);
        Assert.Equal("git push origin main", denial.Target);
        Assert.Equal("auto-denied", denial.Reason);
    }

    [Fact]
    public void BuildSuggestedRules_GeneratesExactAndBroadRulesForCommonTools()
    {
        var (bashExact, bashBroad) = ClaudePermissionsService.BuildSuggestedRules("Bash", "git push origin main");
        Assert.Equal("Bash(git push origin main)", bashExact);
        Assert.Equal("Bash(git push *)", bashBroad);

        var (editExact, editBroad) = ClaudePermissionsService.BuildSuggestedRules("Edit", "/repo/src/Program.cs");
        Assert.Equal("Edit(/repo/src/Program.cs)", editExact);
        Assert.Equal("Edit", editBroad);

        var (fetchExact, fetchBroad) = ClaudePermissionsService.BuildSuggestedRules("WebFetch", "https://docs.anthropic.com/en/docs");
        Assert.Equal("WebFetch(domain:docs.anthropic.com)", fetchExact);
        Assert.Equal("WebFetch", fetchBroad);

        var (mcpExact, mcpBroad) = ClaudePermissionsService.BuildSuggestedRules("mcp__github__create_issue", "repo");
        Assert.Equal("mcp__github__create_issue", mcpExact);
        Assert.Null(mcpBroad);
    }

    [Fact]
    public void ConflictDetection_FindsWildcardAndCrossFileConflicts_AndReplaceRemovesDeny()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-perm-svc-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(root, "home");
        var projectDir = Path.Combine(root, "proj");
        Directory.CreateDirectory(fakeHome);
        Directory.CreateDirectory(projectDir);

        try
        {
            var globalPath = ClaudePermissionsService.GetSettingsFilePath(PermissionScopeTarget.Global, projectDir, fakeHome);
            var localPath = ClaudePermissionsService.GetSettingsFilePath(PermissionScopeTarget.ProjectLocal, projectDir, fakeHome);

            Directory.CreateDirectory(Path.GetDirectoryName(globalPath)!);
            File.WriteAllText(globalPath, """{"model":"sonnet","permissions":{"deny":["Bash(git push *)"]}}""");
            ClaudePermissionsService.AddRule(localPath, PermissionRuleKind.Allow, "Bash(git push origin main)");

            var rules = ClaudePermissionsService.LoadAllRules(projectDir, fakeHome);
            var conflicts = ClaudePermissionsService.DetectConflicts(rules);

            var conflict = Assert.Single(conflicts);
            Assert.Equal("Bash(git push *)", conflict.DenyRule.Rule);
            Assert.Equal(PermissionScopeTarget.Global, conflict.DenyRule.Scope);
            Assert.Equal("Bash(git push origin main)", conflict.AllowRule.Rule);
            Assert.Equal(PermissionScopeTarget.ProjectLocal, conflict.AllowRule.Scope);
            Assert.True(conflict.DenyRule.HasConflict);
            Assert.True(conflict.AllowRule.HasConflict);

            ClaudePermissionsService.ReplaceDenyWithAllow(conflict.DenyRule, conflict.AllowRule.Rule, localPath);

            var afterRules = ClaudePermissionsService.LoadAllRules(projectDir, fakeHome);
            Assert.Empty(ClaudePermissionsService.DetectConflicts(afterRules));
            Assert.DoesNotContain(afterRules, r => r.Kind == PermissionRuleKind.Deny);
            Assert.Contains(afterRules, r => r.Kind == PermissionRuleKind.Allow && r.Rule == "Bash(git push origin main)");

            using var globalDoc = JsonDocument.Parse(File.ReadAllText(globalPath));
            Assert.Equal("sonnet", globalDoc.RootElement.GetProperty("model").GetString());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void AgentViewModel_TracksBlockedPermissionsFromDenialsAndErrorsWithoutDuplicates()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "perm-agent", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var toolUse = """{"type":"assistant","uuid":"a-1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_1","name":"Bash","input":{"command":"dotnet publish"}}]}}""";
        var toolErr = """{"type":"user","uuid":"u-1","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"toolu_1","is_error":true,"content":"Claude requested permissions to use Bash, which were denied."}]}}""";
        var resultDenial = """{"type":"result","subtype":"success","session_id":"s-1","permission_denials":[{"tool_name":"Bash","tool_use_id":"toolu_1","tool_input":{"command":"dotnet publish"},"reason":"blocked"},{"tool_name":"WebFetch","tool_use_id":"toolu_2","tool_input":{"url":"https://example.com/a"}}]}""";

        foreach (var line in new[] { toolUse, toolErr, resultDenial })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        Assert.True(agent.HasBlockedPermissions);
        Assert.Equal("permissions (2)", agent.PermissionsButtonLabel);
        Assert.Equal(2, agent.BlockedPermissions.Count);
        Assert.Contains(agent.BlockedPermissions, b => b.ExactRule == "Bash(dotnet publish)");
        Assert.Contains(agent.BlockedPermissions, b => b.ExactRule == "WebFetch(domain:example.com)");
    }

    [Fact]
    public async Task MainViewModel_PermissionsDashboard_SupportsScopesAddConflictReplaceAndRemove()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-perm-vm-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(root, "home");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(fakeHome);
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog, userProfileOverride: fakeHome);
            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "perm-chat";
            await vm.CreateAgentAsync();

            var agent = Assert.Single(vm.DoneAgents);
            vm.SelectAgent(agent);

            agent.RecordBlockedPermission("Bash", "npm test", "denied by permission rule", "toolu_npm", DateTimeOffset.UtcNow);
            var globalSettings = ClaudePermissionsService.GetSettingsFilePath(PermissionScopeTarget.Global, workDir, fakeHome);
            ClaudePermissionsService.AddRule(globalSettings, PermissionRuleKind.Deny, "Bash(npm *)");

            vm.OpenPermissionsDashboard();

            Assert.True(vm.IsPermissionsModalOpen);
            Assert.True(vm.IsPermScopeProjectLocal);
            Assert.EndsWith("settings.local.json", vm.PermissionsTargetFilePath);
            var blockedItem = Assert.Single(vm.DashboardBlockedPermissions);
            Assert.True(blockedItem.HasConflictingDeny);

            vm.SetPermissionsTargetScope("project_shared");
            Assert.True(vm.IsPermScopeProjectShared);
            Assert.EndsWith(Path.Combine(".claude", "settings.json"), vm.PermissionsTargetFilePath);

            vm.ReplaceBlockedDenyWithAllow(blockedItem, useBroad: true);
            Assert.Empty(vm.PermissionConflicts);
            Assert.True(Assert.Single(vm.DashboardBlockedPermissions).IsAlreadyAllowed);
            Assert.Contains(vm.ActivePermissionRules, r => r.Scope == PermissionScopeTarget.ProjectShared && r.Rule == "Bash(npm test *)");

            vm.SetPermissionsTargetScope("global");
            Assert.True(vm.IsPermScopeGlobal);
            vm.PermissionsCustomRuleText = "Bash(npm test)";
            vm.AddCustomDenyRule();
            Assert.Single(vm.PermissionConflicts);

            var conflict = Assert.Single(vm.PermissionConflicts);
            vm.ReplaceConflictWithAllow(conflict);
            Assert.Empty(vm.PermissionConflicts);

            var toRemove = vm.ActivePermissionRules.First();
            vm.RemovePermissionRule(toRemove);
            Assert.DoesNotContain(vm.ActivePermissionRules, r => r.Rule == toRemove.Rule && r.FilePath == toRemove.FilePath);

            vm.ClosePermissionsModal();
            Assert.False(vm.IsPermissionsModalOpen);
            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
