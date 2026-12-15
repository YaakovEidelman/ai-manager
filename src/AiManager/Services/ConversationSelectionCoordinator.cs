using System.Text;
using AiManager.Controls;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AiManager.Services;

public enum PointHitKind
{
    Inside,
    BeforeBlock,
    AfterBlock,
    LeftOfBlock,
    RightOfBlock
}

public readonly record struct SelectableBlockLayout(int Index, Rect Bounds, int TextLength);

public readonly record struct BlockTargetHit(int BlockIndex, PointHitKind Kind);

public static class ConversationSelectionMath
{
    public static BlockTargetHit? FindTargetBlock(
        IReadOnlyList<SelectableBlockLayout> blocks,
        Point point,
        int anchorIndex)
    {
        if (blocks.Count == 0)
        {
            return null;
        }

        for (var i = 0; i < blocks.Count; i++)
        {
            if (blocks[i].Bounds.Contains(point))
            {
                return new BlockTargetHit(i, PointHitKind.Inside);
            }
        }

        var bestRowIdx = -1;
        var bestRowDist = double.MaxValue;
        var bestRowKind = PointHitKind.Inside;

        for (var i = 0; i < blocks.Count; i++)
        {
            var bounds = blocks[i].Bounds;
            if (point.Y >= bounds.Top && point.Y <= bounds.Bottom)
            {
                double dist;
                PointHitKind kind;
                if (point.X < bounds.Left)
                {
                    dist = bounds.Left - point.X;
                    kind = PointHitKind.LeftOfBlock;
                }
                else if (point.X > bounds.Right)
                {
                    dist = point.X - bounds.Right;
                    kind = PointHitKind.RightOfBlock;
                }
                else
                {
                    dist = 0;
                    kind = PointHitKind.Inside;
                }

                if (dist < bestRowDist)
                {
                    bestRowDist = dist;
                    bestRowIdx = i;
                    bestRowKind = kind;
                }
            }
        }

        if (bestRowIdx >= 0)
        {
            return new BlockTargetHit(bestRowIdx, bestRowKind);
        }

        var aboveIdx = -1;
        var maxBottom = double.NegativeInfinity;
        var belowIdx = -1;
        var minTop = double.PositiveInfinity;

        for (var i = 0; i < blocks.Count; i++)
        {
            var bounds = blocks[i].Bounds;
            if (bounds.Bottom <= point.Y && bounds.Bottom >= maxBottom)
            {
                maxBottom = bounds.Bottom;
                aboveIdx = i;
            }

            if (bounds.Top >= point.Y && bounds.Top < minTop)
            {
                minTop = bounds.Top;
                belowIdx = i;
            }
        }

        if (aboveIdx < 0)
        {
            return new BlockTargetHit(belowIdx >= 0 ? belowIdx : 0, PointHitKind.BeforeBlock);
        }

        if (belowIdx < 0)
        {
            return new BlockTargetHit(aboveIdx, PointHitKind.AfterBlock);
        }

        if (anchorIndex >= 0 && anchorIndex > aboveIdx)
        {
            return new BlockTargetHit(belowIdx, PointHitKind.BeforeBlock);
        }

        return new BlockTargetHit(aboveIdx, PointHitKind.AfterBlock);
    }

    public static (int Start, int End)[] ComputeBlockSelectionRanges(
        int blockCount,
        int anchorBlock,
        int anchorChar,
        int activeBlock,
        int activeChar,
        Func<int, int> getLength)
    {
        var ranges = new (int Start, int End)[blockCount];
        if (blockCount == 0 || anchorBlock < 0 || anchorBlock >= blockCount || activeBlock < 0 || activeBlock >= blockCount)
        {
            return ranges;
        }

        if (anchorBlock == activeBlock)
        {
            var len = Math.Max(0, getLength(anchorBlock));
            var a = Math.Clamp(anchorChar, 0, len);
            var b = Math.Clamp(activeChar, 0, len);
            ranges[anchorBlock] = (Math.Min(a, b), Math.Max(a, b));
            return ranges;
        }

        if (anchorBlock < activeBlock)
        {
            var firstLen = Math.Max(0, getLength(anchorBlock));
            ranges[anchorBlock] = (Math.Clamp(anchorChar, 0, firstLen), firstLen);

            for (var i = anchorBlock + 1; i < activeBlock; i++)
            {
                ranges[i] = (0, Math.Max(0, getLength(i)));
            }

            var lastLen = Math.Max(0, getLength(activeBlock));
            ranges[activeBlock] = (0, Math.Clamp(activeChar, 0, lastLen));
            return ranges;
        }

        var topLen = Math.Max(0, getLength(activeBlock));
        ranges[activeBlock] = (Math.Clamp(activeChar, 0, topLen), topLen);

        for (var i = activeBlock + 1; i < anchorBlock; i++)
        {
            ranges[i] = (0, Math.Max(0, getLength(i)));
        }

        var bottomLen = Math.Max(0, getLength(anchorBlock));
        ranges[anchorBlock] = (0, Math.Clamp(anchorChar, 0, bottomLen));
        return ranges;
    }

    public static (int Start, int End) FindWordRange(string text, int charIndex)
    {
        if (string.IsNullOrEmpty(text))
        {
            return (0, 0);
        }

        var idx = Math.Clamp(charIndex, 0, text.Length - 1);
        var kind = ClassifyChar(text[idx]);

        var start = idx;
        while (start > 0 && ClassifyChar(text[start - 1]) == kind)
        {
            start--;
        }

        var end = idx + 1;
        while (end < text.Length && ClassifyChar(text[end]) == kind)
        {
            end++;
        }

        return (start, end);
    }

    public static string CombineSelectedChunks(IReadOnlyList<(string Text, bool SameRowAsPrevious)> chunks)
    {
        if (chunks.Count == 0)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        var hasAny = false;

        foreach (var (rawText, sameRowAsPrevious) in chunks)
        {
            var cleaned = rawText.Replace("\uFFFC", string.Empty);
            if (cleaned.Length == 0)
            {
                continue;
            }

            if (hasAny)
            {
                sb.Append(sameRowAsPrevious ? '\t' : '\n');
            }

            sb.Append(cleaned);
            hasAny = true;
        }

        return sb.ToString();
    }

    private static int ClassifyChar(char ch)
    {
        if (char.IsLetterOrDigit(ch) || ch == '_')
        {
            return 0;
        }

        if (char.IsWhiteSpace(ch))
        {
            return 1;
        }

        return 2;
    }
}

public sealed class ConversationSelectionCoordinator
{
    private readonly ScrollViewer _scrollViewer;
    private readonly Func<string?> _getWorkingDirectory;
    private readonly DispatcherTimer _autoScrollTimer;
    private readonly List<SelectableTextBlock> _snapshotBlocks = [];
    private readonly List<SelectableBlockLayout> _snapshotLayouts = [];

    private bool _isPointerDown;
    private bool _didDrag;
    private bool _hasAnchor;
    private bool _hasPotentiallyActiveSelection;
    private SelectableTextBlock? _anchorControl;
    private int _anchorBlockIndex = -1;
    private int _anchorCharIndex;
    private Point _pressPointInScroll;
    private Point _lastPointerInScroll;
    private string? _pressLinkTarget;

    public ConversationSelectionCoordinator(ScrollViewer scrollViewer, Func<string?> getWorkingDirectory)
    {
        _scrollViewer = scrollViewer;
        _getWorkingDirectory = getWorkingDirectory;
        _autoScrollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(30)
        };
        _autoScrollTimer.Tick += OnAutoScrollTick;

        _scrollViewer.AddHandler(InputElement.PointerPressedEvent, OnPointerPressed, RoutingStrategies.Tunnel);
        _scrollViewer.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel);
        _scrollViewer.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel);
        _scrollViewer.PointerCaptureLost += OnPointerCaptureLost;
    }

    public bool HasSelection => EnumerateVisibleBlocks().Any(tb => tb.SelectionStart != tb.SelectionEnd);

    public string GetSelectedText()
    {
        var contentVisual = _scrollViewer.Content as Visual;
        var chunks = new List<(string Text, bool SameRowAsPrevious)>();
        Rect? prevBounds = null;

        foreach (var tb in EnumerateVisibleBlocks())
        {
            if (tb.SelectionStart == tb.SelectionEnd)
            {
                continue;
            }

            var fullText = GetFullText(tb);
            if (fullText.Length == 0)
            {
                continue;
            }

            var start = Math.Clamp(Math.Min(tb.SelectionStart, tb.SelectionEnd), 0, fullText.Length);
            var end = Math.Clamp(Math.Max(tb.SelectionStart, tb.SelectionEnd), 0, fullText.Length);
            if (end <= start)
            {
                continue;
            }

            var slice = fullText[start..end];
            var sameRow = false;
            Rect? currentBounds = null;

            if (contentVisual is not null)
            {
                var pos = tb.TranslatePoint(new Point(0, 0), contentVisual);
                if (pos.HasValue)
                {
                    currentBounds = new Rect(pos.Value, tb.Bounds.Size);
                    if (prevBounds.HasValue &&
                        Math.Abs(currentBounds.Value.Top - prevBounds.Value.Top) <= 4.0 &&
                        currentBounds.Value.Left > prevBounds.Value.Left)
                    {
                        sameRow = true;
                    }
                }
            }

            chunks.Add((slice, sameRow));
            prevBounds = currentBounds;
        }

        return ConversationSelectionMath.CombineSelectedChunks(chunks);
    }

    public async Task<bool> CopySelectionToClipboardAsync(TopLevel? topLevel)
    {
        var text = GetSelectedText();
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var clipboard = topLevel?.Clipboard ?? TopLevel.GetTopLevel(_scrollViewer)?.Clipboard;
        if (clipboard is null)
        {
            return false;
        }

        try
        {
            await clipboard.SetTextAsync(text);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void ClearSelection()
    {
        if (!_hasPotentiallyActiveSelection && !_isPointerDown && !_hasAnchor)
        {
            return;
        }

        StopDrag(null);
        _hasAnchor = false;
        _anchorControl = null;
        _anchorBlockIndex = -1;
        _anchorCharIndex = 0;

        foreach (var tb in EnumerateVisibleBlocks())
        {
            tb.ClearSelection();
        }

        _hasPotentiallyActiveSelection = false;
    }

    public void Dispose()
    {
        StopDrag(null);
        _autoScrollTimer.Tick -= OnAutoScrollTick;
        _scrollViewer.RemoveHandler(InputElement.PointerPressedEvent, OnPointerPressed);
        _scrollViewer.RemoveHandler(InputElement.PointerMovedEvent, OnPointerMoved);
        _scrollViewer.RemoveHandler(InputElement.PointerReleasedEvent, OnPointerReleased);
        _scrollViewer.PointerCaptureLost -= OnPointerCaptureLost;
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsInteractiveControl(e.Source as Visual, _scrollViewer))
        {
            return;
        }

        var props = e.GetCurrentPoint(_scrollViewer).Properties;
        if (props.IsRightButtonPressed)
        {
            if (HasSelection)
            {
                ShowSelectionMenu(e.Source as Control ?? _scrollViewer);
                e.Handled = true;
            }

            return;
        }

        if (!props.IsLeftButtonPressed)
        {
            return;
        }

        RefreshSnapshot();
        if (_snapshotBlocks.Count == 0)
        {
            return;
        }

        _scrollViewer.Focus();
        var scrollPoint = e.GetPosition(_scrollViewer);
        var contentPoint = ToContentPoint(scrollPoint);
        if (!contentPoint.HasValue)
        {
            return;
        }

        var hit = ConversationSelectionMath.FindTargetBlock(_snapshotLayouts, contentPoint.Value, -1);
        if (!hit.HasValue)
        {
            return;
        }

        var targetTb = _snapshotBlocks[hit.Value.BlockIndex];
        var charIndex = ResolveCharIndex(targetTb, hit.Value.Kind, e.GetPosition(targetTb));

        if (e.ClickCount == 3 && hit.Value.Kind == PointHitKind.Inside)
        {
            ClearBlockSelections();
            var len = GetFullText(targetTb).Length;
            SetBlockSelection(targetTb, 0, len);
            _hasPotentiallyActiveSelection = len > 0;
            _hasAnchor = true;
            _anchorControl = targetTb;
            _anchorBlockIndex = hit.Value.BlockIndex;
            _anchorCharIndex = 0;
            _isPointerDown = false;
            _didDrag = false;
            e.Handled = true;
            return;
        }

        if (e.ClickCount == 2 && hit.Value.Kind == PointHitKind.Inside)
        {
            ClearBlockSelections();
            var fullText = GetFullText(targetTb);
            var (start, end) = ConversationSelectionMath.FindWordRange(fullText, charIndex);
            SetBlockSelection(targetTb, start, end);
            _hasPotentiallyActiveSelection = end > start;
            _hasAnchor = true;
            _anchorControl = targetTb;
            _anchorBlockIndex = hit.Value.BlockIndex;
            _anchorCharIndex = start;
            _isPointerDown = false;
            _didDrag = false;
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _hasAnchor && _anchorControl is not null)
        {
            var resolvedAnchorIdx = _snapshotBlocks.IndexOf(_anchorControl);
            if (resolvedAnchorIdx >= 0)
            {
                _anchorBlockIndex = resolvedAnchorIdx;
                ApplyRangeSelection(_anchorBlockIndex, _anchorCharIndex, hit.Value.BlockIndex, charIndex);
                e.Handled = true;
                return;
            }
        }

        ClearBlockSelections();
        _hasAnchor = true;
        _anchorControl = targetTb;
        _anchorBlockIndex = hit.Value.BlockIndex;
        _anchorCharIndex = charIndex;
        _pressPointInScroll = scrollPoint;
        _lastPointerInScroll = scrollPoint;
        _pressLinkTarget = hit.Value.Kind == PointHitKind.Inside && targetTb is LinkSelectableTextBlock linkTb
            ? linkTb.HitTestLinkAt(e.GetPosition(linkTb))
            : null;
        _isPointerDown = true;
        _didDrag = false;
        e.Pointer.Capture(_scrollViewer);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPointerDown)
        {
            return;
        }

        if (!e.GetCurrentPoint(_scrollViewer).Properties.IsLeftButtonPressed)
        {
            StopDrag(e.Pointer);
            return;
        }

        _lastPointerInScroll = e.GetPosition(_scrollViewer);
        if (!_didDrag)
        {
            var dx = _lastPointerInScroll.X - _pressPointInScroll.X;
            var dy = _lastPointerInScroll.Y - _pressPointInScroll.Y;
            if (dx * dx + dy * dy < 9.0)
            {
                e.Handled = true;
                return;
            }

            _didDrag = true;
            _pressLinkTarget = null;
            if (!_autoScrollTimer.IsEnabled)
            {
                _autoScrollTimer.Start();
            }
        }

        UpdateSelectionAtScrollPoint(_lastPointerInScroll);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPointerDown)
        {
            return;
        }

        var didDrag = _didDrag;
        var linkTarget = _pressLinkTarget;
        var anchorControl = _anchorControl;
        StopDrag(e.Pointer);

        if (!didDrag && linkTarget is not null && anchorControl is LinkSelectableTextBlock linkTb)
        {
            var hitNow = linkTb.HitTestLinkAt(e.GetPosition(linkTb));
            if (string.Equals(hitNow, linkTarget, StringComparison.Ordinal))
            {
                LinkLauncher.Open(linkTarget, _getWorkingDirectory());
            }
        }

        e.Handled = true;
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isPointerDown)
        {
            StopDrag(null);
        }
    }

    private void OnAutoScrollTick(object? sender, EventArgs e)
    {
        if (!_isPointerDown || !_didDrag)
        {
            _autoScrollTimer.Stop();
            return;
        }

        var height = _scrollViewer.Bounds.Height;
        if (height <= 0)
        {
            return;
        }

        const double edgeZone = 32.0;
        var maxY = Math.Max(0, _scrollViewer.Extent.Height - _scrollViewer.Viewport.Height);
        if (maxY <= 0)
        {
            return;
        }

        double delta = 0;
        if (_lastPointerInScroll.Y < edgeZone)
        {
            delta = -Math.Clamp((edgeZone - _lastPointerInScroll.Y) * 0.65, 6.0, 28.0);
        }
        else if (_lastPointerInScroll.Y > height - edgeZone)
        {
            delta = Math.Clamp((_lastPointerInScroll.Y - (height - edgeZone)) * 0.65, 6.0, 28.0);
        }

        if (Math.Abs(delta) < 0.1)
        {
            return;
        }

        var nextY = Math.Clamp(_scrollViewer.Offset.Y + delta, 0, maxY);
        if (Math.Abs(nextY - _scrollViewer.Offset.Y) < 0.1)
        {
            return;
        }

        _scrollViewer.Offset = new Vector(_scrollViewer.Offset.X, nextY);
        UpdateSelectionAtScrollPoint(_lastPointerInScroll);
    }

    private void UpdateSelectionAtScrollPoint(Point scrollPoint)
    {
        if (_snapshotBlocks.Count == 0 || _anchorBlockIndex < 0 || _anchorBlockIndex >= _snapshotBlocks.Count)
        {
            return;
        }

        var contentPoint = ToContentPoint(scrollPoint);
        if (!contentPoint.HasValue)
        {
            return;
        }

        var hit = ConversationSelectionMath.FindTargetBlock(_snapshotLayouts, contentPoint.Value, _anchorBlockIndex);
        if (!hit.HasValue)
        {
            return;
        }

        var targetTb = _snapshotBlocks[hit.Value.BlockIndex];
        var localPoint = _scrollViewer.TranslatePoint(scrollPoint, targetTb) ?? new Point(0, 0);
        var activeChar = ResolveCharIndex(targetTb, hit.Value.Kind, localPoint);
        ApplyRangeSelection(_anchorBlockIndex, _anchorCharIndex, hit.Value.BlockIndex, activeChar);
    }

    private void ApplyRangeSelection(int anchorBlock, int anchorChar, int activeBlock, int activeChar)
    {
        var ranges = ConversationSelectionMath.ComputeBlockSelectionRanges(
            _snapshotBlocks.Count,
            anchorBlock,
            anchorChar,
            activeBlock,
            activeChar,
            idx => _snapshotLayouts[idx].TextLength);

        _hasPotentiallyActiveSelection = true;
        for (var i = 0; i < _snapshotBlocks.Count; i++)
        {
            SetBlockSelection(_snapshotBlocks[i], ranges[i].Start, ranges[i].End);
        }
    }

    private void RefreshSnapshot()
    {
        _snapshotBlocks.Clear();
        _snapshotLayouts.Clear();

        if (_scrollViewer.Content is not Visual contentVisual)
        {
            return;
        }

        var index = 0;
        foreach (var tb in EnumerateVisibleBlocks())
        {
            var pos = tb.TranslatePoint(new Point(0, 0), contentVisual);
            if (!pos.HasValue)
            {
                continue;
            }

            var len = GetFullText(tb).Length;
            _snapshotBlocks.Add(tb);
            _snapshotLayouts.Add(new SelectableBlockLayout(index, new Rect(pos.Value, tb.Bounds.Size), len));
            index++;
        }
    }

    private IEnumerable<SelectableTextBlock> EnumerateVisibleBlocks()
    {
        if (_scrollViewer.Content is not Visual contentVisual)
        {
            yield break;
        }

        foreach (var tb in contentVisual.GetVisualDescendants().OfType<SelectableTextBlock>())
        {
            if (!tb.IsEffectivelyVisible || IsInteractiveControl(tb, _scrollViewer))
            {
                continue;
            }

            yield return tb;
        }
    }

    private Point? ToContentPoint(Point scrollPoint)
    {
        return _scrollViewer.Content is Visual contentVisual
            ? _scrollViewer.TranslatePoint(scrollPoint, contentVisual)
            : null;
    }

    private int ResolveCharIndex(SelectableTextBlock tb, PointHitKind kind, Point localPoint)
    {
        var len = GetFullText(tb).Length;
        if (len == 0)
        {
            return 0;
        }

        return kind switch
        {
            PointHitKind.BeforeBlock or PointHitKind.LeftOfBlock => 0,
            PointHitKind.AfterBlock or PointHitKind.RightOfBlock => len,
            _ => HitTestCharIndex(tb, localPoint, len)
        };
    }

    private static int HitTestCharIndex(SelectableTextBlock tb, Point localPoint, int textLength)
    {
        try
        {
            var layout = tb.TextLayout;
            if (layout is null)
            {
                return 0;
            }

            var adjusted = new Point(localPoint.X - tb.Padding.Left, localPoint.Y - tb.Padding.Top);
            var hit = layout.HitTestPoint(adjusted);
            return Math.Clamp(hit.TextPosition, 0, textLength);
        }
        catch
        {
            return 0;
        }
    }

    private void ClearBlockSelections()
    {
        if (!_hasPotentiallyActiveSelection)
        {
            return;
        }

        foreach (var tb in EnumerateVisibleBlocks())
        {
            tb.ClearSelection();
        }

        _hasPotentiallyActiveSelection = false;
    }

    private static void SetBlockSelection(SelectableTextBlock tb, int start, int end)
    {
        if (tb.SelectionStart != start)
        {
            tb.SelectionStart = start;
        }

        if (tb.SelectionEnd != end)
        {
            tb.SelectionEnd = end;
        }
    }

    private void StopDrag(IPointer? pointer)
    {
        _autoScrollTimer.Stop();
        _isPointerDown = false;
        _didDrag = false;
        _pressLinkTarget = null;
        if (pointer is not null && ReferenceEquals(pointer.Captured, _scrollViewer))
        {
            pointer.Capture(null);
        }
    }

    private void ShowSelectionMenu(Control target)
    {
        var flyout = new MenuFlyout();
        var copyItem = new MenuItem { Header = "Copy" };
        copyItem.Click += (_, _) => _ = CopySelectionToClipboardAsync(TopLevel.GetTopLevel(_scrollViewer));

        var clearItem = new MenuItem { Header = "Clear selection" };
        clearItem.Click += (_, _) => ClearSelection();

        flyout.Items.Add(copyItem);
        flyout.Items.Add(clearItem);
        flyout.ShowAt(target, showAtPointer: true);
    }

    private static string GetFullText(SelectableTextBlock tb)
    {
        if (tb.Inlines is { Count: > 0 } inlines)
        {
            return inlines.Text ?? string.Empty;
        }

        return tb.Text ?? string.Empty;
    }

    private static bool IsInteractiveControl(Visual? source, Visual stopAt)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is Button or TextBox or ScrollBar or Thumb or RepeatButton or MenuItem)
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }
}
