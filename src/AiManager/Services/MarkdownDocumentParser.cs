using System.Text;

namespace AiManager.Services;

public enum MarkdownTableAlignment
{
    Left,
    Center,
    Right
}

public abstract record MarkdownBlock;

public sealed record MarkdownParagraphBlock(string Text) : MarkdownBlock;

public sealed record MarkdownHeadingBlock(int Level, string Text) : MarkdownBlock;

public sealed record MarkdownCodeBlock(string Language, string Code) : MarkdownBlock;

public sealed record MarkdownTableBlock(
    IReadOnlyList<string> Headers,
    IReadOnlyList<MarkdownTableAlignment> Alignments,
    IReadOnlyList<IReadOnlyList<string>> Rows) : MarkdownBlock;

public sealed record MarkdownBlockquoteBlock(
    string? CalloutKind,
    IReadOnlyList<MarkdownBlock> Children) : MarkdownBlock;

public sealed record MarkdownHorizontalRuleBlock : MarkdownBlock;

public sealed record MarkdownListItem(
    int IndentLevel,
    bool IsOrdered,
    string Marker,
    bool? IsChecked,
    string Text);

public sealed record MarkdownListBlock(IReadOnlyList<MarkdownListItem> Items) : MarkdownBlock;

public sealed record MarkdownImageBlock(string AltText, string Source) : MarkdownBlock;

public static class MarkdownDocumentParser
{
    private static readonly string[] CalloutKinds = ["NOTE", "TIP", "IMPORTANT", "WARNING", "CAUTION"];

    public static IReadOnlyList<MarkdownBlock> Parse(string? markdown)
    {
        var blocks = new List<MarkdownBlock>();
        if (string.IsNullOrWhiteSpace(markdown))
        {
            return blocks;
        }

        var lines = markdown.Replace("\r\n", "\n").Replace("\r", "\n").Split('\n');
        var paragraph = new List<string>();
        var listItems = new List<MarkdownListItem>();
        var i = 0;

        void FlushParagraph()
        {
            if (paragraph.Count == 0)
            {
                return;
            }

            blocks.Add(new MarkdownParagraphBlock(string.Join('\n', paragraph)));
            paragraph.Clear();
        }

        void FlushList()
        {
            if (listItems.Count == 0)
            {
                return;
            }

            blocks.Add(new MarkdownListBlock(listItems.ToList()));
            listItems.Clear();
        }

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (TryParseFenceStart(trimmed, out var fenceChar, out var fenceLength, out var language))
            {
                FlushParagraph();
                FlushList();
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !IsFenceEnd(lines[i].TrimStart(), fenceChar, fenceLength))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }

                if (i < lines.Length)
                {
                    i++;
                }

                blocks.Add(new MarkdownCodeBlock(language, string.Join('\n', codeLines)));
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph();
                FlushList();
                i++;
                continue;
            }

            if (i + 1 < lines.Length && TryParseTableStart(line, lines[i + 1], out var headers, out var alignments))
            {
                FlushParagraph();
                FlushList();
                i += 2;
                var rows = new List<IReadOnlyList<string>>();
                while (i < lines.Length && IsTableBodyLine(lines[i]))
                {
                    var cells = SplitTableRow(lines[i], out _);
                    rows.Add(NormalizeTableRow(cells, headers.Count));
                    i++;
                }

                blocks.Add(new MarkdownTableBlock(headers, alignments, rows));
                continue;
            }

            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                FlushParagraph();
                FlushList();
                blocks.Add(new MarkdownHeadingBlock(level, headingText));
                i++;
                continue;
            }

            if (IsHorizontalRule(trimmed))
            {
                FlushParagraph();
                FlushList();
                blocks.Add(new MarkdownHorizontalRuleBlock());
                i++;
                continue;
            }

            if (trimmed.StartsWith('>'))
            {
                FlushParagraph();
                FlushList();
                var quoteLines = new List<string>();
                while (i < lines.Length)
                {
                    var qt = lines[i].TrimStart();
                    if (!qt.StartsWith('>'))
                    {
                        break;
                    }

                    var inner = qt.Length > 1 && qt[1] == ' ' ? qt[2..] : qt[1..];
                    quoteLines.Add(inner);
                    i++;
                }

                blocks.Add(BuildBlockquote(quoteLines));
                continue;
            }

            if (TryParseStandaloneImage(trimmed, out var imgAlt, out var imgSrc))
            {
                FlushParagraph();
                FlushList();
                blocks.Add(new MarkdownImageBlock(imgAlt, imgSrc));
                i++;
                continue;
            }

            if (TryParseListItem(line, out var listItem))
            {
                FlushParagraph();
                listItems.Add(listItem);
                i++;
                continue;
            }

            FlushList();
            paragraph.Add(line);
            i++;
        }

        FlushParagraph();
        FlushList();
        return blocks;
    }

    private static bool TryParseFenceStart(string trimmed, out char fenceChar, out int fenceLength, out string language)
    {
        fenceChar = '\0';
        fenceLength = 0;
        language = string.Empty;

        if (trimmed.Length < 3 || (trimmed[0] != '`' && trimmed[0] != '~'))
        {
            return false;
        }

        var ch = trimmed[0];
        var len = 0;
        while (len < trimmed.Length && trimmed[len] == ch)
        {
            len++;
        }

        if (len < 3)
        {
            return false;
        }

        var rest = trimmed[len..].Trim();
        if (ch == '`' && rest.Contains('`'))
        {
            return false;
        }

        var spaceIdx = rest.IndexOfAny([' ', '\t']);
        language = spaceIdx >= 0 ? rest[..spaceIdx] : rest;
        fenceChar = ch;
        fenceLength = len;
        return true;
    }

    private static bool IsFenceEnd(string trimmed, char fenceChar, int minLength)
    {
        if (trimmed.Length < minLength || trimmed[0] != fenceChar)
        {
            return false;
        }

        var count = 0;
        while (count < trimmed.Length && trimmed[count] == fenceChar)
        {
            count++;
        }

        return count >= minLength && string.IsNullOrWhiteSpace(trimmed[count..]);
    }

    private static bool TryParseHeading(string trimmed, out int level, out string text)
    {
        level = 0;
        while (level < trimmed.Length && level < 7 && trimmed[level] == '#')
        {
            level++;
        }

        if (level is >= 1 and <= 6 && level < trimmed.Length && trimmed[level] == ' ')
        {
            text = trimmed[(level + 1)..].Trim();
            return true;
        }

        level = 0;
        text = string.Empty;
        return false;
    }

    private static bool IsHorizontalRule(string trimmed)
    {
        var compact = new StringBuilder();
        foreach (var ch in trimmed)
        {
            if (ch is ' ' or '\t')
            {
                continue;
            }

            compact.Append(ch);
        }

        if (compact.Length < 3)
        {
            return false;
        }

        var marker = compact[0];
        if (marker is not ('-' or '*' or '_'))
        {
            return false;
        }

        for (var i = 1; i < compact.Length; i++)
        {
            if (compact[i] != marker)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseTableStart(
        string headerLine,
        string separatorLine,
        out IReadOnlyList<string> headers,
        out IReadOnlyList<MarkdownTableAlignment> alignments)
    {
        headers = [];
        alignments = [];

        if (!headerLine.Contains('|') || !separatorLine.Contains('|'))
        {
            return false;
        }

        var headerCells = SplitTableRow(headerLine, out var headerHasOuterPipes);
        var sepCells = SplitTableRow(separatorLine, out var sepHasOuterPipes);

        if (headerCells.Count == 0 || headerCells.Count != sepCells.Count)
        {
            return false;
        }

        if (headerCells.Count == 1 && !(headerHasOuterPipes && sepHasOuterPipes))
        {
            return false;
        }

        var parsedAlignments = new List<MarkdownTableAlignment>(sepCells.Count);
        foreach (var cell in sepCells)
        {
            if (!TryParseSeparatorCell(cell, out var align))
            {
                return false;
            }

            parsedAlignments.Add(align);
        }

        headers = headerCells;
        alignments = parsedAlignments;
        return true;
    }

    private static bool TryParseSeparatorCell(string cell, out MarkdownTableAlignment alignment)
    {
        alignment = MarkdownTableAlignment.Left;
        var s = cell.Trim();
        if (s.Length == 0)
        {
            return false;
        }

        var startsColon = s[0] == ':';
        var endsColon = s.Length > 1 && s[^1] == ':';
        var start = startsColon ? 1 : 0;
        var end = endsColon ? s.Length - 1 : s.Length;

        if (end - start < 1)
        {
            return false;
        }

        for (var i = start; i < end; i++)
        {
            if (s[i] != '-')
            {
                return false;
            }
        }

        alignment = (startsColon, endsColon) switch
        {
            (true, true) => MarkdownTableAlignment.Center,
            (false, true) => MarkdownTableAlignment.Right,
            _ => MarkdownTableAlignment.Left
        };
        return true;
    }

    private static bool IsTableBodyLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains('|'))
        {
            return false;
        }

        var trimmed = line.TrimStart();
        if (TryParseFenceStart(trimmed, out _, out _, out _) ||
            TryParseHeading(trimmed, out _, out _) ||
            IsHorizontalRule(trimmed) ||
            trimmed.StartsWith('>'))
        {
            return false;
        }

        return true;
    }

    private static List<string> SplitTableRow(string line, out bool hasOuterPipes)
    {
        var trimmed = line.Trim();
        var startsWithPipe = trimmed.StartsWith('|');
        var endsWithPipe = trimmed.Length > 1 && trimmed.EndsWith('|') && !IsEscapedAt(trimmed, trimmed.Length - 1);
        hasOuterPipes = startsWithPipe && endsWithPipe;

        var startIdx = startsWithPipe ? 1 : 0;
        var endIdx = endsWithPipe ? trimmed.Length - 1 : trimmed.Length;
        var inner = startIdx <= endIdx ? trimmed[startIdx..endIdx] : string.Empty;

        var cells = new List<string>();
        var current = new StringBuilder();
        var inCode = false;

        for (var i = 0; i < inner.Length; i++)
        {
            var ch = inner[i];
            if (ch == '\\' && i + 1 < inner.Length && inner[i + 1] == '|')
            {
                current.Append('|');
                i++;
                continue;
            }

            if (ch == '`')
            {
                inCode = !inCode;
                current.Append(ch);
                continue;
            }

            if (ch == '|' && !inCode)
            {
                cells.Add(current.ToString().Trim());
                current.Clear();
                continue;
            }

            current.Append(ch);
        }

        cells.Add(current.ToString().Trim());
        return cells;
    }

    private static bool IsEscapedAt(string text, int index)
    {
        var backslashes = 0;
        for (var i = index - 1; i >= 0 && text[i] == '\\'; i--)
        {
            backslashes++;
        }

        return backslashes % 2 == 1;
    }

    private static IReadOnlyList<string> NormalizeTableRow(List<string> cells, int columnCount)
    {
        if (cells.Count == columnCount)
        {
            return cells;
        }

        var result = new string[columnCount];
        var copyCount = Math.Min(cells.Count, columnCount);
        for (var i = 0; i < copyCount; i++)
        {
            result[i] = cells[i];
        }

        for (var i = copyCount; i < columnCount; i++)
        {
            result[i] = string.Empty;
        }

        return result;
    }

    private static MarkdownBlockquoteBlock BuildBlockquote(List<string> quoteLines)
    {
        string? calloutKind = null;
        if (quoteLines.Count > 0)
        {
            var first = quoteLines[0].TrimStart();
            if (first.StartsWith("[!", StringComparison.Ordinal))
            {
                var closeIdx = first.IndexOf(']');
                if (closeIdx > 2)
                {
                    var candidate = first[2..closeIdx].Trim().ToUpperInvariant();
                    if (CalloutKinds.Contains(candidate, StringComparer.Ordinal))
                    {
                        calloutKind = candidate;
                        var remainder = first[(closeIdx + 1)..].TrimStart();
                        if (string.IsNullOrEmpty(remainder))
                        {
                            quoteLines.RemoveAt(0);
                        }
                        else
                        {
                            quoteLines[0] = remainder;
                        }
                    }
                }
            }
        }

        var children = Parse(string.Join('\n', quoteLines));
        return new MarkdownBlockquoteBlock(calloutKind, children);
    }

    private static bool TryParseStandaloneImage(string trimmed, out string altText, out string source)
    {
        altText = string.Empty;
        source = string.Empty;

        if (!trimmed.StartsWith("![", StringComparison.Ordinal))
        {
            return false;
        }

        var closeBracket = trimmed.IndexOf(']', 2);
        if (closeBracket < 2 || closeBracket + 1 >= trimmed.Length || trimmed[closeBracket + 1] != '(')
        {
            return false;
        }

        var targetStart = closeBracket + 2;
        var pos = targetStart;
        var depth = 0;
        while (pos < trimmed.Length)
        {
            var ch = trimmed[pos];
            if (ch == '(')
            {
                depth++;
            }
            else if (ch == ')')
            {
                if (depth == 0)
                {
                    break;
                }

                depth--;
            }

            pos++;
        }

        if (pos != trimmed.Length - 1 || trimmed[pos] != ')')
        {
            return false;
        }

        var rawTarget = trimmed[targetStart..pos].Trim();
        var titleIdx = rawTarget.IndexOf(" \"", StringComparison.Ordinal);
        if (titleIdx > 0)
        {
            rawTarget = rawTarget[..titleIdx].Trim();
        }

        if (rawTarget.Length >= 2 && rawTarget[0] == '<' && rawTarget[^1] == '>')
        {
            rawTarget = rawTarget[1..^1].Trim();
        }

        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            return false;
        }

        altText = trimmed[2..closeBracket].Trim();
        source = rawTarget;
        return true;
    }

    private static bool TryParseListItem(string line, out MarkdownListItem item)
    {
        item = null!;
        var spaces = 0;
        var pos = 0;
        while (pos < line.Length && (line[pos] == ' ' || line[pos] == '\t'))
        {
            spaces += line[pos] == '\t' ? 2 : 1;
            pos++;
        }

        var indent = Math.Clamp(spaces / 2, 0, 6);
        var rest = line[pos..];

        if (rest.Length >= 2 && (rest[0] == '-' || rest[0] == '*' || rest[0] == '+') && rest[1] == ' ')
        {
            var body = rest[2..];
            bool? isChecked = null;
            if (body.Length >= 4 && body[0] == '[' && body[2] == ']' && body[3] == ' ' &&
                (body[1] == ' ' || body[1] == 'x' || body[1] == 'X'))
            {
                isChecked = body[1] != ' ';
                body = body[4..];
            }

            item = new MarkdownListItem(indent, false, rest[0].ToString(), isChecked, body);
            return true;
        }

        var digits = 0;
        while (digits < rest.Length && char.IsDigit(rest[digits]))
        {
            digits++;
        }

        if (digits > 0 && digits + 1 < rest.Length && (rest[digits] == '.' || rest[digits] == ')') && rest[digits + 1] == ' ')
        {
            var marker = rest[..(digits + 1)];
            var body = rest[(digits + 2)..];
            item = new MarkdownListItem(indent, true, marker, null, body);
            return true;
        }

        return false;
    }
}
