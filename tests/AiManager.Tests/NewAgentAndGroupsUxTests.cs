using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class NewAgentAndGroupsUxTests
{
    [Fact]
    public async Task NewAgent_AllowsCustomNonBedrockEnvVarsAndBedrockButtonMergesDefaultsWithoutOverwriting()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-env-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var workDir = Path.Combine(root, "work");

        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(workDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            store.SaveConfig(new AppConfig
            {
                BedrockEnvironment = new Dictionary<string, string>
                {
                    ["AWS_REGION"] = "us-west-2",
                    ["AWS_PROFILE"] = "corp-sso"
                }
            });

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            vm.OpenNewAgent();
            Assert.Equal(string.Empty, vm.NewAgentEnvText);
            Assert.False(vm.NewAgentUseBedrock);

            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "plain-env";
            vm.NewAgentEnvText = "FOO=bar\nMY_FLAG=1";
            await vm.CreateAgentAsync();

            var plain = Assert.Single(vm.DoneAgents);
            Assert.False(plain.IsBedrock);
            Assert.NotNull(plain.Record.Environment);
            Assert.Equal("bar", plain.Record.Environment!["FOO"]);
            Assert.Equal("1", plain.Record.Environment["MY_FLAG"]);

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "merged-bedrock";
            vm.NewAgentEnvText = "CUSTOM_KEY=keep-me";
            vm.AddNewAgentBedrockEnv();

            Assert.True(vm.NewAgentUseBedrock);
            Assert.Contains("CUSTOM_KEY=keep-me", vm.NewAgentEnvText);
            Assert.Contains("CLAUDE_CODE_USE_BEDROCK=1", vm.NewAgentEnvText);
            Assert.Contains("AWS_REGION=us-west-2", vm.NewAgentEnvText);
            Assert.Contains("AWS_PROFILE=corp-sso", vm.NewAgentEnvText);

            await vm.CreateAgentAsync();

            var bedrockAgent = vm.DoneAgents.First(a => a.Name == "merged-bedrock");
            Assert.True(bedrockAgent.IsBedrock);
            Assert.Equal("keep-me", bedrockAgent.Record.Environment!["CUSTOM_KEY"]);
            Assert.Equal("1", bedrockAgent.Record.Environment["CLAUDE_CODE_USE_BEDROCK"]);
            Assert.Equal("us-west-2", bedrockAgent.Record.Environment["AWS_REGION"]);

            vm.OpenEditAgentFor(plain);
            vm.AddEditAgentBedrockEnv();
            Assert.Contains("FOO=bar", vm.EditAgentEnvText);
            Assert.Contains("CLAUDE_CODE_USE_BEDROCK=1", vm.EditAgentEnvText);
            Assert.Contains("AWS_REGION=us-west-2", vm.EditAgentEnvText);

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

    [Fact]
    public async Task NewAgent_GroupSelectionAndOpenNewAgentForGroup_AssignAndExpandGroup()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-grp-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var workDir = Path.Combine(root, "work");

        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(workDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            store.SaveConfig(new AppConfig
            {
                Groups = ["backend", "frontend"]
            });

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            vm.OpenNewAgent();
            Assert.Equal(MainViewModel.NoGroupOption, vm.NewAgentSelectedGroup);
            Assert.Contains(MainViewModel.NoGroupOption, vm.NewAgentGroupOptions);
            Assert.Contains("backend", vm.NewAgentGroupOptions);
            Assert.Contains("frontend", vm.NewAgentGroupOptions);

            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "api-task";
            vm.NewAgentSelectedGroup = "frontend";
            await vm.CreateAgentAsync();

            var frontendGroup = vm.CustomGroups.First(g => g.Name == "frontend");
            Assert.Contains(frontendGroup.Agents, a => a.Name == "api-task");
            Assert.True(frontendGroup.IsExpanded);

            vm.OpenNewAgentForGroup("backend");
            Assert.Equal("backend", vm.NewAgentSelectedGroup);
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "db-task";
            await vm.CreateAgentAsync();

            var backendGroup = vm.CustomGroups.First(g => g.Name == "backend");
            Assert.Contains(backendGroup.Agents, a => a.Name == "db-task");
            Assert.True(backendGroup.IsExpanded);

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

    [Fact]
    public async Task Ungrouped_ActsAsCollapsibleOrderedGroupCardAndParticipatesInNavigationAndDrops()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-ungrp-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var workDir = Path.Combine(root, "work");

        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(workDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            store.SaveConfig(new AppConfig
            {
                Groups = ["ops"]
            });

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            Assert.True(vm.IsUngroupedExpanded);
            Assert.True(vm.IsUngroupedEmpty);
            Assert.Equal("0", vm.UngroupedCountText);

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "done-chat";
            await vm.CreateAgentAsync();

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "needs-chat";
            await vm.CreateAgentAsync();

            vm.OpenNewAgentForGroup("ops");
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "ops-chat";
            await vm.CreateAgentAsync();

            var doneChat = vm.DoneAgents.First(a => a.Name == "done-chat");
            var needsChat = vm.DoneAgents.First(a => a.Name == "needs-chat");
            var opsChat = vm.CustomGroups.First(g => g.Name == "ops").Agents.Single();

            needsChat.ApplyStreamEventForTesting(new AskUserQuestionEvent(new AskUserQuestionPromptItem
            {
                RequestId = "req-u1"
            }));

            Assert.Equal(2, vm.UngroupedAgents.Count);
            Assert.Equal("2", vm.UngroupedCountText);
            Assert.False(vm.IsUngroupedEmpty);
            Assert.Same(needsChat, vm.UngroupedAgents[0]);
            Assert.Same(doneChat, vm.UngroupedAgents[1]);

            vm.ToggleUngroupedExpanded();
            Assert.False(vm.IsUngroupedExpanded);

            vm.SelectAgent(opsChat);
            vm.SelectAdjacentAgent(-1);
            Assert.Same(opsChat, vm.SelectedAgent);

            Assert.True(vm.DropAgentToUngrouped(opsChat));
            Assert.True(vm.IsUngroupedExpanded);
            Assert.Equal("3", vm.UngroupedCountText);
            Assert.Contains(opsChat, vm.UngroupedAgents);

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
