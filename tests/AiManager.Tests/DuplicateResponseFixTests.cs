using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class DuplicateResponseFixTests
{
    [Fact]
    public void ConversationBuilder_MatchesStreamDeltaIndexWithZeroBasedAssistantTextIndex()
    {
        var builder = new ConversationBuilder { EnableLiveReveal = true };
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new AssistantTextDeltaEvent("Hello ", 1, null, now));
        builder.Apply(items, new AssistantTextDeltaEvent("world!", 1, null, now));
        builder.Apply(items, new AssistantTextEvent("u1:text:0", "Hello world!", null, now, 0));

        var msg = Assert.Single(items.OfType<AssistantMessageItem>());
        Assert.Equal("Hello world!", msg.Markdown);
        Assert.False(msg.IsStreaming);
    }

    [Fact]
    public void ConversationBuilder_DeduplicatesAssistantTextAfterThinkingAttachmentFinalizesStream()
    {
        var builder = new ConversationBuilder { EnableLiveReveal = true };
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new AssistantTextDeltaEvent("Here is the answer.", 1, null, now));
        builder.Apply(items, new AssistantAttachmentEvent("att1", "thinking", "thought", null, null, null, "reasoning", null, now));
        builder.Apply(items, new AssistantTextEvent("u2:text:0", "Here is the answer.", null, now, 0));

        var assistantMessages = items.OfType<AssistantMessageItem>().ToList();
        Assert.Single(assistantMessages);
        Assert.Equal("Here is the answer.", assistantMessages[0].Markdown);
        Assert.Single(items.OfType<AssistantAttachmentItem>());
    }

    [Fact]
    public void ConversationBuilder_CombinesMultiBlockStreamWhenFinalEventsUseIndexZero()
    {
        var builder = new ConversationBuilder { EnableLiveReveal = true };
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new AssistantTextDeltaEvent("First paragraph", 0, null, now));
        builder.Apply(items, new AssistantTextDeltaEvent("Second paragraph", 2, null, now));

        builder.Apply(items, new AssistantTextEvent("u1:text:0", "First paragraph", null, now, 0));
        builder.Apply(items, new AssistantTextEvent("u2:text:0", "Second paragraph", null, now, 0));

        var msg = Assert.Single(items.OfType<AssistantMessageItem>());
        Assert.Equal("First paragraph\n\nSecond paragraph", msg.Markdown);
        Assert.False(msg.IsStreaming);
    }

    [Fact]
    public void ConversationBuilder_PreservesLegitimateRepeatedTextAcrossSteps()
    {
        var builder = new ConversationBuilder { EnableLiveReveal = true };
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new AssistantTextEvent("u1:text:0", "OK", null, now, 0));
        builder.Apply(items, new ToolUseEvent("t1", new ToolCallEntry
        {
            ToolUseId = "tool_1",
            ToolName = "Read",
            Category = ToolCategory.Read,
            Target = "a.cs"
        }, now));
        builder.Apply(items, new AssistantTextEvent("u2:text:0", "OK", null, now, 0));

        var assistantMessages = items.OfType<AssistantMessageItem>().ToList();
        Assert.Equal(2, assistantMessages.Count);
        Assert.All(assistantMessages, m => Assert.Equal("OK", m.Markdown));
    }

    [Fact]
    public void ConversationBuilder_DeduplicatesToolUseByToolUseIdEvenWithDifferentUuid()
    {
        var builder = new ConversationBuilder();
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new ToolUseEvent("uuid_1:tool:toolu_abc", new ToolCallEntry
        {
            ToolUseId = "toolu_abc",
            ToolName = "Edit",
            Category = ToolCategory.Edit,
            Target = "file.cs"
        }, now));
        builder.Apply(items, new ToolUseEvent("uuid_2:tool:toolu_abc", new ToolCallEntry
        {
            ToolUseId = "toolu_abc",
            ToolName = "Edit",
            Category = ToolCategory.Edit,
            Target = "file.cs"
        }, now));

        var group = Assert.Single(items.OfType<ToolActivityGroupItem>());
        Assert.Single(group.Entries);
    }

    [Fact]
    public void ConversationBuilder_DeduplicatesPermissionAndQuestionByRequestId()
    {
        var builder = new ConversationBuilder();
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = "req_perm_1",
            ToolName = "Bash",
            PromptText = "Run command",
            Timestamp = now
        }));
        builder.Apply(items, new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = "req_perm_1",
            ToolName = "Bash",
            PromptText = "Run command",
            Timestamp = now
        }));

        builder.Apply(items, new AskUserQuestionEvent(new AskUserQuestionPromptItem
        {
            RequestId = "req_q_1",
            Timestamp = now
        }));
        builder.Apply(items, new AskUserQuestionEvent(new AskUserQuestionPromptItem
        {
            RequestId = "req_q_1",
            Timestamp = now
        }));

        Assert.Single(items.OfType<PermissionPromptItem>());
        Assert.Single(items.OfType<AskUserQuestionPromptItem>());
    }

    [Fact]
    public void ParseStreamLine_UsesMessageIdFallbackForDeterministicUuid()
    {
        var line = """{"type":"assistant","message":{"id":"msg_det_123","content":[{"type":"text","text":"Hello"}]}}""";

        var first = Assert.Single(ClaudeProtocol.ParseStreamLine(line).OfType<AssistantTextEvent>());
        var second = Assert.Single(ClaudeProtocol.ParseStreamLine(line).OfType<AssistantTextEvent>());

        Assert.Equal("msg_det_123:text:0", first.Uuid);
        Assert.Equal(first.Uuid, second.Uuid);
    }
}
