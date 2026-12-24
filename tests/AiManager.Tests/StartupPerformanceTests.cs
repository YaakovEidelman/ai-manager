using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class StartupPerformanceTests
{
    [Fact]
    public void ParseStreamLine_FastSkipsIgnoredTypesAndParsesHandledTypes()
    {
        Assert.Empty(ClaudeProtocol.ParseStreamLine("""{"type":"queue-operation","data":"x"}"""));
        Assert.Empty(ClaudeProtocol.ParseStreamLine("""{"type":"last-prompt","lastPrompt":"hi"}"""));
        Assert.Empty(ClaudeProtocol.ParseStreamLine("""{"type":"api-request-blob","payload":"big"}"""));
        Assert.Empty(ClaudeProtocol.ParseStreamLine("""{"type":"progress","pct":50}"""));
        Assert.Empty(ClaudeProtocol.ParseStreamLine("""{"type":"file-history-snapshot","files":[]}"""));

        var assistantEvents = ClaudeProtocol.ParseStreamLine(
            """{"type":"assistant","uuid":"u1","message":{"content":[{"type":"text","text":"hello"}]}}""");
        Assert.Single(assistantEvents.OfType<AssistantTextEvent>());

        var userEvents = ClaudeProtocol.ParseStreamLine(
            """{"type":"user","uuid":"u2","message":{"content":"hi there"}}""");
        Assert.Single(userEvents.OfType<UserTextEvent>());

        var resultEvents = ClaudeProtocol.ParseStreamLine(
            """{"type":"result","subtype":"success","session_id":"s1","is_error":false}""");
        Assert.Single(resultEvents.OfType<TurnResultEvent>());
    }

    [Fact]
    public void ParseFileOffThread_ProducesItemsMetadataAndTailRawLines()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"ai-mgr-parse-{Guid.NewGuid():N}.jsonl");
        File.WriteAllLines(tempFile,
        [
            """{"type":"queue-operation","data":"ignored"}""",
            """{"type":"user","uuid":"u1","message":{"content":"Question 1"}}""",
            """{"type":"assistant","uuid":"a1","message":{"model":"claude-sonnet-4-5","content":[{"type":"text","text":"Answer 1"}]}}""",
            """{"type":"result","subtype":"success","session_id":"s1","is_error":false}"""
        ]);
        try
        {
            var snapshot = TranscriptLoader.ParseFileOffThread(tempFile, maxRawJsonLines: 2);
            Assert.Equal(4, snapshot.TotalRawLines);
            Assert.Equal(2, snapshot.TailRawLines.Count);
            Assert.Contains(snapshot.Items.OfType<UserMessageItem>(), m => m.Text == "Question 1");
            Assert.Contains(snapshot.Items.OfType<AssistantMessageItem>(), m => m.Markdown == "Answer 1");
            Assert.Contains(snapshot.MetadataEvents.OfType<TurnResultEvent>(), _ => true);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task EnsureTranscriptLoadedAsync_LoadsDeferredTranscriptOnceAndDeduplicates()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-lazy-{Guid.NewGuid():N}");
        var projectsDir = Path.Combine(root, ".claude", "projects");
        var workDir = Path.Combine(root, "work");
        Directory.CreateDirectory(workDir);
        var encoded = PlatformPaths.EncodeClaudeProjectPath(workDir);
        var sessionDir = Path.Combine(projectsDir, encoded);
        Directory.CreateDirectory(sessionDir);
        var sessionId = "sess-lazy-1";
        var transcriptPath = Path.Combine(sessionDir, $"{sessionId}.jsonl");
        File.WriteAllLines(transcriptPath,
        [
            """{"type":"user","uuid":"u1","message":{"content":"Deferred prompt"}}""",
            """{"type":"assistant","uuid":"a1","message":{"model":"claude-opus-4-6","content":[{"type":"text","text":"Deferred reply"}]}}""",
            """{"type":"result","subtype":"success","session_id":"sess-lazy-1","is_error":false}"""
        ]);
        try
        {
            var record = new AgentRecord
            {
                Name = "LazyAgent",
                SessionId = sessionId,
                WorkingDirectory = workDir
            };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, dispatch: a => a());
            agent.MarkTranscriptDeferred(projectsDir);

            Assert.False(agent.HasLoadedTranscript);
            Assert.Empty(agent.Items);

            var t1 = agent.EnsureTranscriptLoadedAsync();
            var t2 = agent.EnsureTranscriptLoadedAsync();
            await Task.WhenAll(t1, t2);

            Assert.True(agent.HasLoadedTranscript);
            Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "Deferred prompt");
            Assert.Contains(agent.Items.OfType<AssistantMessageItem>(), m => m.Markdown == "Deferred reply");
            Assert.True(agent.HasRawJsonEntries);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void RawJsonBuffer_LoadLines_IsLazyAndAccurateBeforeMaterialization()
    {
        var buffer = new RawJsonBuffer();
        buffer.LoadLines(
        [
            """{"type":"user","message":{"content":"hello"}}""",
            """{"type":"assistant","message":{"content":[{"type":"text","text":"world"}]}}"""
        ], totalLinesCount: 10);

        Assert.False(buffer.IsMaterialized);
        Assert.True(buffer.HasEntries);
        Assert.Equal("2", buffer.CountText);
        Assert.Equal("raw json (2)", buffer.ButtonLabel);

        var entries = buffer.Entries;
        Assert.True(buffer.IsMaterialized);
        Assert.Equal(2, entries.Count);
        Assert.Equal(9, entries[0].SequenceNumber);
        Assert.Equal(10, entries[1].SequenceNumber);
    }

    [Fact]
    public void ParseStreamLine_TopLevelTypeFilter_SkipsAttachmentContainingHandledKeywords()
    {
        var attachmentLine = """{"type":"attachment","payload":{"nested":"{\"type\":\"assistant\",\"text\":\"user system result\"}"}}""";
        var blobLine = """{"type":"api-request-blob","messages":[{"role":"user"},{"role":"assistant"}],"kind":"system"}""";
        Assert.Empty(ClaudeProtocol.ParseStreamLine(attachmentLine));
        Assert.Empty(ClaudeProtocol.ParseStreamLine(blobLine));
        Assert.Empty(ClaudeProtocol.ParseStreamLine("not valid json {"));

        var validLine = """{"uuid":"u1","message":{"content":"hi"},"type":"user"}""";
        Assert.Single(ClaudeProtocol.ParseStreamLine(validLine).OfType<UserTextEvent>());
    }

    [Fact]
    public async Task EnsureTranscriptLoadedAsync_LoadsHistoricalSubagentsOffThreadAndCapsWindow()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-lazy-sub-{Guid.NewGuid():N}");
        var projectsDir = Path.Combine(root, ".claude", "projects");
        var workDir = Path.Combine(root, "work");
        Directory.CreateDirectory(workDir);
        var encoded = PlatformPaths.EncodeClaudeProjectPath(workDir);
        var sessionDir = Path.Combine(projectsDir, encoded);
        var sessionId = "sess-sub-cap";
        var subDir = Path.Combine(sessionDir, sessionId, "subagents");
        Directory.CreateDirectory(subDir);

        var transcriptLines = new List<string>();
        for (var i = 0; i < 60; i++)
        {
            transcriptLines.Add($$$"""{"type":"user","uuid":"u{{{i}}}","message":{"content":"Prompt {{{i}}}"}}""");
        }

        var transcriptPath = Path.Combine(sessionDir, $"{sessionId}.jsonl");
        File.WriteAllLines(transcriptPath, transcriptLines);
        File.WriteAllText(Path.Combine(subDir, "agent-abc123.jsonl"), """{"type":"user","uuid":"su1","message":{"content":"sub prompt"}}""" + "\n");
        File.WriteAllText(Path.Combine(subDir, "agent-abc123.meta.json"), """{"agentType":"Explore","description":"Find files","toolUseId":"toolu_1"}""");
        try
        {
            var record = new AgentRecord
            {
                Name = "BigAgent",
                SessionId = sessionId,
                WorkingDirectory = workDir
            };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, dispatch: a => a());
            agent.MarkTranscriptDeferred(projectsDir);

            using var window = new ConversationDisplayWindow(agent.Items);
            Assert.Empty(window.VisibleItems);

            await agent.EnsureTranscriptLoadedAsync();

            Assert.Equal(60, agent.Items.Count);
            Assert.Equal(ConversationDisplayWindow.DefaultInitialTailCount, window.VisibleItems.Count);
            Assert.Equal(30, window.StartIndex);
            Assert.Single(agent.Subagents);
            Assert.Equal("Find files", agent.Subagents[0].Name);
            Assert.Equal("Explore", agent.Subagents[0].SubagentType);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
