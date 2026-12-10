using System.Text;

namespace AiManager.Services;

public struct TerminalCell
{
    public char Ch;
    public uint Fg;
    public uint Bg;
    public byte Attrs;

    public const byte AttrBold = 1;
    public const byte AttrDim = 2;
    public const byte AttrItalic = 4;
    public const byte AttrUnderline = 8;
    public const byte AttrInverse = 16;

    public static TerminalCell Blank => new() { Ch = ' ', Fg = 0, Bg = 0, Attrs = 0 };
}

public sealed class TerminalSnapshot
{
    public required int Rows { get; init; }
    public required int Cols { get; init; }
    public required int ScrollbackCount { get; init; }
    public required int CursorRow { get; init; }
    public required int CursorCol { get; init; }
    public required bool CursorVisible { get; init; }
    public required bool UseAlternateScreen { get; init; }
    public required bool BracketedPasteMode { get; init; }
    public required bool ApplicationCursorKeys { get; init; }
    public required TerminalCell[][] VisibleRows { get; init; }
}

public sealed class TerminalScreenBuffer
{
    public const uint DefaultFgArgb = 0xFF1B1E23;
    public const uint DefaultBgArgb = 0xFFF1F2EE;

    private static readonly uint[] Palette16 =
    [
        0xFF1B1E23,
        0xFFC93C37,
        0xFF1D7A46,
        0xFF9E6208,
        0xFF1A62C6,
        0xFF8A3FA0,
        0xFF0E7490,
        0xFF57606A,
        0xFF6E7781,
        0xFFE5534B,
        0xFF2DA44E,
        0xFFB86A0B,
        0xFF218BFF,
        0xFFA475F9,
        0xFF1B8A9E,
        0xFF1F2328
    ];

    private const int MaxScrollback = 2000;

    private readonly object _lock = new();
    private readonly Decoder _utf8Decoder = Encoding.UTF8.GetDecoder();
    private readonly List<TerminalCell[]> _scrollback = [];
    private readonly StringBuilder _oscBuffer = new();
    private readonly StringBuilder _csiParams = new();

    private TerminalCell[,] _primary;
    private TerminalCell[,] _alternate;
    private int _rows;
    private int _cols;

    private bool _useAlt;
    private int _cursorRow;
    private int _cursorCol;
    private bool _pendingWrap;
    private bool _cursorVisible = true;
    private bool _applicationCursorKeys;
    private bool _bracketedPasteMode;

    private int _scrollTop;
    private int _scrollBottom;

    private uint _curFg;
    private uint _curBg;
    private byte _curAttrs;

    private int _savedRow;
    private int _savedCol;
    private uint _savedFg;
    private uint _savedBg;
    private byte _savedAttrs;

    private ParserState _state = ParserState.Normal;
    private bool _oscEscPending;

    private enum ParserState
    {
        Normal,
        Escape,
        EscapeSkipOne,
        Csi,
        Osc
    }

    public TerminalScreenBuffer(int rows = 24, int cols = 80)
    {
        _rows = Math.Max(2, rows);
        _cols = Math.Max(2, cols);
        _primary = CreateGrid(_rows, _cols);
        _alternate = CreateGrid(_rows, _cols);
        _scrollBottom = _rows - 1;
    }

    public Action<string>? WriteBack { get; set; }
    public string Title { get; private set; } = string.Empty;

    public bool ApplicationCursorKeys
    {
        get
        {
            lock (_lock)
            {
                return _applicationCursorKeys;
            }
        }
    }

    public bool BracketedPasteMode
    {
        get
        {
            lock (_lock)
            {
                return _bracketedPasteMode;
            }
        }
    }

    public void Feed(ReadOnlySpan<byte> bytes)
    {
        if (bytes.IsEmpty)
        {
            return;
        }

        var maxChars = Encoding.UTF8.GetMaxCharCount(bytes.Length);
        var chars = maxChars <= 1024 ? stackalloc char[maxChars] : new char[maxChars];

        lock (_lock)
        {
            var count = _utf8Decoder.GetChars(bytes, chars, flush: false);
            for (var i = 0; i < count; i++)
            {
                ProcessChar(chars[i]);
            }
        }
    }

    public void FeedText(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        lock (_lock)
        {
            foreach (var ch in text)
            {
                ProcessChar(ch);
            }
        }
    }

    public void Resize(int newRows, int newCols)
    {
        var r = Math.Clamp(newRows, 2, 200);
        var c = Math.Clamp(newCols, 2, 500);

        lock (_lock)
        {
            if (r == _rows && c == _cols)
            {
                return;
            }

            _primary = ResizeGrid(_primary, _rows, _cols, r, c);
            _alternate = ResizeGrid(_alternate, _rows, _cols, r, c);
            _rows = r;
            _cols = c;
            _scrollTop = 0;
            _scrollBottom = _rows - 1;
            _cursorRow = Math.Clamp(_cursorRow, 0, _rows - 1);
            _cursorCol = Math.Clamp(_cursorCol, 0, _cols - 1);
            _pendingWrap = false;
        }
    }

    public void ClearScrollbackAndScreen()
    {
        lock (_lock)
        {
            _scrollback.Clear();
            var grid = ActiveGrid;
            ClearRange(grid, 0, 0, _rows - 1, _cols - 1);
            _cursorRow = 0;
            _cursorCol = 0;
            _pendingWrap = false;
        }
    }

    public TerminalSnapshot CreateSnapshot(int scrollBackOffset)
    {
        lock (_lock)
        {
            var sbCount = _useAlt ? 0 : _scrollback.Count;
            var offset = Math.Clamp(scrollBackOffset, 0, sbCount);
            var grid = ActiveGrid;
            var result = new TerminalCell[_rows][];

            for (var row = 0; row < _rows; row++)
            {
                var copy = new TerminalCell[_cols];
                var virtualRow = sbCount - offset + row;
                if (virtualRow < sbCount && virtualRow >= 0)
                {
                    var hist = _scrollback[virtualRow];
                    var len = Math.Min(_cols, hist.Length);
                    Array.Copy(hist, copy, len);
                    for (var c = len; c < _cols; c++)
                    {
                        copy[c] = TerminalCell.Blank;
                    }
                }
                else
                {
                    var gridRow = virtualRow - sbCount;
                    if (gridRow >= 0 && gridRow < _rows)
                    {
                        for (var c = 0; c < _cols; c++)
                        {
                            copy[c] = grid[gridRow, c];
                        }
                    }
                }

                result[row] = copy;
            }

            return new TerminalSnapshot
            {
                Rows = _rows,
                Cols = _cols,
                ScrollbackCount = sbCount,
                CursorRow = _cursorRow,
                CursorCol = _cursorCol,
                CursorVisible = _cursorVisible && offset == 0,
                UseAlternateScreen = _useAlt,
                BracketedPasteMode = _bracketedPasteMode,
                ApplicationCursorKeys = _applicationCursorKeys,
                VisibleRows = result
            };
        }
    }

    public string GetSelectedText(int startVisRow, int startCol, int endVisRow, int endCol, int scrollBackOffset)
    {
        var snap = CreateSnapshot(scrollBackOffset);
        var r1 = Math.Clamp(startVisRow, 0, snap.Rows - 1);
        var c1 = Math.Clamp(startCol, 0, snap.Cols - 1);
        var r2 = Math.Clamp(endVisRow, 0, snap.Rows - 1);
        var c2 = Math.Clamp(endCol, 0, snap.Cols - 1);

        if (r1 > r2 || (r1 == r2 && c1 > c2))
        {
            (r1, r2) = (r2, r1);
            (c1, c2) = (c2, c1);
        }

        var sb = new StringBuilder();
        for (var r = r1; r <= r2; r++)
        {
            var fromCol = r == r1 ? c1 : 0;
            var toCol = r == r2 ? c2 : snap.Cols - 1;
            var rowCells = snap.VisibleRows[r];
            var lineSb = new StringBuilder();
            for (var c = fromCol; c <= toCol; c++)
            {
                var ch = rowCells[c].Ch;
                lineSb.Append(ch == '\0' ? ' ' : ch);
            }

            sb.Append(lineSb.ToString().TrimEnd());
            if (r < r2)
            {
                sb.AppendLine();
            }
        }

        return sb.ToString();
    }

    public string GetPlainText()
    {
        lock (_lock)
        {
            var sb = new StringBuilder();
            if (!_useAlt)
            {
                foreach (var row in _scrollback)
                {
                    sb.AppendLine(RowToString(row));
                }
            }

            var grid = ActiveGrid;
            for (var r = 0; r < _rows; r++)
            {
                var line = GridRowToString(grid, r, _cols);
                sb.AppendLine(line);
            }

            return sb.ToString().TrimEnd();
        }
    }

    private TerminalCell[,] ActiveGrid => _useAlt ? _alternate : _primary;

    private static TerminalCell[,] CreateGrid(int rows, int cols)
    {
        var grid = new TerminalCell[rows, cols];
        for (var r = 0; r < rows; r++)
        {
            for (var c = 0; c < cols; c++)
            {
                grid[r, c] = TerminalCell.Blank;
            }
        }

        return grid;
    }

    private static TerminalCell[,] ResizeGrid(TerminalCell[,] oldGrid, int oldRows, int oldCols, int newRows, int newCols)
    {
        var next = CreateGrid(newRows, newCols);
        var copyRows = Math.Min(oldRows, newRows);
        var copyCols = Math.Min(oldCols, newCols);
        for (var r = 0; r < copyRows; r++)
        {
            for (var c = 0; c < copyCols; c++)
            {
                next[r, c] = oldGrid[r, c];
            }
        }

        return next;
    }

    private void ProcessChar(char ch)
    {
        switch (_state)
        {
            case ParserState.EscapeSkipOne:
                _state = ParserState.Normal;
                return;

            case ParserState.Escape:
                HandleEscape(ch);
                return;

            case ParserState.Csi:
                HandleCsiChar(ch);
                return;

            case ParserState.Osc:
                HandleOscChar(ch);
                return;
        }

        switch (ch)
        {
            case '\x1B':
                _state = ParserState.Escape;
                break;

            case '\r':
                _cursorCol = 0;
                _pendingWrap = false;
                break;

            case '\n':
            case '\v':
            case '\f':
                LineFeed();
                _pendingWrap = false;
                break;

            case '\b':
                if (_pendingWrap)
                {
                    _pendingWrap = false;
                }
                else if (_cursorCol > 0)
                {
                    _cursorCol--;
                }
                break;

            case '\t':
                _pendingWrap = false;
                var nextTab = ((_cursorCol / 8) + 1) * 8;
                _cursorCol = Math.Min(_cols - 1, nextTab);
                break;

            case '\x07':
                break;

            default:
                if (ch >= ' ' && !char.IsControl(ch))
                {
                    PutChar(ch);
                }
                break;
        }
    }

    private void HandleEscape(char ch)
    {
        switch (ch)
        {
            case '[':
                _csiParams.Clear();
                _state = ParserState.Csi;
                break;

            case ']':
                _oscBuffer.Clear();
                _oscEscPending = false;
                _state = ParserState.Osc;
                break;

            case '(':
            case ')':
            case '*':
            case '+':
                _state = ParserState.EscapeSkipOne;
                break;

            case 'M':
                ReverseIndex();
                _pendingWrap = false;
                _state = ParserState.Normal;
                break;

            case 'D':
                LineFeed();
                _pendingWrap = false;
                _state = ParserState.Normal;
                break;

            case 'E':
                _cursorCol = 0;
                LineFeed();
                _pendingWrap = false;
                _state = ParserState.Normal;
                break;

            case '7':
                SaveCursor();
                _state = ParserState.Normal;
                break;

            case '8':
                RestoreCursor();
                _state = ParserState.Normal;
                break;

            case 'c':
                FullReset();
                _state = ParserState.Normal;
                break;

            default:
                _state = ParserState.Normal;
                break;
        }
    }

    private void HandleOscChar(char ch)
    {
        if (ch == '\x07')
        {
            ApplyOsc(_oscBuffer.ToString());
            _oscBuffer.Clear();
            _oscEscPending = false;
            _state = ParserState.Normal;
            return;
        }

        if (_oscEscPending && ch == '\\')
        {
            if (_oscBuffer.Length > 0 && _oscBuffer[^1] == '\x1B')
            {
                _oscBuffer.Length--;
            }

            ApplyOsc(_oscBuffer.ToString());
            _oscBuffer.Clear();
            _oscEscPending = false;
            _state = ParserState.Normal;
            return;
        }

        _oscEscPending = ch == '\x1B';
        if (_oscBuffer.Length < 4096)
        {
            _oscBuffer.Append(ch);
        }
    }

    private void ApplyOsc(string osc)
    {
        var semi = osc.IndexOf(';');
        if (semi <= 0)
        {
            return;
        }

        var code = osc[..semi];
        if (code == "0" || code == "2")
        {
            Title = osc[(semi + 1)..];
        }
    }

    private void HandleCsiChar(char ch)
    {
        if (ch >= '@' && ch <= '~')
        {
            ExecuteCsi(_csiParams.ToString(), ch);
            _csiParams.Clear();
            _state = ParserState.Normal;
            return;
        }

        if (_csiParams.Length < 256)
        {
            _csiParams.Append(ch);
        }
    }

    private void ExecuteCsi(string rawParams, char cmd)
    {
        var isPrivate = rawParams.StartsWith('?');
        var clean = isPrivate ? rawParams[1..] : rawParams;
        if (clean.StartsWith('>') || clean.StartsWith('='))
        {
            return;
        }

        var args = ParseCsiArgs(clean);
        int Arg(int idx, int def) => idx < args.Length && args[idx] > 0 ? args[idx] : def;
        int ArgZero(int idx, int def) => idx < args.Length && args[idx] >= 0 ? args[idx] : def;

        var grid = ActiveGrid;

        if (isPrivate)
        {
            switch (cmd)
            {
                case 'h':
                    SetPrivateModes(args, true);
                    break;
                case 'l':
                    SetPrivateModes(args, false);
                    break;
            }

            return;
        }

        switch (cmd)
        {
            case 'A':
                _cursorRow = Math.Max(_scrollTop, _cursorRow - Arg(0, 1));
                _pendingWrap = false;
                break;

            case 'B':
            case 'e':
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + Arg(0, 1));
                _pendingWrap = false;
                break;

            case 'C':
            case 'a':
                _cursorCol = Math.Min(_cols - 1, _cursorCol + Arg(0, 1));
                _pendingWrap = false;
                break;

            case 'D':
                _cursorCol = Math.Max(0, _cursorCol - Arg(0, 1));
                _pendingWrap = false;
                break;

            case 'E':
                _cursorRow = Math.Min(_scrollBottom, _cursorRow + Arg(0, 1));
                _cursorCol = 0;
                _pendingWrap = false;
                break;

            case 'F':
                _cursorRow = Math.Max(_scrollTop, _cursorRow - Arg(0, 1));
                _cursorCol = 0;
                _pendingWrap = false;
                break;

            case 'G':
            case '`':
                _cursorCol = Math.Clamp(Arg(0, 1) - 1, 0, _cols - 1);
                _pendingWrap = false;
                break;

            case 'd':
                _cursorRow = Math.Clamp(Arg(0, 1) - 1, 0, _rows - 1);
                _pendingWrap = false;
                break;

            case 'H':
            case 'f':
                _cursorRow = Math.Clamp(Arg(0, 1) - 1, 0, _rows - 1);
                _cursorCol = Math.Clamp(Arg(1, 1) - 1, 0, _cols - 1);
                _pendingWrap = false;
                break;

            case 'J':
                switch (ArgZero(0, 0))
                {
                    case 0:
                        ClearRange(grid, _cursorRow, _cursorCol, _rows - 1, _cols - 1);
                        break;
                    case 1:
                        ClearRange(grid, 0, 0, _cursorRow, _cursorCol);
                        break;
                    case 2:
                        ClearRange(grid, 0, 0, _rows - 1, _cols - 1);
                        break;
                    case 3:
                        _scrollback.Clear();
                        ClearRange(grid, 0, 0, _rows - 1, _cols - 1);
                        break;
                }
                _pendingWrap = false;
                break;

            case 'K':
                switch (ArgZero(0, 0))
                {
                    case 0:
                        ClearRowRange(grid, _cursorRow, _cursorCol, _cols - 1);
                        break;
                    case 1:
                        ClearRowRange(grid, _cursorRow, 0, _cursorCol);
                        break;
                    case 2:
                        ClearRowRange(grid, _cursorRow, 0, _cols - 1);
                        break;
                }
                _pendingWrap = false;
                break;

            case 'X':
                var eraseCount = Arg(0, 1);
                ClearRowRange(grid, _cursorRow, _cursorCol, Math.Min(_cols - 1, _cursorCol + eraseCount - 1));
                break;

            case 'L':
                InsertLines(Arg(0, 1));
                _pendingWrap = false;
                break;

            case 'M':
                DeleteLines(Arg(0, 1));
                _pendingWrap = false;
                break;

            case '@':
                InsertChars(Arg(0, 1));
                break;

            case 'P':
                DeleteChars(Arg(0, 1));
                break;

            case 'S':
                ScrollUpRegion(Arg(0, 1), _scrollTop, _scrollBottom, saveScrollback: false);
                break;

            case 'T':
                ScrollDownRegion(Arg(0, 1), _scrollTop, _scrollBottom);
                break;

            case 'r':
                var top = Arg(0, 1) - 1;
                var bot = Arg(1, _rows) - 1;
                if (top >= 0 && bot < _rows && top < bot)
                {
                    _scrollTop = top;
                    _scrollBottom = bot;
                }
                else
                {
                    _scrollTop = 0;
                    _scrollBottom = _rows - 1;
                }

                _cursorRow = 0;
                _cursorCol = 0;
                _pendingWrap = false;
                break;

            case 's':
                SaveCursor();
                break;

            case 'u':
                RestoreCursor();
                break;

            case 'm':
                ApplySgr(args);
                break;

            case 'n':
                if (ArgZero(0, 0) == 6)
                {
                    WriteBack?.Invoke($"\x1B[{_cursorRow + 1};{_cursorCol + 1}R");
                }
                else if (ArgZero(0, 0) == 5)
                {
                    WriteBack?.Invoke("\x1B[0n");
                }
                break;
        }
    }

    private void SetPrivateModes(int[] args, bool enable)
    {
        foreach (var mode in args)
        {
            switch (mode)
            {
                case 1:
                    _applicationCursorKeys = enable;
                    break;
                case 25:
                    _cursorVisible = enable;
                    break;
                case 47:
                case 1047:
                    SwitchAltScreen(enable, saveCursor: false);
                    break;
                case 1049:
                    SwitchAltScreen(enable, saveCursor: true);
                    break;
                case 2004:
                    _bracketedPasteMode = enable;
                    break;
            }
        }
    }

    private void SwitchAltScreen(bool enable, bool saveCursor)
    {
        if (enable == _useAlt)
        {
            return;
        }

        if (enable)
        {
            if (saveCursor)
            {
                SaveCursor();
            }

            _useAlt = true;
            ClearRange(_alternate, 0, 0, _rows - 1, _cols - 1);
            _cursorRow = 0;
            _cursorCol = 0;
            _pendingWrap = false;
        }
        else
        {
            _useAlt = false;
            if (saveCursor)
            {
                RestoreCursor();
            }

            _pendingWrap = false;
        }

        _scrollTop = 0;
        _scrollBottom = _rows - 1;
    }

    private void ApplySgr(int[] args)
    {
        if (args.Length == 0)
        {
            ResetAttributes();
            return;
        }

        for (var i = 0; i < args.Length; i++)
        {
            var code = args[i] < 0 ? 0 : args[i];
            switch (code)
            {
                case 0:
                    ResetAttributes();
                    break;
                case 1:
                    _curAttrs |= TerminalCell.AttrBold;
                    break;
                case 2:
                    _curAttrs |= TerminalCell.AttrDim;
                    break;
                case 3:
                    _curAttrs |= TerminalCell.AttrItalic;
                    break;
                case 4:
                    _curAttrs |= TerminalCell.AttrUnderline;
                    break;
                case 7:
                    _curAttrs |= TerminalCell.AttrInverse;
                    break;
                case 22:
                    _curAttrs = (byte)(_curAttrs & ~(TerminalCell.AttrBold | TerminalCell.AttrDim));
                    break;
                case 23:
                    _curAttrs = (byte)(_curAttrs & ~TerminalCell.AttrItalic);
                    break;
                case 24:
                    _curAttrs = (byte)(_curAttrs & ~TerminalCell.AttrUnderline);
                    break;
                case 27:
                    _curAttrs = (byte)(_curAttrs & ~TerminalCell.AttrInverse);
                    break;
                case >= 30 and <= 37:
                    _curFg = Palette16[code - 30];
                    break;
                case 38:
                    i = ParseExtendedColor(args, i, out var fgColor);
                    if (fgColor != 0)
                    {
                        _curFg = fgColor;
                    }
                    break;
                case 39:
                    _curFg = 0;
                    break;
                case >= 40 and <= 47:
                    _curBg = Palette16[code - 40];
                    break;
                case 48:
                    i = ParseExtendedColor(args, i, out var bgColor);
                    if (bgColor != 0)
                    {
                        _curBg = bgColor;
                    }
                    break;
                case 49:
                    _curBg = 0;
                    break;
                case >= 90 and <= 97:
                    _curFg = Palette16[8 + (code - 90)];
                    break;
                case >= 100 and <= 107:
                    _curBg = Palette16[8 + (code - 100)];
                    break;
            }
        }
    }

    private static int ParseExtendedColor(int[] args, int i, out uint color)
    {
        color = 0;
        if (i + 1 >= args.Length)
        {
            return i;
        }

        var mode = args[i + 1];
        if (mode == 5 && i + 2 < args.Length)
        {
            var idx = Math.Clamp(args[i + 2], 0, 255);
            color = Color256ToArgb(idx);
            return i + 2;
        }

        if (mode == 2 && i + 4 < args.Length)
        {
            var r = (uint)Math.Clamp(args[i + 2], 0, 255);
            var g = (uint)Math.Clamp(args[i + 3], 0, 255);
            var b = (uint)Math.Clamp(args[i + 4], 0, 255);
            color = 0xFF000000u | (r << 16) | (g << 8) | b;
            return i + 4;
        }

        return i;
    }

    private static uint Color256ToArgb(int idx)
    {
        if (idx < 16)
        {
            return Palette16[idx];
        }

        if (idx >= 232)
        {
            var gray = (uint)(8 + (idx - 232) * 10);
            return 0xFF000000u | (gray << 16) | (gray << 8) | gray;
        }

        var v = idx - 16;
        var rIdx = v / 36;
        var gIdx = (v % 36) / 6;
        var bIdx = v % 6;
        uint ToChannel(int c) => c == 0 ? 0u : (uint)(55 + c * 40);
        return 0xFF000000u | (ToChannel(rIdx) << 16) | (ToChannel(gIdx) << 8) | ToChannel(bIdx);
    }

    private void PutChar(char ch)
    {
        if (_pendingWrap)
        {
            _cursorCol = 0;
            LineFeed();
            _pendingWrap = false;
        }

        var grid = ActiveGrid;
        grid[_cursorRow, _cursorCol] = new TerminalCell
        {
            Ch = ch,
            Fg = _curFg,
            Bg = _curBg,
            Attrs = _curAttrs
        };

        if (_cursorCol + 1 >= _cols)
        {
            _pendingWrap = true;
        }
        else
        {
            _cursorCol++;
        }
    }

    private void LineFeed()
    {
        if (_cursorRow == _scrollBottom)
        {
            ScrollUpRegion(1, _scrollTop, _scrollBottom, saveScrollback: !_useAlt && _scrollTop == 0);
        }
        else if (_cursorRow + 1 < _rows)
        {
            _cursorRow++;
        }
    }

    private void ReverseIndex()
    {
        if (_cursorRow == _scrollTop)
        {
            ScrollDownRegion(1, _scrollTop, _scrollBottom);
        }
        else if (_cursorRow > 0)
        {
            _cursorRow--;
        }
    }

    private void ScrollUpRegion(int count, int top, int bottom, bool saveScrollback)
    {
        var grid = ActiveGrid;
        var n = Math.Clamp(count, 1, bottom - top + 1);

        if (saveScrollback)
        {
            for (var r = top; r < top + n; r++)
            {
                var copy = new TerminalCell[_cols];
                for (var c = 0; c < _cols; c++)
                {
                    copy[c] = grid[r, c];
                }

                _scrollback.Add(copy);
                if (_scrollback.Count > MaxScrollback)
                {
                    _scrollback.RemoveAt(0);
                }
            }
        }

        for (var r = top; r <= bottom - n; r++)
        {
            for (var c = 0; c < _cols; c++)
            {
                grid[r, c] = grid[r + n, c];
            }
        }

        ClearRange(grid, bottom - n + 1, 0, bottom, _cols - 1);
    }

    private void ScrollDownRegion(int count, int top, int bottom)
    {
        var grid = ActiveGrid;
        var n = Math.Clamp(count, 1, bottom - top + 1);

        for (var r = bottom; r >= top + n; r--)
        {
            for (var c = 0; c < _cols; c++)
            {
                grid[r, c] = grid[r - n, c];
            }
        }

        ClearRange(grid, top, 0, top + n - 1, _cols - 1);
    }

    private void InsertLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom)
        {
            return;
        }

        ScrollDownRegion(count, _cursorRow, _scrollBottom);
    }

    private void DeleteLines(int count)
    {
        if (_cursorRow < _scrollTop || _cursorRow > _scrollBottom)
        {
            return;
        }

        ScrollUpRegion(count, _cursorRow, _scrollBottom, saveScrollback: false);
    }

    private void InsertChars(int count)
    {
        var grid = ActiveGrid;
        var n = Math.Clamp(count, 1, _cols - _cursorCol);
        for (var c = _cols - 1; c >= _cursorCol + n; c--)
        {
            grid[_cursorRow, c] = grid[_cursorRow, c - n];
        }

        ClearRowRange(grid, _cursorRow, _cursorCol, _cursorCol + n - 1);
    }

    private void DeleteChars(int count)
    {
        var grid = ActiveGrid;
        var n = Math.Clamp(count, 1, _cols - _cursorCol);
        for (var c = _cursorCol; c < _cols - n; c++)
        {
            grid[_cursorRow, c] = grid[_cursorRow, c + n];
        }

        ClearRowRange(grid, _cursorRow, _cols - n, _cols - 1);
    }

    private TerminalCell BlankWithCurrentBg() =>
        new() { Ch = ' ', Fg = 0, Bg = _curBg, Attrs = 0 };

    private void ClearRowRange(TerminalCell[,] grid, int row, int fromCol, int toCol)
    {
        var blank = BlankWithCurrentBg();
        var c1 = Math.Max(0, fromCol);
        var c2 = Math.Min(_cols - 1, toCol);
        for (var c = c1; c <= c2; c++)
        {
            grid[row, c] = blank;
        }
    }

    private void ClearRange(TerminalCell[,] grid, int fromRow, int fromCol, int toRow, int toCol)
    {
        for (var r = fromRow; r <= toRow; r++)
        {
            var cStart = r == fromRow ? fromCol : 0;
            var cEnd = r == toRow ? toCol : _cols - 1;
            ClearRowRange(grid, r, cStart, cEnd);
        }
    }

    private void SaveCursor()
    {
        _savedRow = _cursorRow;
        _savedCol = _cursorCol;
        _savedFg = _curFg;
        _savedBg = _curBg;
        _savedAttrs = _curAttrs;
    }

    private void RestoreCursor()
    {
        _cursorRow = Math.Clamp(_savedRow, 0, _rows - 1);
        _cursorCol = Math.Clamp(_savedCol, 0, _cols - 1);
        _curFg = _savedFg;
        _curBg = _savedBg;
        _curAttrs = _savedAttrs;
        _pendingWrap = false;
    }

    private void ResetAttributes()
    {
        _curFg = 0;
        _curBg = 0;
        _curAttrs = 0;
    }

    private void FullReset()
    {
        _useAlt = false;
        _scrollback.Clear();
        ClearRange(_primary, 0, 0, _rows - 1, _cols - 1);
        ClearRange(_alternate, 0, 0, _rows - 1, _cols - 1);
        _cursorRow = 0;
        _cursorCol = 0;
        _pendingWrap = false;
        _cursorVisible = true;
        _applicationCursorKeys = false;
        _bracketedPasteMode = false;
        _scrollTop = 0;
        _scrollBottom = _rows - 1;
        ResetAttributes();
    }

    private static int[] ParseCsiArgs(string raw)
    {
        if (string.IsNullOrEmpty(raw))
        {
            return [];
        }

        var parts = raw.Split(';');
        var nums = new int[parts.Length];
        for (var i = 0; i < parts.Length; i++)
        {
            nums[i] = int.TryParse(parts[i], out var val) ? val : -1;
        }

        return nums;
    }

    private static string RowToString(TerminalCell[] row)
    {
        var sb = new StringBuilder(row.Length);
        foreach (var cell in row)
        {
            sb.Append(cell.Ch == '\0' ? ' ' : cell.Ch);
        }

        return sb.ToString().TrimEnd();
    }

    private static string GridRowToString(TerminalCell[,] grid, int row, int cols)
    {
        var sb = new StringBuilder(cols);
        for (var c = 0; c < cols; c++)
        {
            var ch = grid[row, c].Ch;
            sb.Append(ch == '\0' ? ' ' : ch);
        }

        return sb.ToString().TrimEnd();
    }
}
