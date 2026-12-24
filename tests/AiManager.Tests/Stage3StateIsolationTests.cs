using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class Stage3StateIsolationTests
{
    [Fact]
    public void RawJsonBuffer_SkipsStreamEventsCapsEntriesAndLoadsTail()
    {
        var buffer = new RawJsonBuffer();
        var addedCount = 0;
        buffer.EntryAdded += _ => addedCount++;

        Assert.Null(buffer.AppendLine("""{"type":"stream_event","event":{"type":"content_block_delta"}}"""));
        Assert.False(buffer.HasEntries);

        for (var i = 0; i < RawJsonBuffer.MaxEntries + 15; i++)
        {
            buffer.AppendLine($$$"""{"type":"assistant","message":{"content":[{"type":"text","text":"m{{{i}}}"}]}}""");
        }

        Assert.Equal(RawJsonBuffer.MaxEntries, buffer.Entries.Count);
        Assert.Equal(RawJsonBuffer.MaxRailItems, buffer.RailItems.Count);
        Assert.Equal(RawJsonBuffer.MaxEntries + 15, addedCount);
        Assert.True(buffer.HasEntries);

        buffer.LoadLines(
            ["""{"type":"system","subtype":"init"}""", """{"type":"result","subtype":"success"}"""],
            totalLinesCount: 10);
        Assert.Equal(2, buffer.Entries.Count);
        Assert.Equal(9, buffer.Entries[0].SequenceNumber);
        Assert.Equal(10, buffer.Entries[1].SequenceNumber);

        buffer.Clear();
        Assert.Empty(buffer.Entries);
        Assert.Empty(buffer.RailItems);
        Assert.False(buffer.HasEntries);
    }

    [Fact]
    public void UsageAndCacheTracker_HandlesContextWindowsTtlCompactAndManualModelChange()
    {
        var tracker = new UsageAndCacheTracker();
        var now = new DateTimeOffset(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

        var res = tracker.ApplyUsageUpdate(
            new UsageUpdateEvent(
                InputTokens: 100,
                CacheCreationTokens: 200,
                CacheReadTokens: 700,
                OutputTokens: 50,
                TotalCostUsd: 0.25,
                Model: "claude-opus-4-6",
                ContextWindow: 1_000_000,
                ParentToolUseId: null,
                IsSidechain: false,
                ModelContextWindows: null,
                Timestamp: now,
                Ephemeral5mCacheTokens: null,
                Ephemeral1hCacheTokens: 200),
            currentModel: null,
            formatShortModel: AgentViewModel.FormatShortModel,
            utcNow: () => now);

        Assert.Equal("claude-opus-4-6", res.UpdatedModel);
        Assert.True(res.CacheStatsChanged);
        Assert.Equal(1_000_000, tracker.ContextWindowTokens);
        Assert.Equal(1050, tracker.ContextUsedTokens);
        Assert.Equal(0.25, tracker.TotalCostUsd);
        Assert.Equal(TimeSpan.FromHours(1), tracker.CacheTtl);

        var synth = tracker.ApplyUsageUpdate(
            new UsageUpdateEvent(null, null, null, null, null, "<synthetic>", null, null, false),
            currentModel: "claude-opus-4-6",
            formatShortModel: AgentViewModel.FormatShortModel,
            utcNow: () => now);
        Assert.Null(synth.UpdatedModel);

        tracker.ApplyCompactBoundary(new CompactBoundaryEvent("cb1", "manual", 50000, 1000, null, now, PostTokens: 4200));
        Assert.Equal(0, tracker.LastInputTokens);
        Assert.Equal(0, tracker.LastCacheReadTokens);
        Assert.Null(tracker.LastCacheActivityUtc);
        Assert.Equal(4200, tracker.ContextUsedTokens);

        tracker.OnManualModelChanged("claude-sonnet-4-5");
        Assert.Equal(200_000, tracker.ContextWindowTokens);
    }

    [Fact]
    public void PermissionQueueController_DedupsPrunesPreservesSubagentsAndTracksBlocked()
    {
        var controller = new PermissionQueueController();
        var parentPrompt = new PermissionPromptItem { RequestId = "p1", ToolName = "Bash", PromptText = "ls" };
        var dupPrompt = new PermissionPromptItem { RequestId = "p1", ToolName = "Bash", PromptText = "ls" };
        var subPrompt = new PermissionPromptItem { RequestId = "s1", ToolName = "Edit", PromptText = "a.cs", ParentToolUseId = "toolu_sub_1" };

        Assert.True(controller.TryAddPending(parentPrompt));
        Assert.False(controller.TryAddPending(dupPrompt));
        Assert.True(controller.TryAddPending(subPrompt));
        Assert.Equal(2, controller.Pending.Count);
        Assert.True(controller.HasUnresolvedForSubagent("toolu_sub_1", null));

        controller.PruneParentTurnAndCancelAutoApprove();
        var remaining = Assert.Single(controller.Pending);
        Assert.Same(subPrompt, remaining);

        var cleared = controller.ClearForSubagent("toolu_sub_1");
        Assert.Single(cleared);
        Assert.Empty(controller.Pending);

        var now = DateTimeOffset.UtcNow;
        Assert.True(controller.RecordBlocked("Bash", "git push origin main", "denied", "tu_1", now));
        Assert.False(controller.RecordBlocked("Bash", "git push origin main", "denied again", "tu_2", now.AddSeconds(1)));
        Assert.Single(controller.Blocked);
    }

    [Fact]
    public void RawJsonInspectorViewModel_FiltersNavigatesAndClearsOnAgentRemoval()
    {
        var agent = new AgentViewModel(new AgentRecord { Name = "Dev", WorkingDirectory = Environment.CurrentDirectory }, _ => { }, _ => { }, a => a());
        agent.RecordRawJsonLine("""{"type":"assistant","message":{"content":[{"type":"text","text":"Alpha"}]}}""");
        agent.RecordRawJsonLine("""{"type":"result","subtype":"success","result":"Done"}""");

        var inspector = new RawJsonInspectorViewModel();
        inspector.Open(agent, null);
        Assert.True(inspector.IsOpen);
        Assert.Equal(2, inspector.FilteredEntries.Count);

        inspector.SetCategoryFilter("assistant");
        Assert.Single(inspector.FilteredEntries);

        inspector.SetCategoryFilter("all");
        inspector.SelectAdjacent(-1);
        Assert.NotNull(inspector.SelectedEntry);

        inspector.ClearIfAgent(agent);
        Assert.False(inspector.IsOpen);
        Assert.Empty(inspector.FilteredEntries);
    }

    [Fact]
    public void PromptInspectorViewModel_OpensRefreshesAndClears()
    {
        var agent = new AgentViewModel(new AgentRecord { Name = "Writer", WorkingDirectory = Environment.CurrentDirectory, Notes = "my note" }, _ => { }, _ => { }, a => a());
        var inspector = new PromptInspectorViewModel();

        inspector.Open(agent);
        Assert.True(inspector.IsOpen);
        Assert.NotEmpty(inspector.Sources);
        Assert.NotNull(inspector.SelectedSource);

        var first = inspector.SelectedSource;
        if (inspector.Sources.Count > 1)
        {
            inspector.SelectAdjacent(1);
            Assert.NotSame(first, inspector.SelectedSource);
        }

        inspector.ClearIfAgent(agent);
        Assert.False(inspector.IsOpen);
        Assert.Empty(inspector.Sources);
    }

    [Fact]
    public void PermissionsDashboardViewModel_ManagesRulesAndClears()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-pdvm-{Guid.NewGuid():N}");
        var fakeHome = Path.Combine(tempDir, "home");
        var proj = Path.Combine(tempDir, "proj");
        Directory.CreateDirectory(fakeHome);
        Directory.CreateDirectory(proj);
        try
        {
            var agent = new AgentViewModel(new AgentRecord { Name = "Sec", WorkingDirectory = proj }, _ => { }, _ => { }, a => a());
            var dashboard = new PermissionsDashboardViewModel(fakeHome, () => agent);
            dashboard.Open(agent);
            Assert.True(dashboard.IsOpen);

            dashboard.CustomRuleText = "Bash(git status)";
            dashboard.AddCustomAllowRule();
            Assert.Contains(dashboard.ActiveRules, r => r.Rule == "Bash(git status)" && r.Kind == PermissionRuleKind.Allow);

            dashboard.ClearIfAgent(agent);
            Assert.False(dashboard.IsOpen);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task ChatSearchViewModel_SearchesOpenAgentsAndJumps()
    {
        var agent = new AgentViewModel(new AgentRecord { Name = "Finder", WorkingDirectory = Environment.CurrentDirectory }, _ => { }, _ => { }, a => a());
        agent.Items.Add(new UserMessageItem { Text = "Find the golden needle" });

        ChatSearchResultItem? jumped = null;
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-csvm-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var catalog = new ClaudeSessionCatalog(
                Path.Combine(root, ".claude"),
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var search = new ChatSearchViewModel(
                catalog,
                () => [agent],
                () => agent,
                () => new HashSet<string>(StringComparer.Ordinal),
                item => jumped = item);

            search.Open();
            search.Query = "golden needle";
            await search.ExecuteSearchAsync();

            var match = Assert.Single(search.Results);
            await search.JumpToSelectedAsync();
            Assert.False(search.IsOpen);
            Assert.Same(match, jumped);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
