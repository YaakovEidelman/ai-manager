using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.VisualTree;

namespace AiManager.Controls;

public sealed class AttachmentPreviewControl : Border
{
    public static readonly StyledProperty<AssistantAttachmentItem?> AttachmentProperty =
        AvaloniaProperty.Register<AttachmentPreviewControl, AssistantAttachmentItem?>(nameof(Attachment));

    private Bitmap? _ownedBitmap;

    public AssistantAttachmentItem? Attachment
    {
        get => GetValue(AttachmentProperty);
        set => SetValue(AttachmentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == AttachmentProperty)
        {
            Rebuild();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Child is null && Attachment is not null)
        {
            Rebuild();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        Child = null;
        ClearBitmap();
    }

    private void ClearBitmap()
    {
        _ownedBitmap?.Dispose();
        _ownedBitmap = null;
    }

    private void Rebuild()
    {
        ClearBitmap();
        Child = null;

        var item = Attachment;
        if (item is null)
        {
            return;
        }

        var dimBrush = ResolveBrush("TextDim", "#666D76");
        var codeBgBrush = ResolveBrush("BgInlineCode", "#141B1E23");
        var codeFgBrush = ResolveBrush("TextCode", "#24292F");
        var linkBrush = ResolveBrush("TextLink", "#1A62C6");

        if (item.IsImage)
        {
            if (!string.IsNullOrWhiteSpace(item.Base64Data) && TryDecodeBase64Bitmap(item.Base64Data, out var bmp))
            {
                _ownedBitmap = bmp;
                var img = new Image
                {
                    Source = bmp,
                    MaxHeight = 420,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                var card = new Border { Child = img };
                card.Classes.Add("md-image-card");
                Child = card;
                return;
            }

            if (!string.IsNullOrWhiteSpace(item.Url))
            {
                var link = new LinkSelectableTextBlock
                {
                    FontSize = 12.5,
                    Foreground = dimBrush,
                    TextWrapping = TextWrapping.Wrap
                };
                link.SetInlineRuns(
                    [new InlineSegment(InlineSegmentKind.Link, item.Url, item.Url)],
                    codeFgBrush,
                    codeBgBrush,
                    dimBrush,
                    linkBrush);
                var card = new Border { Child = link };
                card.Classes.Add("md-image-card");
                Child = card;
                return;
            }
        }

        if (item.IsMarkdownBody && !string.IsNullOrWhiteSpace(item.TextContent))
        {
            Child = new SimpleMarkdownBlock
            {
                Markdown = item.TextContent
            };
            return;
        }

        if (item.IsThinking)
        {
            Child = new SelectableTextBlock
            {
                Text = item.TextContent ?? string.Empty,
                FontSize = 12.5,
                Foreground = dimBrush,
                TextWrapping = TextWrapping.Wrap,
                LineHeight = 12.5 * 1.5
            };
            return;
        }

        var stack = new StackPanel { Spacing = 8 };
        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            var link = new LinkSelectableTextBlock
            {
                FontSize = 12.5,
                Foreground = dimBrush,
                TextWrapping = TextWrapping.Wrap
            };
            link.SetInlineRuns(
                [new InlineSegment(InlineSegmentKind.Link, item.Url, item.Url)],
                codeFgBrush,
                codeBgBrush,
                dimBrush,
                linkBrush);
            stack.Children.Add(link);
        }

        if (!string.IsNullOrWhiteSpace(item.TextContent))
        {
            var tb = new SelectableTextBlock
            {
                Text = item.TextContent
            };
            tb.Classes.Add("md-code-text");

            var codeCard = new Border
            {
                Padding = new Thickness(12, 10),
                Child = tb
            };
            codeCard.Classes.Add("md-code-block");
            stack.Children.Add(codeCard);
        }

        Child = stack;
    }

    private static bool TryDecodeBase64Bitmap(string base64, out Bitmap bitmap)
    {
        bitmap = null!;
        try
        {
            var payload = base64.Trim();
            var commaIdx = payload.IndexOf(',');
            if (payload.StartsWith("data:", StringComparison.OrdinalIgnoreCase) && commaIdx >= 0)
            {
                payload = payload[(commaIdx + 1)..];
            }

            var bytes = Convert.FromBase64String(payload);
            using var ms = new MemoryStream(bytes);
            bitmap = new Bitmap(ms);
            return true;
        }
        catch
        {
            return false;
        }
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
