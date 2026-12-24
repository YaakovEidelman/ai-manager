using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class DraftInputPersistenceTests
{
    [Fact]
    public async Task SwitchingAgentsAndSubagents_KeepsDraftInputsIsolatedAndPersistsAcrossRestart()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-draft-{Guid.NewGuid():N}");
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

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "chat-one";
            await vm.CreateAgentAsync();

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "chat-two";
            await vm.CreateAgentAsync();

            var agentTwo = vm.DoneAgents[0];
            var agentOne = vm.DoneAgents[1];

            vm.SelectAgent(agentOne);
            vm.InputText = "draft for chat one";
            Assert.Equal("draft for chat one", agentOne.DraftInput);

            vm.SelectAgent(agentTwo);
            Assert.Equal(string.Empty, vm.InputText);
            vm.InputText = "draft for chat two";
            Assert.Equal("draft for chat two", agentTwo.DraftInput);

            vm.SelectAgent(agentOne);
            Assert.Equal("draft for chat one", vm.InputText);
            Assert.Equal("draft for chat two", agentTwo.DraftInput);

            agentOne.ApplyStreamEventForTesting(new SubagentStartedEvent(
                "task-d1",
                "toolu-d1",
                "Explore",
                "Explore",
                "Check files",
                1,
                false,
                DateTimeOffset.UtcNow));
            var sub = Assert.Single(agentOne.Subagents);

            vm.SelectSubagent(sub);
            Assert.Equal(string.Empty, vm.InputText);
            vm.InputText = "note for subagent";
            Assert.Equal("note for subagent", sub.DraftInput);
            Assert.Equal("draft for chat one", agentOne.DraftInput);

            await vm.SendInputAsync();
            Assert.Equal(string.Empty, sub.DraftInput);
            Assert.Null(vm.SelectedSubagent);
            Assert.Equal("draft for chat one", vm.InputText);

            await vm.ShutdownAllAsync();

            var reloadedVm = new MainViewModel(store, catalog);
            var reloadedTwo = reloadedVm.DoneAgents.First(a => a.Name == "chat-two");
            var reloadedOne = reloadedVm.DoneAgents.First(a => a.Name == "chat-one");

            reloadedVm.SelectAgent(reloadedOne);
            Assert.Equal("draft for chat one", reloadedVm.InputText);

            reloadedVm.SelectAgent(reloadedTwo);
            Assert.Equal("draft for chat two", reloadedVm.InputText);

            await reloadedVm.ShutdownAllAsync();
        }
        finally
        {
            for (var attempt = 0; attempt < 15 && Directory.Exists(root); attempt++)
            {
                try
                {
                    Directory.Delete(root, recursive: true);
                    break;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    if (attempt < 14)
                    {
                        await Task.Delay(100);
                    }
                }
            }
        }
    }
}
