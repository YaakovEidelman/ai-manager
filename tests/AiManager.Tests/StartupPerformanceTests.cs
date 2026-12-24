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
}
