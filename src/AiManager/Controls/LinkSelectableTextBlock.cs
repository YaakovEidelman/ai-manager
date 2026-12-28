using AiManager.Services;
using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace AiManager.Controls;

public sealed class LinkSelectableTextBlock : SelectableTextBlock
{
    public static readonly StyledProperty<string> PlainLinkTextProperty =
        AvaloniaProperty.Register<LinkSelectableTextBlock, string>(nameof(PlainLinkText), string.Empty);

    private static Cursor? _handCursor;
    private static Cursor? _iBeamCursor;
    private static readonly FontFamily MonoFont = new("avares://ai-manager/Assets/Fonts#JetBrains Mono");

    private readonly List<(int Start, int Length, string Target)> _links = [];
    private string? _pressedLinkTarget;
    private Point _pressPoint;

    public string PlainLinkText
    {
        get => GetValue(PlainLinkTextProperty);
        set => SetValue(PlainLinkTextProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(SelectableTextBlock);

    public static string NormalizeLineEndings(string text) =>
        string.IsNullOrEmpty(text) ? string.Empty : text.Replace("\r\n", "\n").Replace("\r", "\n");

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == PlainLinkTextProperty)
        {
            RenderPlainLinkText();
        }
    }

    public void SetInlineRuns(
        IEnumerable<InlineSegment> segments,
        IBrush codeFgBrush,
        IBrush codeBgBrush,
        IBrush dimBrush,
        IBrush linkBrush)
    {
        var inlines = Inlines;
        if (inlines is null)
        {
            return;
        }

        Text = null;
        inlines.Clear();
        _links.Clear();
        var offset = 0;

        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment.Text))
            {
                continue;
            }

            Run run = segment.Kind switch
            {
                InlineSegmentKind.Code => new Run(segment.Text)
                {
                    FontFamily = MonoFont,
                    Foreground = codeFgBrush,
                    Background = codeBgBrush
                },
                InlineSegmentKind.Bold => new Run(segment.Text)
                {
                    FontWeight = FontWeight.Bold
                },
                InlineSegmentKind.Italic => new Run(segment.Text)
                {
                    FontStyle = FontStyle.Italic,
                    Foreground = dimBrush
                },
                InlineSegmentKind.BoldItalic => new Run(segment.Text)
                {
                    FontWeight = FontWeight.Bold,
                    FontStyle = FontStyle.Italic
                },
                InlineSegmentKind.Strikethrough => new Run(segment.Text)
                {
                    Foreground = dimBrush,
                    TextDecorations = global::Avalonia.Media.TextDecorations.Strikethrough
                },
                InlineSegmentKind.Link => new Run(segment.Text)
                {
                    Foreground = linkBrush,
                    TextDecorations = global::Avalonia.Media.TextDecorations.Underline
                },
                _ => new Run(segment.Text)
            };

            if (segment.Kind == InlineSegmentKind.Link && !string.IsNullOrWhiteSpace(segment.Target))
            {
                _links.Add((offset, segment.Text.Length, segment.Target));
            }

            inlines.Add(run);
            offset += segment.Text.Length;

            if (segment.Kind == InlineSegmentKind.Link && !string.IsNullOrWhiteSpace(segment.Target))
            {
                inlines.Add(CreateLinkCopyContainer(segment.Target));
                offset += 1;
            }
            else if (segment.Kind == InlineSegmentKind.Code &&
                     CommandDetector.LooksLikeCommand(segment.Text))
            {
                inlines.Add(new InlineUIContainer
                {
                    BaselineAlignment = BaselineAlignment.Center,
                    Child = new CopyIconButton
                    {
                        CopyText = CommandDetector.NormalizeForCopy(segment.Text),
                        CopyTooltip = "copy command",
                        IsCompact = true
                    }
                });
                offset += 1;
            }
        }

        InvalidateMeasure();
        InvalidateVisual();
    }

    private void RenderPlainLinkText()
    {
        var normalized = NormalizeLineEndings(PlainLinkText);
        if (string.IsNullOrEmpty(normalized))
        {
            Inlines?.Clear();
            _links.Clear();
            Text = string.Empty;
            InvalidateMeasure();
            InvalidateVisual();
            return;
        }

        var segments = InlineLinkParser.ParsePlainTextLinks(normalized);
        var hasLinks = segments.Any(s => s.Kind == InlineSegmentKind.Link && !string.IsNullOrWhiteSpace(s.Target));
        if (!hasLinks)
        {
            Inlines?.Clear();
            _links.Clear();
            Text = normalized;
            InvalidateMeasure();
            InvalidateVisual();
            return;
        }

        var inlines = Inlines;
        if (inlines is null)
        {
            _links.Clear();
            Text = normalized;
            InvalidateMeasure();
            InvalidateVisual();
            return;
        }

        Text = null;
        inlines.Clear();
        _links.Clear();

        var linkBrush = ResolveBrush("TextLink", "#1A62C6");
        var offset = 0;

        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(segment.Text))
            {
                continue;
            }

            var isLink = segment.Kind == InlineSegmentKind.Link && !string.IsNullOrWhiteSpace(segment.Target);
            var parts = segment.Text.Split('\n');
            for (var i = 0; i < parts.Length; i++)
            {
                if (i > 0)
                {
                    inlines.Add(new LineBreak());
                    offset += Environment.NewLine.Length;
                }

                var part = parts[i];
                if (part.Length == 0)
                {
                    continue;
                }

                if (isLink)
                {
                    inlines.Add(new Run(part)
                    {
                        Foreground = linkBrush,
                        TextDecorations = global::Avalonia.Media.TextDecorations.Underline
                    });
                    _links.Add((offset, part.Length, segment.Target!));
                }
                else
                {
                    inlines.Add(new Run(part));
                }

                offset += part.Length;
            }

            if (isLink && !string.IsNullOrWhiteSpace(segment.Target))
            {
                inlines.Add(CreateLinkCopyContainer(segment.Target));
                offset += 1;
            }
        }

        InvalidateMeasure();
        InvalidateVisual();
    }

    private static InlineUIContainer CreateLinkCopyContainer(string target)
    {
        return new InlineUIContainer
        {
            BaselineAlignment = BaselineAlignment.Center,
            Child = new CopyIconButton
            {
                CopyText = target.Trim(),
                CopyTooltip = "copy link",
                IsCompact = true
            }
        };
    }

    private static bool IsInsideButton(Visual? source, Visual stopAt)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, stopAt))
        {
            if (current is Button)
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    internal string? HitTestLinkAt(Point point) => HitTestLink(point);

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        var target = HitTestLink(e.GetPosition(this));
        if (target is not null)
        {
            Cursor = _handCursor ??= new Cursor(StandardCursorType.Hand);
            ToolTip.SetTip(this, target);
        }
        else
        {
            Cursor = _iBeamCursor ??= new Cursor(StandardCursorType.Ibeam);
            ToolTip.SetTip(this, null);
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        Cursor = _iBeamCursor ??= new Cursor(StandardCursorType.Ibeam);
        ToolTip.SetTip(this, null);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (e.Source is Visual src && IsInsideButton(src, this))
        {
            _pressedLinkTarget = null;
            base.OnPointerPressed(e);
            return;
        }

        if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            _pressPoint = e.GetPosition(this);
            _pressedLinkTarget = HitTestLink(_pressPoint);
        }
        else
        {
            _pressedLinkTarget = null;
        }

        base.OnPointerPressed(e);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        var candidate = _pressedLinkTarget;
        _pressedLinkTarget = null;
        base.OnPointerReleased(e);

        if (candidate is null || e.InitialPressMouseButton != MouseButton.Left)
        {
            return;
        }

        if (!string.IsNullOrEmpty(SelectedText))
        {
            return;
        }

        var releasePoint = e.GetPosition(this);
        var dx = releasePoint.X - _pressPoint.X;
        var dy = releasePoint.Y - _pressPoint.Y;
        if (dx * dx + dy * dy > 25)
        {
            return;
        }

        var hitTarget = HitTestLink(releasePoint);
        if (string.Equals(hitTarget, candidate, StringComparison.Ordinal))
        {
            var baseDir = (this.FindAncestorOfType<Window>()?.DataContext as MainViewModel)?.SelectedAgent?.WorkingDirectory;
            LinkLauncher.Open(candidate, baseDir);
        }
    }

    private string? HitTestLink(Point point)
    {
        if (_links.Count == 0)
        {
            return null;
        }

        try
        {
            var layout = TextLayout;
            if (layout is null)
            {
                return null;
            }

            var adjusted = new Point(point.X - Padding.Left, point.Y - Padding.Top);
            var hit = layout.HitTestPoint(adjusted);
            if (!hit.IsInside)
            {
                return null;
            }

            var pos = hit.TextPosition;
            foreach (var (start, length, target) in _links)
            {
                if (pos >= start && pos < start + length)
                {
                    return target;
                }
            }
        }
        catch
        {
        }

        return null;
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
}
