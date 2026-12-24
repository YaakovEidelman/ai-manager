using System.Collections.ObjectModel;
using AiManager.Models;

namespace AiManager.Services;

public sealed class RawJsonBuffer
{
    public const int MaxEntries = 500;
    public const int MaxRailItems = 12;

    private readonly ObservableCollection<RawJsonEntry> _entries = [];
    private readonly ObservableCollection<RawJsonRailItem> _railItems = [];
    private List<string>? _pendingLines;
    private int _pendingStartSequence;
    private int _sequence;

    public ObservableCollection<RawJsonEntry> Entries
    {
        get
        {
            EnsureMaterialized();
            return _entries;
        }
    }

    public ObservableCollection<RawJsonRailItem> RailItems
    {
        get
        {
            EnsureMaterialized();
            return _railItems;
        }
    }

    public event Action<RawJsonEntry>? EntryAdded;

    private int PendingOrMaterializedCount => _pendingLines?.Count ?? _entries.Count;
    public bool IsMaterialized => _pendingLines is null;
    public bool HasEntries => PendingOrMaterializedCount > 0;
    public string CountText => PendingOrMaterializedCount.ToString();
    public string ButtonLabel => HasEntries ? $"raw json ({PendingOrMaterializedCount})" : "raw json";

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
        EnsureMaterialized();
        _entries.Add(entry);
        while (_entries.Count > MaxEntries)
        {
            _entries.RemoveAt(0);
        }

        _railItems.Add(new RawJsonRailItem
        {
            Entry = entry,
            TooltipText = entry.TooltipText,
            IsLlmOutput = entry.IsLlmOutput
        });
        while (_railItems.Count > MaxRailItems)
        {
            _railItems.RemoveAt(0);
        }

        EntryAdded?.Invoke(entry);
    }

    public RawJsonEntry? AppendLine(string line)
    {
        EnsureMaterialized();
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
        if (tailLines.Count == 0)
        {
            return;
        }

        _pendingLines = [.. tailLines];
        _pendingStartSequence = totalLinesCount - _pendingLines.Count;
    }

    public void EnsureMaterialized()
    {
        var pending = _pendingLines;
        if (pending is null)
        {
            return;
        }

        _pendingLines = null;
        var seq = _pendingStartSequence;
        _pendingStartSequence = 0;
        foreach (var line in pending)
        {
            _entries.Add(RawJsonEntry.Parse(line, ++seq));
        }

        foreach (var railItem in RawJsonRailItem.BuildRailItems(_entries))
        {
            _railItems.Add(railItem);
        }
    }

    public void Clear()
    {
        _pendingLines = null;
        _pendingStartSequence = 0;
        _entries.Clear();
        _railItems.Clear();
        Interlocked.Exchange(ref _sequence, 0);
    }
}
