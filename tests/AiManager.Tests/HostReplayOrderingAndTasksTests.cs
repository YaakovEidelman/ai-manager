using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class HostReplayOrderingAndTasksTests
{
    [Fact]
    public void ParseStreamLine_IgnoresForegroundAndSubagentLocalBashTaskStarted()
    {
        var fgLine = """{"type":"system","subtype":"task_started","task_id":"t_fg","tool_use_id":"tu_fg","task_type":"local_bash","is_backgrounded":false,"description":"ls"}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(fgLine));

        var subOwnedBgLine = """{"type":"system","subtype":"task_started","task_id":"t_sub","tool_use_id":"tu_sub","task_type":"local_bash","is_backgrounded":true,"owned_by_subagent":true,"description":"sub work"}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(subOwnedBgLine));

        var subOwnedFgLine = """{"type":"system","subtype":"task_started","task_id":"t_sub_fg","tool_use_id":"tu_sub_fg","task_type":"local_bash","owned_by_subagent":true,"description":"sub fg"}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(subOwnedFgLine));

        var bgLine = """{"type":"system","subtype":"task_started","task_id":"t_bg","tool_use_id":"tu_bg","task_type":"local_bash","is_backgrounded":true,"description":"watch"}""";
        var bgEv = Assert.IsType<BackgroundTaskStartedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(bgLine)));
        Assert.Equal("t_bg", bgEv.TaskId);

        var legacyLine = """{"type":"system","subtype":"task_started","task_id":"t_legacy","tool_use_id":"tu_legacy","task_type":"local_bash","description":"legacy watch"}""";
        var legacyEv = Assert.IsType<BackgroundTaskStartedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(legacyLine)));
        Assert.Equal("t_legacy", legacyEv.TaskId);
    }

    [Fact]
    public void BackgroundTasksChanged_ExcludesLocalAndRemoteAgentTasksFromShells()
    {
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-bg-filter",
                Name = "filter-test",
                WorkingDirectory = Environment.CurrentDirectory,
                Status = AgentStatus.Working
            },
            _ => { },
            _ => { },
            a => a());

        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent(
            "t_old_shell",
            "tu_old",
            "local_bash",
            "old shell",
            null,
            null,
            DateTimeOffset.UtcNow.AddMinutes(-5)));
        Assert.True(agent.HasRunningTasks);

        agent.ApplyStreamEventForTesting(new BackgroundTasksChangedEvent(
        [
            new BackgroundTaskSnapshot("a_local", "local_agent", "worker 1", DateTimeOffset.UtcNow),
            new BackgroundTaskSnapshot("a_remote", "remote_agent", "worker 2", DateTimeOffset.UtcNow)
        ]));

        Assert.False(agent.HasRunningTasks);
        Assert.DoesNotContain(agent.BackgroundTasks, t => t.TaskId is "a_local" or "a_remote");
        var oldTask = Assert.Single(agent.BackgroundTasks);
        Assert.Equal("completed", oldTask.Status);

        agent.ApplyStreamEventForTesting(new BackgroundTasksChangedEvent(
        [
            new BackgroundTaskSnapshot("a_local", "local_agent", "worker 1", DateTimeOffset.UtcNow),
            new BackgroundTaskSnapshot("t_real_shell", "local_bash", "server watch", DateTimeOffset.UtcNow)
        ]));

        Assert.True(agent.HasRunningTasks);
        Assert.DoesNotContain(agent.BackgroundTasks, t => t.TaskId == "a_local");
        Assert.Contains(agent.BackgroundTasks, t => t.TaskId == "t_real_shell" && t.IsRunning);
    }

    [Fact]
    public async Task AttachToHostSession_DoesNotAppendHistoricalItemsOrCorruptTimestampBeforeTranscriptWatermark()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-replay-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var transcriptPath = Path.Combine(tempDir, "session.jsonl");
            var lines = new[]
            {
                """{"type":"user","uuid":"u_comp","isCompactSummary":true,"timestamp":"2026-12-28T17:37:59Z","message":{"role":"user","content":"Summary of earlier work"}}""",
                """{"type":"user","uuid":"u_last","timestamp":"2026-12-29T16:50:56Z","message":{"role":"user","content":"Latest question"}}""",
                """{"type":"assistant","uuid":"a_last","timestamp":"2026-12-29T16:51:12Z","message":{"role":"assistant","content":[{"type":"text","text":"Latest answer"}]}}"""
            };
            await File.WriteAllLinesAsync(transcriptPath, lines);

            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "a-watermark",
                    Name = "watermark-test",
                    SessionId = "sess-wm",
                    WorkingDirectory = Environment.CurrentDirectory,
                    Status = AgentStatus.Done,
                    IsViewed = true
                },
                _ => { },
                _ => { },
                a => a());

            agent.LoadTranscriptFromPath(transcriptPath);
            var initialTs = Assert.Single(agent.Items.OfType<ResponseTimestampItem>());
            var expectedCompletedAt = initialTs.CompletedAt;
            var initialCount = agent.Items.Count;

            var oldCompactSummaryStream = """{"type":"user","uuid":"u_comp","isCompactSummary":true,"timestamp":"2026-12-28T17:37:59Z","message":{"role":"user","content":[{"type":"text","text":"Summary of earlier work"}]}}""";
            var oldSlashLine = """{"type":"user","uuid":"u_slash_old","timestamp":"2026-12-28T18:00:00Z","message":{"role":"user","content":"<local-command-stdout>old slash output</local-command-stdout>"}}""";
            var oldLocalShellLine = """{"type":"user","uuid":"u_bash_old","timestamp":"2026-12-28T18:01:00Z","message":{"role":"user","content":"<bash-input>echo old</bash-input>"}}""";
            var oldToolLine = """{"type":"assistant","uuid":"a_tool_old","timestamp":"2026-12-28T18:02:00Z","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_old_1","name":"Bash","input":{"command":"echo hi"}}]}}""";
            var oldResultLine = """{"type":"result","subtype":"success","is_error":false,"session_id":"sess-wm","timestamp":"2026-12-27T10:00:00Z","result":"old result"}""";
            var diskMatchedLine = """{"type":"assistant","uuid":"a_last","timestamp":"2026-12-29T16:51:12Z","message":{"role":"assistant","content":[{"type":"text","text":"Latest answer"}]}}""";
            var newUserAfterLine = """{"type":"user","uuid":"u_new_after","timestamp":"2026-12-29T16:59:50Z","message":{"role":"user","content":"Follow up question"}}""";
            var newAfterLine = """{"type":"assistant","uuid":"a_new_after","timestamp":"2026-12-29T17:00:00Z","message":{"role":"assistant","content":[{"type":"text","text":"Brand new reply"}]}}""";

            await using var hostClient = new AgentHostClient();
            agent.AttachToHostSession(hostClient, new HostAttachPayload
            {
                AgentId = "a-watermark",
                ClaudeSessionId = "sess-wm",
                IsRunning = true,
                BufferedLines =
                [
                    oldCompactSummaryStream,
                    oldSlashLine,
                    oldLocalShellLine,
                    oldToolLine,
                    oldResultLine,
                    diskMatchedLine,
                    newUserAfterLine,
                    newAfterLine
                ],
                BufferedStdinEvents = []
            });

            Assert.Single(agent.Items.OfType<CompactSummaryItem>());
            Assert.Empty(agent.Items.OfType<SlashCommandItem>());
            Assert.Empty(agent.Items.OfType<LocalShellCommandItem>());
            Assert.Empty(agent.Items.OfType<ToolActivityGroupItem>());
            Assert.Contains(initialTs, agent.Items);
            Assert.Equal(expectedCompletedAt, initialTs.CompletedAt);
            Assert.Equal(initialCount + 2, agent.Items.Count);
            Assert.Equal("Follow up question", agent.Items.OfType<UserMessageItem>().Last().Text);
            Assert.Contains("Brand new reply", agent.Items.OfType<AssistantMessageItem>().Last().Markdown);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AttachToHostSession_LoadsDiskTranscriptWhenPayloadProvidesMissingSessionId()
    {
        var tempProjects = Path.Combine(Path.GetTempPath(), $"ai-manager-proj-{Guid.NewGuid():N}");
        var workDir = Path.Combine(Path.GetTempPath(), $"ai-manager-work-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);
        try
        {
            var projectSlug = PlatformPaths.EncodeClaudeProjectPath(workDir);
            var sessionDir = Path.Combine(tempProjects, projectSlug);
            Directory.CreateDirectory(sessionDir);
            var sessionId = "sess-missing-id";
            var transcriptPath = Path.Combine(sessionDir, $"{sessionId}.jsonl");
            var diskLines = new[]
            {
                """{"type":"user","uuid":"u_1","timestamp":"2026-12-29T10:00:00Z","message":{"role":"user","content":"First prompt"}}""",
                """{"type":"assistant","uuid":"a_1","timestamp":"2026-12-29T10:01:00Z","message":{"role":"assistant","content":[{"type":"text","text":"First reply"}]}}"""
            };
            await File.WriteAllLinesAsync(transcriptPath, diskLines);

            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "a-missing-sid",
                    Name = "missing-sid",
                    SessionId = null,
                    WorkingDirectory = workDir,
                    Status = AgentStatus.Done,
                    IsViewed = true
                },
                _ => { },
                _ => { },
                a => a());

            agent.MarkTranscriptDeferred(tempProjects);

            await using var hostClient = new AgentHostClient();
            agent.AttachToHostSession(hostClient, new HostAttachPayload
            {
                AgentId = "a-missing-sid",
                ClaudeSessionId = sessionId,
                IsRunning = true,
                BufferedLines =
                [
                    """{"type":"assistant","uuid":"a_1","timestamp":"2026-12-29T10:01:00Z","message":{"role":"assistant","content":[{"type":"text","text":"First reply"}]}}"""
                ],
                BufferedStdinEvents =
                [
                    new HostBufferedStdinEvent
                    {
                        Kind = "user",
                        UserMessageText = "First prompt\r\n",
                        TimestampUtc = DateTimeOffset.Parse("2026-12-29T10:00:00Z")
                    }
                ]
            });

            Assert.Equal(sessionId, agent.SessionId);
            Assert.Single(agent.Items.OfType<UserMessageItem>());
            Assert.Single(agent.Items.OfType<AssistantMessageItem>());
        }
        finally
        {
            if (Directory.Exists(tempProjects))
            {
                Directory.Delete(tempProjects, recursive: true);
            }

            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SubagentViewModel_DoesNotStackInitialPromptsOrSkipDiskTranscriptOnApplyEvent()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-sub-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var subPath = Path.Combine(tempDir, "agent-sub1.jsonl");
            var lines = new[]
            {
                """{"type":"user","uuid":"su_1","timestamp":"2026-12-29T12:00:00Z","message":{"role":"user","content":"Original subagent prompt"}}""",
                """{"type":"assistant","uuid":"sa_1","timestamp":"2026-12-29T12:01:00Z","message":{"role":"assistant","content":[{"type":"text","text":"Original subagent reply"}]}}"""
            };
            await File.WriteAllLinesAsync(subPath, lines);

            var parent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "a-parent",
                    Name = "parent",
                    WorkingDirectory = Environment.CurrentDirectory
                },
                _ => { },
                _ => { },
                a => a());

            var sub = new SubagentViewModel(parent, "tu_sub1", "sub1", "Worker", "Agent", 1, subPath);

            sub.ApplyEvent(new AssistantTextEvent(
                "sa_2",
                "New subagent reply",
                "tu_sub1",
                DateTimeOffset.Parse("2026-12-29T12:05:00Z")));

            Assert.Single(sub.Items.OfType<UserMessageItem>());
            Assert.Contains(sub.Items.OfType<AssistantMessageItem>(), m => m.Markdown.Contains("Original subagent reply"));
            Assert.Contains(sub.Items.OfType<AssistantMessageItem>(), m => m.Markdown.Contains("New subagent reply"));

            sub.SetInitialPrompt("Different replayed prompt", DateTimeOffset.Parse("2026-12-29T12:06:00Z"));
            sub.SetInitialPrompt("Another replayed prompt", DateTimeOffset.Parse("2026-12-29T12:07:00Z"));

            Assert.Single(sub.Items.OfType<UserMessageItem>());
            Assert.Equal("Original subagent prompt", sub.Items.OfType<UserMessageItem>().Single().Text);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
