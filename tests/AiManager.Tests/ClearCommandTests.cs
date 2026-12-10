using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class ClearCommandTests
{
    [Fact]
    public void IsClearSlashCommand_MatchesClearAndIgnoresOtherText()
    {
        Assert.True(AgentViewModel.IsClearSlashCommand("/clear"));
        Assert.True(AgentViewModel.IsClearSlashCommand("  /CLEAR  "));
        Assert.True(AgentViewModel.IsClearSlashCommand("/clear new-task"));
        Assert.False(AgentViewModel.IsClearSlashCommand("/clear-all"));
        Assert.False(AgentViewModel.IsClearSlashCommand("clear everything"));
        Assert.False(AgentViewModel.IsClearSlashCommand("   "));
    }

    [Fact]
    public async Task SendMessageAsync_ClearWhenIdle_ClearsChatTokensAndSessionId()
    {
        var changedCount = 0;
        var record = new AgentRecord
        {
            Id = "a-clear-1",
            Name = "worker",
            WorkingDirectory = "/tmp/repo",
            SessionId = "old-session-123",
            Status = AgentStatus.Done
        };
        var agent = new AgentViewModel(
            record,
            _ => changedCount++,
            _ => { },
            action => action());

        agent.Items.Add(new UserMessageItem { Text = "old question", Timestamp = DateTimeOffset.UtcNow });
        agent.Items.Add(new AssistantMessageItem { Markdown = "old answer", Timestamp = DateTimeOffset.UtcNow });
        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(12_000, 3_000, 5_000, 500, 200_000, "claude-opus-5-5", 1.25));
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("sub-1", "toolu-sub-1", "look around", "Explore", null, 1, false, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("bg-1", "toolu-bg-1", "local_bash", "ls", "list files", "/tmp/out.txt", DateTimeOffset.UtcNow));
        agent.PendingPermission = new PermissionPromptItem
        {
            RequestId = "req-1",
            ToolName = "Bash",
            PromptText = "rm -rf /tmp/x"
        };

        Assert.Equal(2, agent.Items.Count);
        Assert.Single(agent.UserMessageDots);
        Assert.Equal(20_500, agent.ContextUsedTokens);
        Assert.Equal(1.25, agent.TotalCostUsd);
        Assert.Single(agent.Subagents);
        Assert.Single(agent.BackgroundTasks);

        await agent.SendMessageAsync("/clear", "claude");

        Assert.Empty(agent.Items);
        Assert.Empty(agent.UserMessageDots);
        Assert.Empty(agent.Subagents);
        Assert.Empty(agent.VisibleSubagents);
        Assert.Empty(agent.BackgroundTasks);
        Assert.Empty(agent.VisibleBackgroundTasks);
        Assert.Null(agent.PendingPermission);
        Assert.Null(agent.PendingQuestion);
        Assert.Equal(0, agent.ContextUsedTokens);
        Assert.Equal(0, agent.ContextUsedPercent);
        Assert.Equal(100, agent.ContextRemainingPercent);
        Assert.Equal(0, agent.TotalCostUsd);
        Assert.Null(agent.SessionId);
        Assert.Null(agent.Record.SessionId);
        Assert.Equal(AgentStatus.Done, agent.Status);
        Assert.True(changedCount > 0);
    }

    [Fact]
    public void SessionInitEvent_ClearsWhenSwitchingSessionsAndPreservesWhenStartingFirstSession()
    {
        var agent = new AgentViewModel(
            new AgentRecord
            {
                Id = "a-clear-2",
                Name = "worker",
                WorkingDirectory = "/tmp/repo",
                SessionId = null
            },
            _ => { },
            _ => { },
            action => action());

        agent.Items.Add(new UserMessageItem { Text = "first message", Timestamp = DateTimeOffset.UtcNow });
        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(4_000, 0, 0, 200, 200_000, "claude-opus-5-5", 0.40));

        agent.ApplyStreamEventForTesting(new SessionInitEvent("first-session", "claude-opus-5-5", "/tmp/repo", "auto"));

        Assert.Single(agent.Items);
        Assert.Equal("first-session", agent.SessionId);
        Assert.Equal(4_200, agent.ContextUsedTokens);
        Assert.Equal(0.40, agent.TotalCostUsd);

        agent.ApplyStreamEventForTesting(new SessionInitEvent("second-session", "claude-opus-5-5", "/tmp/repo", "auto"));

        Assert.Empty(agent.Items);
        Assert.Empty(agent.UserMessageDots);
        Assert.Equal("second-session", agent.SessionId);
        Assert.Equal("second-session", agent.Record.SessionId);
        Assert.Equal(0, agent.ContextUsedTokens);
        Assert.Equal(0, agent.TotalCostUsd);
    }

    [Fact]
    public void ParseStreamLine_IgnoresCommandNameUserText()
    {
        var line = """{"type":"user","uuid":"u-cmd-1","message":{"role":"user","content":"<command-name>/clear</command-name>\n<command-message>clear</command-message>\n<command-args></command-args>"}}""";

        var events = ClaudeProtocol.ParseStreamLine(line);

        Assert.Empty(events);
    }
}
