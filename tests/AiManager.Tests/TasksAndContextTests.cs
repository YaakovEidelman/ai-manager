using System.Text.Json;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class TasksAndContextTests
{
    [Fact]
    public void BuildsStopTaskAndParsesShellMonitorAndUsageEvents()
    {
        var stopJson = ClaudeProtocol.BuildStopTaskRequest("req_stop_1", "bqctufm4u");
        using var stopDoc = JsonDocument.Parse(stopJson);
        Assert.Equal("control_request", stopDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("stop_task", stopDoc.RootElement.GetProperty("request").GetProperty("subtype").GetString());
        Assert.Equal("bqctufm4u", stopDoc.RootElement.GetProperty("request").GetProperty("task_id").GetString());

        var shellStarted = """{"type":"system","subtype":"task_started","task_id":"t_sh1","tool_use_id":"tu_1","task_type":"local_bash","description":"Watch build"}""";
        var bgEv = Assert.IsType<BackgroundTaskStartedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(shellStarted)));
        Assert.Equal("t_sh1", bgEv.TaskId);
        Assert.Equal("local_bash", bgEv.TaskType);

        var monitorStarted = """{"type":"system","subtype":"task_started","task_id":"t_mon1","tool_use_id":"tu_2","task_type":"monitor","description":"Watch log"}""";
        var monEv = Assert.IsType<BackgroundTaskStartedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(monitorStarted)));
        Assert.Equal("monitor", monEv.TaskType);

        var changedLine = """{"type":"system","subtype":"background_tasks_changed","tasks":[{"task_id":"t_sh1","task_type":"local_bash","description":"Watch build","start_time":1796764004468}]}""";
        var changedEv = Assert.IsType<BackgroundTasksChangedEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(changedLine)));
        Assert.Single(changedEv.Tasks);

        var assistantUsage = """
            {
              "type":"assistant",
              "uuid":"a1",
              "parent_tool_use_id":null,
              "message":{
                "model":"claude-opus-5-5",
                "role":"assistant",
                "usage":{"input_tokens":10,"cache_creation_input_tokens":2000,"cache_read_input_tokens":30000,"output_tokens":90},
                "content":[{"type":"text","text":"Hi"}]
              }
            }
            """;
        var events = ClaudeProtocol.ParseStreamLine(assistantUsage);
        var usageEv = Assert.Single(events.OfType<UsageUpdateEvent>());
        Assert.Equal(10, usageEv.InputTokens);
        Assert.Equal(2000, usageEv.CacheCreationTokens);
        Assert.Equal(30000, usageEv.CacheReadTokens);
        Assert.Equal(90, usageEv.OutputTokens);
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-opus-5-5"));
        Assert.Equal(200_000, ClaudeProtocol.InferContextWindowFromModel("claude-sonnet-4-5"));
    }

    [Fact]
    public void AgentManagesBackgroundTasksContextAndUserMessageDots()
    {
        var tempOut = Path.GetTempFileName();
        try
        {
            File.WriteAllLines(tempOut, ["line 1", "line 2", "line 3"]);

            var record = new AgentRecord { Id = "ag1", Name = "main", WorkingDirectory = "/repo" };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());

            agent.Items.Add(new UserMessageItem { Text = "First question" });
            agent.Items.Add(new UserMessageItem { Text = "[Request interrupted by user]", IsSystemNotice = true });
            agent.Items.Add(new UserMessageItem { Text = "Second question" });

            Assert.Equal(2, agent.UserMessageDots.Count);
            Assert.Equal("1. First question", agent.UserMessageDots[0].TooltipText);
            Assert.Equal("2. Second question", agent.UserMessageDots[1].TooltipText);
            Assert.True(agent.UserMessageDots[1].IsActive);

            agent.SetActiveUserMessageIndex(1);
            Assert.True(agent.UserMessageDots[0].IsActive);
            Assert.False(agent.UserMessageDots[1].IsActive);

            agent.ApplyStreamEventForTesting(new ToolUseEvent("u_mon", new ToolCallEntry
            {
                ToolUseId = "tu_mon",
                ToolName = "Monitor",
                Category = ToolCategory.Command,
                Target = "tail -f app.log"
            }, DateTimeOffset.UtcNow));

            agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent(
                "task_m1",
                "tu_mon",
                "local_bash",
                "Watch app log",
                null,
                tempOut,
                DateTimeOffset.UtcNow));

            Assert.Empty(agent.Subagents);
            var task = Assert.Single(agent.BackgroundTasks);
            Assert.Equal("monitor", task.KindLabel);
            Assert.Equal("tail -f app.log", task.Command);
            Assert.True(task.IsRunning);
            Assert.True(agent.IsTasksDrawerOpen);

            task.ToggleExpanded();
            Assert.Contains("line 3", task.OutputPreview);

            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("task_m1", "tu_mon", "completed", "Log finished", tempOut));
            Assert.False(task.IsRunning);
            Assert.Equal("completed", task.Status);

            agent.ApplyStreamEventForTesting(new UsageUpdateEvent(100, 50_000, 700_000, 900, 1_000_000, "claude-opus-5-5", 0.42));
            Assert.Equal(751_000, agent.ContextUsedTokens);
            Assert.Equal(249_000, agent.ContextRemainingTokens);
            Assert.Equal(75, agent.ContextUsedPercent);
            Assert.True(agent.IsContextHigh);
            Assert.Equal("opus-5-5", agent.ShortModelLabel);
            Assert.Contains("249k left", agent.ContextShortText);
        }
        finally
        {
            File.Delete(tempOut);
        }
    }
}
