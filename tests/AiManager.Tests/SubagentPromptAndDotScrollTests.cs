using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using AiManager.Views;
using Xunit;

namespace AiManager.Tests;

public sealed class SubagentPromptAndDotScrollTests
{
    [Fact]
    public void AgentToolUseEvent_CapturesSubagentPromptAndPopulatesSubagentItemsWithoutDuplicates()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "p1", Name = "parent", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var toolLine = """{"type":"assistant","uuid":"a-1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_sub_1","name":"Agent","input":{"description":"Explore codebase","subagent_type":"Explore","prompt":"Find all authentication handlers."}}]}}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(toolLine))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        var toolGroup = Assert.IsType<ToolActivityGroupItem>(Assert.Single(agent.Items));
        var toolEntry = Assert.Single(toolGroup.Entries);
        Assert.True(toolEntry.HasSubagentPrompt);
        Assert.Equal("Find all authentication handlers.", toolEntry.SubagentPrompt);
        Assert.Equal("Explore", toolEntry.SubagentType);

        var sub = Assert.Single(agent.Subagents);
        var promptItem = Assert.IsType<UserMessageItem>(Assert.Single(sub.Items));
        Assert.Equal("Find all authentication handlers.", promptItem.Text);
        Assert.Single(sub.UserMessageDots);

        var startedLine = """{"type":"system","subtype":"task_started","task_id":"task-sub-1","tool_use_id":"toolu_sub_1","description":"Explore codebase","task_type":"local_agent","prompt":"Find all authentication handlers."}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(startedLine))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        var matchingUserLine = """{"type":"user","uuid":"u-sub-1","parent_tool_use_id":"toolu_sub_1","message":{"role":"user","content":"Find all authentication handlers."}}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(matchingUserLine))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        Assert.Single(sub.Items);
        Assert.Single(sub.UserMessageDots);
    }

    [Fact]
    public void SubagentStartedEvent_PrependsInitialPromptEvenIfAssistantTextArrivedFirst()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "p2", Name = "parent", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var toolLine = """{"type":"assistant","uuid":"a-2","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_sub_2","name":"Agent","input":{"description":"Check tests"}}]}}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(toolLine))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        var childReply = """{"type":"assistant","uuid":"a-sub-2","parent_tool_use_id":"toolu_sub_2","message":{"role":"assistant","content":[{"type":"text","text":"Starting analysis..."}]}}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(childReply))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        var startedLine = """{"type":"system","subtype":"task_started","task_id":"task-sub-2","tool_use_id":"toolu_sub_2","description":"Check tests","task_type":"local_agent","prompt":"Run and summarize unit tests."}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(startedLine))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        var sub = Assert.Single(agent.Subagents);
        Assert.Equal(2, sub.Items.Count);
        var first = Assert.IsType<UserMessageItem>(sub.Items[0]);
        Assert.Equal("Run and summarize unit tests.", first.Text);
        Assert.IsType<AssistantMessageItem>(sub.Items[1]);
    }

    [Fact]
    public void HistoricalSubagent_PreservesToolUsePromptEvenWithTranscriptFile()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-subprompt-{Guid.NewGuid():N}");
        var projectDir = Path.Combine(root, "projects", "encoded");
        var subDir = Path.Combine(projectDir, "sess-1", "subagents");
        Directory.CreateDirectory(subDir);

        try
        {
            var parentTranscript = Path.Combine(projectDir, "sess-1.jsonl");
            var toolLine = """{"type":"assistant","uuid":"a-hist-1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_hist_1","name":"Agent","input":{"description":"Audit API","subagent_type":"general-purpose","prompt":"Review API error codes."}}]}}""";
            File.WriteAllText(parentTranscript, toolLine + Environment.NewLine);

            var subTranscript = Path.Combine(subDir, "agent-subhist1.jsonl");
            var subMeta = Path.Combine(subDir, "agent-subhist1.meta.json");
            File.WriteAllText(subMeta, """{"agentType":"general-purpose","description":"Audit API","toolUseId":"toolu_hist_1","spawnDepth":1}""");
            File.WriteAllText(subTranscript, """{"type":"assistant","uuid":"sa-1","message":{"role":"assistant","content":[{"type":"text","text":"All routes checked."}]}}""" + Environment.NewLine);

            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "p-hist",
                    Name = "parent",
                    WorkingDirectory = "/tmp/repo",
                    SessionId = "sess-1"
                },
                _ => { },
                _ => { },
                action => action());

            agent.LoadTranscriptFromDisk(Path.Combine(root, "projects"));

            var sub = Assert.Single(agent.Subagents);
            var preClick = Assert.IsType<UserMessageItem>(Assert.Single(sub.Items));
            Assert.Equal("Review API error codes.", preClick.Text);

            sub.EnsureTranscriptLoaded();

            Assert.Equal(3, sub.Items.Count);
            Assert.Equal("Review API error codes.", Assert.IsType<UserMessageItem>(sub.Items[0]).Text);
            Assert.Equal("All routes checked.", Assert.IsType<AssistantMessageItem>(sub.Items[1]).Markdown);
            Assert.IsType<ResponseTimestampItem>(sub.Items[2]);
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
    public void CalculateJumpScrollLayout_ComputesExactTargetAndBottomSpacer()
    {
        var enoughContent = MainWindow.CalculateJumpScrollLayout(
            containerY: 200,
            viewportHeight: 600,
            contentHeightWithoutSpacer: 1500);
        Assert.Equal(184, enoughContent.TargetY);
        Assert.Equal(0, enoughContent.SpacerHeight);

        var shortTail = MainWindow.CalculateJumpScrollLayout(
            containerY: 900,
            viewportHeight: 600,
            contentHeightWithoutSpacer: 1000);
        Assert.Equal(884, shortTail.TargetY);
        Assert.Equal(484, shortTail.SpacerHeight);

        var topItem = MainWindow.CalculateJumpScrollLayout(
            containerY: 10,
            viewportHeight: 600,
            contentHeightWithoutSpacer: 300);
        Assert.Equal(0, topItem.TargetY);
        Assert.Equal(300, topItem.SpacerHeight);
    }
}
