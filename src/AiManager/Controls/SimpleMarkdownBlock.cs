using AiManager.Services;
using Avalonia;
using Avalonia.Controls;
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
        var linkBrush = ResolveBrush("TextLink", "#1A62C6");

        var lines = text.Replace("\r\n", "\n").Split('\n');
        var paragraph = new List<string>();
        var i = 0;

        while (i < lines.Length)
        {
            var line = lines[i];
            var trimmed = line.TrimStart();

            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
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
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
                i++;
                continue;
            }

            if (TryParseHeading(trimmed, out var level, out var headingText))
            {
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
                Children.Add(CreateHeading(level, headingText, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush));
                i++;
                continue;
            }

            if (IsBulletLine(trimmed, out var bulletText))
            {
                FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
                Children.Add(CreateBulletLine(bulletText, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush));
                i++;
                continue;
            }

            paragraph.Add(line);
            i++;
        }

        FlushParagraph(paragraph, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
    }

    private void FlushParagraph(
        List<string> lines,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush codeBgBrush,
        IBrush codeFgBrush,
        IBrush linkBrush)
    {
        if (lines.Count == 0)
        {
            return;
        }

        var joined = string.Join('\n', lines);
        lines.Clear();
        var tb = CreateInlineTextBlock(joined, 13.5, FontWeight.Normal, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
        Children.Add(tb);
    }

    private static Control CreateHeading(
        int level,
        string text,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush codeBgBrush,
        IBrush codeFgBrush,
        IBrush linkBrush)
    {
        var size = level switch
        {
            1 => 16.0,
            2 => 14.5,
            _ => 13.5
        };
        var tb = CreateInlineTextBlock(text, size, FontWeight.SemiBold, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
        tb.Margin = new Thickness(0, 4, 0, 0);
        return tb;
    }

    private static Control CreateBulletLine(
        string text,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush codeBgBrush,
        IBrush codeFgBrush,
        IBrush linkBrush)
    {
        return CreateInlineTextBlock($"  \u2022 {text}", 13.5, FontWeight.Normal, primaryBrush, dimBrush, codeBgBrush, codeFgBrush, linkBrush);
    }

    private static Control CreateCodeBlock(string code)
    {
        var tb = new SelectableTextBlock
        {
            Text = code
        };
        tb.Classes.Add("md-code-text");

        var copyBtn = new CopyIconButton
        {
            CopyText = CommandDetector.NormalizeForCopy(code),
            CopyTooltip = "copy command",
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(8, 0, 0, 0)
        };

        var grid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto")
        };
        Grid.SetColumn(tb, 0);
        Grid.SetColumn(copyBtn, 1);
        grid.Children.Add(tb);
        grid.Children.Add(copyBtn);

        var border = new Border
        {
            Child = grid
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
        IBrush codeFgBrush,
        IBrush linkBrush)
    {
        var tb = new LinkSelectableTextBlock
        {
            FontSize = fontSize,
            FontWeight = defaultWeight,
            Foreground = defaultBrush,
            TextWrapping = TextWrapping.Wrap,
            LineHeight = fontSize * 1.55
        };

        var segments = InlineLinkParser.ParseMarkdownInlines(text);
        tb.SetInlineRuns(segments, codeFgBrush, codeBgBrush, dimBrush, linkBrush);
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
