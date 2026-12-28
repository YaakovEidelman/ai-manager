using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class ConversationBuilderTests
{
    [Fact]
    public void FoldsReadAndCommandToolsIntoSingleSummaryLine()
    {
        var items = new ObservableCollection<ConversationItem>();
        var builder = new ConversationBuilder();

        for (var i = 1; i <= 9; i++)
        {
            builder.Apply(items, new ToolUseEvent($"u_r{i}", new ToolCallEntry
            {
                ToolUseId = $"t_r{i}",
                ToolName = "Read",
                Category = ToolCategory.Read,
                Target = $"file{i}.cs"
            }, DateTimeOffset.UtcNow));
        }

        for (var i = 1; i <= 2; i++)
        {
            builder.Apply(items, new ToolUseEvent($"u_c{i}", new ToolCallEntry
            {
                ToolUseId = $"t_c{i}",
                ToolName = "Bash",
                Category = ToolCategory.Command,
                Target = $"cmd{i}"
            }, DateTimeOffset.UtcNow));
        }

        var group = Assert.IsType<ToolActivityGroupItem>(Assert.Single(items));
        Assert.Equal("▸ read 9 files, ran 2 commands", group.SummaryLine);

        group.ToggleExpanded();
        Assert.Equal("▾ read 9 files, ran 2 commands", group.SummaryLine);
    }

    [Fact]
    public void FormatsEditCountsWithUnicodeMinus()
    {
        var items = new ObservableCollection<ConversationItem>();
        var builder = new ConversationBuilder();

        builder.Apply(items, new ToolUseEvent("u_e1", new ToolCallEntry
        {
            ToolUseId = "t_e1",
            ToolName = "Edit",
            Category = ToolCategory.Edit,
            Target = "a.cs",
            AddedLines = 10,
            RemovedLines = 4
        }, DateTimeOffset.UtcNow));

        builder.Apply(items, new ToolUseEvent("u_e2", new ToolCallEntry
        {
            ToolUseId = "t_e2",
            ToolName = "Edit",
            Category = ToolCategory.Edit,
            Target = "b.cs",
            AddedLines = 4,
            RemovedLines = 2
        }, DateTimeOffset.UtcNow));

        var group = Assert.IsType<ToolActivityGroupItem>(Assert.Single(items));
        Assert.Equal("▸ edited 2 files +14 \u22126", group.SummaryLine);
    }

    [Fact]
    public void TranscriptLoaderReconstructsMultiTurnConversation()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tempFile,
            [
                """{"type":"user","uuid":"u1","message":{"role":"user","content":"Check readme"}}""",
                """{"type":"assistant","uuid":"a1","message":{"role":"assistant","content":[{"type":"tool_use","id":"t1","name":"Read","input":{"file_path":"/repo/README.md"}}]}}""",
                """{"type":"user","uuid":"u2","message":{"role":"user","content":[{"type":"tool_result","tool_use_id":"t1","content":"ok","is_error":false}]}}""",
                """{"type":"assistant","uuid":"a2","message":{"role":"assistant","content":[{"type":"text","text":"All checked."}]}}"""
            ]);

            var items = new ObservableCollection<ConversationItem>();
            var builder = new ConversationBuilder();
            TranscriptLoader.LoadFromFile(tempFile, items, builder);

            Assert.Equal(4, items.Count);
            var userMsg = Assert.IsType<UserMessageItem>(items[0]);
            Assert.Equal("Check readme", userMsg.Text);

            var tsDivider = Assert.IsType<ResponseTimestampItem>(items[1]);

            var toolGroup = Assert.IsType<ToolActivityGroupItem>(items[2]);
            Assert.True(toolGroup.Entries[0].IsCompleted);

            var reply = Assert.IsType<AssistantMessageItem>(items[3]);
            Assert.Equal("All checked.", reply.Markdown);
            Assert.Equal(reply.Timestamp, tsDivider.CompletedAt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void TurnResultEvent_AppendsSingleResponseTimestampDividerWithCompletionTime()
    {
        var items = new ObservableCollection<ConversationItem>();
        var builder = new ConversationBuilder();
        var t0 = new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddSeconds(12);
        var t2 = t0.AddSeconds(25);
        var tDone = t0.AddSeconds(41);

        builder.Apply(items, new UserTextEvent("u1", "Do work", null, t0));
        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, t1));
        Assert.Single(items);

        builder.Apply(items, new AssistantTextEvent("a1", "Working on it", null, t1, 0));
        builder.Apply(items, new ToolUseEvent("tu1", new ToolCallEntry
        {
            ToolUseId = "tool_1",
            ToolName = "Read",
            Category = ToolCategory.Read,
            Target = "app.cs"
        }, t2));
        Assert.DoesNotContain(items, i => i is ResponseTimestampItem);

        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, tDone));
        Assert.Equal(4, items.Count);
        Assert.IsType<UserMessageItem>(items[0]);
        var divider = Assert.IsType<ResponseTimestampItem>(items[1]);
        Assert.IsType<AssistantMessageItem>(items[2]);
        Assert.IsType<ToolActivityGroupItem>(items[3]);
        Assert.Equal(tDone, divider.CompletedAt);
        Assert.Equal(ResponseTimestampItem.FormatLocalTime(tDone), divider.FormattedTime);
        Assert.Equal(ResponseTimestampItem.FormatFullLocalTimestamp(tDone), divider.FullTooltip);

        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, tDone.AddSeconds(5)));
        Assert.Equal(4, items.Count);
        Assert.Single(items.OfType<ResponseTimestampItem>());
    }

    [Fact]
    public void ResponseTimestamp_SkipsToolOnlyTurnsSkillsLocalShellAndToolInterrupts()
    {
        var items = new ObservableCollection<ConversationItem>();
        var builder = new ConversationBuilder();
        var t0 = new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);

        builder.Apply(items, new UserTextEvent("u1", "Run check", null, t0));
        builder.Apply(items, new ToolUseEvent("tu1", new ToolCallEntry
        {
            ToolUseId = "tool_1",
            ToolName = "Bash",
            Category = ToolCategory.Command,
            Target = "dotnet test"
        }, t0.AddSeconds(2)));
        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, t0.AddSeconds(5)));
        Assert.Empty(items.OfType<ResponseTimestampItem>());

        builder.Apply(items, new AssistantTextEvent("a1", "Starting", null, t0.AddSeconds(6), 0));
        builder.Apply(items, new SkillPromptEvent("sk1", "review", "skill body", null, t0.AddSeconds(7)));
        builder.Apply(items, new ToolUseEvent("tu2", new ToolCallEntry
        {
            ToolUseId = "tool_2",
            ToolName = "Read",
            Category = ToolCategory.Read,
            Target = "file.cs"
        }, t0.AddSeconds(8)));
        builder.Apply(items, new UserTextEvent("u-int", "[Request interrupted by user for tool use]", null, t0.AddSeconds(9)));
        builder.Apply(items, new LocalShellCommandEvent("sh1", "git status", null, t0.AddSeconds(10)));
        builder.Apply(items, new AssistantTextEvent("a2", "Finished", null, t0.AddSeconds(12), 0));
        Assert.Empty(items.OfType<ResponseTimestampItem>());

        var finalTs = t0.AddSeconds(15);
        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, finalTs));
        var divider = Assert.Single(items.OfType<ResponseTimestampItem>());
        Assert.Equal(finalTs, divider.CompletedAt);

        var parent = new ViewModels.AgentViewModel(
            new AgentRecord { Id = "p1", Name = "parent", WorkingDirectory = "/repo" },
            _ => { },
            _ => { },
            a => a());
        parent.ApplyStreamEventForTesting(new SubagentStartedEvent("bg-1", "tool-bg", "BG Runner", "general", "watch", 1, true, t0));
        parent.ApplyStreamEventForTesting(new AssistantTextEvent("bg-a1", "step 1", "tool-bg", t0.AddSeconds(5), 0));
        parent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "end_turn", null, t0.AddSeconds(10)));

        var bgSub = Assert.Single(parent.Subagents);
        Assert.True(bgSub.IsBackground);
        Assert.Empty(bgSub.Items.OfType<ResponseTimestampItem>());
    }

    [Fact]
    public void TranscriptLoader_InsertsResponseTimestampsBetweenMultiTurnResponsesAndReplacesSpeculativeOnLiveContinue()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tempFile,
            [
                """{"type":"user","uuid":"u1","timestamp":"2026-12-22T18:00:00Z","message":{"role":"user","content":"First question"}}""",
                """{"type":"assistant","uuid":"a1","timestamp":"2026-12-22T18:01:05Z","message":{"role":"assistant","content":[{"type":"text","text":"First answer"}]}}""",
                """{"type":"user","uuid":"u2","timestamp":"2026-12-22T18:05:00Z","message":{"role":"user","content":"Second question"}}""",
                """{"type":"assistant","uuid":"a2","timestamp":"2026-12-22T18:06:10Z","message":{"role":"assistant","content":[{"type":"text","text":"Second answer"}]}}"""
            ]);

            var items = new ObservableCollection<ConversationItem>();
            var builder = new ConversationBuilder();
            TranscriptLoader.LoadFromFile(tempFile, items, builder);

            Assert.Equal(6, items.Count);
            var firstDivider = Assert.IsType<ResponseTimestampItem>(items[1]);
            Assert.IsType<AssistantMessageItem>(items[2]);
            var secondDivider = Assert.IsType<ResponseTimestampItem>(items[4]);
            Assert.IsType<AssistantMessageItem>(items[5]);
            Assert.Equal(DateTimeOffset.Parse("2026-12-22T18:01:05Z"), firstDivider.CompletedAt);
            Assert.Equal(DateTimeOffset.Parse("2026-12-22T18:06:10Z"), secondDivider.CompletedAt);

            var liveDeltaTs = DateTimeOffset.Parse("2026-12-22T18:06:20Z");
            var finalTurnTs = DateTimeOffset.Parse("2026-12-22T18:06:35Z");
            builder.Apply(items, new AssistantTextDeltaEvent(" continued", 0, null, liveDeltaTs));
            Assert.Equal(5, items.Count);
            Assert.Single(items.OfType<ResponseTimestampItem>());

            builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, finalTurnTs));
            Assert.Equal(6, items.Count);
            var finalDivider = Assert.IsType<ResponseTimestampItem>(items[4]);
            Assert.IsType<AssistantMessageItem>(items[5]);
            Assert.Equal(finalTurnTs, finalDivider.CompletedAt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void AutonomousSecondTurn_StartsSeparateResponseWithOwnTopTimestampDivider()
    {
        var items = new ObservableCollection<ConversationItem>();
        var builder = new ConversationBuilder();
        var t0 = new DateTimeOffset(2026, 12, 22, 18, 0, 0, TimeSpan.Zero);
        var t1 = t0.AddSeconds(10);
        var t2 = t0.AddSeconds(30);
        var t3 = t0.AddSeconds(45);

        builder.Apply(items, new UserTextEvent("u1", "Start task", null, t0));
        builder.Apply(items, new AssistantTextEvent("a1", "First reply", null, t1, 0));
        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, t1));

        builder.Apply(items, new AssistantTextEvent("a2", "Second reply", null, t2, 0));
        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, t3));

        Assert.Equal(5, items.Count);
        Assert.IsType<UserMessageItem>(items[0]);
        var d1 = Assert.IsType<ResponseTimestampItem>(items[1]);
        Assert.Equal(t1, d1.CompletedAt);
        Assert.Equal("First reply", Assert.IsType<AssistantMessageItem>(items[2]).Markdown);
        var d2 = Assert.IsType<ResponseTimestampItem>(items[3]);
        Assert.Equal(t3, d2.CompletedAt);
        Assert.Equal("Second reply", Assert.IsType<AssistantMessageItem>(items[4]).Markdown);
    }

    [Fact]
    public void TurnResultEvent_DoesNotCopyAssistantAnswerIntoErrorMessage()
    {
        var answer = "1. No new PR is needed. The fixes were already in both branches.";
        var agent = new ViewModels.AgentViewModel(
            new AgentRecord { Id = "a-err", Name = "migrations", WorkingDirectory = "/repo" },
            _ => { },
            _ => { },
            a => a());

        agent.ApplyStreamEventForTesting(new AssistantTextEvent("a1", answer, null, DateTimeOffset.UtcNow, 0));
        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", true, "success", null, answer));
        Assert.Null(agent.ErrorMessage);
        Assert.Equal(AgentStatus.Done, agent.Status);

        agent.Status = AgentStatus.Working;
        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", true, "error_during_execution", "error_during_execution", answer));
        Assert.Equal("Turn ended with an error", agent.ErrorMessage);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);

        var json = """{"type":"result","session_id":"s1","is_error":true,"subtype":"error_during_execution","result":"1. No new PR is needed. The fixes were already in both branches.","errors":["Rate limit exceeded"]}""";
        var parsedResult = Assert.Single(ClaudeProtocol.ParseStreamLine(json).OfType<TurnResultEvent>());
        agent.Status = AgentStatus.Working;
        agent.ApplyStreamEventForTesting(parsedResult);
        Assert.Equal("Rate limit exceeded", agent.ErrorMessage);
        Assert.Equal(AgentStatus.NeedsYou, agent.Status);

        agent.Status = AgentStatus.Working;
        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", true, "error_during_execution", "aborted_tools", answer));
        Assert.Null(agent.ErrorMessage);
        Assert.Equal(AgentStatus.Done, agent.Status);
    }
}
