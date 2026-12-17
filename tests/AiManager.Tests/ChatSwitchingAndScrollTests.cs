using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class ChatSwitchingAndScrollTests
{
    [Fact]
    public void ConversationScrollState_DefaultsCapturesPinsAndResetsCorrectly()
    {
        var state = new ConversationScrollState();

        Assert.False(state.HasSavedPosition);
        Assert.True(state.IsPinnedToBottom);
        Assert.Equal(2000, state.ResolveRestoreOffset(2000));

        state.Capture(640, 2000, 0);
        Assert.True(state.HasSavedPosition);
        Assert.False(state.IsPinnedToBottom);
        Assert.Equal(640, state.OffsetY);
        Assert.Equal(640, state.ResolveRestoreOffset(2000));
        Assert.Equal(640, state.ResolveRestoreOffset(3500));
        Assert.Equal(400, state.ResolveRestoreOffset(400));

        state.Capture(1975, 2000, 0);
        Assert.True(state.IsPinnedToBottom);
        Assert.Equal(2600, state.ResolveRestoreOffset(2600));

        state.Capture(1975, 2000, 300);
        Assert.False(state.IsPinnedToBottom);
        Assert.Equal(300, state.BottomSpacerHeight);
        Assert.Equal(1975, state.ResolveRestoreOffset(2600));

        state.PinToBottom();
        Assert.True(state.HasSavedPosition);
        Assert.True(state.IsPinnedToBottom);
        Assert.Equal(0, state.BottomSpacerHeight);
        Assert.Equal(2600, state.ResolveRestoreOffset(2600));

        state.Reset();
        Assert.False(state.HasSavedPosition);
        Assert.True(state.IsPinnedToBottom);
        Assert.Equal(0, state.OffsetY);
        Assert.Equal(0, state.BottomSpacerHeight);
        Assert.Equal(2600, state.ResolveRestoreOffset(2600));
    }

    [Fact]
    public async Task SwitchingAgentsAndSubagents_PreservesScrollStateAndDoesNotForceScrollToBottom()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-scroll-{Guid.NewGuid():N}");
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
            vm.NewAgentName = "chat-one";
            await vm.CreateAgentAsync();

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "chat-two";
            await vm.CreateAgentAsync();

            var agentTwo = vm.DoneAgents[0];
            var agentOne = vm.DoneAgents[1];

            var forcedScrollCount = 0;
            vm.ScrollToBottomRequested += force =>
            {
                if (force)
                {
                    forcedScrollCount++;
                }
            };

            vm.SelectAgent(agentOne);
            agentOne.ScrollState.Capture(520, 2000, 0);

            vm.SelectAgent(agentTwo);
            agentTwo.ScrollState.Capture(1980, 2000, 0);

            vm.SelectAgent(agentOne);
            Assert.Equal(0, forcedScrollCount);
            Assert.False(agentOne.ScrollState.IsPinnedToBottom);
            Assert.Equal(520, agentOne.ScrollState.ResolveRestoreOffset(2400));
            Assert.True(agentTwo.ScrollState.IsPinnedToBottom);
            Assert.Equal(2400, agentTwo.ScrollState.ResolveRestoreOffset(2400));

            agentOne.ApplyStreamEventForTesting(new SubagentStartedEvent(
                "task-s1",
                "toolu-s1",
                "Explore",
                "Explore",
                "Check files",
                1,
                false,
                DateTimeOffset.UtcNow));
            var sub = Assert.Single(agentOne.Subagents);

            vm.SelectSubagent(sub);
            sub.ScrollState.Capture(310, 1500, 0);

            vm.ReturnToParentAgent();
            Assert.Equal(0, forcedScrollCount);
            Assert.Same(agentOne, vm.SelectedAgent);
            Assert.Null(vm.SelectedSubagent);
            Assert.Equal(520, agentOne.ScrollState.ResolveRestoreOffset(2000));
            Assert.Equal(310, sub.ScrollState.ResolveRestoreOffset(1500));

            vm.SelectSubagent(sub);
            Assert.Same(sub, vm.SelectedSubagent);
            Assert.Equal(310, sub.ScrollState.ResolveRestoreOffset(1500));

            vm.SelectAgent(agentTwo);
            Assert.Equal(0, forcedScrollCount);
            Assert.Same(agentTwo, vm.SelectedAgent);
            Assert.Null(vm.SelectedSubagent);

            vm.SelectAdjacentAgent(1);
            Assert.Same(agentOne, vm.SelectedAgent);

            vm.SelectAdjacentAgent(1);
            Assert.Same(agentOne, vm.SelectedAgent);

            vm.SelectAdjacentAgent(-1);
            Assert.Same(agentTwo, vm.SelectedAgent);

            vm.SelectAdjacentAgent(-1);
            Assert.Same(agentTwo, vm.SelectedAgent);

            await agentOne.SendMessageAsync("/clear", "claude");
            Assert.False(agentOne.ScrollState.HasSavedPosition);
            Assert.True(agentOne.ScrollState.IsPinnedToBottom);
            Assert.Equal(2000, agentOne.ScrollState.ResolveRestoreOffset(2000));

            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task SwitchingAgentsAcrossDirectories_CachesProjectSkills()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-skillcache-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var dirAlpha = Path.Combine(root, "alpha");
        var dirBeta = Path.Combine(root, "beta");

        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(Path.Combine(dirAlpha, ".claude", "commands"));
        Directory.CreateDirectory(Path.Combine(dirBeta, ".claude", "commands"));

        var alphaCmdPath = Path.Combine(dirAlpha, ".claude", "commands", "deploy-alpha.md");
        var betaCmdPath = Path.Combine(dirBeta, ".claude", "commands", "deploy-beta.md");
        File.WriteAllText(alphaCmdPath, "---\ndescription: Alpha deploy\n---\n");
        File.WriteAllText(betaCmdPath, "---\ndescription: Beta deploy\n---\n");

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
            vm.NewAgentFolder = dirAlpha;
            vm.NewAgentName = "alpha-agent";
            await vm.CreateAgentAsync();

            vm.OpenNewAgent();
            vm.NewAgentFolder = dirBeta;
            vm.NewAgentName = "beta-agent";
            await vm.CreateAgentAsync();

            var betaAgent = vm.DoneAgents[0];
            var alphaAgent = vm.DoneAgents[1];

            vm.SelectAgent(alphaAgent);
            vm.InputText = "/deploy";
            Assert.Contains(vm.FilteredSlashCommands, c => c.Name == "deploy-alpha");
            Assert.DoesNotContain(vm.FilteredSlashCommands, c => c.Name == "deploy-beta");

            File.Delete(alphaCmdPath);

            vm.SelectAgent(betaAgent);
            vm.InputText = "/deploy";
            Assert.Contains(vm.FilteredSlashCommands, c => c.Name == "deploy-beta");
            Assert.DoesNotContain(vm.FilteredSlashCommands, c => c.Name == "deploy-alpha");

            vm.SelectAgent(alphaAgent);
            vm.InputText = "/deploy";
            Assert.Contains(vm.FilteredSlashCommands, c => c.Name == "deploy-alpha");
            Assert.DoesNotContain(vm.FilteredSlashCommands, c => c.Name == "deploy-beta");

            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void UserMessageNavigation_StepsBetweenSentMessagesAndScrollsToBottomFromLast()
    {
        double[] targets = [0, 420, 900];

        var fromBottomUp = ConversationScrollState.ResolveUserMessageNavigation(
            3, -1, null, targets, scrollOffsetY: 1300, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(2, false), fromBottomUp);

        var stepUp1 = ConversationScrollState.ResolveUserMessageNavigation(
            3, -1, 2, targets, scrollOffsetY: 900, bottomScrollY: 1300, spacerHeight: 300);
        Assert.Equal(new UserMessageNavTarget(1, false), stepUp1);

        var stepUp2 = ConversationScrollState.ResolveUserMessageNavigation(
            3, -1, 1, targets, scrollOffsetY: 420, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(0, false), stepUp2);

        var clampTop = ConversationScrollState.ResolveUserMessageNavigation(
            3, -1, 0, targets, scrollOffsetY: 0, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(0, false), clampTop);

        var stepDown1 = ConversationScrollState.ResolveUserMessageNavigation(
            3, 1, 0, targets, scrollOffsetY: 0, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(1, false), stepDown1);

        var stepDown2 = ConversationScrollState.ResolveUserMessageNavigation(
            3, 1, 1, targets, scrollOffsetY: 420, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(2, false), stepDown2);

        var downFromLastToBottom = ConversationScrollState.ResolveUserMessageNavigation(
            3, 1, 2, targets, scrollOffsetY: 900, bottomScrollY: 1300, spacerHeight: 300);
        Assert.Equal(new UserMessageNavTarget(null, true), downFromLastToBottom);

        var alreadyAlignedAtTopOfLast = ConversationScrollState.ResolveUserMessageNavigation(
            3, -1, null, [0, 420, 990], scrollOffsetY: 990, bottomScrollY: 990, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(1, false), alreadyAlignedAtTopOfLast);

        var midResponseUp = ConversationScrollState.ResolveUserMessageNavigation(
            3, -1, null, targets, scrollOffsetY: 650, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(1, false), midResponseUp);

        var midResponseDown = ConversationScrollState.ResolveUserMessageNavigation(
            3, 1, null, targets, scrollOffsetY: 650, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(2, false), midResponseDown);

        var belowLastDown = ConversationScrollState.ResolveUserMessageNavigation(
            3, 1, null, targets, scrollOffsetY: 960, bottomScrollY: 1300, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(null, true), belowLastDown);

        var emptyUp = ConversationScrollState.ResolveUserMessageNavigation(
            0, -1, null, [], scrollOffsetY: 0, bottomScrollY: 0, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(null, false), emptyUp);

        var emptyDown = ConversationScrollState.ResolveUserMessageNavigation(
            0, 1, null, [], scrollOffsetY: 0, bottomScrollY: 0, spacerHeight: 0);
        Assert.Equal(new UserMessageNavTarget(null, true), emptyDown);

        var state = new ConversationScrollState { NavMessageIndex = 2 };
        state.PinToBottom();
        Assert.Null(state.NavMessageIndex);
        state.NavMessageIndex = 1;
        state.Reset();
        Assert.Null(state.NavMessageIndex);
    }

    [Fact]
    public void ConversationScrollState_AutoScrollsOnGrowthUntilUserScrollsUpAndPreservesOnSwitch()
    {
        var state = new ConversationScrollState();
        Assert.True(state.IsPinnedToBottom);

        Assert.True(state.ApplyScrollDelta(
            offsetDeltaY: 0,
            extentDeltaY: 400,
            offsetY: 1600,
            maxScrollY: 2000,
            bottomSpacerHeight: 0));
        Assert.True(state.IsPinnedToBottom);

        Assert.False(state.ApplyScrollDelta(
            offsetDeltaY: -15,
            extentDeltaY: 0,
            offsetY: 1985,
            maxScrollY: 2000,
            bottomSpacerHeight: 0));
        Assert.False(state.IsPinnedToBottom);
        Assert.Equal(1985, state.OffsetY);

        Assert.False(state.ApplyScrollDelta(
            offsetDeltaY: 0,
            extentDeltaY: 300,
            offsetY: 1985,
            maxScrollY: 2300,
            bottomSpacerHeight: 0));
        Assert.False(state.IsPinnedToBottom);
        Assert.Equal(1985, state.OffsetY);

        state.CaptureForSlotDeactivation(1985, 2500, 0);
        Assert.False(state.IsPinnedToBottom);
        Assert.Equal(1985, state.OffsetY);
        Assert.Equal(1985, state.ResolveRestoreOffset(2500));

        Assert.False(state.ApplyScrollDelta(
            offsetDeltaY: 500,
            extentDeltaY: 0,
            offsetY: 2485,
            maxScrollY: 2500,
            bottomSpacerHeight: 0));
        Assert.True(state.IsPinnedToBottom);

        Assert.False(state.ApplyScrollDelta(
            offsetDeltaY: -100,
            extentDeltaY: -100,
            offsetY: 2400,
            maxScrollY: 2400,
            bottomSpacerHeight: 0));
        Assert.True(state.IsPinnedToBottom);

        state.PinToBottom();
        state.CaptureForSlotDeactivation(1800, 2600, 0);
        Assert.True(state.IsPinnedToBottom);
        Assert.Equal(2600, state.ResolveRestoreOffset(2600));
    }
}
