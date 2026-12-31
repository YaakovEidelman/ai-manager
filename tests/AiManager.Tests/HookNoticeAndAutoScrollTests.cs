using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class HookNoticeAndAutoScrollTests
{
    [Fact]
    public void ParseStreamLine_ParsesInformationalHookBlockAndIgnoresNonHookInformational()
    {
        var phiLine = """{"type":"system","subtype":"informational","level":"warning","uuid":"info-phi-1","timestamp":"2026-12-29T16:46:54.614Z","content":"UserPromptSubmit operation blocked by hook:\nBlocked: this message may contain PHI, so it was not sent to Claude.\n  - medical, resident or insurance ID (line 4)"}""";
        var notice = Assert.IsType<SystemNoticeEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(phiLine)));
        Assert.Equal("info-phi-1", notice.Uuid);
        Assert.True(notice.StopsTurn);
        Assert.Contains("UserPromptSubmit operation blocked by hook", notice.Text);

        var orgLine = """{"type":"system","subtype":"informational","level":"info","uuid":"info-org-1","content":"Your organization may apply global configuration to Claude Code."}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(orgLine));

        var remoteLine = """{"type":"system","subtype":"informational","level":"warning","uuid":"info-rc-1","content":"Remote Control disconnected — another connection took over this session (code 4090)"}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(remoteLine));
    }

    [Fact]
    public void ParseStreamLine_ParsesHookResponseAndStopHookSummaryBlocks()
    {
        var blockedHookResp = """{"type":"system","subtype":"hook_response","uuid":"hr-block-1","hook_event":"UserPromptSubmit","hook_name":"phi-guard","exit_code":2,"outcome":"error","stderr":"Blocked: likely PHI detected"}""";
        var hrNotice = Assert.IsType<SystemNoticeEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(blockedHookResp)));
        Assert.True(hrNotice.StopsTurn);
        Assert.Contains("UserPromptSubmit blocked by hook", hrNotice.Text);
        Assert.Contains("Blocked: likely PHI detected", hrNotice.Text);

        var okHookResp = """{"type":"system","subtype":"hook_response","uuid":"hr-ok-1","hook_event":"UserPromptSubmit","exit_code":0,"outcome":"success","stdout":"ok"}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(okHookResp));

        var stopHookLine = """{"type":"system","subtype":"stop_hook_summary","uuid":"sh-1","preventedContinuation":true,"stopReason":"Quality check failed","hookErrors":["Missing unit tests"]}""";
        var stopNotice = Assert.IsType<SystemNoticeEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(stopHookLine)));
        Assert.True(stopNotice.StopsTurn);
        Assert.Contains("Stop hook blocked response", stopNotice.Text);
        Assert.Contains("Quality check failed", stopNotice.Text);
        Assert.Contains("Missing unit tests", stopNotice.Text);
    }

    [Fact]
    public async Task AgentViewModel_DisplaysHookBlockedNoticeDeduplicatesAdjacentAndStopsWorkingTurn()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-hook-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "a-hook-notice",
                    Name = "hook-test",
                    SessionId = "sess-hook",
                    WorkingDirectory = Environment.CurrentDirectory,
                    Status = AgentStatus.Working,
                    IsViewed = false
                },
                _ => { },
                _ => { },
                a => a());

            var ts = DateTimeOffset.Parse("2026-12-29T16:46:54Z");
            agent.ApplyStreamEventForTesting(new SystemNoticeEvent(
                "hook-1",
                "UserPromptSubmit operation blocked by hook:\nBlocked: PHI",
                null,
                ts,
                StopsTurn: true));

            Assert.Equal(AgentStatus.Done, agent.Status);
            var noticeItem = Assert.Single(agent.Items.OfType<UserMessageItem>());
            Assert.True(noticeItem.IsSystemNotice);
            Assert.Contains("Blocked: PHI", noticeItem.Text);

            agent.ApplyStreamEventForTesting(new SystemNoticeEvent(
                "hook-2",
                "UserPromptSubmit operation blocked by hook:\nBlocked: PHI",
                null,
                ts.AddMilliseconds(10),
                StopsTurn: true));

            Assert.Single(agent.Items.OfType<UserMessageItem>());

            var transcriptPath = Path.Combine(tempDir, "session.jsonl");
            var phiJsonLine = """{"type":"system","subtype":"informational","level":"warning","uuid":"disk-hook-1","timestamp":"2026-12-29T16:46:54Z","content":"UserPromptSubmit operation blocked by hook:\nBlocked: PHI"}""";
            await File.WriteAllLinesAsync(transcriptPath, [phiJsonLine]);

            agent.LoadTranscriptFromPath(transcriptPath);
            Assert.Single(agent.Items.OfType<UserMessageItem>());

            await using var hostClient = new AgentHostClient();
            agent.AttachToHostSession(hostClient, new HostAttachPayload
            {
                AgentId = "a-hook-notice",
                ClaudeSessionId = "sess-hook",
                IsRunning = true,
                BufferedLines = [phiJsonLine],
                BufferedStdinEvents = []
            });

            Assert.Single(agent.Items.OfType<UserMessageItem>());
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ConversationScrollState_ApplyScrollDelta_StaysPinnedWhenViewportGrowsAtBottom()
    {
        var state = new ConversationScrollState();
        state.PinToBottom();

        Assert.False(state.ApplyScrollDelta(
            offsetDeltaY: -28,
            extentDeltaY: 0,
            offsetY: 1472,
            maxScrollY: 1472,
            bottomSpacerHeight: 0,
            viewportDeltaY: 28));
        Assert.True(state.IsPinnedToBottom);

        Assert.False(state.ApplyScrollDelta(
            offsetDeltaY: -28,
            extentDeltaY: 0,
            offsetY: 1444,
            maxScrollY: 1472,
            bottomSpacerHeight: 0,
            viewportDeltaY: 0));
        Assert.False(state.IsPinnedToBottom);
    }

    [Fact]
    public void AgentViewModel_CopySessionIdTooltipTracksSessionId()
    {
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-copy-id",
                Name = "copy-id",
                SessionId = null,
                WorkingDirectory = Environment.CurrentDirectory
            },
            _ => { },
            _ => { },
            a => a());

        Assert.False(agent.HasSessionId);
        Assert.Equal(string.Empty, agent.CopySessionIdTooltip);

        agent.SessionId = "39f2a803-63ce-48c6-ac5d-5e2bb0fa889a";
        Assert.True(agent.HasSessionId);
        Assert.Contains("39f2a803-63ce-48c6-ac5d-5e2bb0fa889a", agent.CopySessionIdTooltip);
    }
}
