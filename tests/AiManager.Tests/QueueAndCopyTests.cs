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
    public void BackgroundSubagentDetection_PreservesIsBackgroundFromToolInputPatchAndAsyncResult()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-bg-detect", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var toolUseBgLine = """{"type":"assistant","uuid":"u1","message":{"content":[{"type":"tool_use","id":"toolu_bg1","name":"Agent","input":{"description":"bg one","prompt":"work","run_in_background":true}}]}}""";
        var toolEv1 = Assert.Single(ClaudeProtocol.ParseStreamLine(toolUseBgLine).OfType<ToolUseEvent>());
        Assert.True(toolEv1.Entry.SubagentRunInBackground);
        agent.ApplyStreamEventForTesting(toolEv1);

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_bg1", "toolu_bg1", "bg one", "Agent", "work", 1, false, DateTimeOffset.UtcNow));
        var sub1 = Assert.Single(agent.Subagents, s => s.ToolUseId == "toolu_bg1");
        Assert.True(sub1.IsBackground);

        var toolUseFg2Line = """{"type":"assistant","uuid":"u2","message":{"content":[{"type":"tool_use","id":"toolu_bg2","name":"Agent","input":{"description":"bg two","prompt":"work2"}}]}}""";
        var toolEv2 = Assert.Single(ClaudeProtocol.ParseStreamLine(toolUseFg2Line).OfType<ToolUseEvent>());
        Assert.False(toolEv2.Entry.SubagentRunInBackground);
        agent.ApplyStreamEventForTesting(toolEv2);
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task_bg2", "toolu_bg2", "bg two", "Agent", "work2", 1, false, DateTimeOffset.UtcNow));

        var patchLine = """{"type":"system","subtype":"task_updated","task_id":"task_bg2","tool_use_id":"toolu_bg2","patch":{"is_backgrounded":true}}""";
        var patchEv = Assert.Single(ClaudeProtocol.ParseStreamLine(patchLine).OfType<SubagentUpdatedEvent>());
        Assert.True(patchEv.IsBackground);
        agent.ApplyStreamEventForTesting(patchEv);

        var sub2 = Assert.Single(agent.Subagents, s => s.ToolUseId == "toolu_bg2");
        Assert.True(sub2.IsBackground);

        var toolUseFg3Line = """{"type":"assistant","uuid":"u3","message":{"content":[{"type":"tool_use","id":"toolu_bg3","name":"Agent","input":{"description":"bg three","prompt":"work3"}}]}}""";
        var toolEv3 = Assert.Single(ClaudeProtocol.ParseStreamLine(toolUseFg3Line).OfType<ToolUseEvent>());
        agent.ApplyStreamEventForTesting(toolEv3);
        agent.ApplyStreamEventForTesting(new ToolResultEvent("toolu_bg3", false, "Async agent launched successfully.", null));

        var sub3 = Assert.Single(agent.Subagents, s => s.ToolUseId == "toolu_bg3");
        Assert.True(sub3.IsBackground);
        Assert.Equal(AgentStatus.Working, sub3.Status);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "aborted_streaming", null));

        Assert.Equal(AgentStatus.Working, sub1.Status);
        Assert.Equal(AgentStatus.Working, sub2.Status);
        Assert.Equal(AgentStatus.Working, sub3.Status);
    }

    [Fact]
    public async Task AgentViewModel_EditQueuedMessageWhileWorking_UpdatesTextAndClearsSlashDescription()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        agent.Status = AgentStatus.Working;

        await agent.SendMessageAsync("/review original args", "/nonexistent/claude", slashDescription: "review PR");
        var queued = Assert.Single(agent.QueuedMessages);
        Assert.Equal("review PR", queued.SlashDescription);

        queued.BeginEditCommand.Execute(null);
        Assert.True(queued.IsEditing);
        Assert.Equal("/review original args", queued.EditText);
        Assert.Contains("paused while editing", agent.QueuedSubheaderText);

        queued.EditText = "   ";
        Assert.False(queued.CanSaveEdit);
        await queued.SaveEditCommand.ExecuteAsync(null);
        Assert.True(queued.IsEditing);
        Assert.Equal("/review original args", queued.Text);

        queued.EditText = "updated follow up message";
        Assert.True(queued.CanSaveEdit);
        await queued.SaveEditCommand.ExecuteAsync(null);

        Assert.False(queued.IsEditing);
        Assert.Equal("updated follow up message", queued.Text);
        Assert.Equal("updated follow up message", queued.PreviewText);
        Assert.Null(queued.SlashDescription);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "end_turn", null));
        await Task.Delay(50);

        Assert.Empty(agent.QueuedMessages);
        Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "updated follow up message");
    }

    [Fact]
    public async Task AgentViewModel_TurnFinishesWhileEditingFront_PausesDequeueUntilSavedOrCanceled()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        agent.Status = AgentStatus.Working;

        await agent.SendMessageAsync("first queued", "/nonexistent/claude");
        await agent.SendMessageAsync("second queued", "/nonexistent/claude");

        var first = agent.QueuedMessages[0];
        var second = agent.QueuedMessages[1];

        second.BeginEditCommand.Execute(null);
        Assert.True(second.IsEditing);

        first.BeginEditCommand.Execute(null);
        Assert.False(second.IsEditing);
        Assert.True(first.IsEditing);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "end_turn", null));
        await Task.Delay(50);

        Assert.Equal(2, agent.QueuedMessages.Count);
        Assert.Equal("turn finished \u00b7 save to send", agent.QueuedSubheaderText);
        Assert.Empty(agent.Items);

        first.EditText = "first edited after turn end";
        await first.SaveEditCommand.ExecuteAsync(null);
        await Task.Delay(50);

        Assert.Single(agent.QueuedMessages);
        Assert.Equal("second queued", agent.QueuedMessages[0].Text);
        Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "first edited after turn end");

        agent.Status = AgentStatus.Working;
        second.BeginEditCommand.Execute(null);
        second.EditText = "abandoned edit";

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "end_turn", null));
        await Task.Delay(50);

        Assert.Single(agent.QueuedMessages);
        Assert.True(second.IsEditing);

        second.CancelEditCommand.Execute(null);
        await Task.Delay(50);

        Assert.Single(agent.QueuedMessages);
        Assert.False(second.IsEditing);
        Assert.Equal("second queued", second.Text);
        Assert.Equal("second queued", second.EditText);
        Assert.Equal("ready \u00b7 click send now to send", agent.QueuedSubheaderText);
        Assert.DoesNotContain(agent.Items.OfType<UserMessageItem>(), m => m.Text == "second queued");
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

    [Fact]
    public async Task MainViewModel_EditQueuedMessage_PullsIntoEmptyComposerOrStartsInlineEditAndRemoveDeletes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-queued-edit-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var workDir = Path.Combine(root, "work");

        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(workDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "queue-worker";
            await vm.CreateAgentAsync();

            var agent = Assert.Single(vm.DoneAgents);
            vm.SelectAgent(agent);

            agent.Status = AgentStatus.Working;
            await agent.SendMessageAsync("queued back to composer", "/nonexistent/claude");
            await agent.SendMessageAsync("second inline item", "/nonexistent/claude");
            await agent.SendMessageAsync("third deleted item", "/nonexistent/claude");

            var focusCount = 0;
            vm.FocusInputRequested += () => focusCount++;

            vm.InputText = "   ";
            var first = agent.QueuedMessages[0];
            var moved = vm.EditQueuedMessage(first);

            Assert.True(moved);
            Assert.Equal("queued back to composer", vm.InputText);
            Assert.Equal("queued back to composer", agent.DraftInput);
            Assert.Equal(2, agent.QueuedMessages.Count);
            Assert.DoesNotContain(first, agent.QueuedMessages);
            Assert.Equal(1, focusCount);

            var second = agent.QueuedMessages[0];
            var movedWhileTyping = vm.EditQueuedMessage(second);

            Assert.False(movedWhileTyping);
            Assert.Equal("queued back to composer", vm.InputText);
            Assert.True(second.IsEditing);
            Assert.Equal("second inline item", second.EditText);

            var third = agent.QueuedMessages[1];
            third.RemoveCommand.Execute(null);
            Assert.Single(agent.QueuedMessages);
            Assert.DoesNotContain(third, agent.QueuedMessages);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }
}
