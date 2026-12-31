using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class NotificationServiceTests
{
    private sealed class FakeNotificationService : INotificationService
    {
        public List<(string AgentId, string AgentName, AgentNotificationKind Kind, string? Detail, bool IsWindowActive, bool IsSelectedAgent)> Calls { get; } = [];
        public int TestCalls { get; private set; }

        public void NotifyAgent(
            string agentId,
            string agentName,
            AgentNotificationKind kind,
            string? detail,
            bool isWindowActive,
            bool isSelectedAgent,
            NotificationPreferences prefs)
        {
            if (!DesktopNotificationService.ShouldNotify(kind, isWindowActive, isSelectedAgent, prefs))
            {
                return;
            }

            Calls.Add((agentId, agentName, kind, detail, isWindowActive, isSelectedAgent));
        }

        public void SendTestNotification(NotificationPreferences prefs) => TestCalls++;
    }

    [Fact]
    public void ShouldNotify_RespectsPreferencesAndFocus()
    {
        var defaults = new NotificationPreferences();
        Assert.False(DesktopNotificationService.ShouldNotify(AgentNotificationKind.Done, true, true, defaults));
        Assert.False(DesktopNotificationService.ShouldNotify(AgentNotificationKind.Done, true, false, defaults));
        Assert.False(DesktopNotificationService.ShouldNotify(AgentNotificationKind.NeedsYou, true, false, defaults));
        Assert.True(DesktopNotificationService.ShouldNotify(AgentNotificationKind.Done, false, true, defaults));
        Assert.True(DesktopNotificationService.ShouldNotify(AgentNotificationKind.NeedsYou, false, false, defaults));

        var alwaysNotify = new NotificationPreferences(NotifyOnlyWhenUnfocused: false);
        Assert.True(DesktopNotificationService.ShouldNotify(AgentNotificationKind.Done, true, true, alwaysNotify));
        Assert.True(DesktopNotificationService.ShouldNotify(AgentNotificationKind.Done, true, false, alwaysNotify));

        var noDone = new NotificationPreferences(NotifyOnAgentDone: false);
        Assert.False(DesktopNotificationService.ShouldNotify(AgentNotificationKind.Done, false, false, noDone));
        Assert.True(DesktopNotificationService.ShouldNotify(AgentNotificationKind.NeedsYou, false, false, noDone));

        var noNeedsYou = new NotificationPreferences(NotifyOnAgentNeedsYou: false);
        Assert.False(DesktopNotificationService.ShouldNotify(AgentNotificationKind.NeedsYou, false, false, noNeedsYou));
        Assert.False(DesktopNotificationService.ShouldNotify(AgentNotificationKind.Error, false, false, noNeedsYou));
    }

    [Fact]
    public void NotifyAgent_SuppressesWhenLiveForegroundCheckIsTrueEvenIfCachedFlagIsFalse()
    {
        var dispatches = 0;
        var foreground = true;
        var service = new DesktopNotificationService(
            isAppForeground: () => foreground,
            dispatchOverride: (_, _, _, _, _) => dispatches++);

        var defaults = new NotificationPreferences();
        service.NotifyAgent("a1", "Worker", AgentNotificationKind.Done, "ready", isWindowActive: false, isSelectedAgent: true, defaults);
        Assert.Equal(0, dispatches);

        service.NotifyAgent("a2", "Other", AgentNotificationKind.NeedsYou, "approval", isWindowActive: false, isSelectedAgent: false, defaults);
        Assert.Equal(0, dispatches);

        foreground = false;
        service.NotifyAgent("a1", "Worker", AgentNotificationKind.Done, "ready", isWindowActive: false, isSelectedAgent: true, defaults);
        Assert.Equal(1, dispatches);
    }

    [Fact]
    public void BuildMessage_FormatsAndTruncatesCleanly()
    {
        var (doneTitle, doneBody) = DesktopNotificationService.BuildMessage("Builder", AgentNotificationKind.Done, null);
        Assert.Equal("Builder finished", doneTitle);
        Assert.Equal("Response is ready.", doneBody);

        var (needsTitle, needsBody) = DesktopNotificationService.BuildMessage("Helper", AgentNotificationKind.NeedsYou, new string('x', 240));
        Assert.Equal("Helper needs you", needsTitle);
        Assert.Equal(180, needsBody.Length);
        Assert.EndsWith("...", needsBody);
    }

    [Fact]
    public void AgentViewModel_RaisesNotificationsForLiveCompletionAndPermission()
    {
        var record = new AgentRecord { Name = "Worker", WorkingDirectory = Environment.CurrentDirectory };
        var agent = new AgentViewModel(record, _ => { }, _ => { }, dispatch: a => a());
        var events = new List<(AgentNotificationKind Kind, string? Detail)>();
        agent.NotificationRequested += (_, kind, detail) => events.Add((kind, detail));

        agent.Status = AgentStatus.Working;
        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", null, null, DateTimeOffset.UtcNow));
        Assert.Single(events);
        Assert.Equal(AgentNotificationKind.Done, events[0].Kind);

        agent.ApplyStreamEventForTesting(new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = "req_1",
            ToolName = "Bash",
            PromptText = "ls -la",
            Timestamp = DateTimeOffset.UtcNow
        }));
        Assert.Equal(2, events.Count);
        Assert.Equal(AgentNotificationKind.NeedsYou, events[1].Kind);
        Assert.Contains("Bash", events[1].Detail);
    }

    [Fact]
    public void MainViewModel_PersistsNotificationSettingsAndSendsTest()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-notif-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(tempDir);
            var fake = new FakeNotificationService();
            var vm = new MainViewModel(store, notificationService: fake);

            vm.OpenSettings();
            vm.SelectSettingsSection("general");
            vm.SetSettingsNotifyOnAgentDone("false");
            vm.SetSettingsNotifySoundEnabled("false");
            vm.SetSettingsNotifyOnlyWhenUnfocused("false");
            vm.SendTestNotification();
            vm.SaveSettings();

            Assert.Equal(1, fake.TestCalls);
            var saved = store.LoadConfig();
            Assert.False(saved.NotifyOnAgentDone);
            Assert.True(saved.NotifyOnAgentNeedsYou);
            Assert.False(saved.NotifySoundEnabled);
            Assert.False(saved.NotifyOnlyWhenUnfocused);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
