using System.Collections.ObjectModel;
using System.Text.Json;
using AiManager.Models;

namespace AiManager.Services;

public sealed record HistoricalSubagentSnapshot(
    string FilePath,
    string TaskId,
    string ToolUseId,
    string Description,
    string SubagentType,
    int SpawnDepth,
    string? ParentSubagentId);

public sealed class ParsedTranscriptSnapshot
{
    public required List<ConversationItem> Items { get; init; }
    public required List<ClaudeEvent> MetadataEvents { get; init; }
    public required List<string> TailRawLines { get; init; }
    public required int TotalRawLines { get; init; }
    public required ConversationBuilder Builder { get; init; }
    public List<HistoricalSubagentSnapshot> HistoricalSubagents { get; init; } = [];
}

public static class TranscriptLoader
{
    public static ParsedTranscriptSnapshot ParseFileOffThread(
        string transcriptPath,
        int maxRawJsonLines = RawJsonBuffer.MaxEntries,
        string? sessionId = null,
        bool acceptSubagentEvents = false)
    {
        var builder = new ConversationBuilder(acceptSubagentEvents) { EnableLiveReveal = false };
        var tempItems = new ObservableCollection<ConversationItem>();
        var metadataEvents = new List<ClaudeEvent>();
        var pendingLines = new Queue<string>(maxRawJsonLines + 1);
        var totalLines = 0;

        if (File.Exists(transcriptPath))
        {
            using var stream = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);

            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                totalLines++;
                pendingLines.Enqueue(line);
                if (pendingLines.Count > maxRawJsonLines)
                {
                    pendingLines.Dequeue();
                }

                var events = ClaudeProtocol.ParseStreamLine(line);
                foreach (var ev in events)
                {
                    builder.Apply(tempItems, ev);
                    metadataEvents.Add(ev);
                }
            }

            builder.CompletePendingTurn(tempItems, markAsTrailing: true);
        }

        var historicalSubagents = !string.IsNullOrWhiteSpace(sessionId)
            ? ScanHistoricalSubagents(transcriptPath, sessionId)
            : [];

        return new ParsedTranscriptSnapshot
        {
            Items = [.. tempItems],
            MetadataEvents = metadataEvents,
            TailRawLines = [.. pendingLines],
            TotalRawLines = totalLines,
            Builder = builder,
            HistoricalSubagents = historicalSubagents
        };
    }

    public static List<HistoricalSubagentSnapshot> ScanHistoricalSubagents(string parentTranscriptPath, string? sessionId)
    {
        var parentDir = Path.GetDirectoryName(parentTranscriptPath);
        if (string.IsNullOrWhiteSpace(parentDir) || string.IsNullOrWhiteSpace(sessionId))
        {
            return [];
        }

        var subDir = Path.Combine(parentDir, sessionId, "subagents");
        if (!Directory.Exists(subDir))
        {
            return [];
        }

        List<string> jsonlFiles;
        try
        {
            jsonlFiles = Directory.EnumerateFiles(subDir, "agent-*.jsonl", SearchOption.TopDirectoryOnly)
                .OrderBy(f => File.GetLastWriteTimeUtc(f))
                .ToList();
        }
        catch
        {
            return [];
        }

        var result = new List<HistoricalSubagentSnapshot>(jsonlFiles.Count);
        foreach (var filePath in jsonlFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(filePath);
            var taskId = fileName.StartsWith("agent-", StringComparison.Ordinal) ? fileName[6..] : fileName;
            var metaPath = Path.Combine(subDir, $"{fileName}.meta.json");

            var subagentType = "Agent";
            var description = taskId;
            var toolUseId = taskId;
            var spawnDepth = 1;
            string? parentSubagentId = null;

            if (File.Exists(metaPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("agentType", out var at) && at.ValueKind == JsonValueKind.String)
                    {
                        subagentType = at.GetString() ?? subagentType;
                    }

                    if (root.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String)
                    {
                        description = desc.GetString() ?? description;
                    }

                    if (root.TryGetProperty("toolUseId", out var tuid) && tuid.ValueKind == JsonValueKind.String)
                    {
                        toolUseId = tuid.GetString() ?? toolUseId;
                    }

                    if (root.TryGetProperty("spawnDepth", out var sd) && sd.ValueKind == JsonValueKind.Number && sd.TryGetInt32(out var depth))
                    {
                        spawnDepth = depth;
                    }

                    parentSubagentId = ReadOptionalString(root, "parentToolUseId")
                        ?? ReadOptionalString(root, "parent_tool_use_id")
                        ?? ReadOptionalString(root, "parentTaskId")
                        ?? ReadOptionalString(root, "parentAgentId");
                }
                catch
                {
                }
            }

            result.Add(new HistoricalSubagentSnapshot(
                filePath,
                taskId,
                toolUseId,
                description,
                subagentType,
                spawnDepth,
                parentSubagentId));
        }

        return result;
    }

    private static string? ReadOptionalString(JsonElement root, string propName)
    {
        return root.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    public static void LoadFromFile(
        string transcriptPath,
        ObservableCollection<ConversationItem> targetItems,
        ConversationBuilder builder,
        Action<ClaudeEvent>? onMetadataEvent = null,
        Action<string>? onRawLine = null)
    {
        builder.Reset();
        targetItems.Clear();

        if (!File.Exists(transcriptPath))
        {
            return;
        }

        var prevLiveReveal = builder.EnableLiveReveal;
        builder.EnableLiveReveal = false;
        try
        {
            using var stream = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream);

            while (reader.ReadLine() is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                onRawLine?.Invoke(line);

                var events = ClaudeProtocol.ParseStreamLine(line);
                foreach (var ev in events)
                {
                    builder.Apply(targetItems, ev);
                    onMetadataEvent?.Invoke(ev);
                }
            }

            builder.CompletePendingTurn(targetItems, markAsTrailing: true);
        }
        finally
        {
            builder.EnableLiveReveal = prevLiveReveal;
        }
    }
}
