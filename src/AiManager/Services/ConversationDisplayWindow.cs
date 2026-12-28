using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AiManager.Models;

namespace AiManager.Services;

public sealed class ConversationDisplayWindow : IDisposable
{
    public const int DefaultInitialTailCount = 30;
    public const int DefaultLoadMoreBatchSize = 40;

    private readonly ObservableCollection<ConversationItem> _source;
    private readonly int _initialTailCount;
    private bool _disposed;

    public ConversationDisplayWindow(
        ObservableCollection<ConversationItem> source,
        int initialTailCount = DefaultInitialTailCount,
        int? initialStartIndex = null)
    {
        _source = source;
        _initialTailCount = Math.Max(1, initialTailCount);
        StartIndex = initialStartIndex.HasValue
            ? Math.Clamp(initialStartIndex.Value, 0, source.Count)
            : Math.Max(0, source.Count - _initialTailCount);

        for (var i = StartIndex; i < source.Count; i++)
        {
            VisibleItems.Add(source[i]);
        }

        _source.CollectionChanged += OnSourceCollectionChanged;
    }

    public ObservableCollection<ConversationItem> VisibleItems { get; } = [];
    public int StartIndex { get; private set; }
    public int HiddenCount => StartIndex;
    public bool HasHiddenItems => StartIndex > 0;
    public event Action? HiddenCountChanged;
    public event Action? TailRebuilt;

    public int LoadMore(int count = DefaultLoadMoreBatchSize)
    {
        if (_disposed || StartIndex <= 0 || count <= 0)
        {
            return 0;
        }

        var newStart = Math.Max(0, StartIndex - count);
        var added = StartIndex - newStart;
        for (var i = 0; i < added; i++)
        {
            VisibleItems.Insert(i, _source[newStart + i]);
        }

        StartIndex = newStart;
        HiddenCountChanged?.Invoke();
        return added;
    }

    public bool EnsureItemIncluded(ConversationItem item, int contextAbove = 4)
    {
        if (_disposed)
        {
            return false;
        }

        var idx = _source.IndexOf(item);
        if (idx < 0 || idx >= StartIndex)
        {
            return false;
        }

        var newStart = Math.Max(0, idx - Math.Max(0, contextAbove));
        var added = StartIndex - newStart;
        for (var i = 0; i < added; i++)
        {
            VisibleItems.Insert(i, _source[newStart + i]);
        }

        StartIndex = newStart;
        HiddenCountChanged?.Invoke();
        return true;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _source.CollectionChanged -= OnSourceCollectionChanged;
        VisibleItems.Clear();
    }

    private void OnSourceCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed)
        {
            return;
        }

        switch (e.Action)
        {
            case NotifyCollectionChangedAction.Add:
                if (e.NewItems is null || e.NewStartingIndex < 0)
                {
                    RebuildTail();
                    return;
                }

                if (e.NewStartingIndex >= StartIndex)
                {
                    var insertAt = Math.Clamp(e.NewStartingIndex - StartIndex, 0, VisibleItems.Count);
                    for (var i = 0; i < e.NewItems.Count; i++)
                    {
                        if (e.NewItems[i] is ConversationItem addedItem)
                        {
                            VisibleItems.Insert(insertAt + i, addedItem);
                        }
                    }
                }
                else
                {
                    StartIndex += e.NewItems.Count;
                    HiddenCountChanged?.Invoke();
                }
                break;

            case NotifyCollectionChangedAction.Remove:
                if (e.OldItems is null || e.OldStartingIndex < 0)
                {
                    RebuildTail();
                    return;
                }

                if (e.OldStartingIndex >= StartIndex)
                {
                    var removeAt = e.OldStartingIndex - StartIndex;
                    for (var i = 0; i < e.OldItems.Count && removeAt < VisibleItems.Count; i++)
                    {
                        VisibleItems.RemoveAt(removeAt);
                    }
                }
                else if (e.OldStartingIndex + e.OldItems.Count <= StartIndex)
                {
                    StartIndex = Math.Max(0, StartIndex - e.OldItems.Count);
                    HiddenCountChanged?.Invoke();
                }
                else
                {
                    RebuildFrom(Math.Clamp(e.OldStartingIndex, 0, _source.Count));
                }
                break;

            case NotifyCollectionChangedAction.Replace:
                if (e.NewItems is null || e.NewStartingIndex < 0)
                {
                    RebuildTail();
                    return;
                }

                if (e.NewStartingIndex >= StartIndex)
                {
                    var replaceAt = e.NewStartingIndex - StartIndex;
                    for (var i = 0; i < e.NewItems.Count && replaceAt + i < VisibleItems.Count; i++)
                    {
                        if (e.NewItems[i] is ConversationItem replacedItem)
                        {
                            VisibleItems[replaceAt + i] = replacedItem;
                        }
                    }
                }
                break;

            default:
                RebuildTail();
                break;
        }
    }

    private void RebuildTail()
    {
        RebuildFrom(Math.Max(0, _source.Count - _initialTailCount));
        if (VisibleItems.Count > 0)
        {
            TailRebuilt?.Invoke();
        }
    }

    private void RebuildFrom(int startIndex)
    {
        StartIndex = Math.Clamp(startIndex, 0, _source.Count);
        VisibleItems.Clear();
        for (var i = StartIndex; i < _source.Count; i++)
        {
            VisibleItems.Add(_source[i]);
        }

        HiddenCountChanged?.Invoke();
    }
}
