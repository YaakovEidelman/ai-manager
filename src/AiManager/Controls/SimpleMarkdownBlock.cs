using System.Text;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Layout;
using Avalonia.Media;

namespace AiManager.Controls;

public sealed class SimpleMarkdownBlock : StackPanel
{
    public static readonly StyledProperty<string> MarkdownProperty =
        AvaloniaProperty.Register<SimpleMarkdownBlock, string>(nameof(Markdown), string.Empty);

    private string? _lastRenderedMarkdown;

    public SimpleMarkdownBlock()
    {
        Spacing = 8;
        Orientation = Orientation.Vertical;
    }

    public string Markdown
    {
        get => GetValue(MarkdownProperty);
        set => SetValue(MarkdownProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MarkdownProperty)
        {
            RenderMarkdown();
        }
    }

    private void RenderMarkdown()
    {
        var text = Markdown;
        if (string.Equals(text, _lastRenderedMarkdown, StringComparison.Ordinal))
        {
            return;
        }

        _lastRenderedMarkdown = text;
        Children.Clear();
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var primaryBrush = ResolveBrush("TextPrimary", "#1B1E23");
        var dimBrush = ResolveBrush("TextDim", "#666D76");
        var codeBgBrush = ResolveBrush("BgCode", "#F1F2EE");
        var codeFgBrush = ResolveBrush("TextCode", "#24292F");

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        var i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
                var codeLines = new List<string>();
                i++;
                while (i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal))
                {
                    codeLines.Add(lines[i]);
                    i++;
                }

                Children.Add(CreateCodeBlock(string.Join('\n', codeLines)));
                i++;
                continue;
            }

            if (string.IsNullOrWhiteSpace(line))
            {
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
                i++;
                continue;
            }

            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
                Children.Add(CreateHeading(level, headingText, primaryBrush, dimBrush, codeBgBrush, codeFgBrush));
                i++;
                continue;
            }

            if (IsBulletLine(trimmed, out var bulletText))
            {
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
                Children.Add(CreateBulletLine(bulletText, primaryBrush, dimBrush, codeBgBrush, codeFgBrush));
                i++;
                continue;
            }

            paragraph.Add(line);
            i++;
        }

        FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
    }

    private void FlushParagraph(
        List<string> lines,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush codeBgBrush,
        IBrush codeFgBrush)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var joined = string.Join('\n', lines);
        lines.Clear();
        var tb = CreateInlineTextBlock(joined, 13.5, FontWeight.Normal, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
        Children.Add(tb);
    }

    private static Control CreateHeading(
        int level,
        string text,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush codeBgBrush,
        IBrush codeFgBrush)
    {
        var size = level switch
        {
            1 => 16.0,
            2 => 14.5,
            _ => 13.5
        };
        var tb = CreateInlineTextBlock(text, size, FontWeight.SemiBold, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
        tb.Margin = new Thickness(0, 4, 0, 0);
        return tb;
    }

    private static Control CreateBulletLine(
        string text,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush codeBgBrush,
        IBrush codeFgBrush)
    {
        return CreateInlineTextBlock($"  \u2022 {text}", 13.5, FontWeight.Normal, primaryBrush, dimBrush, codeBgBrush, codeFgBrush);
    }

    private static Control CreateCodeBlock(string code)
    {
        var tb = new SelectableTextBlock
        {
            Text = code
        };
        tb.Classes.Add("md-code-text");

        var border = new Border
        {
            Child = tb
        };
        border.Classes.Add("md-code-block");
        return border;
    }

    private static SelectableTextBlock CreateInlineTextBlock(
        string text,
        double fontSize,
        FontWeight defaultWeight,
        IBrush defaultBrush,
        IBrush dimBrush,
        IBrush codeBgBrush,
        IBrush codeFgBrush)
    {
        var tb = new SelectableTextBlock
        {
            FontSize = fontSize,
            FontWeight = defaultWeight,
            Foreground = defaultBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = fontSize * 1.55
        };

        var inlines = tb.Inlines;
        if (inlines is null)
        {
            tb.Text = text;
            return tb;
        }

        var sb = new StringBuilder();
        var i = 0;

        void FlushNormal()
        {
            if (sb.Length > 0)
            {
                inlines.Add(new Run(sb.ToString()));
                sb.Clear();
            }
        }

        while (i < text.Length)
        {
            if (text[i] == '`')
            {
                var end = text.IndexOf('`', i + 1);
                if (end > i)
                {
                    FlushNormal();
                    var code = text[(i + 1)..end];
                    inlines.Add(new Run(code)
                    {
                        Foreground = codeFgBrush,
                        Background = codeBgBrush
                    });
                    i = end + 1;
                    continue;
                }
            }

            if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*')
            {
                var end = text.IndexOf("**", i + 2, StringComparison.Ordinal);
                if (end > i + 1)
                {
                    FlushNormal();
                    inlines.Add(new Run(text[(i + 2)..end])
                    {
                        FontWeight = FontWeight.Bold
                    });
                    i = end + 2;
                    continue;
                }
            }

            if (text[i] == '*' && (i + 1 < text.Length && text[i + 1] != ' '))
            {
                var end = text.IndexOf('*', i + 1);
                if (end > i + 1)
                {
                    FlushNormal();
                    inlines.Add(new Run(text[(i + 1)..end])
                    {
                        FontStyle = FontStyle.Italic,
                        Foreground = dimBrush
                    });
                    i = end + 1;
                    continue;
                }
            }

            sb.Append(text[i]);
            i++;
        }

        FlushNormal();
        return tb;
    }

    private IBrush ResolveBrush(string key, string fallbackHex)
    {
        if (Application.Current is not null &&
            Application.Current.TryFindResource(key, ActualThemeVariant, out var resource) &&
            resource is IBrush brush)
        {
            return brush;
        }

        return Brush.Parse(fallbackHex);
    }

    private static bool TryParseHeading(string trimmed, out int level, out string text)
    {
        level = 0;
        while (level < trimmed.Length && level < 4 && trimmed[level] == '#')
        {
            level++;
        }

        if (level is >= 1 and <= 3 && level < trimmed.Length && trimmed[level] == ' ')
        {
            text = trimmed[(level + 1)..].Trim();
            return true;
        }

        level = 0;
        text = string.Empty;
        return false;
    }

    private static bool IsBulletLine(string trimmed, out string text)
    {
        if ((trimmed.StartsWith("- ", StringComparison.Ordinal) || trimmed.StartsWith("* ", StringComparison.Ordinal))
            && trimmed.Length > 2)
        {
            text = trimmed[2..];
            return true;
        }

        var dotIdx = 0;
        while (dotIdx < trimmed.Length && char.IsDigit(trimmed[dotIdx]))
        {
            dotIdx++;
        }

        if (dotIdx > 0 && dotIdx + 1 < trimmed.Length && trimmed[dotIdx] == '.' && trimmed[dotIdx + 1] == ' ')
        {
            text = trimmed[(dotIdx + 2)..];
            return true;
        }

        text = string.Empty;
        return false;
    }
}
