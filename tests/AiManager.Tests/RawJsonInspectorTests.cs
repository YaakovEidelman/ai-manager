using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Text;
using System.Text.Json;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class RawJsonInspectorTests
{
    [Fact]
    public void Parse_AssistantTextAndToolUse_ExtractsMetadataAndPreview()
    {
        var raw = JsonSerializer.Serialize(new
        {
            type = "assistant",
            timestamp = "2026-12-14T10:15:30Z",
            message = new
            {
                model = "claude-opus-5-5",
                content = new object[]
                {
                    new { type = "text", text = "Checking\tfiles\nnow." },
                    new { type = "tool_use", id = "toolu_1", name = "Read" },
                    new { type = "tool_use", id = "toolu_2", name = "Bash" }
                }
            }
        });

        var entry = RawJsonEntry.Parse(raw, 4);

        Assert.Equal(4, entry.SequenceNumber);
        Assert.Equal("#4", entry.SequenceLabel);
        Assert.Equal("assistant", entry.EventType);
        Assert.Null(entry.Subtype);
        Assert.Equal("assistant", entry.BadgeText);
        Assert.Equal("assistant", entry.FilterCategory);
        Assert.True(entry.IsLlmOutput);
        Assert.Equal(DateTimeOffset.Parse("2026-12-14T10:15:30Z"), entry.Timestamp);
        Assert.Contains("Checking files now.", entry.PreviewText);
        Assert.Contains("tool_use: Read, Bash", entry.PreviewText);
        Assert.DoesNotContain('\n', entry.PreviewText);
        Assert.DoesNotContain('\t', entry.PreviewText);
        Assert.True(entry.PreviewText.Length <= 120);
    }

    [Fact]
    public void Parse_Result_ExtractsMetadataAndCostSummary()
    {
        var raw = JsonSerializer.Serialize(new
        {
            type = "result",
            subtype = "success",
            is_error = false,
            total_cost_usd = 0.0425,
            result = "Completed all updates."
        });

        var fallback = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var entry = RawJsonEntry.Parse(raw, 12, fallback);

        Assert.Equal("result", entry.EventType);
        Assert.Equal("success", entry.Subtype);
        Assert.Equal("result:success", entry.BadgeText);
        Assert.Equal("result", entry.FilterCategory);
        Assert.True(entry.IsLlmOutput);
        Assert.Equal(fallback, entry.Timestamp);
        Assert.Contains("success", entry.PreviewText);
        Assert.Contains("$0.0425", entry.PreviewText);
        Assert.Contains("Completed all updates.", entry.PreviewText);
    }

    [Fact]
    public void Parse_SystemInit_ExtractsSubtypeAndModel()
    {
        var raw = JsonSerializer.Serialize(new
        {
            type = "system",
            subtype = "init",
            model = "claude-sonnet-4-5",
            session_id = "sess-123"
        });

        var entry = RawJsonEntry.Parse(raw, 1);

        Assert.Equal("system", entry.EventType);
        Assert.Equal("init", entry.Subtype);
        Assert.Equal("system:init", entry.BadgeText);
        Assert.Equal("system", entry.FilterCategory);
        Assert.False(entry.IsLlmOutput);
        Assert.Contains("init", entry.PreviewText);
        Assert.Contains("claude-sonnet-4-5", entry.PreviewText);
    }

    [Fact]
    public void Parse_ControlRequest_SetsControlCategoryAndPreview()
    {
        var raw = JsonSerializer.Serialize(new
        {
            type = "control_request",
            request_id = "req_1",
            request = new
            {
                subtype = "can_use_tool",
                tool_name = "Bash",
                parent_tool_use_id = "toolu_parent_req"
            }
        });

        var entry = RawJsonEntry.Parse(raw, 7);

        Assert.Equal("control_request", entry.EventType);
        Assert.Equal("control", entry.FilterCategory);
        Assert.False(entry.IsLlmOutput);
        Assert.Equal("toolu_parent_req", entry.ParentToolUseId);
        Assert.Contains("can_use_tool", entry.PreviewText);
        Assert.Contains("Bash", entry.PreviewText);
    }

    [Fact]
    public void Parse_UserTextAndToolResult_SummarizesBothVariants()
    {
        var textRaw = JsonSerializer.Serialize(new
        {
            type = "user",
            message = new
            {
                role = "user",
                content = "Please summarize the diff."
            }
        });

        var toolResultRaw = JsonSerializer.Serialize(new
        {
            type = "user",
            message = new
            {
                role = "user",
                content = new object[]
                {
                    new { type = "tool_result", tool_use_id = "toolu_1", content = "ok" },
                    new { type = "tool_result", tool_use_id = "toolu_2", content = "done" }
                }
            }
        });

        var textEntry = RawJsonEntry.Parse(textRaw, 2);
        var toolResultEntry = RawJsonEntry.Parse(toolResultRaw, 3);

        Assert.Equal("user", textEntry.FilterCategory);
        Assert.False(textEntry.IsLlmOutput);
        Assert.Equal("Please summarize the diff.", textEntry.PreviewText);

        Assert.Equal("user", toolResultEntry.FilterCategory);
        Assert.Contains("tool_result", toolResultEntry.PreviewText);
        Assert.Contains("2", toolResultEntry.PreviewText);
    }

    [Fact]
    public void Parse_MalformedRawText_FallsBackToRawWithoutThrowing()
    {
        var malformed = "{ \"type\": \"assistant\", \"broken\": ";
        var fallback = new DateTimeOffset(2026, 12, 14, 9, 30, 0, TimeSpan.Zero);

        var entry = RawJsonEntry.Parse(malformed, 99, fallback);

        Assert.Equal("raw", entry.EventType);
        Assert.Equal("other", entry.FilterCategory);
        Assert.False(entry.IsLlmOutput);
        Assert.Equal(fallback, entry.Timestamp);
        Assert.Equal(malformed.Trim(), entry.PreviewText);
        Assert.Equal(malformed, entry.PrettyJson);
    }

    [Fact]
    public void Parse_ExtractsParentToolUseIdFromRoot()
    {
        var raw = JsonSerializer.Serialize(new
        {
            type = "assistant",
            parent_tool_use_id = "toolu_subagent_42",
            message = new
            {
                content = new object[]
                {
                    new { type = "text", text = "Subagent reply." }
                }
            }
        });

        var entry = RawJsonEntry.Parse(raw, 5);

        Assert.Equal("toolu_subagent_42", entry.ParentToolUseId);
    }

    [Fact]
    public void PrettyJson_IndentsValidJsonLazilyAndCachesResult()
    {
        var raw = "{\"type\":\"system\",\"subtype\":\"init\"}";
        var entry = RawJsonEntry.Parse(raw, 1);

        var first = entry.PrettyJson;
        var second = entry.PrettyJson;

        Assert.Same(first, second);
        Assert.Contains("\n", first);
        Assert.Contains("  \"type\": \"system\"", first);
    }

    [Fact]
    public void SizeLabel_FormatsBytesAndKilobytes()
    {
        var small = RawJsonEntry.Parse("{\"type\":\"user\"}", 1);
        var largePayload = new string('a', 1500);
        var large = RawJsonEntry.Parse($"{{\"type\":\"user\",\"text\":\"{largePayload}\"}}", 2);

        Assert.Equal($"{Encoding.UTF8.GetByteCount(small.RawJson)} B", small.SizeLabel);
        Assert.EndsWith(" KB", large.SizeLabel);
    }

    [Fact]
    public void BuildRailItems_CapsAtTwelveAndPreservesChronologicalOrder()
    {
        var entries = new List<RawJsonEntry>();
        for (var i = 1; i <= 20; i++)
        {
            var type = i % 2 == 0 ? "assistant" : "user";
            var json = $"{{\"type\":\"{type}\",\"message\":{{\"content\":\"msg {i}\"}}}}";
            entries.Add(RawJsonEntry.Parse(json, i));
        }

        var rail = RawJsonRailItem.BuildRailItems(entries);

        Assert.Equal(12, rail.Count);
        Assert.Equal(9, rail[0].Entry.SequenceNumber);
        Assert.Equal(20, rail[^1].Entry.SequenceNumber);
        for (var i = 0; i < rail.Count; i++)
        {
            Assert.Equal(9 + i, rail[i].Entry.SequenceNumber);
            Assert.Equal(rail[i].Entry.TooltipText, rail[i].TooltipText);
            Assert.Equal(rail[i].Entry.IsLlmOutput, rail[i].IsLlmOutput);
        }
    }

    [Fact]
    public void TranscriptLoader_LoadFromFile_InvokesOnRawLineForEveryNonEmptyLine()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"ai-manager-raw-{Guid.NewGuid():N}.jsonl");
        try
        {
            var line1 = JsonSerializer.Serialize(new
            {
                type = "system",
                subtype = "init",
                session_id = "sess-raw-test"
            });
            var line2 = JsonSerializer.Serialize(new
            {
                type = "user",
                uuid = "u1",
                message = new { role = "user", content = "Hello" }
            });
            var line3 = JsonSerializer.Serialize(new
            {
                type = "assistant",
                uuid = "a1",
                message = new
                {
                    content = new object[]
                    {
                        new { type = "text", text = "Hi there" }
                    }
                }
            });

            File.WriteAllText(tempFile, $"{line1}\n\n   \n{line2}\n{line3}\n");

            var items = new ObservableCollection<ConversationItem>();
            var builder = new ConversationBuilder();
            var captured = new List<string>();

            TranscriptLoader.LoadFromFile(tempFile, items, builder, onRawLine: line => captured.Add(line));

            Assert.Equal(3, captured.Count);
            Assert.Equal(line1, captured[0]);
            Assert.Equal(line2, captured[1]);
            Assert.Equal(line3, captured[2]);
            Assert.NotEmpty(items);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public void AgentViewModel_RecordRawJsonLine_CapsAt500_AndForwardsToSubagent()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "raw-cap", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var toolUseJson = """{"type":"assistant","uuid":"a-sub","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_sub_1","name":"Agent","input":{"description":"Helper","subagent_type":"Explore","prompt":"Inspect"}}]}}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(toolUseJson))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        var sub = Assert.Single(agent.Subagents);

        for (var i = 1; i <= 505; i++)
        {
            var line = JsonSerializer.Serialize(new
            {
                type = i % 2 == 0 ? "assistant" : "user",
                message = new { content = $"msg-{i}" }
            });
            agent.RecordRawJsonLine(line);
        }

        Assert.Equal(500, agent.RawJsonEntries.Count);
        Assert.Equal("500", agent.RawJsonCountText);
        Assert.True(agent.HasRawJsonEntries);
        Assert.Equal(6, agent.RawJsonEntries[0].SequenceNumber);
        Assert.Equal(505, agent.RawJsonEntries[^1].SequenceNumber);
        Assert.Equal(12, agent.RawJsonRailItems.Count);
        Assert.Equal(494, agent.RawJsonRailItems[0].Entry.SequenceNumber);
        Assert.Equal(505, agent.RawJsonRailItems[^1].Entry.SequenceNumber);

        var subLine = JsonSerializer.Serialize(new
        {
            type = "assistant",
            parent_tool_use_id = "toolu_sub_1",
            message = new
            {
                content = new object[]
                {
                    new { type = "text", text = "Subagent output" }
                }
            }
        });
        agent.RecordRawJsonLine(subLine);

        var subEntry = Assert.Single(sub.RawJsonEntries);
        Assert.Equal("assistant", subEntry.EventType);
        Assert.Contains("Subagent output", subEntry.PreviewText);
        Assert.Single(sub.RawJsonRailItems);
        Assert.True(sub.HasRawJsonEntries);
    }

    [Fact]
    public void AgentViewModel_LoadTranscriptFromPath_PopulatesRawJsonEntries()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"ai-manager-load-raw-{Guid.NewGuid():N}.jsonl");
        try
        {
            var lines = new[]
            {
                """{"type":"system","subtype":"init","session_id":"s-1","model":"claude-sonnet-4-5"}""",
                """{"type":"user","uuid":"u-1","message":{"role":"user","content":"Check tests"}}""",
                """{"type":"assistant","uuid":"a-1","message":{"role":"assistant","content":[{"type":"text","text":"Running tests"}]}}"""
            };
            File.WriteAllLines(tempFile, lines);

            var agent = new AgentViewModel(
                new AgentRecord { Id = "raw-load", Name = "loader", WorkingDirectory = "/tmp" },
                _ => { },
                _ => { },
                action => action());

            agent.LoadTranscriptFromPath(tempFile);

            Assert.Equal(3, agent.RawJsonEntries.Count);
            Assert.Equal("system", agent.RawJsonEntries[0].EventType);
            Assert.Equal("user", agent.RawJsonEntries[1].EventType);
            Assert.Equal("assistant", agent.RawJsonEntries[2].EventType);
            Assert.Equal(3, agent.RawJsonRailItems.Count);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task MainViewModel_OpenRawJsonInspector_FiltersTogglesAndClosesCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-raw-vm-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(workDir);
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
            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "json-test";
            await vm.CreateAgentAsync();

            var agent = Assert.Single(vm.DoneAgents);
            vm.SelectAgent(agent);

            agent.RecordRawJsonLine("""{"type":"system","subtype":"init","model":"claude-sonnet-4-5"}""");
            agent.RecordRawJsonLine("""{"type":"assistant","message":{"content":[{"type":"text","text":"Alpha keyword here"}]}}""");
            agent.RecordRawJsonLine("""{"type":"result","subtype":"success","total_cost_usd":0.01,"result":"Done"}""");

            vm.OpenRawJsonInspector();

            Assert.True(vm.IsRawJsonModalOpen);
            Assert.Equal(3, vm.FilteredRawJsonEntries.Count);
            Assert.NotNull(vm.SelectedRawJsonEntry);
            Assert.Equal(3, vm.SelectedRawJsonEntry!.SequenceNumber);
            Assert.True(vm.IsRawJsonPretty);
            Assert.Equal("pretty", vm.RawJsonFormatToggleLabel);
            Assert.Contains("\n", vm.SelectedRawJsonDisplayText);

            vm.ToggleRawJsonFormatCommand.Execute(null);
            Assert.False(vm.IsRawJsonPretty);
            Assert.Equal("raw", vm.RawJsonFormatToggleLabel);
            Assert.DoesNotContain("\n", vm.SelectedRawJsonDisplayText);

            vm.SetRawJsonCategoryFilterCommand.Execute("assistant");
            var assistantOnly = Assert.Single(vm.FilteredRawJsonEntries);
            Assert.Equal("assistant", assistantOnly.EventType);

            vm.SetRawJsonCategoryFilterCommand.Execute("all");
            vm.RawJsonSearchText = "Alpha";
            var searchMatch = Assert.Single(vm.FilteredRawJsonEntries);
            Assert.Equal(2, searchMatch.SequenceNumber);

            vm.CloseRawJsonModal();
            Assert.False(vm.IsRawJsonModalOpen);
            Assert.Empty(vm.FilteredRawJsonEntries);
            Assert.Null(vm.SelectedRawJsonEntry);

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
    public void AgentViewModel_LoadTranscriptFromPath_600Lines_CapsAt500WithAccurateSequencesAnd12RailItems()
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"ai-manager-600-{Guid.NewGuid():N}.jsonl");
        try
        {
            var lines = new string[600];
            for (var i = 0; i < 600; i++)
            {
                lines[i] = $"{{\"type\":\"assistant\",\"message\":{{\"content\":[{{\"type\":\"text\",\"text\":\"line-{i + 1}\"}}]}}}}";
            }

            File.WriteAllLines(tempFile, lines);

            var agent = new AgentViewModel(
                new AgentRecord { Id = "raw-600", Name = "batch", WorkingDirectory = "/tmp" },
                _ => { },
                _ => { },
                action => action());

            agent.LoadTranscriptFromPath(tempFile);

            Assert.Equal(500, agent.RawJsonEntries.Count);
            Assert.Equal(101, agent.RawJsonEntries[0].SequenceNumber);
            Assert.Equal(600, agent.RawJsonEntries[^1].SequenceNumber);
            Assert.Equal(12, agent.RawJsonRailItems.Count);
            Assert.Equal(589, agent.RawJsonRailItems[0].Entry.SequenceNumber);
            Assert.Equal(600, agent.RawJsonRailItems[^1].Entry.SequenceNumber);
        }
        finally
        {
            if (File.Exists(tempFile))
            {
                File.Delete(tempFile);
            }
        }
    }

    [Fact]
    public async Task MainViewModel_LargePayload_TruncatesDisplayPreservesCopyAndAppendsIncrementally()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-raw-large-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(workDir);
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
            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "json-large";
            await vm.CreateAgentAsync();

            var agent = Assert.Single(vm.DoneAgents);
            vm.SelectAgent(agent);

            var largeBody = new string('x', 30_000);
            var largeLine = JsonSerializer.Serialize(new
            {
                type = "assistant",
                message = new
                {
                    content = new object[]
                    {
                        new { type = "text", text = largeBody }
                    }
                }
            });
            agent.RecordRawJsonLine(largeLine);

            vm.OpenRawJsonInspector();

            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (vm.IsSelectedRawJsonLoading && DateTime.UtcNow < deadline)
            {
                await Task.Delay(15);
            }

            Assert.False(vm.IsSelectedRawJsonLoading);
            Assert.True(vm.IsSelectedRawJsonTruncated);
            Assert.True(vm.SelectedRawJsonDisplayText.Length <= RawJsonEntry.DefaultDisplayCharLimit);
            Assert.True(vm.SelectedRawJsonCopyText.Length > RawJsonEntry.DefaultDisplayCharLimit);
            Assert.Contains(largeBody, vm.SelectedRawJsonCopyText);

            vm.ShowFullRawJsonPayloadCommand.Execute(null);
            Assert.False(vm.IsSelectedRawJsonTruncated);
            Assert.Contains(largeBody, vm.SelectedRawJsonDisplayText);

            var actions = new List<NotifyCollectionChangedAction>();
            vm.FilteredRawJsonEntries.CollectionChanged += (_, e) => actions.Add(e.Action);

            agent.RecordRawJsonLine("""{"type":"result","subtype":"success","result":"ok"}""");

            Assert.Contains(NotifyCollectionChangedAction.Add, actions);
            Assert.DoesNotContain(NotifyCollectionChangedAction.Reset, actions);
            Assert.Equal(2, vm.FilteredRawJsonEntries.Count);

            vm.CloseRawJsonModal();
            Assert.Empty(vm.FilteredRawJsonEntries);
            Assert.Null(vm.SelectedRawJsonEntry);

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
}
