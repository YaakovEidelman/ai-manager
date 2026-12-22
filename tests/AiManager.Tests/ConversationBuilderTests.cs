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

            var toolGroup = Assert.IsType<ToolActivityGroupItem>(items[1]);
            Assert.True(toolGroup.Entries[0].IsCompleted);

            var reply = Assert.IsType<AssistantMessageItem>(items[2]);
            Assert.Equal("All checked.", reply.Markdown);

            var tsDivider = Assert.IsType<ResponseTimestampItem>(items[3]);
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
        var divider = Assert.IsType<ResponseTimestampItem>(items[3]);
        Assert.Equal(tDone, divider.CompletedAt);
        Assert.Equal(ResponseTimestampItem.FormatLocalTime(tDone), divider.FormattedTime);
        Assert.Equal(ResponseTimestampItem.FormatFullLocalTimestamp(tDone), divider.FullTooltip);

        builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, tDone.AddSeconds(5)));
        Assert.Equal(4, items.Count);
        Assert.Single(items.OfType<ResponseTimestampItem>());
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
            var firstDivider = Assert.IsType<ResponseTimestampItem>(items[2]);
            var secondDivider = Assert.IsType<ResponseTimestampItem>(items[5]);
            Assert.Equal(DateTimeOffset.Parse("2026-12-22T18:01:05Z"), firstDivider.CompletedAt);
            Assert.Equal(DateTimeOffset.Parse("2026-12-22T18:06:10Z"), secondDivider.CompletedAt);

            var liveDeltaTs = DateTimeOffset.Parse("2026-12-22T18:06:20Z");
            var finalTurnTs = DateTimeOffset.Parse("2026-12-22T18:06:35Z");
            builder.Apply(items, new AssistantTextDeltaEvent(" continued", 0, null, liveDeltaTs));
            Assert.Equal(5, items.Count);
            Assert.Single(items.OfType<ResponseTimestampItem>());

            builder.Apply(items, new TurnResultEvent("s1", false, "success", "end_turn", null, finalTurnTs));
            Assert.Equal(6, items.Count);
            var finalDivider = Assert.IsType<ResponseTimestampItem>(items[5]);
            Assert.Equal(finalTurnTs, finalDivider.CompletedAt);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
