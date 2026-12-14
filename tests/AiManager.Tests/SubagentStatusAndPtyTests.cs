using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SubagentStatusAndPtyTests
{
    [Fact]
    public void TerminalScreenBuffer_HandlesCursorSgrScrollbackAltScreenDsrAndSelection()
    {
        var replies = new List<string>();
        var buffer = new TerminalScreenBuffer(rows: 4, cols: 20)
        {
            WriteBack = reply => replies.Add(reply)
        };

        buffer.FeedText("row1\r\n\x1B[31mrow2\x1B[0m\r\nrow3\r\nrow4\r\nrow5");
        var plain = buffer.GetPlainText();
        Assert.Contains("row1", plain);
        Assert.Contains("row5", plain);

        var snap = buffer.CreateSnapshot(scrollBackOffset: 0);
        Assert.Equal(1, snap.ScrollbackCount);
        Assert.Equal("row2", buffer.GetSelectedText(0, 0, 0, 3, 0));

        buffer.FeedText("\x1B[2;5H");
        buffer.FeedText("\x1B[6n");
        Assert.Single(replies);
        Assert.Equal("\x1B[2;5R", replies[0]);

        buffer.FeedText("\x1B[?1049hALT-SCREEN");
        var altSnap = buffer.CreateSnapshot(0);
        Assert.True(altSnap.UseAlternateScreen);
        Assert.Contains("ALT-SCREEN", buffer.GetPlainText());

        buffer.FeedText("\x1B[?1049l");
        var restoredSnap = buffer.CreateSnapshot(0);
        Assert.False(restoredSnap.UseAlternateScreen);
        Assert.Contains("row5", buffer.GetPlainText());
        Assert.DoesNotContain("ALT-SCREEN", buffer.GetPlainText());

        buffer.Resize(6, 30);
        var resized = buffer.CreateSnapshot(0);
        Assert.Equal(6, resized.Rows);
        Assert.Equal(30, resized.Cols);
    }

    [Fact]
    public async Task BuiltInTerminalViewModel_StartsRealPtyAndReceivesInteractiveOutput()
    {
        var workDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-pty-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        var vm = new BuiltInTerminalViewModel(workDir, action => action());
        try
        {
            vm.EnsureStarted(null, cols: 80, rows: 24);
            Assert.True(vm.IsRunning);

            await Task.Delay(350);
            vm.SendInput("echo pty-ok-12345\r");

            var found = false;
            for (var i = 0; i < 40; i++)
            {
                await Task.Delay(100);
                if (vm.Buffer.GetPlainText().Contains("pty-ok-12345", StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }

            Assert.True(found);

            vm.Resize(100, 30);
            var snap = vm.Buffer.CreateSnapshot(0);
            Assert.Equal(100, snap.Cols);
            Assert.Equal(30, snap.Rows);

            vm.StopRunning();
            Assert.False(vm.IsRunning);
        }
        finally
        {
            vm.StopRunning();
            await Task.Delay(100);
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, recursive: true);
            }
        }
    }

    [Fact]
    public void SubagentUsageUpdateEvent_UpdatesSubagentWithoutOverwritingParent()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "p-usage", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var parentInit = """{"type":"system","subtype":"init","session_id":"s-1","model":"claude-opus-5-5","permissionMode":"auto"}""";
        var parentAsst = """{"type":"assistant","uuid":"pa-1","message":{"role":"assistant","model":"claude-opus-5-5","usage":{"input_tokens":10000,"output_tokens":500},"content":[{"type":"tool_use","id":"toolu_sub_u1","name":"Agent","input":{"description":"Inspect UI","subagent_type":"Explore","prompt":"Check styles."}}]}}""";
        var subAsst = """{"type":"assistant","uuid":"sa-1","parent_tool_use_id":"toolu_sub_u1","message":{"role":"assistant","model":"claude-haiku-5-5","usage":{"input_tokens":2000,"cache_read_input_tokens":3000,"output_tokens":400},"content":[{"type":"text","text":"Looked at styles."}]}}""";

        foreach (var line in new[] { parentInit, parentAsst, subAsst })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        Assert.Equal("claude-opus-5-5", agent.ModelName);
        Assert.Equal("opus 5.5", agent.ShortModelLabel);
        Assert.Equal(10_500, agent.ContextUsedTokens);

        var sub = Assert.Single(agent.Subagents);
        Assert.Equal("claude-haiku-5-5", sub.ModelName);
        Assert.Equal("haiku 5.5", sub.ShortModelLabel);
        Assert.Equal(5_400, sub.ContextUsedTokens);
        Assert.Contains("5.4k", sub.ContextShortText);
        Assert.Equal("subagent · Explore", sub.SubagentStatusBadge);
        Assert.Equal("parent: main", sub.ParentNameLabel);
    }

    [Fact]
    public void UserMessageDotViewModel_MergesExcessMessagesAndKeepsSmallCountExact()
    {
        var smallItems = new List<ConversationItem>();
        for (var i = 1; i <= 5; i++)
        {
            smallItems.Add(new UserMessageItem { Text = $"msg {i}", Timestamp = DateTimeOffset.UtcNow });
        }

        var smallDots = UserMessageDotViewModel.BuildDots(smallItems);
        Assert.Equal(5, smallDots.Count);
        Assert.All(smallDots, d => Assert.False(d.IsMerged));

        var items25 = new List<ConversationItem>();
        for (var i = 1; i <= 25; i++)
        {
            items25.Add(new UserMessageItem { Text = $"turn {i}", Timestamp = DateTimeOffset.UtcNow });
        }

        var dots25 = UserMessageDotViewModel.BuildDots(items25);
        Assert.Equal(7, dots25.Count);
        Assert.True(dots25.Count <= UserMessageDotViewModel.MaxVisibleDots);
        Assert.True(dots25[0].IsMerged);
        Assert.Equal("1\u201310", dots25[0].RangeLabel);
        Assert.Equal(10, dots25[0].Messages.Count);
        Assert.True(dots25[1].IsMerged);
        Assert.Equal("11\u201320", dots25[1].RangeLabel);
        Assert.Equal(10, dots25[1].Messages.Count);
        for (var k = 2; k < 7; k++)
        {
            Assert.False(dots25[k].IsMerged);
            Assert.Equal((21 + k - 2).ToString(), dots25[k].RangeLabel);
        }

        Assert.Contains("1\u201310 (10 messages)", dots25[0].TooltipText);

        var items85 = new List<ConversationItem>();
        for (var i = 1; i <= 85; i++)
        {
            items85.Add(new UserMessageItem { Text = $"q {i}", Timestamp = DateTimeOffset.UtcNow });
        }

        var dots85 = UserMessageDotViewModel.BuildDots(items85);
        Assert.Equal(9, dots85.Count);
        Assert.True(dots85.Count <= UserMessageDotViewModel.MaxVisibleDots);
        Assert.Equal(85, dots85.Sum(d => d.Messages.Count));
        Assert.Equal("1\u201310", dots85[0].RangeLabel);
        Assert.Equal("81\u201385", dots85[^1].RangeLabel);

        var items250 = new List<ConversationItem>();
        for (var i = 1; i <= 250; i++)
        {
            items250.Add(new UserMessageItem { Text = $"big {i}", Timestamp = DateTimeOffset.UtcNow });
        }

        var dots250 = UserMessageDotViewModel.BuildDots(items250);
        Assert.True(dots250.Count <= UserMessageDotViewModel.MaxVisibleDots);
        Assert.Equal(9, dots250.Count);
        Assert.Equal(30, dots250[0].Messages.Count);
        Assert.Equal(250, dots250[^1].EndMessageIndex);
        Assert.Equal(250, dots250.Sum(d => d.Messages.Count));

        var agent = new AgentViewModel(
            new AgentRecord { Id = "dots-vm", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());
        for (var i = 1; i <= 25; i++)
        {
            agent.Items.Add(items25[i - 1]);
        }

        Assert.Equal(25, agent.TotalUserMessages);
        Assert.Equal(25, agent.ActiveUserMessageNumber);
        Assert.Equal("25/25", agent.UserMessageCounterText);

        agent.SetActiveUserMessage(2, 14);
        Assert.Equal(14, agent.ActiveUserMessageNumber);
        Assert.Equal("14/25", agent.UserMessageCounterText);
        Assert.True(agent.UserMessageDots[1].IsActive);
        Assert.False(agent.UserMessageDots[^1].IsActive);
    }

    [Fact]
    public async Task AgentAndSubagent_TrackCacheAndUncachedTokensAndResetOnClear()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "cache-1", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        Assert.False(agent.HasCacheStats);
        Assert.Equal(string.Empty, agent.CacheStatusText);

        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(500, 18_000, 0, 200, 200_000, "claude-opus-5-5", 0.5));
        Assert.True(agent.HasCacheStats);
        Assert.True(agent.IsCacheUncachedWarning);
        Assert.Equal("18.5k uncached", agent.CacheStatusText);
        Assert.Contains("cache read: 0 (0%)", agent.CacheTooltip);

        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(12, 400, 19_200, 150, 200_000, "claude-opus-5-5", 0.6));
        Assert.True(agent.HasCacheStats);
        Assert.False(agent.IsCacheUncachedWarning);
        Assert.Equal("98% cached", agent.CacheStatusText);

        var subStart = """{"type":"assistant","uuid":"a-c1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_cache_1","name":"Agent","input":{"description":"Cache check","subagent_type":"Explore","prompt":"Check cache."}}]}}""";
        var subUsage = """{"type":"assistant","uuid":"a-c2","parent_tool_use_id":"toolu_cache_1","message":{"role":"assistant","model":"claude-haiku-5-5","usage":{"input_tokens":4500,"cache_creation_input_tokens":500,"cache_read_input_tokens":0,"output_tokens":100},"content":[{"type":"text","text":"Done."}]}}""";
        foreach (var line in new[] { subStart, subUsage })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        var sub = Assert.Single(agent.Subagents);
        Assert.True(sub.HasCacheStats);
        Assert.True(sub.IsCacheUncachedWarning);
        Assert.Equal("5k uncached", sub.CacheStatusText);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s-cache", false, "success", null, null));
        await agent.SendMessageAsync("/clear", "claude");
        Assert.False(agent.HasCacheStats);
        Assert.Equal(string.Empty, agent.CacheStatusText);
    }
}
