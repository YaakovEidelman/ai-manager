using System.Globalization;
using System.Text;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.Models;

public sealed partial class RawJsonEntry : ObservableObject
{
    public const int AsyncFormatCharThreshold = 16_384;
    public const int DefaultDisplayCharLimit = 24_000;
    public const int SearchRawScanCharLimit = 65_536;

    private static readonly JsonSerializerOptions IndentedOptions = new()
    {
        WriteIndented = true
    };

    private string? _prettyJson;

    public int SequenceNumber { get; init; }
    public DateTimeOffset Timestamp { get; init; }
    public required string RawJson { get; init; }
    public required string EventType { get; init; }
    public string? Subtype { get; init; }
    public string? ParentToolUseId { get; init; }
    public required string PreviewText { get; init; }
    public int ByteCount { get; init; }
    public required string SizeLabel { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    public string BadgeText => string.IsNullOrWhiteSpace(Subtype) ? EventType : $"{EventType}:{Subtype}";
    public string SequenceLabel => $"#{SequenceNumber}";
    public string TimestampText => Timestamp.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture);
    public bool IsPrettyCached => Volatile.Read(ref _prettyJson) is not null;
    public bool IsLargePayload => RawJson.Length > AsyncFormatCharThreshold;

    public bool IsLlmOutput =>
        string.Equals(EventType, "assistant", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(EventType, "result", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(EventType, "stream_event", StringComparison.OrdinalIgnoreCase);

    public string TooltipText => string.IsNullOrWhiteSpace(PreviewText)
        ? $"#{SequenceNumber} · {BadgeText}"
        : $"#{SequenceNumber} · {BadgeText}\n{PreviewText}";

    public string PrettyJson
    {
        get
        {
            var cached = Volatile.Read(ref _prettyJson);
            if (cached is not null)
            {
                return cached;
            }

            string formatted;
            try
            {
                using var doc = JsonDocument.Parse(RawJson);
                formatted = JsonSerializer.Serialize(doc.RootElement, IndentedOptions);
            }
            catch
            {
                formatted = RawJson;
            }

            Volatile.Write(ref _prettyJson, formatted);
            return formatted;
        }
    }

    public static (string DisplayText, bool IsTruncated) SliceForDisplay(string fullText, int maxChars = DefaultDisplayCharLimit)
    {
        if (string.IsNullOrEmpty(fullText) || fullText.Length <= maxChars)
        {
            return (fullText, false);
        }

        var cut = maxChars;
        var minCut = Math.Max(0, maxChars - 200);
        for (var i = maxChars - 1; i >= minCut; i--)
        {
            if (fullText[i] == '\n')
            {
                cut = i;
                break;
            }
        }

        return (fullText[..cut], true);
    }

    public bool MatchesSearch(string query)
    {
        if (string.IsNullOrEmpty(query))
        {
            return true;
        }

        if (BadgeText.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            PreviewText.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (RawJson.Length <= SearchRawScanCharLimit)
        {
            return RawJson.Contains(query, StringComparison.OrdinalIgnoreCase);
        }

        return RawJson.AsSpan(0, SearchRawScanCharLimit).Contains(query.AsSpan(), StringComparison.OrdinalIgnoreCase);
    }

    public string FilterCategory => EventType.ToLowerInvariant() switch
    {
        "assistant" => "assistant",
        "result" => "result",
        "system" => "system",
        "user" => "user",
        "control_request" or "control_response" => "control",
        _ => "other"
    };

    public static RawJsonEntry Parse(string rawLine, int sequenceNumber, DateTimeOffset? fallbackTimestamp = null)
    {
        var effectiveTimestamp = fallbackTimestamp ?? DateTimeOffset.UtcNow;
        var byteCount = Encoding.UTF8.GetByteCount(rawLine);
        var sizeLabel = FormatByteSize(byteCount);

        try
        {
            using var doc = JsonDocument.Parse(rawLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new RawJsonEntry
                {
                    SequenceNumber = sequenceNumber,
                    Timestamp = effectiveTimestamp,
                    RawJson = rawLine,
                    EventType = "raw",
                    PreviewText = NormalizePreview(rawLine),
                    ByteCount = byteCount,
                    SizeLabel = sizeLabel
                };
            }

            var eventType = GetString(root, "type");
            if (string.IsNullOrWhiteSpace(eventType))
            {
                eventType = "raw";
            }

            var subtype = GetString(root, "subtype");
            var parentToolUseId = GetString(root, "parent_tool_use_id");
            if (string.IsNullOrEmpty(parentToolUseId) &&
                root.TryGetProperty("request", out var reqForParent) &&
                reqForParent.ValueKind == JsonValueKind.Object)
            {
                parentToolUseId = GetString(reqForParent, "parent_tool_use_id");
            }

            var timestampText = GetString(root, "timestamp");
            var timestamp = DateTimeOffset.TryParse(
                timestampText,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var parsedTimestamp)
                ? parsedTimestamp
                : effectiveTimestamp;

            var preview = BuildPreview(root, eventType, subtype, rawLine);

            return new RawJsonEntry
            {
                SequenceNumber = sequenceNumber,
                Timestamp = timestamp,
                RawJson = rawLine,
                EventType = eventType,
                Subtype = subtype,
                ParentToolUseId = parentToolUseId,
                PreviewText = preview,
                ByteCount = byteCount,
                SizeLabel = sizeLabel
            };
        }
        catch
        {
            return new RawJsonEntry
            {
                SequenceNumber = sequenceNumber,
                Timestamp = effectiveTimestamp,
                RawJson = rawLine,
                EventType = "raw",
                PreviewText = NormalizePreview(rawLine),
                ByteCount = byteCount,
                SizeLabel = sizeLabel
            };
        }
    }

    private static string FormatByteSize(int bytes)
    {
        return bytes < 1024
            ? $"{bytes} B"
            : string.Create(CultureInfo.InvariantCulture, $"{bytes / 1024.0:0.0} KB");
    }

    private static string BuildPreview(JsonElement root, string eventType, string? subtype, string rawLine)
    {
        return eventType.ToLowerInvariant() switch
        {
            "assistant" => BuildAssistantPreview(root, rawLine),
            "result" => BuildResultPreview(root, subtype, rawLine),
            "system" => BuildSystemPreview(root, subtype, rawLine),
            "user" => BuildUserPreview(root, rawLine),
            "control_request" => BuildControlRequestPreview(root, rawLine),
            "control_response" => BuildControlResponsePreview(root, rawLine),
            _ => NormalizePreview(rawLine)
        };
    }

    private static string BuildAssistantPreview(JsonElement root, string rawLine)
    {
        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
        {
            var topModel = GetString(root, "model");
            return NormalizePreview(string.IsNullOrWhiteSpace(topModel) ? rawLine : topModel);
        }

        var textParts = new List<string>();
        var toolNames = new List<string>();

        if (msg.TryGetProperty("content", out var content))
        {
            if (content.ValueKind == JsonValueKind.String)
            {
                var str = content.GetString();
                if (!string.IsNullOrWhiteSpace(str))
                {
                    textParts.Add(str);
                }
            }
            else if (content.ValueKind == JsonValueKind.Array)
            {
                foreach (var block in content.EnumerateArray())
                {
                    if (block.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var blockType = GetString(block, "type");
                    if (string.Equals(blockType, "text", StringComparison.Ordinal))
                    {
                        var text = GetString(block, "text");
                        if (!string.IsNullOrWhiteSpace(text))
                        {
                            textParts.Add(text);
                        }
                    }
                    else if (string.Equals(blockType, "tool_use", StringComparison.Ordinal))
                    {
                        var name = GetString(block, "name");
                        if (!string.IsNullOrWhiteSpace(name))
                        {
                            toolNames.Add(name);
                        }
                    }
                }
            }
        }

        if (textParts.Count > 0 && toolNames.Count > 0)
        {
            var combinedText = string.Join(" ", textParts);
            var toolsSummary = $"tool_use: {string.Join(", ", toolNames)}";
            return NormalizePreview($"{combinedText} ({toolsSummary})");
        }

        if (textParts.Count > 0)
        {
            return NormalizePreview(string.Join(" ", textParts));
        }

        if (toolNames.Count > 0)
        {
            return NormalizePreview($"tool_use: {string.Join(", ", toolNames)}");
        }

        var model = GetString(msg, "model") ?? GetString(root, "model");
        return NormalizePreview(string.IsNullOrWhiteSpace(model) ? rawLine : model);
    }

    private static string BuildResultPreview(JsonElement root, string? subtype, string rawLine)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(subtype))
        {
            parts.Add(subtype);
        }

        if (GetBool(root, "is_error"))
        {
            parts.Add("is_error=true");
        }

        if (root.TryGetProperty("total_cost_usd", out var costEl) &&
            costEl.ValueKind == JsonValueKind.Number &&
            costEl.TryGetDouble(out var cost))
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"${cost:0.####}"));
        }

        var resultText = GetString(root, "result");
        if (!string.IsNullOrWhiteSpace(resultText))
        {
            parts.Add(resultText);
        }

        return parts.Count > 0
            ? NormalizePreview(string.Join(" · ", parts))
            : NormalizePreview(rawLine);
    }

    private static string BuildSystemPreview(JsonElement root, string? subtype, string rawLine)
    {
        var parts = new List<string>();

        if (!string.IsNullOrWhiteSpace(subtype))
        {
            parts.Add(subtype);
        }

        var model = GetString(root, "model");
        if (!string.IsNullOrWhiteSpace(model))
        {
            parts.Add(model);
        }

        var taskId = GetString(root, "task_id");
        if (!string.IsNullOrWhiteSpace(taskId))
        {
            parts.Add(taskId);
        }

        var summary = GetString(root, "summary") ?? GetString(root, "description");
        if (!string.IsNullOrWhiteSpace(summary))
        {
            parts.Add(summary);
        }

        return parts.Count > 0
            ? NormalizePreview(string.Join(" · ", parts))
            : NormalizePreview(rawLine);
    }

    private static string BuildUserPreview(JsonElement root, string rawLine)
    {
        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
        {
            return NormalizePreview(rawLine);
        }

        if (!msg.TryGetProperty("content", out var content))
        {
            return NormalizePreview(rawLine);
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            var str = content.GetString();
            return NormalizePreview(string.IsNullOrWhiteSpace(str) ? rawLine : str);
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return NormalizePreview(rawLine);
        }

        var textParts = new List<string>();
        var toolResultCount = 0;

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var blockType = GetString(block, "type");
            if (string.Equals(blockType, "text", StringComparison.Ordinal))
            {
                var text = GetString(block, "text");
                if (!string.IsNullOrWhiteSpace(text))
                {
                    textParts.Add(text);
                }
            }
            else if (string.Equals(blockType, "tool_result", StringComparison.Ordinal))
            {
                toolResultCount++;
            }
        }

        if (textParts.Count > 0 && toolResultCount > 0)
        {
            return NormalizePreview($"{string.Join(" ", textParts)} (tool_result: {toolResultCount})");
        }

        if (textParts.Count > 0)
        {
            return NormalizePreview(string.Join(" ", textParts));
        }

        if (toolResultCount > 0)
        {
            return NormalizePreview($"tool_result: {toolResultCount}");
        }

        return NormalizePreview(rawLine);
    }

    private static string BuildControlRequestPreview(JsonElement root, string rawLine)
    {
        if (!root.TryGetProperty("request", out var req) || req.ValueKind != JsonValueKind.Object)
        {
            return NormalizePreview(rawLine);
        }

        var parts = new List<string>();
        var reqSubtype = GetString(req, "subtype");
        if (!string.IsNullOrWhiteSpace(reqSubtype))
        {
            parts.Add(reqSubtype);
        }

        var toolName = GetString(req, "tool_name");
        if (!string.IsNullOrWhiteSpace(toolName))
        {
            parts.Add(toolName);
        }

        return parts.Count > 0
            ? NormalizePreview(string.Join(" · ", parts))
            : NormalizePreview(rawLine);
    }

    private static string BuildControlResponsePreview(JsonElement root, string rawLine)
    {
        if (!root.TryGetProperty("response", out var resp) || resp.ValueKind != JsonValueKind.Object)
        {
            return NormalizePreview(rawLine);
        }

        var parts = new List<string>();
        var respSubtype = GetString(resp, "subtype");
        if (!string.IsNullOrWhiteSpace(respSubtype))
        {
            parts.Add(respSubtype);
        }

        var reqId = GetString(resp, "request_id");
        if (!string.IsNullOrWhiteSpace(reqId))
        {
            parts.Add(reqId);
        }

        return parts.Count > 0
            ? NormalizePreview(string.Join(" · ", parts))
            : NormalizePreview(rawLine);
    }

    private static string NormalizePreview(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var singleLine = text
            .Replace('\r', ' ')
            .Replace('\n', ' ')
            .Replace('\t', ' ')
            .Trim();

        if (singleLine.Length <= 120)
        {
            return singleLine;
        }

        return string.Concat(singleLine.AsSpan(0, 117), "...");
    }

    private static string? GetString(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static bool GetBool(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.True;
    }
}

public sealed class RawJsonRailItem
{
    public required RawJsonEntry Entry { get; init; }
    public required string TooltipText { get; init; }
    public bool IsLlmOutput { get; init; }

    public static List<RawJsonRailItem> BuildRailItems(IReadOnlyList<RawJsonEntry> entries, int maxVisible = 12)
    {
        if (entries.Count == 0 || maxVisible <= 0)
        {
            return [];
        }

        var start = Math.Max(0, entries.Count - maxVisible);
        var result = new List<RawJsonRailItem>(entries.Count - start);
        for (var i = start; i < entries.Count; i++)
        {
            var entry = entries[i];
            result.Add(new RawJsonRailItem
            {
                Entry = entry,
                TooltipText = entry.TooltipText,
                IsLlmOutput = entry.IsLlmOutput
            });
        }

        return result;
    }
}
