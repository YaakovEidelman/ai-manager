using System.Globalization;
using System.Text;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media;
using Avalonia.Threading;

namespace AiManager.Controls;

public sealed class TerminalEmulatorControl : Control
{
    public static readonly StyledProperty<BuiltInTerminalViewModel?> SessionProperty =
        AvaloniaProperty.Register<TerminalEmulatorControl, BuiltInTerminalViewModel?>(nameof(Session));

    public static readonly StyledProperty<Func<IReadOnlyDictionary<string, string>?>?> EnvProviderProperty =
        AvaloniaProperty.Register<TerminalEmulatorControl, Func<IReadOnlyDictionary<string, string>?>?>(nameof(EnvProvider));

    private const double FontSize = 12.5;
    private const double PaddingX = 16;
    private const double PaddingY = 12;

    private static readonly FontFamily MonoFont = new("avares://ai-manager/Assets/Fonts#JetBrains Mono");
    private static readonly Typeface NormalTypeface = new(MonoFont, FontStyle.Normal, FontWeight.Normal);
    private static readonly Typeface BoldTypeface = new(MonoFont, FontStyle.Normal, FontWeight.Bold);
    private static readonly Typeface ItalicTypeface = new(MonoFont, FontStyle.Italic, FontWeight.Normal);
    private static readonly Typeface BoldItalicTypeface = new(MonoFont, FontStyle.Italic, FontWeight.Bold);

    private static readonly IBrush DefaultBgBrush = new SolidColorBrush(Color.FromUInt32(TerminalScreenBuffer.DefaultBgArgb));
    private static readonly IBrush DefaultFgBrush = new SolidColorBrush(Color.FromUInt32(TerminalScreenBuffer.DefaultFgArgb));
    private static readonly IBrush SelectionBrush = new SolidColorBrush(Color.Parse("#264F78"));
    private static readonly IBrush CursorFocusedBrush = new SolidColorBrush(Color.FromArgb(190, 0x60, 0xA5, 0xFA));
    private static readonly IPen CursorUnfocusedPen = new Pen(new SolidColorBrush(Color.FromArgb(180, 0x60, 0xA5, 0xFA)), 1.2);

    private readonly Dictionary<uint, IBrush> _brushCache = new();
    private double _cellWidth = 7.5;
    private double _cellHeight = 18.0;
    private bool _cellMeasured;
    private int _currentCols = 80;
    private int _currentRows = 24;
    private int _scrollBackOffset;
    private int _redrawQueued;

    private bool _hasSelection;
    private bool _isSelecting;
    private int _selStartRow;
    private int _selStartCol;
    private int _selEndRow;
    private int _selEndCol;

    private BuiltInTerminalViewModel? _hookedSession;

    public TerminalEmulatorControl()
    {
        Focusable = true;
        ClipToBounds = true;
    }

    public BuiltInTerminalViewModel? Session
    {
        get => GetValue(SessionProperty);
        set => SetValue(SessionProperty, value);
    }

    public Func<IReadOnlyDictionary<string, string>?>? EnvProvider
    {
        get => GetValue(EnvProviderProperty);
        set => SetValue(EnvProviderProperty, value);
    }

    public (int Cols, int Rows) CurrentGridSize => (_currentCols, _currentRows);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == SessionProperty)
        {
            HookSession(Session);
            _scrollBackOffset = 0;
            _hasSelection = false;
            SyncSizeAndMaybeStart();
            QueueRedraw();
        }
        else if (change.Property == IsVisibleProperty || change.Property == BoundsProperty)
        {
            SyncSizeAndMaybeStart();
            QueueRedraw();
        }
        else if (change.Property == IsFocusedProperty)
        {
            InvalidateVisual();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        HookSession(null);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        HookSession(Session);
        if (IsVisible)
        {
            EnsureCellMeasured();
        }

        SyncSizeAndMaybeStart();
        QueueRedraw();
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var arranged = base.ArrangeOverride(finalSize);
        if (IsEffectivelyVisible)
        {
            EnsureCellMeasured();
            UpdateGridSize(arranged);
        }

        return arranged;
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        EnsureCellMeasured();
        context.FillRectangle(DefaultBgBrush, new Rect(Bounds.Size));

        var session = Session;
        if (session is null)
        {
            return;
        }

        var snap = session.Buffer.CreateSnapshot(_scrollBackOffset);
        _scrollBackOffset = Math.Clamp(_scrollBackOffset, 0, snap.ScrollbackCount);

        var hasSel = TryGetOrderedSelection(out var sr1, out var sc1, out var sr2, out var sc2);

        for (var r = 0; r < snap.Rows; r++)
        {
            var rowCells = snap.VisibleRows[r];
            var y = PaddingY + r * _cellHeight;

            for (var c = 0; c < snap.Cols; c++)
            {
                var cell = rowCells[c];
                var selected = hasSel && IsCellSelected(r, c, sr1, sc1, sr2, sc2);
                var inverse = (cell.Attrs & TerminalCell.AttrInverse) != 0;
                uint bgArgb = 0;
                if (inverse)
                {
                    bgArgb = cell.Fg != 0 ? cell.Fg : TerminalScreenBuffer.DefaultFgArgb;
                }
                else if (cell.Bg != 0)
                {
                    bgArgb = cell.Bg;
                }

                if (selected)
                {
                    context.FillRectangle(SelectionBrush, new Rect(PaddingX + c * _cellWidth, y, _cellWidth + 0.5, _cellHeight));
                }
                else if (bgArgb != 0)
                {
                    context.FillRectangle(GetBrush(bgArgb), new Rect(PaddingX + c * _cellWidth, y, _cellWidth + 0.5, _cellHeight));
                }
            }

            var col = 0;
            while (col < snap.Cols)
            {
                var first = rowCells[col];
                var firstInverse = (first.Attrs & TerminalCell.AttrInverse) != 0;
                var fgArgb = ResolveCellFg(first, firstInverse);
                var styleKey = (byte)(first.Attrs & (TerminalCell.AttrBold | TerminalCell.AttrDim | TerminalCell.AttrItalic | TerminalCell.AttrUnderline));

                var runEnd = col + 1;
                while (runEnd < snap.Cols)
                {
                    var next = rowCells[runEnd];
                    var nextInverse = (next.Attrs & TerminalCell.AttrInverse) != 0;
                    var nextFg = ResolveCellFg(next, nextInverse);
                    var nextStyle = (byte)(next.Attrs & (TerminalCell.AttrBold | TerminalCell.AttrDim | TerminalCell.AttrItalic | TerminalCell.AttrUnderline));
                    if (nextFg != fgArgb || nextStyle != styleKey)
                    {
                        break;
                    }

                    runEnd++;
                }

                var sb = new StringBuilder(runEnd - col);
                var hasNonSpace = false;
                for (var k = col; k < runEnd; k++)
                {
                    var ch = rowCells[k].Ch;
                    if (ch == '\0' || ch == ' ')
                    {
                        sb.Append(' ');
                    }
                    else
                    {
                        sb.Append(ch);
                        hasNonSpace = true;
                    }
                }

                var x = PaddingX + col * _cellWidth;
                if (hasNonSpace)
                {
                    var brush = GetTextBrush(fgArgb, (styleKey & TerminalCell.AttrDim) != 0);
                    var tf = PickTypeface(styleKey);
                    var ft = new FormattedText(
                        sb.ToString(),
                        CultureInfo.InvariantCulture,
                        FlowDirection.LeftToRight,
                        tf,
                        FontSize,
                        brush);
                    context.DrawText(ft, new Point(x, y));
                }

                if ((styleKey & TerminalCell.AttrUnderline) != 0)
                {
                    var pen = new Pen(GetBrush(fgArgb), 1);
                    var uy = y + _cellHeight - 2;
                    context.DrawLine(pen, new Point(x, uy), new Point(x + (runEnd - col) * _cellWidth, uy));
                }

                col = runEnd;
            }
        }

        if (snap.CursorVisible &&
            snap.CursorRow >= 0 && snap.CursorRow < snap.Rows &&
            snap.CursorCol >= 0 && snap.CursorCol < snap.Cols)
        {
            var cx = PaddingX + snap.CursorCol * _cellWidth;
            var cy = PaddingY + snap.CursorRow * _cellHeight;
            var cursorRect = new Rect(cx, cy, _cellWidth, _cellHeight);
            if (IsFocused)
            {
                context.FillRectangle(CursorFocusedBrush, cursorRect);
            }
            else
            {
                context.DrawRectangle(null, CursorUnfocusedPen, cursorRect);
            }
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        Focus();
        e.Handled = true;

        var point = e.GetCurrentPoint(this);
        if (point.Properties.IsRightButtonPressed)
        {
            _ = PasteClipboardAsync();
            return;
        }

        if (point.Properties.IsLeftButtonPressed)
        {
            var (row, col) = HitTestCell(point.Position);
            _isSelecting = true;
            _hasSelection = true;
            _selStartRow = row;
            _selStartCol = col;
            _selEndRow = row;
            _selEndCol = col;
            e.Pointer.Capture(this);
            InvalidateVisual();
        }
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isSelecting)
        {
            return;
        }

        var (row, col) = HitTestCell(e.GetPosition(this));
        if (row != _selEndRow || col != _selEndCol)
        {
            _selEndRow = row;
            _selEndCol = col;
            InvalidateVisual();
        }
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_isSelecting)
        {
            _isSelecting = false;
            if (e.Pointer.Captured == this)
            {
                e.Pointer.Capture(null);
            }

            if (_selStartRow == _selEndRow && _selStartCol == _selEndCol)
            {
                _hasSelection = false;
            }

            InvalidateVisual();
        }
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _isSelecting = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        var session = Session;
        if (session is null)
        {
            return;
        }

        var deltaLines = e.Delta.Y > 0 ? 3 : -3;
        var next = Math.Max(0, _scrollBackOffset + deltaLines);
        var snap = session.Buffer.CreateSnapshot(next);
        _scrollBackOffset = Math.Clamp(next, 0, snap.ScrollbackCount);
        e.Handled = true;
        InvalidateVisual();
    }

    protected override void OnTextInput(TextInputEventArgs e)
    {
        base.OnTextInput(e);
        var session = Session;
        if (session is null || string.IsNullOrEmpty(e.Text))
        {
            return;
        }

        if (!session.IsRunning)
        {
            session.EnsureStarted(EnvProvider?.Invoke(), _currentCols, _currentRows);
        }

        _scrollBackOffset = 0;
        _hasSelection = false;
        session.SendInput(e.Text);
        e.Handled = true;
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        var session = Session;
        if (session is null)
        {
            return;
        }

        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var alt = e.KeyModifiers.HasFlag(KeyModifiers.Alt);

        if (ctrl && e.Key == Key.OemTilde)
        {
            return;
        }

        if ((ctrl && shift && e.Key == Key.C) || (ctrl && !shift && !alt && e.Key == Key.C && _hasSelection))
        {
            _ = CopySelectionAsync();
            e.Handled = true;
            return;
        }

        if ((ctrl && shift && e.Key == Key.V) || (ctrl && !shift && !alt && e.Key == Key.V))
        {
            _ = PasteClipboardAsync();
            e.Handled = true;
            return;
        }

        var seq = TranslateKeyToSequence(e.Key, ctrl, shift, alt, session.Buffer.ApplicationCursorKeys);
        if (seq is not null)
        {
            if (!session.IsRunning)
            {
                session.EnsureStarted(EnvProvider?.Invoke(), _currentCols, _currentRows);
            }

            _scrollBackOffset = 0;
            _hasSelection = false;
            session.SendInput(seq);
            e.Handled = true;
        }
    }

    private static string? TranslateKeyToSequence(Key key, bool ctrl, bool shift, bool alt, bool appCursor)
    {
        string? raw = key switch
        {
            Key.Enter => "\r",
            Key.Back => alt ? "\x1B\x7F" : "\x7F",
            Key.Tab => shift ? "\x1B[Z" : "\t",
            Key.Escape => "\x1B",
            Key.Up => appCursor ? "\x1BOA" : "\x1B[A",
            Key.Down => appCursor ? "\x1BOB" : "\x1B[B",
            Key.Right => appCursor ? "\x1BOC" : "\x1B[C",
            Key.Left => appCursor ? "\x1BOD" : "\x1B[D",
            Key.Home => appCursor ? "\x1BOH" : "\x1B[H",
            Key.End => appCursor ? "\x1BOF" : "\x1B[F",
            Key.Insert => "\x1B[2~",
            Key.Delete => "\x1B[3~",
            Key.PageUp => "\x1B[5~",
            Key.PageDown => "\x1B[6~",
            Key.F1 => "\x1BOP",
            Key.F2 => "\x1BOQ",
            Key.F3 => "\x1BOR",
            Key.F4 => "\x1BOS",
            Key.F5 => "\x1B[15~",
            Key.F6 => "\x1B[17~",
            Key.F7 => "\x1B[18~",
            Key.F8 => "\x1B[19~",
            Key.F9 => "\x1B[20~",
            Key.F10 => "\x1B[21~",
            Key.F11 => "\x1B[23~",
            Key.F12 => "\x1B[24~",
            _ => null
        };

        if (raw is not null)
        {
            if (alt && !raw.StartsWith('\x1B'))
            {
                return "\x1B" + raw;
            }

            return raw;
        }

        if (ctrl && !alt)
        {
            if (key is >= Key.A and <= Key.Z)
            {
                var ctrlCode = (char)(1 + (key - Key.A));
                return ctrlCode.ToString();
            }

            return key switch
            {
                Key.Space => "\0",
                Key.OemOpenBrackets => "\x1B",
                Key.OemBackslash or Key.OemPipe => "\x1C",
                Key.OemCloseBrackets => "\x1D",
                _ => null
            };
        }

        return null;
    }

    private async Task CopySelectionAsync()
    {
        var session = Session;
        if (session is null || !TryGetOrderedSelection(out var r1, out var c1, out var r2, out var c2))
        {
            return;
        }

        var text = session.Buffer.GetSelectedText(r1, c1, r2, c2, _scrollBackOffset);
        _hasSelection = false;
        InvalidateVisual();

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is not null && !string.IsNullOrEmpty(text))
        {
            try
            {
                await clipboard.SetTextAsync(text);
            }
            catch
            {
            }
        }
    }

    private async Task PasteClipboardAsync()
    {
        var session = Session;
        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (session is null || clipboard is null)
        {
            return;
        }

        string? text = null;
        try
        {
            text = await clipboard.TryGetTextAsync();
        }
        catch
        {
        }

        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (!session.IsRunning)
        {
            session.EnsureStarted(EnvProvider?.Invoke(), _currentCols, _currentRows);
        }

        _scrollBackOffset = 0;
        _hasSelection = false;
        var payload = session.Buffer.BracketedPasteMode
            ? $"\x1B[200~{text}\x1B[201~"
            : text;
        session.SendInput(payload);
    }

    private void HookSession(BuiltInTerminalViewModel? next)
    {
        if (ReferenceEquals(_hookedSession, next))
        {
            return;
        }

        if (_hookedSession is not null)
        {
            _hookedSession.ScreenUpdated -= QueueRedraw;
        }

        _hookedSession = next;
        if (_hookedSession is not null)
        {
            _hookedSession.ScreenUpdated += QueueRedraw;
        }
    }

    private void QueueRedraw()
    {
        if (Interlocked.Exchange(ref _redrawQueued, 1) != 0)
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _redrawQueued, 0);
            InvalidateVisual();
        }, DispatcherPriority.Render);
    }

    private void SyncSizeAndMaybeStart()
    {
        if (!IsEffectivelyVisible)
        {
            return;
        }

        EnsureCellMeasured();
        UpdateGridSize(Bounds.Size);
        if (Session is { IsRunning: false, HasExited: false } session && Bounds.Width > 20 && Bounds.Height > 20)
        {
            session.EnsureStarted(EnvProvider?.Invoke(), _currentCols, _currentRows);
        }
    }

    private void UpdateGridSize(Size size)
    {
        if (size.Width <= PaddingX * 2 || size.Height <= PaddingY * 2)
        {
            return;
        }

        EnsureCellMeasured();
        var cols = Math.Max(2, (int)Math.Floor((size.Width - PaddingX * 2) / _cellWidth));
        var rows = Math.Max(2, (int)Math.Floor((size.Height - PaddingY * 2) / _cellHeight));
        if (cols != _currentCols || rows != _currentRows)
        {
            _currentCols = cols;
            _currentRows = rows;
            Session?.Resize(cols, rows);
        }
    }

    private void EnsureCellMeasured()
    {
        if (_cellMeasured)
        {
            return;
        }

        _cellMeasured = true;
        var probe = new FormattedText(
            "WWWWWWWWWW",
            CultureInfo.InvariantCulture,
            FlowDirection.LeftToRight,
            NormalTypeface,
            FontSize,
            DefaultFgBrush);
        _cellWidth = Math.Max(4.0, probe.Width / 10.0);
        _cellHeight = Math.Max(12.0, Math.Ceiling(probe.Height) + 2.0);
    }

    private (int Row, int Col) HitTestCell(Point position)
    {
        var row = (int)Math.Floor((position.Y - PaddingY) / _cellHeight);
        var col = (int)Math.Floor((position.X - PaddingX) / _cellWidth);
        return (Math.Clamp(row, 0, Math.Max(0, _currentRows - 1)),
                Math.Clamp(col, 0, Math.Max(0, _currentCols - 1)));
    }

    private bool TryGetOrderedSelection(out int r1, out int c1, out int r2, out int c2)
    {
        r1 = _selStartRow;
        c1 = _selStartCol;
        r2 = _selEndRow;
        c2 = _selEndCol;
        if (!_hasSelection)
        {
            return false;
        }

        if (r1 > r2 || (r1 == r2 && c1 > c2))
        {
            (r1, r2) = (r2, r1);
            (c1, c2) = (c2, c1);
        }

        return true;
    }

    private static bool IsCellSelected(int r, int c, int r1, int c1, int r2, int c2)
    {
        if (r < r1 || r > r2)
        {
            return false;
        }

        if (r == r1 && r == r2)
        {
            return c >= c1 && c <= c2;
        }

        if (r == r1)
        {
            return c >= c1;
        }

        if (r == r2)
        {
            return c <= c2;
        }

        return true;
    }

    private static uint ResolveCellFg(TerminalCell cell, bool inverse)
    {
        if (inverse)
        {
            return cell.Bg != 0 ? cell.Bg : TerminalScreenBuffer.DefaultBgArgb;
        }

        return cell.Fg != 0 ? cell.Fg : TerminalScreenBuffer.DefaultFgArgb;
    }

    private static Typeface PickTypeface(byte attrs)
    {
        var bold = (attrs & TerminalCell.AttrBold) != 0;
        var italic = (attrs & TerminalCell.AttrItalic) != 0;
        return (bold, italic) switch
        {
            (true, true) => BoldItalicTypeface,
            (true, false) => BoldTypeface,
            (false, true) => ItalicTypeface,
            _ => NormalTypeface
        };
    }

    private IBrush GetBrush(uint argb)
    {
        if (!_brushCache.TryGetValue(argb, out var brush))
        {
            brush = new SolidColorBrush(Color.FromUInt32(argb));
            _brushCache[argb] = brush;
        }

        return brush;
    }

    private IBrush GetTextBrush(uint argb, bool dim)
    {
        if (!dim)
        {
            return GetBrush(argb);
        }

        var dimmedArgb = (0x99u << 24) | (argb & 0x00FFFFFFu);
        return GetBrush(dimmedArgb);
    }
}
