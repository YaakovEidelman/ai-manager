using AiManager.Services;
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
}
