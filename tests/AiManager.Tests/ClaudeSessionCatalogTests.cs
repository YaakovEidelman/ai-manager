using System.Text.Json;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class ClaudeSessionCatalogTests
{
    [Fact]
    public async Task PeeksLargeFilesSkipsSubagentsAndUsesCache()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-cat-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var projDir = Path.Combine(claudeRoot, "projects", "-home-alice-app");
        var subagentsDir = Path.Combine(projDir, "sess-big", "subagents");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "sessions-meta.json");
        var cachePath = Path.Combine(root, "session-index-cache.json");

        Directory.CreateDirectory(subagentsDir);

        try
        {
            var bigFile = Path.Combine(projDir, "sess-big.jsonl");
            await using (var writer = new StreamWriter(bigFile))
            {
                await writer.WriteLineAsync("""{"type":"user","timestamp":"2026-12-01T10:00:00Z","cwd":"/home/alice/app","gitBranch":"feat/auth","message":{"role":"user","content":"Fix login redirect bug"}}""");
                var filler = new string('x', 4096);
                for (var i = 0; i < 40; i++)
                {
                    await writer.WriteLineAsync($$$"""{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"{{{filler}}}"}]}}""");
                }

                await writer.WriteLineAsync("""{"type":"custom-title","customTitle":"Auth Redirect Fix"}""");
                await writer.WriteLineAsync("""{"type":"last-prompt","lastPrompt":"Run final tests"}""");
                await writer.WriteLineAsync("""{"type":"bridge-session","bridgeSessionId":"cse_remote123"}""");
            }

            var subFile = Path.Combine(subagentsDir, "agent-sub1.jsonl");
            await File.WriteAllTextAsync(subFile, """{"type":"user","message":{"role":"user","content":"Nested subagent"}}""");

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var firstScan = await catalog.ScanAllSessionsAsync();

            var item = Assert.Single(firstScan);
            Assert.Equal("sess-big", item.SessionId);
            Assert.Equal("/home/alice/app", item.WorkingDirectory);
            Assert.Equal("feat/auth", item.GitBranch);
            Assert.Equal("Fix login redirect bug", item.FirstPrompt);
            Assert.Equal("Run final tests", item.LastPrompt);
            Assert.Equal("Auth Redirect Fix", item.CustomTitle);
            Assert.Equal("cse_remote123", item.BridgeSessionId);

            var secondScan = await catalog.ScanAllSessionsAsync();
            var cachedItem = Assert.Single(secondScan);
            Assert.Equal("Auth Redirect Fix", cachedItem.CustomTitle);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task EditsMetadataArchivesUnarchivesAndDeletesSessionCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-life-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var projDir = Path.Combine(claudeRoot, "projects", "-home-alice-repo");
        var companionDir = Path.Combine(projDir, "sess-1", "subagents");
        var fileHistoryDir = Path.Combine(claudeRoot, "file-history", "sess-1");
        var sessionEnvDir = Path.Combine(claudeRoot, "session-env", "sess-1");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "sessions-meta.json");
        var cachePath = Path.Combine(root, "session-index-cache.json");

        Directory.CreateDirectory(companionDir);
        Directory.CreateDirectory(fileHistoryDir);
        Directory.CreateDirectory(sessionEnvDir);

        try
        {
            var sessionFile = Path.Combine(projDir, "sess-1.jsonl");
            await File.WriteAllLinesAsync(sessionFile,
            [
                """{"type":"user","cwd":"/home/alice/repo","message":{"role":"user","content":"Initial task"}}""",
                """{"type":"bridge-session","bridgeSessionId":"cse_abc999"}"""
            ]);
            await File.WriteAllTextAsync(Path.Combine(companionDir, "sub.jsonl"), "{}");
            await File.WriteAllTextAsync(Path.Combine(fileHistoryDir, "snap.json"), "{}");
            await File.WriteAllTextAsync(
                Path.Combine(projDir, "sessions-index.json"),
                """{"version":1,"entries":[{"sessionId":"sess-1"},{"sessionId":"sess-keep"}]}""");

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            catalog.SaveSessionMetadata("sess-1", "Custom Name", "Custom note");

            var list = await catalog.ScanAllSessionsAsync();
            var session = Assert.Single(list);
            Assert.Equal("Custom Name", session.UserName);
            Assert.Equal("Custom note", session.UserDescription);

            var archived = catalog.ArchiveSession(session);
            Assert.True(archived.IsArchived);
            Assert.False(File.Exists(sessionFile));
            Assert.True(File.Exists(archived.FilePath));
            Assert.True(Directory.Exists(Path.Combine(archiveDir, "-home-alice-repo", "sess-1", "subagents")));

            var restored = catalog.UnarchiveSession(archived);
            Assert.False(restored.IsArchived);
            Assert.True(File.Exists(sessionFile));
            Assert.True(Directory.Exists(companionDir));

            var delResult = catalog.DeleteSession(restored);
            Assert.True(delResult.DeletedLocally);
            Assert.Equal("cse_abc999", delResult.RemoteBridgeSessionId);
            Assert.False(File.Exists(sessionFile));
            Assert.False(Directory.Exists(Path.Combine(projDir, "sess-1")));
            Assert.False(Directory.Exists(fileHistoryDir));
            Assert.False(Directory.Exists(sessionEnvDir));

            var indexText = await File.ReadAllTextAsync(Path.Combine(projDir, "sessions-index.json"));
            Assert.DoesNotContain("sess-1", indexText);
            Assert.Contains("sess-keep", indexText);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task DeletesMultipleSessionsInOneBatch()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-batch-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var projDir = Path.Combine(claudeRoot, "projects", "-home-alice-batch");
        var comp1 = Path.Combine(projDir, "s1", "subagents");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "sessions-meta.json");
        var cachePath = Path.Combine(root, "cache.json");

        Directory.CreateDirectory(comp1);

        try
        {
            var f1 = Path.Combine(projDir, "s1.jsonl");
            var f2 = Path.Combine(projDir, "s2.jsonl");
            var f3 = Path.Combine(projDir, "s3.jsonl");
            await File.WriteAllLinesAsync(f1,
            [
                """{"type":"user","cwd":"/home/alice/batch","message":{"role":"user","content":"First"}}""",
                """{"type":"bridge-session","bridgeSessionId":"cse_rem1"}"""
            ]);
            await File.WriteAllTextAsync(Path.Combine(comp1, "agent-1.jsonl"), "{}");
            await File.WriteAllTextAsync(f2, """{"type":"user","cwd":"/home/alice/batch","message":{"role":"user","content":"Second"}}""" + "\n");
            await File.WriteAllTextAsync(f3, """{"type":"user","cwd":"/home/alice/batch","message":{"role":"user","content":"Third"}}""" + "\n");

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            catalog.SaveSessionMetadata("s1", "Name 1", null);
            catalog.SaveSessionMetadata("s3", "Keep 3", null);

            var all = await catalog.ScanAllSessionsAsync();
            Assert.Equal(3, all.Count);

            var toDelete = all.Where(s => s.SessionId is "s1" or "s2").ToList();
            var results = catalog.DeleteSessions(toDelete);

            Assert.Equal(2, results.Count);
            Assert.All(results, r => Assert.True(r.DeletedLocally));
            Assert.Contains(results, r => r.RemoteBridgeSessionId == "cse_rem1");
            Assert.False(File.Exists(f1));
            Assert.False(Directory.Exists(Path.Combine(projDir, "s1")));
            Assert.False(File.Exists(f2));
            Assert.True(File.Exists(f3));

            var remaining = await catalog.ScanAllSessionsAsync();
            var kept = Assert.Single(remaining);
            Assert.Equal("s3", kept.SessionId);
            Assert.Equal("Keep 3", kept.UserName);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task SessionsManagerMultiSelectAndBulkDelete()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-sm-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var projDir = Path.Combine(claudeRoot, "projects", "-home-alice-multi");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "sessions-meta.json");
        var cachePath = Path.Combine(root, "cache.json");

        Directory.CreateDirectory(projDir);

        try
        {
            var baseTime = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
            for (var i = 1; i <= 4; i++)
            {
                var p = Path.Combine(projDir, $"sess-{i}.jsonl");
                var prompt = i == 4 ? "beta 4" : $"alpha {i}";
                var userLine = JsonSerializer.Serialize(new
                {
                    type = "user",
                    cwd = "/home/alice/multi",
                    message = new { role = "user", content = prompt }
                });
                var lines = i == 2
                    ? new[] { userLine, """{"type":"bridge-session","bridgeSessionId":"cse_2"}""" }
                    : new[] { userLine };
                await File.WriteAllLinesAsync(p, lines);
                File.SetLastWriteTimeUtc(p, baseTime.AddMinutes(i).UtcDateTime);
            }

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var closedIds = new List<string>();
            var manager = new SessionsManagerViewModel(
                catalog,
                id =>
                {
                    closedIds.Add(id);
                    return Task.CompletedTask;
                },
                (_, _, _) => { },
                _ => Task.CompletedTask);

            await manager.LoadAsync([]);
            Assert.Equal(4, manager.FilteredSessions.Count);

            var item0 = manager.FilteredSessions[0];
            var item2 = manager.FilteredSessions[2];
            manager.ToggleChecked(item0);
            Assert.Equal(1, manager.CheckedCount);

            manager.ToggleChecked(item2, extendRange: true);
            Assert.Equal(3, manager.CheckedCount);
            Assert.True(manager.FilteredSessions[0].IsChecked);
            Assert.True(manager.FilteredSessions[1].IsChecked);
            Assert.True(manager.FilteredSessions[2].IsChecked);
            Assert.False(manager.FilteredSessions[3].IsChecked);

            manager.SearchQuery = "alpha";
            Assert.Equal(3, manager.FilteredSessions.Count);
            Assert.Equal(2, manager.CheckedCount);

            manager.ToggleSelectAllFiltered();
            Assert.Equal(3, manager.CheckedCount);
            Assert.True(manager.AreAllFilteredChecked);

            manager.SearchQuery = "beta";
            Assert.Single(manager.FilteredSessions);
            Assert.Equal(0, manager.CheckedCount);

            manager.SearchQuery = string.Empty;
            Assert.Equal(0, manager.CheckedCount);

            manager.ToggleChecked(manager.FilteredSessions.First(s => s.SessionId == "sess-1"));
            manager.ToggleChecked(manager.FilteredSessions.First(s => s.SessionId == "sess-2"));
            Assert.Equal(2, manager.CheckedCount);
            Assert.Contains("permanently delete 2 local sessions?", manager.DeleteConfirmPrompt);
            Assert.Contains("remote copies", manager.DeleteConfirmPrompt);

            manager.RequestDeleteSelected();
            Assert.True(manager.IsConfirmingDelete);
            await manager.ConfirmDeleteSelectedAsync();

            Assert.False(manager.IsConfirmingDelete);
            Assert.Equal(0, manager.CheckedCount);
            Assert.Equal(2, manager.FilteredSessions.Count);
            Assert.Contains("sess-1", closedIds);
            Assert.Contains("sess-2", closedIds);
            Assert.Contains("deleted 2 sessions locally (1 had remote copies)", manager.StatusMessage);

            manager.ToggleSelectAllFiltered();
            Assert.Equal(2, manager.CheckedCount);
            await manager.ToggleArchiveSelectedAsync();
            Assert.Equal(0, manager.CheckedCount);
            Assert.All(manager.FilteredSessions, s => Assert.True(s.IsArchived));
            Assert.Contains("archived 2 sessions locally", manager.StatusMessage);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
