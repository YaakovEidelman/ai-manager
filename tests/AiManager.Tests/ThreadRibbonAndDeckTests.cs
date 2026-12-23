using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class ThreadRibbonAndDeckTests
{
    private static async Task WithTestHostAsync(Func<MainViewModel, AgentStore, string, Task> test)
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-ribbon-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(root);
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

            var vm = new MainViewModel(store, catalog);
            try
            {
                await test(vm, store, root);
            }
            finally
            {
                await vm.ShutdownAllAsync();
            }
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
    public async Task FlatVisibleSubagents_OrdersNestedSubagentsDepthFirstAndRespectsShowCompleted()
    {
        await WithTestHostAsync((vm, store, root) =>
        {
            var agent = new AgentViewModel(new AgentRecord
            {
                Id = "root-1",
                Name = "Main",
                WorkingDirectory = root
            }, _ => { }, _ => { }, a => a());

            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t1", "tool-1", "Parent Sub", "Explore", "check files", 1, false, DateTimeOffset.UtcNow));
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t2", "tool-2", "Child Sub", "general", "dig deeper", 2, false, DateTimeOffset.UtcNow, "tool-1"));
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t3", "tool-3", "Done Sub", "Explore", "finished scan", 1, false, DateTimeOffset.UtcNow));
            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("t3", "tool-3", "completed", "Done scanning"));

            Assert.Equal(2, agent.FlatVisibleSubagents.Count);
            Assert.Equal("Parent Sub", agent.FlatVisibleSubagents[0].Name);
            Assert.Equal("Child Sub", agent.FlatVisibleSubagents[1].Name);
            Assert.True(agent.FlatVisibleSubagents[1].HasParentSubagent);
            Assert.Equal("\u21b3 Child Sub", agent.FlatVisibleSubagents[1].RibbonDisplayName);
            Assert.True(agent.HasHiddenCompletedSubagents);
            Assert.Equal("+1 done", agent.HiddenCompletedBadgeText);

            agent.ShowCompletedSubagents = true;
            Assert.Equal(3, agent.FlatVisibleSubagents.Count);
            Assert.Equal("Done Sub", agent.FlatVisibleSubagents[2].Name);
            Assert.Equal("Done scanning", agent.FlatVisibleSubagents[2].CardPreviewText);
            Assert.False(agent.HasHiddenCompletedSubagents);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ActiveForkFamily_BuildsFullRootToDescendantTreeAndUpdatesOnSelection()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-forkfam-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            store.SaveAgents(
            [
                new AgentRecord { Id = "a-root", Name = "Root", WorkingDirectory = root, UpdatedAtUtc = DateTimeOffset.UtcNow },
                new AgentRecord { Id = "a-f1", Name = "Fork 1", WorkingDirectory = root, ParentAgentId = "a-root", UpdatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(1) },
                new AgentRecord { Id = "a-f2", Name = "Fork 2", WorkingDirectory = root, ParentAgentId = "a-f1", UpdatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(2) },
                new AgentRecord { Id = "a-solo", Name = "Solo", WorkingDirectory = root, UpdatedAtUtc = DateTimeOffset.UtcNow.AddSeconds(3) }
            ]);

            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            try
            {
                var rootAgent = vm.UngroupedAgents.Single(a => a.Id == "a-root");
                var fork1 = rootAgent.Forks.Single(f => f.Id == "a-f1");
                var fork2 = fork1.Forks.Single(f => f.Id == "a-f2");
                var solo = vm.UngroupedAgents.Single(a => a.Id == "a-solo");

                vm.SelectAgent(solo);
                Assert.False(vm.HasActiveForkFamily);
                Assert.Empty(vm.ActiveForkFamily);
                Assert.False(vm.IsThreadRibbonVisible);

                vm.SelectAgent(fork2);
                Assert.True(vm.HasActiveForkFamily);
                Assert.True(vm.IsThreadRibbonVisible);
                Assert.Equal("3 branches", vm.ActiveForkFamilyLabel);
                Assert.Equal(["Root", "Fork 1", "Fork 2"], vm.ActiveForkFamily.Select(n => n.Name).ToArray());
                Assert.Equal([0, 1, 2], vm.ActiveForkFamily.Select(n => n.Depth).ToArray());
                Assert.False(vm.ActiveForkFamily[0].IsCurrent);
                Assert.False(vm.ActiveForkFamily[1].IsCurrent);
                Assert.True(vm.ActiveForkFamily[2].IsCurrent);
            }
            finally
            {
                await vm.ShutdownAllAsync();
            }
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
    public async Task ThreadRibbonAndDeck_OpenAgentCrewDeckAndDismissAllCompletedWorkCleanly()
    {
        await WithTestHostAsync((vm, _, root) =>
        {
            var agent = new AgentViewModel(new AgentRecord
            {
                Id = "a-crew",
                Name = "Crew Host",
                WorkingDirectory = root
            }, _ => { }, _ => { }, a => a());
            vm.UngroupedAgents.Add(agent);
            vm.SelectAgent(agent);

            Assert.False(vm.IsThreadRibbonVisible);
            Assert.False(vm.IsThreadDeckVisible);

            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t-done", "tool-done", "Old Search", "Explore", "old", 1, false, DateTimeOffset.UtcNow));
            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("t-done", "tool-done", "completed", "Found it"));

            Assert.True(vm.IsThreadRibbonVisible);
            Assert.False(vm.IsThreadDeckVisible);
            Assert.False(agent.ShowCompletedSubagents);

            vm.OpenAgentCrewDeck(agent);
            Assert.True(agent.ShowCompletedSubagents);
            Assert.True(vm.IsThreadDeckVisible);
            Assert.Equal("hide crew", vm.ThreadDeckToggleLabel);

            vm.ToggleThreadDeck();
            Assert.False(vm.IsThreadDeckVisible);
            Assert.Equal("crew", vm.ThreadDeckToggleLabel);

            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t-work", "tool-work", "Active Runner", "general", "still working", 1, false, DateTimeOffset.UtcNow));
            Assert.Equal("1 working \u00b7 1 done", agent.SubagentsCrewSummary);

            vm.DismissAllCompletedSubagentsForSelected();
            var remaining = Assert.Single(agent.Subagents);
            Assert.Equal("Active Runner", remaining.Name);
            Assert.True(vm.IsThreadRibbonVisible);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ActiveAndCompletedFlatSubagents_SeparateWorkingAndDoneAndUpdateLive()
    {
        await WithTestHostAsync((vm, _, root) =>
        {
            var agent = new AgentViewModel(new AgentRecord
            {
                Id = "a-split",
                Name = "Split Host",
                WorkingDirectory = root
            }, _ => { }, _ => { }, a => a());
            vm.UngroupedAgents.Add(agent);
            vm.SelectAgent(agent);

            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t1", "tool-1", "Worker Root", "Explore", "scanning", 1, false, DateTimeOffset.UtcNow));
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t2", "tool-2", "Worker Child", "general", "checking", 2, false, DateTimeOffset.UtcNow, "tool-1"));
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t3", "tool-3", "Finished One", "Explore", "done", 1, false, DateTimeOffset.UtcNow));
            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("t3", "tool-3", "completed", "All clear"));

            Assert.Equal(["Worker Root", "Worker Child"], agent.ActiveFlatSubagents.Select(s => s.Name).ToArray());
            Assert.Equal(["Finished One"], agent.CompletedFlatSubagents.Select(s => s.Name).ToArray());
            Assert.True(agent.HasActiveSubagents);
            Assert.Equal("2", agent.ActiveSubagentsCountText);
            Assert.Equal("1", agent.CompletedSubagentsCountText);
            Assert.Equal("subagents (3)", vm.SubagentsPanelButtonText);

            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("t2", "tool-2", "completed", "Child done"));

            Assert.Equal(["Worker Root"], agent.ActiveFlatSubagents.Select(s => s.Name).ToArray());
            Assert.Equal(["Worker Child", "Finished One"], agent.CompletedFlatSubagents.Select(s => s.Name).ToArray());
            Assert.Equal("1", agent.ActiveSubagentsCountText);
            Assert.Equal("2", agent.CompletedSubagentsCountText);

            vm.DismissAllCompletedSubagentsForSelected();

            Assert.Equal(["Worker Root"], agent.ActiveFlatSubagents.Select(s => s.Name).ToArray());
            Assert.Empty(agent.CompletedFlatSubagents);
            Assert.Equal("subagents (1)", vm.SubagentsPanelButtonText);

            return Task.CompletedTask;
        });
    }
}
