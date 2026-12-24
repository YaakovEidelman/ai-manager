using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class ForkAndNestedSubagentTests
{
    [Fact]
    public void NestedSubagents_GroupUnderParentSubagent_BubbleStatus_AndCompleteCleanly()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "p-nest", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var outerToolJson = """{"type":"assistant","uuid":"a-1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_outer","name":"Agent","input":{"description":"Outer worker","subagent_type":"general-purpose","prompt":"Run inner tasks."}}]}}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(outerToolJson))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        var innerToolJson = """{"type":"assistant","uuid":"a-2","parent_tool_use_id":"toolu_outer","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_inner","name":"Agent","input":{"description":"Inner explore","subagent_type":"Explore","prompt":"Read files."}}]}}""";
        var innerStartedJson = """{"type":"system","subtype":"task_started","task_id":"task-inner","tool_use_id":"toolu_inner","parent_tool_use_id":"toolu_outer","description":"Inner explore","subagent_type":"Explore","spawn_depth":2,"prompt":"Read files."}""";
        var leafToolJson = """{"type":"assistant","uuid":"a-3","parent_tool_use_id":"toolu_inner","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_leaf","name":"Agent","input":{"description":"Leaf helper","subagent_type":"Explore","prompt":"Check one file."}}]}}""";
        foreach (var line in new[] { innerToolJson, innerStartedJson, leafToolJson })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        var rootSub = Assert.Single(agent.VisibleSubagents);
        Assert.Equal("toolu_outer", rootSub.ToolUseId);
        Assert.True(rootSub.HasVisibleChildSubagents);
        Assert.Equal("1 subagent", rootSub.ChildSubagentsHeaderText);
        Assert.True(rootSub.HasWorkingChildSubagent);

        var innerSub = Assert.Single(rootSub.VisibleChildSubagents);
        Assert.Equal("toolu_inner", innerSub.ToolUseId);
        Assert.Same(rootSub, innerSub.ParentSubagent);
        Assert.Equal(2, innerSub.SpawnDepth);
        Assert.Contains("child of Outer worker", innerSub.HeaderSubtitle);
        Assert.True(innerSub.HasVisibleChildSubagents);

        var leafSub = Assert.Single(innerSub.VisibleChildSubagents);
        Assert.Same(innerSub, leafSub.ParentSubagent);
        Assert.Equal(3, leafSub.SpawnDepth);
        Assert.Contains("child of Inner explore", leafSub.HeaderSubtitle);

        agent.ApplyStreamEventForTesting(new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = "req-leaf",
            ToolUseId = "toolu_leaf_bash",
            ParentToolUseId = "toolu_leaf",
            ToolName = "Bash",
            PromptText = "wants to run: ls"
        }));

        Assert.True(rootSub.HasNeedsYouChildSubagent);
        Assert.True(innerSub.HasNeedsYouChildSubagent);
        Assert.True(agent.HasNeedsYouSubagent);

        agent.ApplyStreamEventForTesting(new ToolResultEvent("toolu_leaf", false, "done", "toolu_inner"));
        Assert.Equal(AgentStatus.Done, leafSub.Status);
        Assert.Empty(innerSub.VisibleChildSubagents);

        agent.ShowCompletedSubagents = true;
        Assert.Single(innerSub.VisibleChildSubagents);
    }

    [Fact]
    public void LoadHistoricalSubagentsFromDisk_LinksNestedChildrenFromMetaAndParentTranscript()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-nest-hist-{Guid.NewGuid():N}");
        var projectDir = Path.Combine(root, "projects", "encoded");
        var subDir = Path.Combine(projectDir, "sess-nest", "subagents");
        Directory.CreateDirectory(subDir);

        try
        {
            var parentTranscript = Path.Combine(projectDir, "sess-nest.jsonl");
            File.WriteAllLines(parentTranscript,
            [
                """{"type":"assistant","uuid":"pa-1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_p1","name":"Agent","input":{"description":"Top agent","subagent_type":"general-purpose","prompt":"Go."}}]}}""",
                """{"type":"assistant","uuid":"pa-2","parent_tool_use_id":"toolu_p1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_c1","name":"Agent","input":{"description":"Child via transcript","subagent_type":"Explore","prompt":"Sub."}}]}}"""
            ]);

            File.WriteAllText(
                Path.Combine(subDir, "agent-top1.meta.json"),
                """{"agentType":"general-purpose","description":"Top agent","toolUseId":"toolu_p1","spawnDepth":1}""");
            File.WriteAllText(
                Path.Combine(subDir, "agent-top1.jsonl"),
                """{"type":"assistant","uuid":"t1","message":{"role":"assistant","content":[{"type":"text","text":"Top reply"}]}}""" + Environment.NewLine);

            File.WriteAllText(
                Path.Combine(subDir, "agent-child1.meta.json"),
                """{"agentType":"Explore","description":"Child via transcript","toolUseId":"toolu_c1","spawnDepth":2}""");
            File.WriteAllText(
                Path.Combine(subDir, "agent-child1.jsonl"),
                """{"type":"assistant","uuid":"c1","message":{"role":"assistant","content":[{"type":"text","text":"Child reply"}]}}""" + Environment.NewLine);

            File.WriteAllText(
                Path.Combine(subDir, "agent-grand1.meta.json"),
                """{"agentType":"Explore","description":"Grandchild via meta","toolUseId":"toolu_g1","parentToolUseId":"toolu_c1","spawnDepth":3}""");
            File.WriteAllText(
                Path.Combine(subDir, "agent-grand1.jsonl"),
                """{"type":"assistant","uuid":"g1","message":{"role":"assistant","content":[{"type":"text","text":"Grand reply"}]}}""" + Environment.NewLine);

            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "p-hist-nest",
                    Name = "fork-or-parent",
                    WorkingDirectory = "/tmp/repo",
                    SessionId = "sess-nest"
                },
                _ => { },
                _ => { },
                action => action());

            agent.LoadTranscriptFromDisk(Path.Combine(root, "projects"));
            agent.ShowCompletedSubagents = true;

            var top = Assert.Single(agent.VisibleSubagents);
            Assert.Equal("Top agent", top.Name);

            var child = Assert.Single(top.VisibleChildSubagents);
            Assert.Equal("Child via transcript", child.Name);
            Assert.Same(top, child.ParentSubagent);

            var grand = Assert.Single(child.VisibleChildSubagents);
            Assert.Equal("Grandchild via meta", grand.Name);
            Assert.Same(child, grand.ParentSubagent);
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
    public async Task MainViewModel_NavigatesAndClimbsThroughForkSubagentsAndNestedSubagents()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-nav-nest-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        Directory.CreateDirectory(claudeRoot);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            store.SaveAgents(
            [
                new AgentRecord { Id = "root-1", Name = "root", WorkingDirectory = root, Status = AgentStatus.Done, UpdatedAtUtc = DateTimeOffset.UtcNow },
                new AgentRecord { Id = "fork-1", Name = "root (fork)", ParentAgentId = "root-1", WorkingDirectory = root, Status = AgentStatus.Done, UpdatedAtUtc = DateTimeOffset.UtcNow },
                new AgentRecord { Id = "fork-2", Name = "root (fork 2)", ParentAgentId = "fork-1", WorkingDirectory = root, Status = AgentStatus.Done, UpdatedAtUtc = DateTimeOffset.UtcNow }
            ]);

            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            var rootAgent = vm.DoneAgents.Single(a => a.Id == "root-1");
            var fork1 = vm.DoneAgents.Single(a => a.Id == "fork-1");
            var fork2 = vm.DoneAgents.Single(a => a.Id == "fork-2");
            Assert.Empty(rootAgent.Forks);
            Assert.Empty(fork1.Forks);
            Assert.True(fork1.IsFork);
            Assert.True(fork2.IsFork);

            fork1.ApplyStreamEventForTesting(new SubagentStartedEvent(
                "task-f1-sub",
                "toolu_f1_sub",
                "Fork1 outer sub",
                "Explore",
                null,
                1,
                false,
                DateTimeOffset.UtcNow));
            fork1.ApplyStreamEventForTesting(new SubagentStartedEvent(
                "task-f1-inner",
                "toolu_f1_inner",
                "Fork1 inner sub",
                "Explore",
                null,
                2,
                false,
                DateTimeOffset.UtcNow,
                "toolu_f1_sub"));

            var outer = Assert.Single(fork1.VisibleSubagents);
            var inner = Assert.Single(outer.VisibleChildSubagents);

            fork1.IsSubagentsExpanded = true;
            outer.IsChildrenExpanded = true;

            vm.SelectAgent(fork1);
            vm.SelectAdjacentAgent(1);
            Assert.Same(outer, vm.SelectedSubagent);

            vm.SelectAdjacentAgent(1);
            Assert.Same(inner, vm.SelectedSubagent);

            vm.SelectSubagent(inner);
            vm.ReturnToParentAgent();
            Assert.Same(outer, vm.SelectedSubagent);

            vm.ReturnToParentAgent();
            Assert.Null(vm.SelectedSubagent);
            Assert.Same(fork1, vm.SelectedAgent);

            fork1.RemoveSubagent(outer);
            var reparented = Assert.Single(fork1.VisibleSubagents);
            Assert.Same(inner, reparented);
            Assert.Null(inner.ParentSubagent);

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
