using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class CacheClockAndStartupRestoreTests
{
    [Fact]
    public void ClaudeProtocol_ParsesTimestampAndEphemeralCacheWindowTokens()
    {
        var json5m = """
            {
              "type": "assistant",
              "uuid": "msg-5m",
              "timestamp": "2026-12-17T10:15:30Z",
              "message": {
                "model": "claude-haiku-4-5-20251001",
                "content": [{"type": "text", "text": "ok"}],
                "usage": {
                  "input_tokens": 3,
                  "cache_creation_input_tokens": 250,
                  "cache_read_input_tokens": 45000,
                  "output_tokens": 120,
                  "cache_creation": {
                    "ephemeral_5m_input_tokens": 250,
                    "ephemeral_1h_input_tokens": 0
                  }
                }
              }
            }
            """;

        var usage5m = Assert.Single(ClaudeProtocol.ParseStreamLine(json5m).OfType<UsageUpdateEvent>());
        Assert.Equal(DateTimeOffset.Parse("2026-12-17T10:15:30Z"), usage5m.Timestamp);
        Assert.Equal(250, usage5m.Ephemeral5mCacheTokens);
        Assert.Null(usage5m.Ephemeral1hCacheTokens);

        var json1h = """
            {
              "type": "assistant",
              "uuid": "msg-1h",
              "timestamp": "2026-12-17T11:00:00Z",
              "message": {
                "model": "claude-opus-4-6",
                "content": [{"type": "text", "text": "ok"}],
                "usage": {
                  "input_tokens": 4,
                  "cache_creation_input_tokens": 1600,
                  "cache_read_input_tokens": 60000,
                  "output_tokens": 500,
                  "cache_creation": {
                    "ephemeral_5m_input_tokens": 0,
                    "ephemeral_1h_input_tokens": 1600
                  }
                }
              }
            }
            """;

        var usage1h = Assert.Single(ClaudeProtocol.ParseStreamLine(json1h).OfType<UsageUpdateEvent>());
        Assert.Equal(DateTimeOffset.Parse("2026-12-17T11:00:00Z"), usage1h.Timestamp);
        Assert.Null(usage1h.Ephemeral5mCacheTokens);
        Assert.Equal(1600, usage1h.Ephemeral1hCacheTokens);
    }

    [Fact]
    public void AgentAndSubagent_TrackCacheExpirationUsing5mAnd1hWindows()
    {
        var now = new DateTimeOffset(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);
        var agent = new AgentViewModel(
            new AgentRecord { Id = "cache-agent", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action())
        {
            UtcNowProvider = () => now
        };

        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(
            4, 200, 99_800, 300, null, "claude-opus-4-6", null, null, false, null,
            now, Ephemeral5mCacheTokens: 200, Ephemeral1hCacheTokens: null));

        Assert.Equal(TimeSpan.FromMinutes(5), agent.CacheTtl);
        Assert.False(agent.IsCacheExpired);
        Assert.False(agent.IsCacheUncachedWarning);
        Assert.Equal("100% cached", agent.CacheStatusText);

        now = now.AddMinutes(4).AddSeconds(59);
        agent.NotifyCacheClockChanged();
        Assert.False(agent.IsCacheExpired);
        Assert.False(agent.IsCacheUncachedWarning);
        Assert.Equal("100% cached", agent.CacheStatusText);

        now = now.AddSeconds(2);
        agent.NotifyCacheClockChanged();
        Assert.True(agent.IsCacheExpired);
        Assert.True(agent.IsCacheUncachedWarning);
        Assert.Equal("cache expired", agent.CacheStatusText);
        Assert.Contains("5m window", agent.CacheTooltip);

        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(
            4, 1600, 98_400, 300, null, "claude-opus-4-6", null, null, false, null,
            now, Ephemeral5mCacheTokens: null, Ephemeral1hCacheTokens: 1600));
        Assert.Equal(TimeSpan.FromHours(1), agent.CacheTtl);

        now = now.AddMinutes(20);
        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(
            2, 0, 100_000, 200, null, "claude-opus-4-6", null, null, false, null,
            now, Ephemeral5mCacheTokens: null, Ephemeral1hCacheTokens: null));
        Assert.Equal(TimeSpan.FromHours(1), agent.CacheTtl);

        now = now.AddMinutes(45);
        agent.NotifyCacheClockChanged();
        Assert.False(agent.IsCacheExpired);
        Assert.Equal("100% cached", agent.CacheStatusText);

        now = now.AddMinutes(16);
        agent.NotifyCacheClockChanged();
        Assert.True(agent.IsCacheExpired);
        Assert.Equal("cache expired", agent.CacheStatusText);
        Assert.Contains("1h window", agent.CacheTooltip);

        var sub = new SubagentViewModel(agent, "tu-sub", "task-sub", "Explore", "Explore", 1)
        {
            UtcNowProvider = () => now
        };
        sub.ApplyUsageUpdate(new UsageUpdateEvent(
            2, 200, 79_800, 100, null, "claude-haiku-4-5-20251001", null, "tu-sub", true, null,
            now, Ephemeral5mCacheTokens: 200, Ephemeral1hCacheTokens: null));
        Assert.False(sub.IsCacheExpired);
        Assert.Equal("100% cached", sub.CacheStatusText);

        now = now.AddHours(10);
        sub.NotifyCacheClockChanged();
        Assert.True(sub.IsCacheExpired);
        Assert.True(sub.IsCacheUncachedWarning);
        Assert.Equal("cache expired", sub.CacheStatusText);
    }

    [Fact]
    public void LoadingOldTranscript_MarksOvernightCacheAsExpiredImmediately()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-overnight-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);

        try
        {
            var transcriptPath = Path.Combine(tempDir, "sess.jsonl");
            var oldTimestamp = DateTimeOffset.UtcNow.AddHours(-10).ToString("O");
            var jsonLine =
                "{\"type\":\"assistant\",\"uuid\":\"m1\",\"timestamp\":\"" + oldTimestamp + "\"," +
                "\"message\":{\"model\":\"claude-opus-4-6\",\"content\":[{\"type\":\"text\",\"text\":\"ok\"}],\"usage\":{\"input_tokens\":2,\"cache_creation_input_tokens\":0," +
                "\"cache_read_input_tokens\":120000,\"output_tokens\":200," +
                "\"cache_creation\":{\"ephemeral_5m_input_tokens\":0,\"ephemeral_1h_input_tokens\":0}}}}";
            File.WriteAllText(transcriptPath, jsonLine + "\n");

            var agent = new AgentViewModel(
                new AgentRecord { Id = "overnight", Name = "main", WorkingDirectory = tempDir },
                _ => { },
                _ => { },
                action => action());

            agent.LoadTranscriptFromPath(transcriptPath);

            Assert.True(agent.HasCacheStats);
            Assert.Equal(100, agent.CacheHitPercent);
            Assert.True(agent.IsCacheExpired);
            Assert.True(agent.IsCacheUncachedWarning);
            Assert.Equal("cache expired", agent.CacheStatusText);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task StartupRestore_RemembersSelectedChatSubagentAndExpandedState()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-startup-{Guid.NewGuid():N}");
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

            var sessionOneId = Guid.NewGuid().ToString();
            var sessionTwoId = Guid.NewGuid().ToString();
            var encodedProject = PlatformPaths.EncodeClaudeProjectPath(workDir);
            var projectDir = Path.Combine(claudeRoot, "projects", encodedProject);
            Directory.CreateDirectory(projectDir);

            var oldTs = DateTimeOffset.UtcNow.AddMinutes(-2).ToString("O");
            var transcriptTwo = string.Join("\n", new[]
            {
                "{\"type\":\"assistant\",\"uuid\":\"p1\",\"timestamp\":\"" + oldTs + "\",\"message\":{\"model\":\"claude-opus-4-6\",\"content\":[{\"type\":\"tool_use\",\"id\":\"tu_root\",\"name\":\"Agent\",\"input\":{\"description\":\"Root Helper\",\"subagent_type\":\"Explore\",\"prompt\":\"Inspect root\"}}]}}",
                "{\"type\":\"assistant\",\"uuid\":\"c1\",\"parent_tool_use_id\":\"tu_root\",\"isSidechain\":true,\"timestamp\":\"" + oldTs + "\",\"message\":{\"model\":\"claude-haiku-4-5\",\"content\":[{\"type\":\"tool_use\",\"id\":\"tu_child\",\"name\":\"Agent\",\"input\":{\"description\":\"Child Helper\",\"subagent_type\":\"Explore\",\"prompt\":\"Inspect child\"}}]}}"
            }) + "\n";

            File.WriteAllText(Path.Combine(projectDir, $"{sessionOneId}.jsonl"), string.Empty);
            File.WriteAllText(Path.Combine(projectDir, $"{sessionTwoId}.jsonl"), transcriptTwo);
            var subDir = Path.Combine(projectDir, sessionTwoId, "subagents");
            Directory.CreateDirectory(subDir);
            File.WriteAllText(Path.Combine(subDir, "agent-s1.meta.json"), "{\"agentType\":\"Explore\",\"description\":\"Root Helper\",\"toolUseId\":\"tu_root\",\"spawnDepth\":1}");
            File.WriteAllText(Path.Combine(subDir, "agent-s1.jsonl"), string.Empty);
            File.WriteAllText(Path.Combine(subDir, "agent-s2.meta.json"), "{\"agentType\":\"Explore\",\"description\":\"Child Helper\",\"toolUseId\":\"tu_child\",\"parentToolUseId\":\"tu_root\",\"spawnDepth\":2}");
            File.WriteAllText(Path.Combine(subDir, "agent-s2.jsonl"), string.Empty);

            var recOne = new AgentRecord
            {
                Id = "agent-1",
                Name = "first-chat",
                WorkingDirectory = workDir,
                SessionId = sessionOneId,
                UpdatedAtUtc = DateTimeOffset.UtcNow
            };
            var recTwo = new AgentRecord
            {
                Id = "agent-2",
                Name = "second-chat",
                WorkingDirectory = workDir,
                SessionId = sessionTwoId,
                UpdatedAtUtc = DateTimeOffset.UtcNow.AddMinutes(-1)
            };
            store.SaveAgents([recOne, recTwo]);

            var vm1 = new MainViewModel(store, catalog, root);
            Assert.Equal("agent-1", vm1.SelectedAgent?.Id);

            var secondChat = vm1.DoneAgents.First(a => a.Id == "agent-2");
            secondChat.ShowCompletedSubagents = true;
            secondChat.IsSubagentsExpanded = true;

            var rootSub = secondChat.FindSubagentByKey("tu_root");
            var childSub = secondChat.FindSubagentByKey("tu_child");
            Assert.NotNull(rootSub);
            Assert.NotNull(childSub);

            rootSub.IsChildrenExpanded = true;
            vm1.SelectSubagent(childSub);

            await vm1.ShutdownAllAsync();

            var vm2 = new MainViewModel(store, catalog, root);
            try
            {
                Assert.Equal("agent-2", vm2.SelectedAgent?.Id);
                Assert.NotNull(vm2.SelectedSubagent);
                Assert.Equal("tu_child", vm2.SelectedSubagent.ToolUseId);
                Assert.True(vm2.SelectedAgent!.IsSubagentsExpanded);
                Assert.True(vm2.SelectedAgent.ShowCompletedSubagents);
                var reloadedRoot = vm2.SelectedAgent.FindSubagentByKey("tu_root");
                Assert.NotNull(reloadedRoot);
                Assert.True(reloadedRoot.IsChildrenExpanded);

                var firstChat = vm2.DoneAgents.First(a => a.Id == "agent-1");
                vm2.SelectAgent(firstChat);
                Assert.Null(vm2.SelectedSubagent);
                await vm2.ShutdownAllAsync();
            }
            finally
            {
                await vm2.ShutdownAllAsync();
            }

            store.SaveAgents([recOne]);
            var vm3 = new MainViewModel(store, catalog);
            try
            {
                vm3.SelectAgent(vm3.DoneAgents.First());
                await vm3.ShutdownAllAsync();
            }
            finally
            {
                await vm3.ShutdownAllAsync();
            }

            var fallbackConfig = store.LoadConfig();
            fallbackConfig.LastSelectedAgentId = "deleted-id";
            fallbackConfig.LastSelectedSubagentId = "missing-sub";
            store.SaveConfig(fallbackConfig);

            var vm4 = new MainViewModel(store, catalog);
            try
            {
                Assert.Equal("agent-1", vm4.SelectedAgent?.Id);
                Assert.Null(vm4.SelectedSubagent);
            }
            finally
            {
                await vm4.ShutdownAllAsync();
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
    public async Task HostModal_OpensClosesAndExposesHostMetadataCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-hostmodal-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var archiveDir = Path.Combine(root, "archive");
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
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            try
            {
                Assert.False(vm.IsHostModalOpen);
                Assert.False(vm.HasAnyOverlayModalOpen);
                Assert.Equal("Offline (local mode)", vm.HostModalStatusLabel);
                Assert.False(string.IsNullOrWhiteSpace(vm.HostSocketPathText));

                await vm.OpenHostModalAsync();

                Assert.True(vm.IsHostModalOpen);
                Assert.True(vm.HasAnyOverlayModalOpen);
                Assert.False(vm.IsHostModalRefreshing);
                Assert.Equal("\u2014", vm.HostPidText);
                Assert.Equal("No tracked sessions", vm.HostSessionsSummaryText);

                vm.CloseHostModal();

                Assert.False(vm.IsHostModalOpen);
                Assert.False(vm.HasAnyOverlayModalOpen);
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
}
