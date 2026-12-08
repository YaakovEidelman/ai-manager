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

    private static readonly IBrush TextPrimaryBrush = Brush.Parse("#E2E6EC");
    private static readonly IBrush TextDimBrush = Brush.Parse("#8B949E");
    private static readonly IBrush CodeBgBrush = Brush.Parse("#14171C");
    private static readonly IBrush CodeBorderBrush = Brush.Parse("#1C2026");
    private static readonly IBrush InlineCodeFgBrush = Brush.Parse("#D2DCE8");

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
        Children.Clear();
        var text = Markdown;
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        var i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph(paragraph);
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
                FlushParagraph(paragraph);
                i++;
                continue;
            }

            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                FlushParagraph(paragraph);
                Children.Add(CreateHeading(level, headingText));
                i++;
                continue;
            }

            if (IsBulletLine(trimmed, out var bulletText))
            {
                FlushParagraph(paragraph);
                Children.Add(CreateBulletLine(bulletText));
                i++;
                continue;
            }

            paragraph.Add(line);
            i++;
        }

        FlushParagraph(paragraph);
    }

    private void FlushParagraph(List<string> lines)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var joined = string.Join('\n', lines);
        lines.Clear();
        var tb = CreateInlineTextBlock(joined, 13.5, FontWeight.Normal, TextPrimaryBrush);
        Children.Add(tb);
    }

    private static Control CreateHeading(int level, string text)
    {
        var size = level switch
        {
            1 => 16.0,
            2 => 14.5,
            _ => 13.5
        };
        var tb = CreateInlineTextBlock(text, size, FontWeight.SemiBold, TextPrimaryBrush);
        tb.Margin = new Thickness(0, 4, 0, 0);
        return tb;
    }

    private static Control CreateBulletLine(string text)
    {
        var tb = CreateInlineTextBlock($"  \u2022 {text}", 13.5, FontWeight.Normal, TextPrimaryBrush);
        return tb;
    }

    private static Control CreateCodeBlock(string code)
    {
        var tb = new SelectableTextBlock
        {
            Text = code,
            FontSize = 12.5,
            Foreground = InlineCodeFgBrush,
            TextWrapping = TextWrapping.Wrap
        };

        return new Border
        {
            Background = CodeBgBrush,
            BorderBrush = CodeBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(4),
            Padding = new Thickness(12, 10),
            Child = tb
        };
    }

    private static SelectableTextBlock CreateInlineTextBlock(
        string text,
        double fontSize,
        FontWeight defaultWeight,
        IBrush defaultBrush)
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
                        Foreground = InlineCodeFgBrush,
                        Background = CodeBgBrush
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
                        Foreground = TextDimBrush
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
