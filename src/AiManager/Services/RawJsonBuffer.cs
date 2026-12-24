using System.Collections.ObjectModel;
using AiManager.Models;

namespace AiManager.Services;

public sealed class RawJsonBuffer
{
    public const int MaxEntries = 500;
    public const int MaxRailItems = 12;

    private int _sequence;

    public ObservableCollection<RawJsonEntry> Entries { get; } = [];
    public ObservableCollection<RawJsonRailItem> RailItems { get; } = [];
    public event Action<RawJsonEntry>? EntryAdded;

    public bool HasEntries => Entries.Count > 0;
    public string CountText => Entries.Count.ToString();
    public string ButtonLabel => HasEntries ? $"raw json ({Entries.Count})" : "raw json";

    public RawJsonEntry? ParseNext(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || ClaudeProtocol.IsStreamEventLine(line))
        {
            return null;
        }

        var seq = Interlocked.Increment(ref _sequence);
        return RawJsonEntry.Parse(line, seq);
    }

    public void AppendEntry(RawJsonEntry entry)
    {
        Entries.Add(entry);
        while (Entries.Count > MaxEntries)
        {
            Entries.RemoveAt(0);
        }

        RailItems.Add(new RawJsonRailItem
        {
            Entry = entry,
            TooltipText = entry.TooltipText,
            IsLlmOutput = entry.IsLlmOutput
        });
        while (RailItems.Count > MaxRailItems)
        {
            RailItems.RemoveAt(0);
        }

        EntryAdded?.Invoke(entry);
    }

    public RawJsonEntry? AppendLine(string line)
    {
        var entry = ParseNext(line);
        if (entry is null)
        {
            return null;
        }

        AppendEntry(entry);
        return entry;
    }

    public void LoadLines(IReadOnlyCollection<string> tailLines, int totalLinesCount)
    {
        Clear();
        Interlocked.Exchange(ref _sequence, totalLinesCount);
        var seq = totalLinesCount - tailLines.Count;
        foreach (var line in tailLines)
        {
            Entries.Add(RawJsonEntry.Parse(line, ++seq));
        }

        foreach (var railItem in RawJsonRailItem.BuildRailItems(Entries))
        {
            RailItems.Add(railItem);
        }
    }

    public void Clear()
    {
        Entries.Clear();
        RailItems.Clear();
        Interlocked.Exchange(ref _sequence, 0);
    }
}
