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

            Assert.Equal(3, items.Count);
            var userMsg = Assert.IsType<UserMessageItem>(items[0]);
            Assert.Equal("Check readme", userMsg.Text);

            var toolGroup = Assert.IsType<ToolActivityGroupItem>(items[1]);
            Assert.True(toolGroup.Entries[0].IsCompleted);

            var reply = Assert.IsType<AssistantMessageItem>(items[2]);
            Assert.Equal("All checked.", reply.Markdown);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
