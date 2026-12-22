using System.Collections.ObjectModel;
using AiManager.Controls;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SmoothStreamingAndScrollTests
{
    [Fact]
    public void ParseStreamLine_ParsesTextDeltaAndBlockStartStreamEvents()
    {
        var startLine = """{"type":"stream_event","session_id":"s1","event":{"type":"content_block_start","index":0,"content_block":{"type":"text","text":"Hi"}}}""";
        var deltaLine = """{"type":"stream_event","session_id":"s1","parent_tool_use_id":"toolu_sub_1","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":" there"}}}""";
        var thinkingLine = """{"type":"stream_event","session_id":"s1","event":{"type":"content_block_delta","index":1,"delta":{"type":"thinking_delta","thinking":"secret"}}}""";

        var startEvents = ClaudeProtocol.ParseStreamLine(startLine);
        var startEv = Assert.Single(startEvents.OfType<AssistantTextDeltaEvent>());
        Assert.Equal("Hi", startEv.DeltaText);
        Assert.Equal(0, startEv.ContentBlockIndex);
        Assert.Null(startEv.ParentToolUseId);

        var deltaEvents = ClaudeProtocol.ParseStreamLine(deltaLine);
        var deltaEv = Assert.Single(deltaEvents.OfType<AssistantTextDeltaEvent>());
        Assert.Equal(" there", deltaEv.DeltaText);
        Assert.Equal(0, deltaEv.ContentBlockIndex);
        Assert.Equal("toolu_sub_1", deltaEv.ParentToolUseId);

        var thinkingEvents = ClaudeProtocol.ParseStreamLine(thinkingLine);
        Assert.Empty(thinkingEvents);
    }

    [Fact]
    public void IsStreamEventLine_IdentifiesOnlyStreamEvents()
    {
        var streamLine = """{"type":"stream_event","event":{"type":"content_block_delta"}}""";
        var assistantLine = """{"type":"assistant","message":{"content":[{"type":"text","text":"stream_event"}]}}""";
        var invalidLine = """not json stream_event""";

        Assert.True(ClaudeProtocol.IsStreamEventLine(streamLine));
        Assert.True(HostedClaudeSession.IsStreamEventLine(streamLine));

        Assert.False(ClaudeProtocol.IsStreamEventLine(assistantLine));
        Assert.False(HostedClaudeSession.IsStreamEventLine(assistantLine));

        Assert.False(ClaudeProtocol.IsStreamEventLine(invalidLine));
        Assert.False(HostedClaudeSession.IsStreamEventLine(invalidLine));
    }

    [Fact]
    public void ConversationBuilder_AccumulatesDeltasAndDeduplicatesFinalAssistantText()
    {
        var builder = new ConversationBuilder { EnableLiveReveal = true };
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new AssistantTextDeltaEvent("Hello", 0, null, now));
        builder.Apply(items, new AssistantTextDeltaEvent(", world!", 0, null, now));

        var msg = Assert.Single(items.OfType<AssistantMessageItem>());
        Assert.Equal("Hello, world!", msg.Markdown);
        Assert.True(msg.IsStreaming);
        Assert.True(msg.IsLiveReveal);
        Assert.Equal(0, msg.RevealedLength);

        builder.Apply(items, new AssistantTextEvent("u1:text:0", "Hello, world!", null, now, 0));

        Assert.Single(items);
        Assert.Equal("Hello, world!", msg.Markdown);
        Assert.False(msg.IsStreaming);
        Assert.True(msg.IsLiveReveal);
    }

    [Fact]
    public void ConversationBuilder_HandlesMultipleStreamBlocksAndWhitespaceOpeningDeltas()
    {
        var builder = new ConversationBuilder { EnableLiveReveal = true };
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new AssistantTextDeltaEvent("\n  ", 0, null, now));
        Assert.Empty(items);

        builder.Apply(items, new AssistantTextDeltaEvent("First block", 0, null, now));
        builder.Apply(items, new AssistantTextDeltaEvent("Second ", 2, null, now));
        builder.Apply(items, new AssistantTextDeltaEvent("block", 2, null, now));

        var msg = Assert.Single(items.OfType<AssistantMessageItem>());
        Assert.Equal("First block\n\nSecond block", msg.Markdown);

        builder.Apply(items, new AssistantTextEvent("u1:text:0", "First block", null, now, 0));
        Assert.True(msg.IsStreaming);
        Assert.Equal("First block\n\nSecond block", msg.Markdown);

        builder.Apply(items, new AssistantTextEvent("u1:text:2", "Second block", null, now, 2));
        Assert.False(msg.IsStreaming);
        Assert.Equal("First block\n\nSecond block", msg.Markdown);
    }

    [Fact]
    public void ConversationBuilder_FinalizesStreamingOnToolUseOrTurnResult()
    {
        var builder = new ConversationBuilder { EnableLiveReveal = true };
        var items = new ObservableCollection<ConversationItem>();
        var now = DateTimeOffset.UtcNow;

        builder.Apply(items, new AssistantTextDeltaEvent("Partial before tool", 0, null, now));
        var msg = Assert.Single(items.OfType<AssistantMessageItem>());
        Assert.True(msg.IsStreaming);

        builder.Apply(items, new ToolUseEvent("t1", new ToolCallEntry
        {
            ToolUseId = "tool_1",
            ToolName = "Read",
            Category = ToolCategory.Read,
            Target = "Program.cs"
        }, now));

        Assert.False(msg.IsStreaming);
        Assert.Equal(2, items.Count);

        builder.Apply(items, new AssistantTextDeltaEvent("After tool", 0, null, now));
        var msg2 = Assert.IsType<AssistantMessageItem>(items[^1]);
        Assert.True(msg2.IsStreaming);

        builder.Apply(items, new TurnResultEvent("s1", false, "success", null, null));
        Assert.False(msg2.IsStreaming);
    }

    [Fact]
    public void TranscriptLoader_RestoresBuilderLiveRevealFlagAndDisablesDuringLoad()
    {
        var tempFile = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tempFile,
            [
                """{"type":"assistant","uuid":"a1","message":{"content":[{"type":"text","text":"Loaded from disk"}]}}"""
            ]);

            var builder = new ConversationBuilder { EnableLiveReveal = true };
            var items = new ObservableCollection<ConversationItem>();
            TranscriptLoader.LoadFromFile(tempFile, items, builder);

            Assert.True(builder.EnableLiveReveal);
            var msg = Assert.Single(items.OfType<AssistantMessageItem>());
            Assert.False(msg.IsLiveReveal);
            Assert.Equal("Loaded from disk".Length, msg.RevealedLength);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public void AgentViewModel_RoutesLiveDeltasToMainAndSubagentWithoutFloodingRawJson()
    {
        var agent = new AgentViewModel(new AgentRecord
        {
            Id = "a1",
            Name = "test",
            WorkingDirectory = Environment.CurrentDirectory
        }, _ => { }, _ => { }, action => action());

        agent.RecordRawJsonLine("""{"type":"stream_event","event":{"type":"content_block_delta","index":0,"delta":{"type":"text_delta","text":"chunk"}}}""");
        Assert.Empty(agent.RawJsonEntries);

        agent.RecordRawJsonLine("""{"type":"assistant","uuid":"m1","message":{"content":[{"type":"text","text":"done"}]}}""");
        Assert.Single(agent.RawJsonEntries);

        var now = DateTimeOffset.UtcNow;
        agent.ApplyStreamEventForTesting(new ToolUseEvent("toolu_sub_call", new ToolCallEntry
        {
            ToolUseId = "sub_1",
            ToolName = "Agent",
            Category = ToolCategory.Subagent,
            Target = "research",
            SubagentType = "Explore"
        }, now));

        agent.ApplyStreamEventForTesting(new AssistantTextDeltaEvent("Main reply", 0, null, now));
        agent.ApplyStreamEventForTesting(new AssistantTextDeltaEvent("Subagent reply", 0, "sub_1", now));

        var mainMsg = Assert.Single(agent.Items.OfType<AssistantMessageItem>());
        Assert.Equal("Main reply", mainMsg.Markdown);
        Assert.True(mainMsg.IsLiveReveal);

        var sub = Assert.Single(agent.Subagents);
        var subMsg = Assert.Single(sub.Items.OfType<AssistantMessageItem>());
        Assert.Equal("Subagent reply", subMsg.Markdown);
        Assert.True(subMsg.IsLiveReveal);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", null, null));
        Assert.False(mainMsg.IsStreaming);
        Assert.False(subMsg.IsStreaming);
    }

    [Fact]
    public void SmoothStreamRevealHelper_AdvancesSmoothlyAndRespectsSurrogatePairs()
    {
        var text = "Hello world " + new string('a', 120) + " \U0001F680 end";
        var pos = 0;
        var steps = 0;

        while (pos < text.Length)
        {
            var next = SmoothStreamRevealHelper.ComputeNextRevealLength(text, pos);
            Assert.True(next > pos);
            Assert.True(next <= text.Length);
            if (next < text.Length)
            {
                Assert.False(char.IsHighSurrogate(text[next - 1]));
            }

            pos = next;
            steps++;
            Assert.True(steps < 100);
        }

        Assert.Equal(text.Length, pos);
        Assert.Equal(text.Length, SmoothStreamRevealHelper.ComputeNextRevealLength(text, text.Length));
        Assert.Equal(0, SmoothStreamRevealHelper.ComputeNextRevealLength("", 5));
    }

    [Fact]
    public void ConversationScrollState_ComputeNextSmoothScrollY_EasesAndSnapsToTarget()
    {
        var current = 100.0;
        var target = 400.0;
        var iterations = 0;

        while (current < target)
        {
            var next = ConversationScrollState.ComputeNextSmoothScrollY(current, target);
            Assert.True(next > current);
            Assert.True(next <= target);
            current = next;
            iterations++;
            Assert.True(iterations < 120);
        }

        Assert.Equal(target, current);
        Assert.Equal(400.0, ConversationScrollState.ComputeNextSmoothScrollY(399.5, 400.0));

        var dt60 = SmoothStreamRevealHelper.ComputeNextRevealHeight(0, 300, 1.0 / 60.0);
        var dt120 = SmoothStreamRevealHelper.ComputeNextRevealHeight(0, 300, 1.0 / 120.0);
        Assert.True(dt120 > 0);
        Assert.True(dt60 > dt120);

        var scroll60 = ConversationScrollState.ComputeNextSmoothScrollY(0, 300, 1.0 / 60.0);
        var scroll120 = ConversationScrollState.ComputeNextSmoothScrollY(0, 300, 1.0 / 120.0);
        Assert.True(scroll120 > 0);
        Assert.True(scroll60 > scroll120);
    }

    [Fact]
    public void ConversationScrollState_ApplyScrollDelta_StaysPinnedDuringDownwardSmoothStepsAndUnpinsUpward()
    {
        var state = new ConversationScrollState();
        Assert.True(state.IsPinnedToBottom);

        Assert.True(state.ApplyScrollDelta(
            offsetDeltaY: 45,
            extentDeltaY: 20,
            offsetY: 1645,
            maxScrollY: 2020,
            bottomSpacerHeight: 0));
        Assert.True(state.IsPinnedToBottom);

        Assert.False(state.ApplyScrollDelta(
            offsetDeltaY: -10,
            extentDeltaY: 0,
            offsetY: 1635,
            maxScrollY: 2020,
            bottomSpacerHeight: 0));
        Assert.False(state.IsPinnedToBottom);
        Assert.Equal(1635, state.OffsetY);
    }

    [Fact]
    public void SmoothStreamRevealHelper_ComputeNextRevealHeight_EasesAcrossRatesAndSnaps()
    {
        foreach (var dt in new[] { 1.0 / 60.0, 1.0 / 120.0 })
        {
            var h = 0.0;
            var target = 260.0;
            var frames = 0;

            while (h < target)
            {
                var next = SmoothStreamRevealHelper.ComputeNextRevealHeight(h, target, dt);
                Assert.True(next > h);
                Assert.True(next <= target);
                h = next;
                frames++;
                Assert.True(frames < 300);
            }

            Assert.Equal(target, h);
        }

        Assert.Equal(260.0, SmoothStreamRevealHelper.ComputeNextRevealHeight(259.6, 260.0));
    }

    [Fact]
    public void SimpleMarkdownBlock_DoesNotThrowWhenDetachedAndDataContextCleared()
    {
        var block = new SimpleMarkdownBlock
        {
            Markdown = "---",
            SmoothReveal = true,
            DataContext = new AssistantMessageItem
            {
                Markdown = "---",
                IsLiveReveal = true
            }
        };

        block.DataContext = null;
        block.Markdown = string.Empty;
    }

    [Fact]
    public void ConversationScrollState_ComputeNextKeyboardScrollTargetY_StepsCapsClampsAndReverses()
    {
        var down1 = ConversationScrollState.ComputeNextKeyboardScrollTargetY(
            currentY: 100.0,
            existingTargetY: 0.0,
            isKeyboardScrollActive: false,
            existingDirection: 0,
            direction: 1,
            maxScrollY: 500.0);
        Assert.Equal(144.0, down1);

        var down2 = ConversationScrollState.ComputeNextKeyboardScrollTargetY(
            currentY: 100.0,
            existingTargetY: down1,
            isKeyboardScrollActive: true,
            existingDirection: 1,
            direction: 1,
            maxScrollY: 500.0);
        Assert.Equal(188.0, down2);

        var leadCapped = ConversationScrollState.ComputeNextKeyboardScrollTargetY(
            currentY: 100.0,
            existingTargetY: 260.0,
            isKeyboardScrollActive: true,
            existingDirection: 1,
            direction: 1,
            maxScrollY: 500.0);
        Assert.Equal(276.0, leadCapped);

        var clampedBottom = ConversationScrollState.ComputeNextKeyboardScrollTargetY(
            currentY: 480.0,
            existingTargetY: 490.0,
            isKeyboardScrollActive: true,
            existingDirection: 1,
            direction: 1,
            maxScrollY: 500.0);
        Assert.Equal(500.0, clampedBottom);

        var reversedUp = ConversationScrollState.ComputeNextKeyboardScrollTargetY(
            currentY: 120.0,
            existingTargetY: 276.0,
            isKeyboardScrollActive: true,
            existingDirection: 1,
            direction: -1,
            maxScrollY: 500.0);
        Assert.Equal(76.0, reversedUp);

        var clampedTop = ConversationScrollState.ComputeNextKeyboardScrollTargetY(
            currentY: 20.0,
            existingTargetY: 10.0,
            isKeyboardScrollActive: true,
            existingDirection: -1,
            direction: -1,
            maxScrollY: 500.0);
        Assert.Equal(0.0, clampedTop);
    }

    [Fact]
    public void ConversationScrollState_ComputeNextKeyboardScrollY_EasesBothDirectionsAndSnaps()
    {
        var down = 100.0;
        var downTarget = 188.0;
        var downFrames = 0;
        while (down < downTarget)
        {
            var next = ConversationScrollState.ComputeNextKeyboardScrollY(down, downTarget, 1.0 / 60.0);
            Assert.True(next > down);
            Assert.True(next <= downTarget);
            down = next;
            downFrames++;
            Assert.True(downFrames < 120);
        }
        Assert.Equal(downTarget, down);

        var up = 200.0;
        var upTarget = 112.0;
        var upFrames = 0;
        while (up > upTarget)
        {
            var next = ConversationScrollState.ComputeNextKeyboardScrollY(up, upTarget, 1.0 / 60.0);
            Assert.True(next < up);
            Assert.True(next >= upTarget);
            up = next;
            upFrames++;
            Assert.True(upFrames < 120);
        }
        Assert.Equal(upTarget, up);

        Assert.Equal(188.0, ConversationScrollState.ComputeNextKeyboardScrollY(187.6, 188.0));
        Assert.Equal(112.0, ConversationScrollState.ComputeNextKeyboardScrollY(112.4, 112.0));
    }
}
