using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class StatusBarStatsAccuracyTests
{
    [Fact]
    public void SyntheticAndApiErrorMessages_DoNotOverwriteModelWindowOrZeroOutUsage()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "stat-syn", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var realAssistant = """
            {
              "type":"assistant",
              "uuid":"a-real",
              "message":{
                "model":"claude-opus-5-5",
                "role":"assistant",
                "usage":{"input_tokens":10,"cache_creation_input_tokens":2000,"cache_read_input_tokens":120000,"output_tokens":390},
                "content":[{"type":"text","text":"Working answer."}]
              }
            }
            """;

        foreach (var ev in ClaudeProtocol.ParseStreamLine(realAssistant))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        Assert.Equal("claude-opus-5-5", agent.ModelName);
        Assert.Equal("opus 5.5", agent.ShortModelLabel);
        Assert.Equal(1_000_000, agent.ContextWindowTokens);
        Assert.Equal(122_400, agent.ContextUsedTokens);

        var syntheticStub = """
            {
              "type":"assistant",
              "uuid":"a-syn",
              "message":{
                "model":"<synthetic>",
                "role":"assistant",
                "usage":{"input_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":0,"output_tokens":0},
                "content":[{"type":"text","text":"No response requested."}]
              }
            }
            """;

        var apiErrorLine = """
            {
              "type":"assistant",
              "uuid":"a-err",
              "isApiErrorMessage":true,
              "message":{
                "model":"<synthetic>",
                "role":"assistant",
                "usage":{"input_tokens":0,"cache_creation_input_tokens":0,"cache_read_input_tokens":0,"output_tokens":0},
                "content":[{"type":"text","text":"API Error: 529"}]
              }
            }
            """;

        foreach (var line in new[] { syntheticStub, apiErrorLine })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        Assert.Equal("claude-opus-5-5", agent.ModelName);
        Assert.Equal("opus 5.5", agent.ShortModelLabel);
        Assert.Equal(1_000_000, agent.ContextWindowTokens);
        Assert.Equal(122_400, agent.ContextUsedTokens);
        Assert.Equal(120_000, agent.LastCacheReadTokens);
        Assert.False(agent.IsCacheUncachedWarning);
    }

    [Fact]
    public void CompactBoundary_WithPostTokens_UpdatesContextAndClearsCacheLiveAndOnReload()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-cmp-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var agent = new AgentViewModel(
                new AgentRecord { Id = "stat-cmp", Name = "worker", WorkingDirectory = tempDir },
                _ => { },
                _ => { },
                action => action());

            var heavyTurn = """{"type":"assistant","uuid":"a-heavy","message":{"model":"claude-opus-5-5","role":"assistant","usage":{"input_tokens":50,"cache_creation_input_tokens":3000,"cache_read_input_tokens":240000,"output_tokens":500},"content":[{"type":"text","text":"Long context turn."}]}}""";
            var compactLine = """{"type":"system","subtype":"compact_boundary","uuid":"cmp-1","compactMetadata":{"trigger":"manual","preTokens":243550,"postTokens":23557,"durationMs":31200}}""";

            foreach (var line in new[] { heavyTurn, compactLine })
            {
                foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
                {
                    agent.ApplyStreamEventForTesting(ev);
                }
            }

            Assert.Equal(23_557, agent.ContextUsedTokens);
            Assert.False(agent.HasCacheStats);
            Assert.Equal(string.Empty, agent.CacheStatusText);

            var transcriptPath = Path.Combine(tempDir, "session.jsonl");
            File.WriteAllLines(transcriptPath, [heavyTurn, compactLine]);

            var reloaded = new AgentViewModel(
                new AgentRecord { Id = "stat-cmp-r", Name = "worker", WorkingDirectory = tempDir },
                _ => { },
                _ => { },
                action => action());
            reloaded.LoadTranscriptFromPath(transcriptPath);

            Assert.Equal(23_557, reloaded.ContextUsedTokens);
            Assert.False(reloaded.HasCacheStats);

            var subTranscript = Path.Combine(tempDir, "sub.jsonl");
            File.WriteAllLines(subTranscript, [heavyTurn, compactLine]);
            var sub = new SubagentViewModel(reloaded, "tu-cmp", "tk-cmp", "explore", "Explore", 1, subTranscript);
            sub.EnsureTranscriptLoaded();

            Assert.Equal(23_557, sub.ContextUsedTokens);
            Assert.False(sub.HasCacheStats);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void MultiModelResultUsage_PreservesMainModelAndWindowInsteadOfCollapsingToSubagentWindow()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "stat-mu", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var mainAssistant = """
            {
              "type":"assistant",
              "uuid":"a-main",
              "message":{
                "model":"claude-opus-5-5",
                "role":"assistant",
                "usage":{"input_tokens":8,"cache_creation_input_tokens":1500,"cache_read_input_tokens":180000,"output_tokens":492},
                "content":[{"type":"text","text":"Main reply."}]
              }
            }
            """;

        var multiModelResult = """
            {
              "type":"result",
              "subtype":"success",
              "is_error":false,
              "total_cost_usd":1.45,
              "modelUsage":{
                "claude-haiku-4-5":{"inputTokens":20,"cacheCreationInputTokens":500,"cacheReadInputTokens":12000,"outputTokens":80,"contextWindow":200000,"costUSD":0.02},
                "claude-opus-5-5":{"inputTokens":8,"cacheCreationInputTokens":1500,"cacheReadInputTokens":180000,"outputTokens":492,"contextWindow":1000000,"costUSD":1.43}
              }
            }
            """;

        foreach (var line in new[] { mainAssistant, multiModelResult })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        Assert.Equal("claude-opus-5-5", agent.ModelName);
        Assert.Equal("opus 5.5", agent.ShortModelLabel);
        Assert.Equal(1_000_000, agent.ContextWindowTokens);
        Assert.Equal(1.45, agent.TotalCostUsd);
        Assert.Equal(182_000, agent.ContextUsedTokens);
    }

    [Fact]
    public void CacheWarning_OnlyFlagsLowHitColdCacheOrLargeUncachedInput()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "stat-cache", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(4, 4_033, 245_106, 858, 1_000_000, "claude-opus-5-5", 0.5));
        Assert.True(agent.HasCacheStats);
        Assert.False(agent.IsCacheUncachedWarning);
        Assert.Equal("98% cached", agent.CacheStatusText);

        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(2, 210_679, 23_048, 793, 1_000_000, "claude-opus-5-5", 1.2));
        Assert.True(agent.IsCacheUncachedWarning);
        Assert.Equal("210.7k uncached", agent.CacheStatusText);

        agent.ApplyStreamEventForTesting(new UsageUpdateEvent(3_000, 0, 50_000, 100, 1_000_000, "claude-opus-5-5", 1.3));
        Assert.True(agent.IsCacheUncachedWarning);
        Assert.Equal("3k uncached", agent.CacheStatusText);
    }

    [Fact]
    public void TranscriptReloadResetsStaleUsageAndSubagentInheritsParentContextWindow()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-reload-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var agent = new AgentViewModel(
                new AgentRecord { Id = "stat-r", Name = "worker", WorkingDirectory = tempDir },
                _ => { },
                _ => { },
                action => action());

            agent.ApplyStreamEventForTesting(new UsageUpdateEvent(100, 1_000, 90_000, 500, 1_000_000, "claude-opus-5-5", 9.99));
            Assert.Equal(91_600, agent.ContextUsedTokens);
            Assert.Equal(9.99, agent.TotalCostUsd);

            var sub = new SubagentViewModel(agent, "tu-sub-win", "tk-sub-win", "research", "Explore", 1);
            Assert.Equal(1_000_000, sub.ContextWindowTokens);

            var emptyTranscript = Path.Combine(tempDir, "empty.jsonl");
            File.WriteAllText(emptyTranscript, """{"type":"user","uuid":"u1","message":{"role":"user","content":"Hello"}}""" + "\n");

            agent.LoadTranscriptFromPath(emptyTranscript);

            Assert.Equal(0, agent.ContextUsedTokens);
            Assert.Equal(0, agent.TotalCostUsd);
            Assert.False(agent.HasCacheStats);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void FormatHelpers_HandleMillionRoundingAndBracketContextSuffix()
    {
        Assert.Equal("1M", AgentViewModel.FormatTokens(999_960));
        Assert.Equal("999.9k", AgentViewModel.FormatTokens(999_940));
        Assert.Equal("opus 4.6", AgentViewModel.FormatShortModel("claude-opus-4-6[1m]"));
        Assert.Equal("opus 5.5", AgentViewModel.FormatShortModel("claude-opus-5-5[1m]"));
        Assert.Equal("model: default", AgentViewModel.FormatShortModel("<synthetic>"));
        Assert.Equal(1_000_000, ClaudeProtocol.InferContextWindowFromModel("claude-opus-4-6[1m]"));
    }

    [Fact]
    public void MainTranscriptSidechainUsageWithoutParentToolUse_DoesNotPolluteMainAgentStats()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "stat-side", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var mainLine = """
            {
              "type":"assistant",
              "uuid":"a-m1",
              "isSidechain":false,
              "message":{
                "model":"claude-opus-5-5",
                "role":"assistant",
                "usage":{"input_tokens":10,"cache_creation_input_tokens":1000,"cache_read_input_tokens":100000,"output_tokens":200},
                "content":[{"type":"text","text":"Main."}]
              }
            }
            """;

        var orphanSidechainLine = """
            {
              "type":"assistant",
              "uuid":"a-s1",
              "isSidechain":true,
              "message":{
                "model":"claude-haiku-4-5",
                "role":"assistant",
                "usage":{"input_tokens":5,"cache_creation_input_tokens":500,"cache_read_input_tokens":4000,"output_tokens":50},
                "content":[{"type":"text","text":"Side."}]
              }
            }
            """;

        foreach (var line in new[] { mainLine, orphanSidechainLine })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        Assert.Equal("claude-opus-5-5", agent.ModelName);
        Assert.Equal(1_000_000, agent.ContextWindowTokens);
        Assert.Equal(101_210, agent.ContextUsedTokens);

        var sub = new SubagentViewModel(agent, "tu-side", "tk-side", "sub", "Explore", 1);
        foreach (var ev in ClaudeProtocol.ParseStreamLine(orphanSidechainLine))
        {
            sub.ApplyEvent(ev);
            if (ev is UsageUpdateEvent u)
            {
                sub.ApplyUsageUpdate(u);
            }
        }

        Assert.Equal("claude-haiku-4-5", sub.ModelName);
        Assert.Equal(4_555, sub.ContextUsedTokens);
    }
}
