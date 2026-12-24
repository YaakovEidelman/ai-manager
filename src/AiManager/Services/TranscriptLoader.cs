using System.Collections.ObjectModel;
using AiManager.Models;

namespace AiManager.Services;

public sealed class ParsedTranscriptSnapshot
{
    public required List<ConversationItem> Items { get; init; }
    public required List<ClaudeEvent> MetadataEvents { get; init; }
    public required List<string> TailRawLines { get; init; }
    public required int TotalRawLines { get; init; }
    public required ConversationBuilder Builder { get; init; }
}

public static class TranscriptLoader
{
    public static ParsedTranscriptSnapshot ParseFileOffThread(
        string transcriptPath,
        int maxRawJsonLines = RawJsonBuffer.MaxEntries)
    {
        var builder = new ConversationBuilder { EnableLiveReveal = false };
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

        return new ParsedTranscriptSnapshot
        {
            Items = [.. tempItems],
            MetadataEvents = metadataEvents,
            TailRawLines = [.. pendingLines],
            TotalRawLines = totalLines,
            Builder = builder
        };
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
