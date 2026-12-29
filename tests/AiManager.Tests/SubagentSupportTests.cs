using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SubagentSupportTests
{
    [Fact]
    public void ParsesSubagentLifecycleSystemEvents()
    {
        var startedLine = """{"type":"system","subtype":"task_started","task_id":"a123","tool_use_id":"toolu_1","description":"Inspect auth","subagent_type":"Explore","is_backgrounded":false,"spawn_depth":2,"timestamp":"2026-12-08T20:00:00Z"}""";
        var startedEv = Assert.IsType<SubagentStartedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(startedLine)));
        Assert.Equal("a123", startedEv.TaskId);
        Assert.Equal("toolu_1", startedEv.ToolUseId);
        Assert.Equal("Inspect auth", startedEv.Description);
        Assert.Equal("Explore", startedEv.SubagentType);
        Assert.Equal(2, startedEv.SpawnDepth);

        var updatedLine = """{"type":"system","subtype":"task_updated","task_id":"a123","patch":{"status":"completed"}}""";
        var updatedEv = Assert.IsType<SubagentUpdatedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(updatedLine)));
        Assert.Equal("a123", updatedEv.TaskId);
        Assert.Equal("completed", updatedEv.Status);

        var notifLine = """{"type":"system","subtype":"task_notification","task_id":"a123","tool_use_id":"toolu_1","status":"completed","summary":"Found 3 files"}""";
        var notifEv = Assert.IsType<SubagentUpdatedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(notifLine)));
        Assert.Equal("Found 3 files", notifEv.Summary);
    }

    [Fact]
    public void RoutesLiveSubagentStreamEventsAndIsolatesConversations()
    {
        var record = new AgentRecord { Id = "p1", Name = "parent", WorkingDirectory = "/repo" };
        var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());

        agent.ApplyStreamEventForTesting(new ToolUseEvent("u1", new ToolCallEntry
        {
            ToolUseId = "toolu_sub1",
            ToolName = "Agent",
            Category = ToolCategory.Subagent,
            Target = "Check login"
        }, DateTimeOffset.UtcNow));

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent(
            "task_sub1",
            "toolu_sub1",
            "Check login",
            "Explore",
            "Inspect auth.cs",
            1,
            false,
            DateTimeOffset.UtcNow));

        Assert.True(agent.HasSubagents);
        Assert.False(agent.IsSubagentsExpanded);
        agent.ToggleSubagentsExpanded();
        Assert.True(agent.IsSubagentsExpanded);
        var sub = Assert.Single(agent.Subagents);
        Assert.Equal(AgentStatus.Working, sub.Status);

        agent.ApplyStreamEventForTesting(new UserTextEvent("u2", "Inspect auth.cs", "toolu_sub1", DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new ToolUseEvent("u3", new ToolCallEntry
        {
            ToolUseId = "toolu_read1",
            ParentToolUseId = "toolu_sub1",
            ToolName = "Read",
            Category = ToolCategory.Read,
            Target = "auth.cs"
        }, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new AssistantTextEvent("u4", "Auth looks solid.", "toolu_sub1", DateTimeOffset.UtcNow));

        Assert.Equal(3, sub.Items.Count);
        Assert.IsType<UserMessageItem>(sub.Items[0]);
        Assert.IsType<ToolActivityGroupItem>(sub.Items[1]);
        Assert.Equal("Auth looks solid.", Assert.IsType<AssistantMessageItem>(sub.Items[2]).Markdown);

        Assert.Single(agent.Items);
        var parentToolGroup = Assert.IsType<ToolActivityGroupItem>(agent.Items[0]);
        Assert.Single(parentToolGroup.Entries);

        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("task_sub1", "toolu_sub1", "completed", "Done checking"));
        Assert.Equal(AgentStatus.Done, sub.Status);
        Assert.Equal("Done checking", sub.Summary);
    }

    [Fact]
    public void LazyLoadsHistoricalSubagentsAndNavigatesTree()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-sub-{Guid.NewGuid():N}");
        var projDir = Path.Combine(root, "-repo");
        var subDir = Path.Combine(projDir, "sess-1", "subagents");
        Directory.CreateDirectory(subDir);

        try
        {
            File.WriteAllLines(Path.Combine(projDir, "sess-1.jsonl"),
            [
                """{"type":"user","uuid":"u1","message":{"role":"user","content":"Check repo"}}""",
                """{"type":"assistant","uuid":"a1","message":{"role":"assistant","content":[{"type":"text","text":"All good."}]}}"""
            ]);

            File.WriteAllText(
                Path.Combine(subDir, "agent-abc1.meta.json"),
                """{"agentType":"Explore","description":"Scan tests","toolUseId":"toolu_s1","spawnDepth":1}""");

            File.WriteAllLines(Path.Combine(subDir, "agent-abc1.jsonl"),
            [
                """{"type":"user","uuid":"su1","message":{"role":"user","content":"Scan tests folder"}}""",
                """{"type":"assistant","uuid":"sa1","message":{"role":"assistant","content":[{"type":"text","text":"Found 5 test files."}]}}"""
            ]);

            var agentRecord = new AgentRecord
            {
                Id = "ag1",
                Name = "repo",
                WorkingDirectory = "/repo",
                SessionId = "sess-1"
            };
            var agent = new AgentViewModel(agentRecord, _ => { }, _ => { }, a => a());
            agent.LoadTranscriptFromDisk(root);

            var sub = Assert.Single(agent.Subagents);
            Assert.Equal("Scan tests", sub.Name);
            Assert.Equal("Explore", sub.SubagentType);
            Assert.False(agent.IsSubagentsExpanded);
            Assert.Empty(sub.Items);

            sub.EnsureTranscriptLoaded();
            Assert.Equal(3, sub.Items.Count);
            Assert.IsType<ResponseTimestampItem>(sub.Items[1]);
            Assert.Equal("Found 5 test files.", Assert.IsType<AssistantMessageItem>(sub.Items[2]).Markdown);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void SelectAdjacentAgentTraversesExpandedSubagentsOnly()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-nav-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(Path.Combine(tempDir, "agents.json"), Path.Combine(tempDir, "config.json"));
            store.SaveAgents(
            [
                new AgentRecord { Id = "1", Name = "first", WorkingDirectory = tempDir, Status = AgentStatus.Done, UpdatedAtUtc = DateTimeOffset.UtcNow },
                new AgentRecord { Id = "2", Name = "second", WorkingDirectory = tempDir, Status = AgentStatus.Done, UpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1) }
            ]);

            var vm = new MainViewModel(store, new ClaudeSessionCatalog(Path.Combine(tempDir, "claude"), Path.Combine(tempDir, "arch"), Path.Combine(tempDir, "meta.json"), Path.Combine(tempDir, "cache.json")));
            var first = vm.DoneAgents[0];
            var second = vm.DoneAgents[1];

            var child = new SubagentViewModel(first, "tu1", "tk1", "child-1", "Explore", 1);
            first.Subagents.Add(child);
            first.IsSubagentsExpanded = false;

            vm.SelectAgent(first);
            vm.SelectAdjacentAgent(1);
            Assert.Equal(second, vm.SelectedAgent);
            Assert.Null(vm.SelectedSubagent);

            first.IsSubagentsExpanded = true;
            vm.SelectAgent(first);
            vm.SelectAdjacentAgent(1);
            Assert.Equal(child, vm.SelectedSubagent);

            vm.SelectAdjacentAgent(1);
            Assert.Equal(second, vm.SelectedAgent);
            Assert.Null(vm.SelectedSubagent);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
