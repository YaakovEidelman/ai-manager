using System.Text.RegularExpressions;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class PasteAndDoneCleanupTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AiManager.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate AiManager.sln");
    }

    [Fact]
    public void MainWindowInputs_EnableAcceptsReturnForMultiLinePaste()
    {
        var viewsDir = Path.Combine(FindRepoRoot(), "src", "AiManager", "Views");
        var targets = new[]
        {
            (Path.Combine(viewsDir, "MainWindow.axaml"), "MessageInput"),
            (Path.Combine(viewsDir, "Modals", "EditAgentModalView.axaml"), "EditAgentDescriptionInput")
        };

        foreach (var (xamlPath, boxName) in targets)
        {
            var xaml = File.ReadAllText(xamlPath);
            var match = Regex.Match(xaml, $@"<TextBox[^>]*x:Name=""{boxName}""[^>]*/>", RegexOptions.Singleline);
            Assert.True(match.Success, $"Missing TextBox {boxName}");
            Assert.Contains("AcceptsReturn=\"True\"", match.Value, StringComparison.Ordinal);
            Assert.DoesNotContain("AcceptsReturn=\"False\"", match.Value, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void NonBackgroundSubagent_ToolResultClearsWorkingSummaryAndMarksDone()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var workingChanged = new List<bool>();
        agent.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AgentViewModel.HasWorkingSubagent))
            {
                workingChanged.Add(agent.HasWorkingSubagent);
            }
        };

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent(
            "t1",
            "toolu_sub_1",
            "Check tests",
            "Explore",
            null,
            1,
            false,
            DateTimeOffset.UtcNow));

        Assert.True(agent.HasWorkingSubagent);
        Assert.False(agent.Subagents[0].IsDone);

        agent.ApplyStreamEventForTesting(new ToolResultEvent("toolu_sub_1", false, "done", null));

        Assert.True(agent.Subagents[0].IsDone);
        Assert.False(agent.HasWorkingSubagent);
        Assert.Contains(false, workingChanged);
    }

    [Fact]
    public void ShellsBadgeAndClearCompleted_TrackDoneStateAndCleanUpFinishedTasks()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var now = DateTimeOffset.UtcNow;
        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("sh1", "tu1", "local_bash", "npm run dev", "npm run dev", null, now));
        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("sh2", "tu2", "local_bash", "npm test", "npm test", null, now));

        Assert.True(agent.HasRunningTasks);
        Assert.False(agent.HasCompletedBackgroundTasks);
        Assert.Equal("\u25d0 2 shells", agent.TasksBadgeText);

        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("sh1", "tu1", "completed", "ok", null));
        Assert.True(agent.HasRunningTasks);
        Assert.True(agent.HasCompletedBackgroundTasks);

        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("sh2", "tu2", "completed", "ok", null));
        Assert.False(agent.HasRunningTasks);
        Assert.True(agent.HasCompletedBackgroundTasks);
        Assert.Equal("\u2713 2 shells done", agent.TasksBadgeText);

        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("sh3", "tu3", "local_bash", "watch logs", "tail -f app.log", null, now));
        Assert.Equal(3, agent.BackgroundTasks.Count);

        var removed = agent.ClearCompletedBackgroundTasks();
        Assert.Equal(2, removed);
        var remaining = Assert.Single(agent.BackgroundTasks);
        Assert.Equal("sh3", remaining.TaskId);
        Assert.True(agent.HasRunningTasks);
        Assert.False(agent.HasCompletedBackgroundTasks);
    }

    [Fact]
    public async Task MainViewModel_DismissAndClearShellTasks_UpdateSelectionAndCloseModalWhenEmpty()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-shell-clean-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            store.SaveAgents([new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = workDir }]);

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, Path.Combine(root, "meta.json"), Path.Combine(root, "cache.json"));
            var vm = new MainViewModel(store, catalog);
            var agent = Assert.Single(vm.DoneAgents);

            var now = DateTimeOffset.UtcNow;
            agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("s1", "tu1", "local_bash", "first", "echo 1", null, now));
            agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("s2", "tu2", "local_bash", "second", "echo 2", null, now));
            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("s1", "tu1", "completed", "done", null));
            agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("s2", "tu2", "completed", "done", null));

            vm.OpenShellsModal(agent, agent.BackgroundTasks[0]);
            Assert.True(vm.IsShellsModalOpen);
            Assert.Equal(agent.BackgroundTasks[0], vm.SelectedShellTask);

            var firstTask = agent.BackgroundTasks[0];
            var secondTask = agent.BackgroundTasks[1];
            vm.DismissBackgroundTask(firstTask);
            Assert.True(vm.IsShellsModalOpen);
            Assert.Same(secondTask, vm.SelectedShellTask);

            vm.ClearCompletedShellTasks(agent);
            Assert.False(vm.IsShellsModalOpen);
            Assert.Empty(agent.BackgroundTasks);
            Assert.Null(vm.SelectedShellTask);

            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void ChatHeaderName_TruncatesAfterMaxLengthAndSetsTooltipOnlyWhenTooLong()
    {
        var shortName = "fix-auth-bug";
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = shortName, WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        Assert.Equal(shortName, agent.HeaderName);
        Assert.Null(agent.HeaderNameTooltip);

        var longName = "this-is-a-very-long-session-title-that-keeps-going-forever";
        agent.Name = longName;
        Assert.True(agent.HeaderName.Length <= AgentViewModel.HeaderNameMaxLength);
        Assert.EndsWith("...", agent.HeaderName, StringComparison.Ordinal);
        Assert.Equal(longName, agent.HeaderNameTooltip);

        var sub = new SubagentViewModel(agent, "tu1", "t1", longName, "Explore", 1);
        Assert.True(sub.HeaderName.Length <= AgentViewModel.HeaderNameMaxLength);
        Assert.EndsWith("...", sub.HeaderName, StringComparison.Ordinal);
        Assert.Equal(longName, sub.HeaderNameTooltip);

        agent.Name = "short";
        Assert.Equal("short", agent.HeaderName);
        Assert.Null(agent.HeaderNameTooltip);
    }

    [Fact]
    public void CompletedSubagentsAndShells_HideByDefaultAndRevealOnToggle()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var now = DateTimeOffset.UtcNow;
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("sub1", "tu_s1", "First sub", "Explore", null, 1, false, now));
        agent.ApplyStreamEventForTesting(new SubagentStartedEvent("sub2", "tu_s2", "Second sub", "Explore", null, 1, false, now));
        Assert.Equal(2, agent.VisibleSubagents.Count);
        Assert.True(agent.HasVisibleSubagents);

        agent.IsSubagentsExpanded = true;
        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("sub1", "tu_s1", "completed", "ok"));
        var onlyActive = Assert.Single(agent.VisibleSubagents);
        Assert.Equal("sub2", onlyActive.TaskId);
        Assert.True(agent.IsSubagentsExpanded);

        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("sub2", "tu_s2", "completed", "ok"));
        Assert.Empty(agent.VisibleSubagents);
        Assert.False(agent.HasVisibleSubagents);
        Assert.False(agent.IsSubagentsExpanded);
        Assert.Equal(2, agent.Subagents.Count);
        Assert.True(agent.HasCompletedSubagents);

        agent.ShowCompletedSubagents = true;
        Assert.Equal(2, agent.VisibleSubagents.Count);
        Assert.True(agent.HasVisibleSubagents);

        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("sh1", "tu_b1", "local_bash", "server", "npm dev", null, now));
        agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("sh2", "tu_b2", "local_bash", "build", "npm build", null, now));
        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("sh2", "tu_b2", "completed", "ok", null));

        var runningTask = Assert.Single(agent.VisibleBackgroundTasks);
        Assert.Equal("sh1", runningTask.TaskId);
        Assert.Equal("\u25d0 1 shell", agent.TasksBadgeText);

        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("sh1", "tu_b1", "completed", "ok", null));
        Assert.Empty(agent.VisibleBackgroundTasks);
        Assert.False(agent.HasRunningTasks);
        Assert.True(agent.HasCompletedBackgroundTasks);

        agent.ShowCompletedTasks = true;
        Assert.Equal(2, agent.VisibleBackgroundTasks.Count);
    }

    [Fact]
    public async Task ConfirmDeleteAgentAsync_CleansUpSubagentsShellTempFilesAndDiskCompanionDir()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-del-clean-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var projectsDir = Path.Combine(claudeRoot, "projects");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(workDir);
        var projectDir = Path.Combine(projectsDir, PlatformPaths.EncodeClaudeProjectPath(workDir));
        var companionSubDir = Path.Combine(projectDir, "sess-del", "subagents");
        Directory.CreateDirectory(companionSubDir);

        var shellTempFile = Path.Combine(Path.GetTempPath(), $"ai-mgr-shell-out-{Guid.NewGuid():N}.txt");
        File.WriteAllText(shellTempFile, "shell output");

        try
        {
            var sessionPath = Path.Combine(projectDir, "sess-del.jsonl");
            File.WriteAllText(sessionPath, """{"type":"user","uuid":"u1","message":{"role":"user","content":"hi"}}""" + "\n");
            File.WriteAllText(Path.Combine(companionSubDir, "agent-sub1.jsonl"), """{"type":"user","uuid":"su1","message":{"role":"user","content":"sub"}}""" + "\n");

            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            store.SaveAgents([new AgentRecord { Id = "a1", Name = "parent", WorkingDirectory = workDir, SessionId = "sess-del", Status = AgentStatus.Done }]);

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, Path.Combine(root, "meta.json"), Path.Combine(root, "cache.json"));
            var vm = new MainViewModel(store, catalog);
            var agent = Assert.Single(vm.DoneAgents);

            var now = DateTimeOffset.UtcNow;
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("sub1", "tu_s1", "Child", "Explore", null, 1, false, now));
            agent.ApplyStreamEventForTesting(new BackgroundTaskStartedEvent("sh1", "tu_b1", "local_bash", "bg", "echo hi", shellTempFile, now));

            vm.RequestDeleteAgent(agent);
            await vm.ConfirmDeleteAgentAsync();

            Assert.Empty(agent.Subagents);
            Assert.Empty(agent.BackgroundTasks);
            Assert.False(File.Exists(sessionPath));
            Assert.False(Directory.Exists(Path.Combine(projectDir, "sess-del")));
            Assert.False(File.Exists(shellTempFile));

            await vm.ShutdownAllAsync();
        }
        finally
        {
            if (File.Exists(shellTempFile))
            {
                File.Delete(shellTempFile);
            }

            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }
}
