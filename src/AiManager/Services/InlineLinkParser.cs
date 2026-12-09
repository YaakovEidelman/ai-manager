using System.Text;

namespace AiManager.Services;

public enum InlineSegmentKind
{
    Text,
    Code,
    Bold,
    Italic,
    Link
}

public sealed record InlineSegment(InlineSegmentKind Kind, string Text, string? Target = null);

public static class InlineLinkParser
{
    private static readonly string[] BareUrlPrefixes =
    [
        "https://",
        "http://",
        "file://",
        "mailto:",
        "www."
    ];

    public static List<InlineSegment> ParseMarkdownInlines(string text)
    {
        return ParseInternal(text, parseMarkdownFormatting: true);
    }

    public static List<InlineSegment> ParsePlainTextLinks(string text)
    {
        return ParseInternal(text, parseMarkdownFormatting: false);
    }

    private static List<InlineSegment> ParseInternal(string text, bool parseMarkdownFormatting)
    {
        var result = new List<InlineSegment>();
        if (string.IsNullOrEmpty(text))
        {
            return result;
        }

        var sb = new StringBuilder();
        var i = 0;

        void FlushText()
        {
            if (sb.Length > 0)
            {
                result.Add(new InlineSegment(InlineSegmentKind.Text, sb.ToString()));
                sb.Clear();
            }
        }

        while (i < text.Length)
        {
            if (parseMarkdownFormatting && text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i)
                {
                    FlushText();
                    result.Add(new InlineSegment(InlineSegmentKind.Code, text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            if (text[i] == '[' && TryParseMarkdownLink(text, i, out var linkLabel, out var linkTarget, out var linkNext))
            {
                FlushText();
                result.Add(new InlineSegment(InlineSegmentKind.Link, linkLabel, linkTarget));
                i = linkNext;
                continue;
            }

            if (text[i] == '<' && TryParseAutoLink(text, i, out var autoUrl, out var autoNext))
            {
                FlushText();
                result.Add(new InlineSegment(InlineSegmentKind.Link, autoUrl, autoUrl));
                i = autoNext;
                continue;
            }

            if (parseMarkdownFormatting && i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 1)
                {
                    FlushText();
                    var boldInner = text[(i + 2)..end];
                    if (boldInner.Length >= 2 &&
                        boldInner[0] == '`' &&
                        boldInner[^1] == '`' &&
                        boldInner.IndexOf('`', 1) == boldInner.Length - 1)
                    {
                        result.Add(new InlineSegment(InlineSegmentKind.Code, boldInner[1..^1]));
                    }
                    else
                    {
                        result.Add(new InlineSegment(InlineSegmentKind.Bold, boldInner));
                    }

                    i = end + 2;
                    continue;
                }
            }

            if (parseMarkdownFormatting && text[i] == '*' && i + 1 < text.Length && text[i + 1] != ' ')
            {
                var end = text.IndexOf('*', i + 1);
                if (end > i + 1)
                {
                    FlushText();
                    result.Add(new InlineSegment(InlineSegmentKind.Italic, text[(i + 1)..end]));
                    i = end + 1;
                    continue;
                }
            }

            if (IsBareUrlBoundary(text, i) && TryParseBareUrl(text, i, out var bareUrl, out var bareNext))
            {
                FlushText();
                result.Add(new InlineSegment(InlineSegmentKind.Link, bareUrl, bareUrl));
                i = bareNext;
                continue;
            }

            sb.Append(text[i]);
            i++;
        }

        FlushText();
        return result;
    }

    private static bool TryParseMarkdownLink(string text, int start, out string label, out string target, out int nextIndex)
    {
        label = string.Empty;
        target = string.Empty;
        nextIndex = start;

        var pos = start + 1;
        while (pos < text.Length)
        {
            var ch = text[pos];
            if (ch == '\n' || ch == '\r' || ch == '[')
            {
                return false;
            }

            if (ch == ']')
            {
                break;
            }

            pos++;
        }

        if (pos >= text.Length || text[pos] != ']' || pos == start + 1)
        {
            return false;
        }

        if (pos + 1 >= text.Length || text[pos + 1] != '(')
        {
            return false;
        }

        var targetStart = pos + 2;
        var tPos = targetStart;
        var depth = 0;

        while (tPos < text.Length)
        {
            var ch = text[tPos];
            if (ch == '\n' || ch == '\r')
            {
                return false;
            }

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

            tPos++;
        }

        if (tPos >= text.Length || text[tPos] != ')')
        {
            return false;
        }

        var rawLabel = text[(start + 1)..pos].Trim();
        var rawTarget = text[targetStart..tPos].Trim();
        if (string.IsNullOrWhiteSpace(rawLabel) || string.IsNullOrWhiteSpace(rawTarget))
        {
            return false;
        }

        if (rawTarget.Length >= 2 && rawTarget[0] == '<' && rawTarget[^1] == '>')
        {
            rawTarget = rawTarget[1..^1].Trim();
        }
        else
        {
            var titleIdx = rawTarget.IndexOf(" \"", StringComparison.Ordinal);
            if (titleIdx > 0)
            {
                rawTarget = rawTarget[..titleIdx].Trim();
            }
        }

        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            return false;
        }

        label = rawLabel;
        target = rawTarget;
        nextIndex = tPos + 1;
        return true;
    }

    private static bool TryParseAutoLink(string text, int start, out string url, out int nextIndex)
    {
        url = string.Empty;
        nextIndex = start;

        var end = text.IndexOf('>', start + 1);
        if (end <= start + 1)
        {
            return false;
        }

        var inner = text[(start + 1)..end];
        if (inner.IndexOfAny([' ', '\t', '\r', '\n', '<']) >= 0)
        {
            return false;
        }

        if (!inner.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
            !inner.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !inner.StartsWith("file://", StringComparison.OrdinalIgnoreCase) &&
            !inner.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        url = inner;
        nextIndex = end + 1;
        return true;
    }

    private static bool IsBareUrlBoundary(string text, int index)
    {
        if (index == 0)
        {
            return true;
        }

        var prev = text[index - 1];
        return char.IsWhiteSpace(prev) || prev is '(' or '[' or '<' or '"' or '\'' or '=';
    }

    private static bool TryParseBareUrl(string text, int start, out string url, out int nextIndex)
    {
        url = string.Empty;
        nextIndex = start;

        string? matchedPrefix = null;
        foreach (var prefix in BareUrlPrefixes)
        {
            if (start + prefix.Length <= text.Length &&
                string.Compare(text, start, prefix, 0, prefix.Length, StringComparison.OrdinalIgnoreCase) == 0)
            {
                matchedPrefix = prefix;
                break;
            }
        }

        if (matchedPrefix is null)
        {
            return false;
        }

        var end = start + matchedPrefix.Length;
        while (end < text.Length)
        {
            var ch = text[end];
            if (char.IsWhiteSpace(ch) || ch is '<' or '>' or '"' or '\'' or '`')
            {
                break;
            }

            end++;
        }

        var raw = text[start..end];
        var trimmedLen = raw.Length;

        while (trimmedLen > matchedPrefix.Length)
        {
            var last = raw[trimmedLen - 1];
            if (last is '.' or ',' or ';' or ':' or '!' or '?')
            {
                trimmedLen--;
                continue;
            }

            if (last == ')' && CountChar(raw[..trimmedLen], ')') > CountChar(raw[..trimmedLen], '('))
            {
                trimmedLen--;
                continue;
            }

            if (last == ']' && CountChar(raw[..trimmedLen], ']') > CountChar(raw[..trimmedLen], '['))
            {
                trimmedLen--;
                continue;
            }

            break;
        }

        if (trimmedLen <= matchedPrefix.Length)
        {
            return false;
        }

        var finalUrl = raw[..trimmedLen];
        if (matchedPrefix == "www." && !finalUrl.Contains('.', StringComparison.Ordinal))
        {
            return false;
        }

        url = finalUrl;
        nextIndex = start + trimmedLen;
        return true;
    }

    private static int CountChar(string value, char target)
    {
        var count = 0;
        foreach (var ch in value)
        {
            if (ch == target)
            {
                count++;
            }
        }

        return count;
    }
}
