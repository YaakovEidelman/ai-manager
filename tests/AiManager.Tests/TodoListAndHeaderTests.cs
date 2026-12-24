using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class TodoListAndHeaderTests
{
    [Fact]
    public void ClaudeProtocol_ParsesTodoWriteAndTaskCreateUpdateEvents()
    {
        var todoWriteLine = """{"type":"assistant","uuid":"u1","message":{"role":"assistant","content":[{"type":"tool_use","id":"tu_todo","name":"TodoWrite","input":{"todos":[{"id":"1","content":"Inspect code","activeForm":"Inspecting code","status":"completed"},{"id":"2","content":"Apply fix","activeForm":"Applying fix","status":"in_progress"},{"id":"3","content":"Run tests","status":"pending"}]}}]}}""";
        var todoEvents = ClaudeProtocol.ParseStreamLine(todoWriteLine);
        var todoEv = Assert.Single(todoEvents.OfType<TodoListReplacedEvent>());
        Assert.Equal(3, todoEv.Todos.Count);
        Assert.Equal("completed", todoEv.Todos[0].Status);
        Assert.Equal("in_progress", todoEv.Todos[1].Status);
        Assert.Equal("Applying fix", todoEv.Todos[1].ActiveForm);
        Assert.Equal("pending", todoEv.Todos[2].Status);

        var toolEv = Assert.Single(todoEvents.OfType<ToolUseEvent>());
        Assert.Equal("3 tasks", toolEv.Entry.Target);

        var createLine = """{"type":"assistant","uuid":"u2","message":{"role":"assistant","content":[{"type":"tool_use","id":"tu_c1","name":"TaskCreate","input":{"subject":"Build widget","activeForm":"Building widget"}}]}}""";
        var createEv = Assert.Single(ClaudeProtocol.ParseStreamLine(createLine).OfType<TaskItemCreatedEvent>());
        Assert.Equal("tu_c1", createEv.ToolUseId);
        Assert.Equal("Build widget", createEv.Subject);
        Assert.Equal("Building widget", createEv.ActiveForm);

        var updateLine = """{"type":"assistant","uuid":"u3","message":{"role":"assistant","content":[{"type":"tool_use","id":"tu_u1","name":"TaskUpdate","input":{"taskId":"7","status":"completed","subject":"Build widget v2"}}]}}""";
        var updateEv = Assert.Single(ClaudeProtocol.ParseStreamLine(updateLine).OfType<TaskItemUpdatedEvent>());
        Assert.Equal("7", updateEv.TaskId);
        Assert.Equal("completed", updateEv.Status);
        Assert.Equal("Build widget v2", updateEv.Subject);
    }

    [Fact]
    public void AgentViewModel_TracksLiveTodoWriteAndTaskCreateUpdateAndSubagentTodos()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "todo-a", Name = "todo-agent", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a());

        Assert.False(agent.IsTodoPanelVisible);

        agent.ApplyStreamEventForTesting(new TodoListReplacedEvent(
        [
            new TodoItemSnapshot("1", "Read files", "Reading files", "completed"),
            new TodoItemSnapshot("2", "Edit code", "Editing code", "in_progress")
        ], null));

        Assert.True(agent.IsTodoPanelVisible);
        Assert.Equal("1/2", agent.TodoProgressText);
        Assert.Equal("Editing code", agent.TodoActiveSummary);
        Assert.True(agent.TodoItems[0].IsCompleted);
        Assert.True(agent.TodoItems[1].IsInProgress);

        agent.DismissTodoPanelCommand.Execute(null);
        Assert.False(agent.IsTodoPanelVisible);

        agent.ApplyStreamEventForTesting(new TaskItemCreatedEvent("tu_task_9", "Verify build", "Verifying build", null));
        Assert.True(agent.IsTodoPanelVisible);
        Assert.Equal(3, agent.TodoItems.Count);
        agent.ApplyStreamEventForTesting(new ToolResultEvent("tu_task_9", false, "Task #9 created successfully: Verify build", null));
        Assert.Equal("9", agent.TodoItems[2].Id);

        agent.ApplyStreamEventForTesting(new TaskItemUpdatedEvent("9", "completed", null, null, null));
        Assert.Equal("2/3", agent.TodoProgressText);
        Assert.True(agent.TodoItems[2].IsCompleted);

        agent.ApplyStreamEventForTesting(new TaskItemUpdatedEvent("9", "deleted", null, null, null));
        Assert.Equal(2, agent.TodoItems.Count);

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task-sub-1", "sub_todo_1", "helper", "Explore", "p", 1, true, DateTimeOffset.UtcNow));
        var sub = Assert.Single(agent.Subagents);
        agent.ApplyStreamEventForTesting(new TodoListReplacedEvent(
        [
            new TodoItemSnapshot("1", "Helper task", "Doing helper task", "in_progress")
        ], "sub_todo_1"));

        Assert.True(sub.IsTodoPanelVisible);
        Assert.Equal("0/1", sub.TodoProgressText);
        Assert.Equal("Doing helper task", sub.TodoActiveSummary);
        Assert.Equal(2, agent.TodoItems.Count);
    }

    [Fact]
    public void AgentViewModel_ErrorMessageSingleLineCollapsesNewlines()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "err-a", Name = "err-agent", WorkingDirectory = Environment.CurrentDirectory },
            _ => { },
            _ => { },
            a => a());

        agent.ErrorMessage = "Line one\r\n\r\n   Line   two\nLine\tthree";
        Assert.Equal("Line one Line two Line three", agent.ErrorMessageSingleLine);

        agent.ErrorMessage = "   \r\n  ";
        Assert.Null(agent.ErrorMessageSingleLine);

        agent.ErrorMessage = null;
        Assert.Null(agent.ErrorMessageSingleLine);
    }

    [Fact]
    public void MainViewModel_SubagentsPanelButtonLabelAndCountBadgeMatchState()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-header-pill-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        Directory.CreateDirectory(claudeRoot);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            Assert.Equal("Subagents", vm.SubagentsPanelButtonLabel);
            Assert.False(vm.HasSubagentsPanelCountBadge);

            var agent = new AgentViewModel(
                new AgentRecord { Id = "hp-1", Name = "main", WorkingDirectory = root },
                _ => { },
                _ => { },
                a => a());
            vm.UngroupedAgents.Add(agent);
            vm.SelectAgent(agent);
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t1", "s1", "one", "Explore", "p", 1, true, DateTimeOffset.UtcNow));
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("t2", "s2", "two", "Explore", "p", 1, true, DateTimeOffset.UtcNow));

            Assert.Equal("Subagents", vm.SubagentsPanelButtonLabel);
            Assert.Equal("2", vm.SubagentsPanelCountBadge);
            Assert.True(vm.HasSubagentsPanelCountBadge);
            Assert.Equal("subagents (2)", vm.SubagentsPanelButtonText);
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
