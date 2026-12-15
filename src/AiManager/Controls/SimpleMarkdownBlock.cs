using AiManager.Services;
using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace AiManager.Controls;

public sealed class SimpleMarkdownBlock : StackPanel
{
    public static readonly StyledProperty<string> MarkdownProperty =
        AvaloniaProperty.Register<SimpleMarkdownBlock, string>(nameof(Markdown), string.Empty);

    private static readonly Dictionary<Avalonia.Styling.ThemeVariant, MarkdownPalette> PaletteCache = [];
    private readonly List<Bitmap> _ownedBitmaps = [];
    private string? _lastRenderedMarkdown;
    private bool _hasUnresolvedLocalImages;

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

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (_lastRenderedMarkdown is null || _hasUnresolvedLocalImages)
        {
            _lastRenderedMarkdown = null;
            RenderMarkdown();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _lastRenderedMarkdown = null;
        ClearBitmaps();
    }

    private void ClearBitmaps()
    {
        foreach (var bmp in _ownedBitmaps)
        {
            bmp.Dispose();
        }

        _ownedBitmaps.Clear();
    }

    private void RenderMarkdown()
    {
        var text = Markdown;
        if (string.Equals(text, _lastRenderedMarkdown, StringComparison.Ordinal))
        {
            return;
        }

        _lastRenderedMarkdown = text;
        _hasUnresolvedLocalImages = false;
        ClearBitmaps();
        Children.Clear();

        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        var palette = GetPalette();

        var blocks = MarkdownDocumentParser.Parse(text);
        RenderBlocks(blocks, Children, palette);
    }

    private void RenderBlocks(IReadOnlyList<MarkdownBlock> blocks, global::Avalonia.Controls.Controls target, MarkdownPalette palette)
    {
        foreach (var block in blocks)
        {
            target.Add(RenderBlock(block, palette));
        }
    }

    private Control RenderBlock(MarkdownBlock block, MarkdownPalette palette) => block switch
    {
        MarkdownHeadingBlock heading => CreateHeading(heading.Level, heading.Text, palette),
        MarkdownCodeBlock code => CreateCodeBlock(code.Language, code.Code, palette),
        MarkdownTableBlock table => CreateTableBlock(table, palette),
        MarkdownBlockquoteBlock quote => CreateBlockquote(quote, palette),
        MarkdownHorizontalRuleBlock => new Border { Classes = { "md-hr" } },
        MarkdownListBlock list => CreateListBlock(list, palette),
        MarkdownImageBlock image => CreateImageBlock(image, palette),
        MarkdownParagraphBlock paragraph => CreateInlineTextBlock(paragraph.Text, 13.5, FontWeight.Normal, palette.Primary, palette),
        _ => new Border()
    };

    private static Control CreateHeading(int level, string text, MarkdownPalette palette)
    {
        var (size, weight) = level switch
        {
            1 => (17.0, FontWeight.Bold),
            2 => (15.0, FontWeight.SemiBold),
            3 => (14.0, FontWeight.SemiBold),
            4 => (13.5, FontWeight.SemiBold),
            _ => (13.0, FontWeight.SemiBold)
        };

        var tb = CreateInlineTextBlock(text, size, weight, palette.Primary, palette);
        if (level <= 2)
        {
            return new Border
            {
                BorderBrush = palette.BorderSubtle,
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(0, 0, 0, 4),
                Margin = new Thickness(0, 4, 0, 0),
                Child = tb
            };
        }

        tb.Margin = new Thickness(0, 3, 0, 0);
        return tb;
    }

    private static Control CreateCodeBlock(string language, string code, MarkdownPalette palette)
    {
        var tb = new SelectableTextBlock();
        tb.Classes.Add("md-code-block-text");

        var isDiff = string.Equals(language, "diff", StringComparison.OrdinalIgnoreCase) ||
                     string.Equals(language, "patch", StringComparison.OrdinalIgnoreCase);

        if (isDiff && tb.Inlines is { } inlines)
        {
            PopulateDiffInlines(inlines, code, palette);
        }
        else
        {
            tb.Text = code;
        }

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = tb
        };

        var copyBtn = new CopyIconButton
        {
            CopyText = CommandDetector.NormalizeForCopy(code),
            CopyTooltip = "copy code",
            VerticalAlignment = VerticalAlignment.Center
        };

        var headerGrid = new Grid
        {
            ColumnDefinitions = ColumnDefinitions.Parse("*,Auto")
        };

        if (!string.IsNullOrWhiteSpace(language))
        {
            var langText = new TextBlock
            {
                Text = language,
                VerticalAlignment = VerticalAlignment.Center
            };
            langText.Classes.Add("md-code-lang");
            Grid.SetColumn(langText, 0);
            headerGrid.Children.Add(langText);
        }

        Grid.SetColumn(copyBtn, 1);
        headerGrid.Children.Add(copyBtn);

        var headerBorder = new Border
        {
            Child = headerGrid
        };
        headerBorder.Classes.Add("md-code-header");

        var container = new StackPanel
        {
            Spacing = 0
        };
        container.Children.Add(headerBorder);
        container.Children.Add(new Border
        {
            Padding = new Thickness(12, 10),
            Child = scroller
        });

        var border = new Border
        {
            Child = container
        };
        border.Classes.Add("md-code-block");
        return border;
    }

    private static void PopulateDiffInlines(InlineCollection inlines, string code, MarkdownPalette palette)
    {
        var lines = code.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (i > 0)
            {
                inlines.Add(new LineBreak());
            }

            var line = lines[i];
            if (line.StartsWith("@@", StringComparison.Ordinal))
            {
                inlines.Add(new Run(line) { Foreground = palette.Link });
            }
            else if (line.StartsWith('+') && !line.StartsWith("+++", StringComparison.Ordinal))
            {
                inlines.Add(new Run(line) { Foreground = palette.DiffAddText, Background = palette.DiffAddBg });
            }
            else if (line.StartsWith('-') && !line.StartsWith("---", StringComparison.Ordinal))
            {
                inlines.Add(new Run(line) { Foreground = palette.DiffRemoveText, Background = palette.DiffRemoveBg });
            }
            else
            {
                inlines.Add(new Run(line) { Foreground = palette.CodeFg });
            }
        }
    }

    private static Control CreateTableBlock(MarkdownTableBlock table, MarkdownPalette palette)
    {
        var colCount = table.Headers.Count;
        var grid = new Grid();
        for (var c = 0; c < colCount; c++)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition(GridLength.Auto));
        }

        var totalRows = 1 + table.Rows.Count;
        for (var r = 0; r < totalRows; r++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }

        for (var c = 0; c < colCount; c++)
        {
            var align = c < table.Alignments.Count ? table.Alignments[c] : MarkdownTableAlignment.Left;
            var cellText = CreateTableCellText(table.Headers[c], isHeader: true, align, palette);
            var cellBorder = new Border
            {
                BorderThickness = new Thickness(0, 0, c < colCount - 1 ? 1 : 0, 1),
                Child = cellText
            };
            cellBorder.Classes.Add("md-table-header-cell");
            Grid.SetRow(cellBorder, 0);
            Grid.SetColumn(cellBorder, c);
            grid.Children.Add(cellBorder);
        }

        for (var r = 0; r < table.Rows.Count; r++)
        {
            var row = table.Rows[r];
            var isAlt = r % 2 == 1;
            var isLastRow = r == table.Rows.Count - 1;

            for (var c = 0; c < colCount; c++)
            {
                var align = c < table.Alignments.Count ? table.Alignments[c] : MarkdownTableAlignment.Left;
                var value = c < row.Count ? row[c] : string.Empty;
                var cellText = CreateTableCellText(value, isHeader: false, align, palette);
                var cellBorder = new Border
                {
                    BorderThickness = new Thickness(0, 0, c < colCount - 1 ? 1 : 0, isLastRow ? 0 : 1),
                    Child = cellText
                };
                cellBorder.Classes.Add(isAlt ? "md-table-cell-alt" : "md-table-cell");
                Grid.SetRow(cellBorder, r + 1);
                Grid.SetColumn(cellBorder, c);
                grid.Children.Add(cellBorder);
            }
        }

        var scroller = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = grid
        };

        var wrap = new Border
        {
            Child = scroller
        };
        wrap.Classes.Add("md-table-wrap");
        return wrap;
    }

    private static Control CreateTableCellText(
        string text,
        bool isHeader,
        MarkdownTableAlignment alignment,
        MarkdownPalette palette)
    {
        var tb = CreateInlineTextBlock(
            text,
            12.5,
            isHeader ? FontWeight.SemiBold : FontWeight.Normal,
            palette.Primary,
            palette);
        tb.LineHeight = 12.5 * 1.45;
        tb.MaxWidth = 340;
        tb.TextAlignment = alignment switch
        {
            MarkdownTableAlignment.Center => TextAlignment.Center,
            MarkdownTableAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        };
        tb.HorizontalAlignment = alignment switch
        {
            MarkdownTableAlignment.Center => HorizontalAlignment.Center,
            MarkdownTableAlignment.Right => HorizontalAlignment.Right,
            _ => HorizontalAlignment.Left
        };
        return tb;
    }

    private Control CreateBlockquote(MarkdownBlockquoteBlock quote, MarkdownPalette palette)
    {
        var inner = new StackPanel
        {
            Spacing = 6
        };

        if (!string.IsNullOrWhiteSpace(quote.CalloutKind))
        {
            var title = quote.CalloutKind switch
            {
                "NOTE" => "Note",
                "TIP" => "Tip",
                "IMPORTANT" => "Important",
                "WARNING" => "Warning",
                "CAUTION" => "Caution",
                _ => quote.CalloutKind
            };

            var titleBlock = new TextBlock
            {
                Text = title,
                FontSize = 12.5,
                FontWeight = FontWeight.SemiBold,
                Foreground = quote.CalloutKind is "WARNING" or "CAUTION" ? palette.Accent : palette.Link
            };
            inner.Children.Add(titleBlock);
        }

        RenderBlocks(quote.Children, inner.Children, palette);

        var border = new Border
        {
            Child = inner
        };
        border.Classes.Add("md-blockquote");
        if (!string.IsNullOrWhiteSpace(quote.CalloutKind))
        {
            border.Classes.Add($"callout-{quote.CalloutKind.ToLowerInvariant()}");
        }

        return border;
    }

    private static Control CreateListBlock(MarkdownListBlock list, MarkdownPalette palette)
    {
        var stack = new StackPanel
        {
            Spacing = 4
        };

        foreach (var item in list.Items)
        {
            var markerText = item.IsChecked switch
            {
                true => "\u2611",
                false => "\u2610",
                null when item.IsOrdered => item.Marker,
                _ => (item.IndentLevel % 3) switch
                {
                    1 => "\u25e6",
                    2 => "\u25aa",
                    _ => "\u2022"
                }
            };

            var markerBrush = item.IsChecked switch
            {
                true => palette.Accent,
                false => palette.Dim,
                _ => palette.Dim
            };

            var marker = new TextBlock
            {
                Text = markerText,
                FontSize = 13.5,
                LineHeight = 13.5 * 1.55,
                Foreground = markerBrush,
                VerticalAlignment = VerticalAlignment.Top
            };

            var contentBrush = item.IsChecked == true ? palette.Dim : palette.Primary;
            var content = CreateInlineTextBlock(item.Text, 13.5, FontWeight.Normal, contentBrush, palette);

            var row = new Grid
            {
                ColumnDefinitions = ColumnDefinitions.Parse("Auto,*"),
                ColumnSpacing = 8,
                Margin = new Thickness(item.IndentLevel * 18, 0, 0, 0)
            };
            Grid.SetColumn(marker, 0);
            Grid.SetColumn(content, 1);
            row.Children.Add(marker);
            row.Children.Add(content);
            stack.Children.Add(row);
        }

        return stack;
    }

    private Control CreateImageBlock(MarkdownImageBlock image, MarkdownPalette palette)
    {
        var baseDir = (this.FindAncestorOfType<Window>()?.DataContext as MainViewModel)?.SelectedAgent?.WorkingDirectory;
        if (baseDir is null && !Path.IsPathRooted(image.Source) && !image.Source.Contains("://", StringComparison.Ordinal))
        {
            _hasUnresolvedLocalImages = true;
        }

        if (LinkLauncher.TryResolveTarget(image.Source, baseDir, out var resolved) &&
            !resolved.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !resolved.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            var localPath = Uri.TryCreate(resolved, UriKind.Absolute, out var fileUri) && fileUri.IsFile
                ? fileUri.LocalPath
                : resolved;

            if (File.Exists(localPath))
            {
                try
                {
                    var bmp = new Bitmap(localPath);
                    _ownedBitmaps.Add(bmp);

                    var stack = new StackPanel { Spacing = 6 };
                    var imgControl = new Image
                    {
                        Source = bmp,
                        MaxHeight = 420,
                        Stretch = Stretch.Uniform,
                        HorizontalAlignment = HorizontalAlignment.Left
                    };

                    var openBtn = new Button
                    {
                        Background = Brushes.Transparent,
                        BorderThickness = new Thickness(0),
                        Padding = new Thickness(0),
                        Cursor = new Cursor(StandardCursorType.Hand),
                        Content = imgControl
                    };
                    openBtn.Click += (_, _) => LinkLauncher.Open(image.Source, baseDir);
                    ToolTip.SetTip(openBtn, image.Source);
                    stack.Children.Add(openBtn);

                    if (!string.IsNullOrWhiteSpace(image.AltText))
                    {
                        stack.Children.Add(new TextBlock
                        {
                            Text = image.AltText,
                            FontSize = 11.5,
                            Foreground = palette.Dim,
                            TextWrapping = TextWrapping.Wrap
                        });
                    }

                    var card = new Border { Child = stack };
                    card.Classes.Add("md-image-card");
                    return card;
                }
                catch
                {
                }
            }
        }

        var label = string.IsNullOrWhiteSpace(image.AltText) ? image.Source : $"{image.AltText} ({image.Source})";
        var linkText = new LinkSelectableTextBlock
        {
            FontSize = 12.5,
            Foreground = palette.Dim,
            TextWrapping = TextWrapping.Wrap
        };
        linkText.SetInlineRuns(
            [new InlineSegment(InlineSegmentKind.Link, label, image.Source)],
            palette.CodeFg,
            palette.CodeBg,
            palette.Dim,
            palette.Link);

        var fallbackCard = new Border { Child = linkText };
        fallbackCard.Classes.Add("md-image-card");
        return fallbackCard;
    }

    private static LinkSelectableTextBlock CreateInlineTextBlock(
        string text,
        double fontSize,
        FontWeight defaultWeight,
        IBrush defaultBrush,
        MarkdownPalette palette)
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
        tb.SetInlineRuns(segments, palette.CodeFg, palette.CodeBg, palette.Dim, palette.Link);
        return tb;
    }

    private MarkdownPalette GetPalette()
    {
        var theme = ActualThemeVariant;
        if (Application.Current is not null && PaletteCache.TryGetValue(theme, out var cached))
        {
            return cached;
        }

        var palette = new MarkdownPalette(
            ResolveBrush("TextPrimary", "#0F172A"),
            ResolveBrush("TextDim", "#475569"),
            ResolveBrush("TextMuted", "#64748B"),
            ResolveBrush("BgInlineCode", "#120F172A"),
            ResolveBrush("TextCode", "#1E293B"),
            ResolveBrush("TextLink", "#2563EB"),
            ResolveBrush("AccentNeedsYou", "#D97706"),
            ResolveBrush("DiffAddBg", "#1F16A34A"),
            ResolveBrush("DiffAddText", "#15803D"),
            ResolveBrush("DiffRemoveBg", "#1FDC2626"),
            ResolveBrush("DiffRemoveText", "#DC2626"),
            ResolveBrush("BorderSubtle", "#E2E8F0"));

        if (Application.Current is not null)
        {
            PaletteCache[theme] = palette;
        }

        return palette;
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

    private sealed record MarkdownPalette(
        IBrush Primary,
        IBrush Dim,
        IBrush Muted,
        IBrush CodeBg,
        IBrush CodeFg,
        IBrush Link,
        IBrush Accent,
        IBrush DiffAddBg,
        IBrush DiffAddText,
        IBrush DiffRemoveBg,
        IBrush DiffRemoveText,
        IBrush BorderSubtle);
}
