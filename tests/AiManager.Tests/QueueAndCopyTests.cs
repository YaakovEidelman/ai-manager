using AiManager.Controls;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class QueueAndCopyTests
{
    [Fact]
    public async Task AgentViewModel_QueuesMessagesWhileWorkingAndDequeuesOnTurnEnd()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        agent.Status = AgentStatus.Working;

        await agent.SendMessageAsync("follow up one", "/nonexistent/claude");
        await agent.SendMessageAsync("follow up two", "/nonexistent/claude");

        Assert.True(agent.HasQueuedMessages);
        Assert.Equal("2 queued", agent.QueuedHeaderText);
        Assert.Equal("follow up one", agent.QueuedMessages[0].Text);
        Assert.Equal("follow up two", agent.QueuedMessages[1].Text);
        Assert.Empty(agent.Items);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "end_turn", null));
        await Task.Delay(50);

        Assert.Single(agent.QueuedMessages);
        Assert.Equal("1 queued", agent.QueuedHeaderText);
        Assert.Equal("follow up two", agent.QueuedMessages[0].Text);
        Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "follow up one");
    }

    [Fact]
    public async Task AgentViewModel_SendNowMovesToFrontAndSendsOnInterruptedTurnEnd()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        agent.Status = AgentStatus.Working;

        await agent.SendMessageAsync("queued later", "/nonexistent/claude");
        await agent.SendMessageAsync("urgent message", "/nonexistent/claude", sendImmediately: true);

        Assert.Equal(2, agent.QueuedMessages.Count);
        Assert.Equal("urgent message", agent.QueuedMessages[0].Text);
        Assert.Equal("queued later", agent.QueuedMessages[1].Text);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "aborted_streaming", null));
        await Task.Delay(50);

        Assert.Single(agent.QueuedMessages);
        Assert.Equal("queued later", agent.QueuedMessages[0].Text);
        Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "urgent message");

        agent.Status = AgentStatus.Working;
        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", true, "error", "error_during_execution", "boom"));
        await Task.Delay(50);

        Assert.Single(agent.QueuedMessages);

        agent.RemoveQueuedMessage(agent.QueuedMessages[0]);
        Assert.False(agent.HasQueuedMessages);
    }

    [Fact]
    public void CommandDetector_AndInlineParser_RecognizeExpandedCommandsAndBoldCode()
    {
        Assert.True(CommandDetector.LooksLikeCommand("wt.exe -d ."));
        Assert.True(CommandDetector.LooksLikeCommand("dotnet.exe test"));
        Assert.True(CommandDetector.LooksLikeCommand("Get-ChildItem -Recurse"));
        Assert.True(CommandDetector.LooksLikeCommand("ollama run llama3"));
        Assert.True(CommandDetector.LooksLikeCommand("uvx ruff check ."));

        Assert.Equal("git status", CommandDetector.NormalizeForCopy("PS> git status"));
        Assert.Equal("npm test", CommandDetector.NormalizeForCopy("> npm test"));

        var segments = InlineLinkParser.ParseMarkdownInlines("Run **`git status`** now");
        Assert.Contains(segments, s => s.Kind == InlineSegmentKind.Code && s.Text == "git status");
    }

    [Fact]
    public void CopyIconButton_SupportsTooltipAndZeroMinSize()
    {
        var btn = new CopyIconButton
        {
            CopyText = "hello user",
            CopyTooltip = "copy message",
            IsCompact = true
        };

        Assert.Equal(0, btn.MinWidth);
        Assert.Equal(0, btn.MinHeight);
        Assert.Equal("copy message", btn.CopyTooltip);
    }
}
