using System.Collections.ObjectModel;
using AiManager.Models;

namespace AiManager.Services;

public static class TranscriptLoader
{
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
