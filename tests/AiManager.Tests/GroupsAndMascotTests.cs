using AiManager.Controls;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class GroupsAndMascotTests
{
    [Fact]
    public async Task ChatGroups_CreateMoveRenameDeleteAndPersist()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-manager-groups-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            var now = DateTimeOffset.UtcNow;
            store.SaveAgents(
            [
                new AgentRecord { Id = "a1", Name = "auth-fix", WorkingDirectory = workDir, Status = AgentStatus.Done, UpdatedAtUtc = now },
                new AgentRecord { Id = "a2", Name = "ui-polish", WorkingDirectory = workDir, Status = AgentStatus.NeedsYou, UpdatedAtUtc = now.AddMinutes(-1) }
            ]);

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            Assert.Empty(vm.CustomGroups);
            Assert.Single(vm.DoneAgents);
            Assert.Single(vm.NeedsYouAgents);

            Assert.True(vm.CreateGroup("Backend"));
            Assert.True(vm.CreateGroup("backend"));
            Assert.Single(vm.CustomGroups);
            Assert.Equal("Backend", vm.CustomGroups[0].Name);
            Assert.Equal("BACKEND", vm.CustomGroups[0].HeaderTitle);
            Assert.True(vm.CustomGroups[0].IsEmpty);

            var a1 = vm.DoneAgents[0];
            var a2 = vm.NeedsYouAgents[0];
            vm.MoveAgentToGroup(a1, "Backend");
            vm.MoveAgentToGroup(a2, "Backend");

            Assert.Empty(vm.DoneAgents);
            Assert.Empty(vm.NeedsYouAgents);
            Assert.Equal(2, vm.CustomGroups[0].Agents.Count);
            Assert.True(vm.CustomGroups[0].HasNeedsYou);
            Assert.Equal("a2", vm.CustomGroups[0].Agents[0].Id);
            Assert.Equal("a1", vm.CustomGroups[0].Agents[1].Id);

            Assert.True(vm.CreateGroup("Frontend"));
            Assert.False(vm.RenameGroup("Backend", "frontend"));
            Assert.True(vm.RenameGroup("Backend", "Core"));
            Assert.Equal("Core", vm.CustomGroups[0].Name);
            Assert.Equal("Core", a1.Record.GroupName);
            Assert.Equal("Core", a2.Record.GroupName);

            await vm.ShutdownAllAsync();

            var reloadedVm = new MainViewModel(store, catalog);
            Assert.Equal(2, reloadedVm.CustomGroups.Count);
            Assert.Equal("Core", reloadedVm.CustomGroups[0].Name);
            Assert.Equal("Frontend", reloadedVm.CustomGroups[1].Name);
            Assert.Equal(2, reloadedVm.CustomGroups[0].Agents.Count);
            Assert.True(reloadedVm.CustomGroups[1].IsEmpty);

            var reloadedA1 = reloadedVm.CustomGroups[0].Agents.First(a => a.Id == "a1");
            reloadedVm.MoveAgentToGroup(reloadedA1, null);
            Assert.Single(reloadedVm.CustomGroups[0].Agents);
            Assert.Single(reloadedVm.DoneAgents);

            reloadedVm.DeleteGroup("Core");
            Assert.Single(reloadedVm.CustomGroups);
            Assert.Equal("Frontend", reloadedVm.CustomGroups[0].Name);
            Assert.Single(reloadedVm.NeedsYouAgents);
            Assert.Single(reloadedVm.DoneAgents);
            await reloadedVm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task ChatGroups_DragAndDropHelpersMoveChatsAndClearState()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-manager-group-dnd-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            var now = DateTimeOffset.UtcNow;
            store.SaveAgents(
            [
                new AgentRecord { Id = "root1", Name = "main-chat", WorkingDirectory = workDir, Status = AgentStatus.Done, UpdatedAtUtc = now },
                new AgentRecord { Id = "fork1", ParentAgentId = "root1", Name = "fork-chat", WorkingDirectory = workDir, Status = AgentStatus.Done, UpdatedAtUtc = now.AddMinutes(-1) }
            ]);

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            Assert.True(vm.CreateGroup("Alpha"));
            Assert.True(vm.CreateGroup("Beta"));

            var alpha = vm.CustomGroups[0];
            var beta = vm.CustomGroups[1];
            alpha.IsExpanded = false;

            var rootAgent = vm.DoneAgents.Single(a => a.Id == "root1");
            var forkAgent = vm.DoneAgents.Single(a => a.Id == "fork1");
            Assert.Empty(rootAgent.Forks);
            Assert.True(forkAgent.IsFork);

            Assert.True(vm.HasAnyUngroupedAgents);
            Assert.False(vm.CanDropAgentToUngrouped(rootAgent));
            Assert.False(vm.DropAgentToUngrouped(rootAgent));
            Assert.False(vm.CanDropAgentOnGroup(null, alpha));
            Assert.False(vm.CanDropAgentOnGroup(rootAgent, null));
            Assert.True(vm.CanDropAgentOnGroup(rootAgent, alpha));

            vm.SetSidebarDropTarget(alpha, false);
            Assert.True(alpha.IsDropTarget);
            Assert.False(beta.IsDropTarget);
            Assert.False(vm.IsUngroupedDropTarget);

            Assert.True(vm.DropAgentOnGroup(rootAgent, alpha));
            Assert.True(alpha.IsExpanded);
            Assert.True(vm.HasAnyUngroupedAgents);
            Assert.Single(alpha.Agents);
            Assert.Equal("root1", alpha.Agents[0].Id);
            Assert.False(vm.CanDropAgentOnGroup(rootAgent, alpha));
            Assert.False(vm.DropAgentOnGroup(rootAgent, alpha));

            Assert.True(vm.CanDropAgentOnGroup(forkAgent, beta));
            Assert.True(vm.DropAgentOnGroup(forkAgent, beta));
            Assert.Equal("Beta", vm.GetAgentGroupName(forkAgent));
            Assert.Equal("Alpha", vm.GetAgentGroupName(rootAgent));
            Assert.Single(alpha.Agents);
            Assert.Single(beta.Agents);

            Assert.True(vm.CanDropAgentToUngrouped(forkAgent));
            vm.IsDraggingGroupedAgent = true;
            vm.SetSidebarDropTarget(null, true);
            Assert.True(vm.IsUngroupedDropTarget);
            Assert.False(beta.IsDropTarget);

            Assert.True(vm.DropAgentToUngrouped(forkAgent));
            Assert.Equal("Alpha", vm.GetAgentGroupName(rootAgent));
            Assert.Null(vm.GetAgentGroupName(forkAgent));
            Assert.Empty(beta.Agents);
            Assert.True(vm.HasAnyUngroupedAgents);
            Assert.Single(vm.DoneAgents);

            vm.ClearSidebarDragState();
            Assert.False(vm.IsDraggingGroupedAgent);
            Assert.False(vm.IsUngroupedDropTarget);
            Assert.False(alpha.IsDropTarget);
            Assert.False(beta.IsDropTarget);

            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void WorkingMascot_SupportsActiveAndIdleStates()
    {
        var mascot = new WorkingMascot();
        Assert.False(mascot.IsActive);
        Assert.Equal(352, mascot.Width);
        Assert.Equal(64, mascot.Height);

        mascot.IsActive = true;
        Assert.True(mascot.IsActive);

        mascot.IsActive = false;
        Assert.False(mascot.IsActive);
    }
}
