using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class ChatSearchAndGroupDeleteTests
{
    [Fact]
    public void SearchOpenAgents_FindsMessagesToolsShellNotesSubagentsAndMultiWord()
    {
        var record1 = new AgentRecord
        {
            Id = "a1",
            Name = "Backend API",
            Description = "Billing service",
            WorkingDirectory = @"C:\repos\billing",
            Notes = "Remember webhook secret rotation"
        };
        var agent1 = new AgentViewModel(record1, _ => { }, _ => { }, a => a());
        agent1.Items.Add(new UserMessageItem { Text = "Fix invoice pagination bug" });
        agent1.Items.Add(new AssistantMessageItem { Markdown = "Updated `InvoiceController.cs` to validate cursor tokens." });

        var toolGroup = new ToolActivityGroupItem();
        toolGroup.AddOrUpdateEntry(new ToolCallEntry
        {
            ToolUseId = "t1",
            ToolName = "Edit",
            Category = ToolCategory.Edit,
            Target = "InvoiceController.cs",
            FilePath = @"C:\repos\billing\InvoiceController.cs",
            ResultPreview = "Applied offset fix cleanly"
        });
        agent1.Items.Add(toolGroup);
        agent1.Items.Add(new LocalShellCommandItem
        {
            Command = "dotnet test",
            Output = "Passed 42 tests in Billing.Tests",
            IsRunning = false,
            ExitCode = 0
        });

        var sub = new SubagentViewModel(agent1, "sub-tu-1", "task-1", "DB Inspector", "Explore", 1);
        sub.Items.Add(new AssistantMessageItem { Markdown = "Found missing index on ledger_entries" });
        agent1.Subagents.Add(sub);

        var record2 = new AgentRecord
        {
            Id = "a2",
            Name = "Frontend UI",
            WorkingDirectory = @"C:\repos\web"
        };
        var agent2 = new AgentViewModel(record2, _ => { }, _ => { }, a => a());
        agent2.Items.Add(new UserMessageItem { Text = "Check dark theme contrast" });

        var allAgents = new[] { agent1, agent2 };

        var multiWord = ChatSearchService.SearchOpenAgents(allAgents, "cursor validate");
        var assistantMatch = Assert.Single(multiWord);
        Assert.Equal("claude", assistantMatch.SourceLabel);
        Assert.True(assistantMatch.CanRenderMarkdown);
        Assert.Same(agent1, assistantMatch.Agent);

        var noteMatches = ChatSearchService.SearchOpenAgents(allAgents, "webhook rotation");
        var noteMatch = Assert.Single(noteMatches);
        Assert.Equal("notes", noteMatch.SourceLabel);

        var shellMatches = ChatSearchService.SearchOpenAgents(allAgents, "Billing.Tests");
        Assert.Contains(shellMatches, m => m.SourceLabel == "shell");

        var subMatches = ChatSearchService.SearchOpenAgents(allAgents, "ledger_entries");
        var subMatch = Assert.Single(subMatches);
        Assert.Same(sub, subMatch.Subagent);
        Assert.Equal("DB Inspector", subMatch.SubagentName);

        var restricted = ChatSearchService.SearchOpenAgents(allAgents, "contrast", restrictToAgent: agent1);
        Assert.Empty(restricted);
    }

    [Fact]
    public async Task SearchHistorySessionsAsync_ScansTranscriptsAndSkipsOpenSessions()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-hist-search-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);

        try
        {
            var openPath = Path.Combine(root, "open-1.jsonl");
            var closedPath = Path.Combine(root, "closed-2.jsonl");
            File.WriteAllText(
                openPath,
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Deploy telemetry pipeline\"}]}}\n");
            File.WriteAllText(
                closedPath,
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Migrated telemetry metrics to OTLP\"}]}}\n");

            var sessions = new List<DiscoveredSession>
            {
                new()
                {
                    SessionId = "sess-open",
                    FilePath = openPath,
                    ProjectFolderName = "proj",
                    WorkingDirectory = @"C:\repos\proj",
                    CustomTitle = "Open Telemetry",
                    ModifiedAtUtc = DateTimeOffset.UtcNow
                },
                new()
                {
                    SessionId = "sess-closed",
                    FilePath = closedPath,
                    ProjectFolderName = "proj",
                    WorkingDirectory = @"C:\repos\proj",
                    CustomTitle = "OTLP Migration",
                    ModifiedAtUtc = DateTimeOffset.UtcNow.AddHours(-2)
                }
            };

            var excluded = new HashSet<string>(StringComparer.Ordinal) { "sess-open" };
            var results = await ChatSearchService.SearchHistorySessionsAsync(
                sessions,
                excluded,
                "telemetry OTLP",
                maxResults: 50,
                CancellationToken.None);

            var hit = Assert.Single(results);
            Assert.Equal("OTLP Migration", hit.ChatTitle);
            Assert.Equal("history", hit.SourceLabel);
            Assert.True(hit.IsHistoryResult);
            Assert.Contains("telemetry", hit.FullText, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DeleteGroup_AllowsDeletingGroupOnlyOrGroupAndAllChats()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-delgrp-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var workDir = Path.Combine(root, "work");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);
        Directory.CreateDirectory(workDir);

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

            var a1 = new AgentViewModel(new AgentRecord { Id = "1", Name = "One", WorkingDirectory = workDir, GroupName = "Work" }, _ => { }, _ => { }, a => a());
            var a2 = new AgentViewModel(new AgentRecord { Id = "2", Name = "Two", WorkingDirectory = workDir, GroupName = "Work" }, _ => { }, _ => { }, a => a());
            var b1 = new AgentViewModel(new AgentRecord { Id = "3", Name = "KeepMe", WorkingDirectory = workDir, GroupName = "Keep" }, _ => { }, _ => { }, a => a());

            var addField = typeof(MainViewModel).GetField("_allAgents", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var list = (List<AgentViewModel>)addField!.GetValue(vm)!;
            list.AddRange([a1, a2, b1]);

            vm.MoveAgentToGroup(a1, "Work");
            vm.MoveAgentToGroup(a2, "Work");
            vm.MoveAgentToGroup(b1, "Keep");

            vm.RequestDeleteGroup("Work");
            Assert.True(vm.IsDeleteGroupConfirmOpen);
            Assert.Equal(2, vm.PendingDeleteGroupChatCount);
            Assert.True(vm.PendingDeleteGroupHasChats);

            vm.ConfirmDeleteGroupOnly();
            Assert.False(vm.IsDeleteGroupConfirmOpen);
            Assert.DoesNotContain(vm.CustomGroups, g => g.Name == "Work");
            Assert.Null(a1.Record.GroupName);
            Assert.Null(a2.Record.GroupName);
            Assert.Equal(3, list.Count);

            vm.MoveAgentToGroup(a1, "TempGroup");
            vm.MoveAgentToGroup(a2, "TempGroup");

            vm.RequestDeleteGroup("TempGroup");
            Assert.True(vm.IsDeleteGroupConfirmOpen);
            Assert.Equal(2, vm.PendingDeleteGroupChatCount);

            await vm.ConfirmDeleteGroupAndChatsAsync();
            Assert.False(vm.IsDeleteGroupConfirmOpen);
            Assert.DoesNotContain(vm.CustomGroups, g => g.Name == "TempGroup");
            Assert.Single(list);
            Assert.Same(b1, list[0]);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SearchModal_JumpsToMatchedAgentAndItemAndHidesArtifactsWebView()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-vm-search-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var workDir = Path.Combine(root, "work");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);
        Directory.CreateDirectory(workDir);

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
            var targetAgent = new AgentViewModel(new AgentRecord { Id = "a1", Name = "Alpha", WorkingDirectory = workDir }, _ => { }, _ => { }, a => a());
            var targetMessage = new AssistantMessageItem { Markdown = "UniqueMarker777 in assistant" };
            targetAgent.Items.Add(targetMessage);
            var otherAgent = new AgentViewModel(new AgentRecord { Id = "a2", Name = "Beta", WorkingDirectory = workDir }, _ => { }, _ => { }, a => a());

            var allField = typeof(MainViewModel).GetField("_allAgents", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            var list = (List<AgentViewModel>)allField!.GetValue(vm)!;
            list.AddRange([targetAgent, otherAgent]);
            vm.SelectAgent(otherAgent);

            vm.OpenArtifactsModal(otherAgent, initialTab: "team");
            Assert.True(vm.IsArtifactsWebViewAllowed);

            vm.OpenSearchModal();
            Assert.True(vm.IsSearchModalOpen);
            Assert.False(vm.IsArtifactsWebViewAllowed);

            ConversationItem? scrolledItem = null;
            bool scrolledIsSub = true;
            vm.ScrollToConversationItemRequested += (item, isSub) =>
            {
                scrolledItem = item;
                scrolledIsSub = isSub;
            };

            vm.SearchQuery = "UniqueMarker777";
            await Task.Delay(50);

            Assert.Single(vm.SearchResults);
            Assert.NotNull(vm.SelectedSearchResult);

            await vm.JumpToSelectedSearchResultAsync();

            Assert.False(vm.IsSearchModalOpen);
            Assert.False(vm.IsArtifactsModalOpen);
            Assert.Same(targetAgent, vm.SelectedAgent);
            Assert.Same(targetMessage, scrolledItem);
            Assert.False(scrolledIsSub);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
