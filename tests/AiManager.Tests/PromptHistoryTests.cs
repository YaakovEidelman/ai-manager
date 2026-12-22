using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class PromptHistoryTests
{
    private static async Task WithTestViewModelAsync(Func<MainViewModel, AgentViewModel, Task> test)
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-history-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            var agent = new AgentViewModel(new AgentRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = "Test Agent",
                WorkingDirectory = root
            }, _ => { }, _ => { }, a => a());
            vm.UngroupedAgents.Add(agent);
            vm.SelectAgent(agent);

            try
            {
                await test(vm, agent);
            }
            finally
            {
                await vm.ShutdownAllAsync();
            }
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
    public async Task RecallPreviousPrompt_FromEmptyBox_StepsThroughHistoryAndClampsAtOldest()
    {
        await WithTestViewModelAsync((vm, agent) =>
        {
            agent.RecordSentPrompt("first");
            agent.RecordSentPrompt("second");
            agent.RecordSentPrompt("third");

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("third", vm.InputText);
            Assert.True(vm.IsPromptHistoryBrowsing);
            Assert.True(vm.IsPromptHistoryMode);
            Assert.Equal(1, vm.PromptHistoryPosition);
            Assert.Equal(3, vm.PromptHistoryTotal);
            Assert.Equal("history 1/3", vm.InputModeBadgeText);

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("second", vm.InputText);
            Assert.Equal(2, vm.PromptHistoryPosition);

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("first", vm.InputText);
            Assert.Equal(3, vm.PromptHistoryPosition);

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("first", vm.InputText);
            Assert.Equal(3, vm.PromptHistoryPosition);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RecallNextPrompt_PastNewest_RestoresEmptyInputAndExitsBrowsing()
    {
        await WithTestViewModelAsync((vm, agent) =>
        {
            agent.RecordSentPrompt("older");
            agent.RecordSentPrompt("latest");

            Assert.False(vm.RecallNextPrompt());

            Assert.True(vm.RecallPreviousPrompt());
            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("older", vm.InputText);

            Assert.True(vm.RecallNextPrompt());
            Assert.Equal("latest", vm.InputText);
            Assert.True(vm.IsPromptHistoryBrowsing);
            Assert.Equal(1, vm.PromptHistoryPosition);

            Assert.True(vm.RecallNextPrompt());
            Assert.Equal(string.Empty, vm.InputText);
            Assert.False(vm.IsPromptHistoryBrowsing);
            Assert.Equal(0, vm.PromptHistoryPosition);
            Assert.Equal(string.Empty, agent.DraftInput);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task CancelPromptHistoryBrowsing_ClearsRecalledTextWithoutPollutingDraft()
    {
        await WithTestViewModelAsync((vm, agent) =>
        {
            agent.RecordSentPrompt("previous prompt");

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("previous prompt", vm.InputText);
            Assert.Equal(string.Empty, agent.DraftInput);

            Assert.True(vm.CancelPromptHistoryBrowsing());
            Assert.Equal(string.Empty, vm.InputText);
            Assert.Equal(string.Empty, agent.DraftInput);
            Assert.False(vm.IsPromptHistoryBrowsing);
            Assert.False(vm.CancelPromptHistoryBrowsing());

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task EditingRecalledPrompt_ExitsHistoryModeAndSavesDraft()
    {
        await WithTestViewModelAsync((vm, agent) =>
        {
            agent.RecordSentPrompt("hello world");

            Assert.True(vm.RecallPreviousPrompt());
            Assert.True(vm.IsPromptHistoryBrowsing);

            vm.InputText = "hello world edited";

            Assert.False(vm.IsPromptHistoryBrowsing);
            Assert.Equal("hello world edited", agent.DraftInput);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RecallPreviousPrompt_WhenBoxHasTypedText_DoesNothing()
    {
        await WithTestViewModelAsync((vm, agent) =>
        {
            agent.RecordSentPrompt("saved prompt");
            vm.InputText = "draft in progress";

            Assert.False(vm.RecallPreviousPrompt());
            Assert.Equal("draft in progress", vm.InputText);
            Assert.False(vm.IsPromptHistoryBrowsing);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task RecallPreviousPrompt_WithSlashOrMention_DoesNotOpenAutocompletePopups()
    {
        await WithTestViewModelAsync((vm, agent) =>
        {
            agent.RecordSentPrompt("check @README.md");
            agent.RecordSentPrompt("/compact");

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("/compact", vm.InputText);
            Assert.True(vm.IsPromptHistoryBrowsing);
            Assert.True(vm.IsSlashInputMode);
            Assert.False(vm.IsPromptHistoryMode);
            Assert.False(vm.IsSlashPopupOpen);
            Assert.False(vm.IsMentionPopupOpen);
            Assert.Contains("history 1/2", vm.InputModeActionHint);

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("check @README.md", vm.InputText);
            Assert.False(vm.IsSlashPopupOpen);
            Assert.False(vm.IsMentionPopupOpen);
            Assert.True(vm.IsPromptHistoryMode);

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task PromptHistory_SeedsFromLoadedItemsAndSkipsSystemNoticesAndConsecutiveDuplicates()
    {
        await WithTestViewModelAsync((_, agent) =>
        {
            agent.Items.Add(new UserMessageItem { Text = "notice", IsSystemNotice = true });
            agent.Items.Add(new UserMessageItem { Text = "first" });
            agent.Items.Add(new UserMessageItem { Text = "first" });
            agent.Items.Add(new LocalShellCommandItem { Command = "git status" });
            agent.Items.Add(new UserMessageItem { Text = "second" });
            agent.Items.Add(new UserMessageItem { Text = "ignored notice", IsSystemNotice = true });

            var history = agent.GetPromptHistory();

            Assert.Equal(["first", "!git status", "second"], history);

            agent.RecordSentPrompt("second");
            agent.RecordSentPrompt("third");

            Assert.Equal(["first", "!git status", "second", "third"], agent.GetPromptHistory());

            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task SwitchingAgents_ExitsPromptHistoryBrowsingWithoutOverwritingPreviousDraft()
    {
        await WithTestViewModelAsync((vm, agent) =>
        {
            agent.RecordSentPrompt("agent one prompt");
            var secondAgent = new AgentViewModel(new AgentRecord
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = "Second Agent",
                WorkingDirectory = agent.WorkingDirectory,
                DraftInput = "second draft"
            }, _ => { }, _ => { }, a => a());
            vm.UngroupedAgents.Add(secondAgent);

            Assert.True(vm.RecallPreviousPrompt());
            Assert.Equal("agent one prompt", vm.InputText);
            Assert.Equal(string.Empty, agent.DraftInput);

            vm.SelectAgent(secondAgent);

            Assert.False(vm.IsPromptHistoryBrowsing);
            Assert.Equal("second draft", vm.InputText);
            Assert.Equal(string.Empty, agent.DraftInput);

            return Task.CompletedTask;
        });
    }
}
