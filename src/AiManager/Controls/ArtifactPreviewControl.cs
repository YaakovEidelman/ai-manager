using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AiManager.Controls;

public sealed class ArtifactPreviewControl : Border
{
    public static readonly StyledProperty<SessionArtifactItem?> ArtifactProperty =
        AvaloniaProperty.Register<ArtifactPreviewControl, SessionArtifactItem?>(nameof(Artifact));

    public static readonly StyledProperty<bool> ShowRawSourceProperty =
        AvaloniaProperty.Register<ArtifactPreviewControl, bool>(nameof(ShowRawSource));

    private Bitmap? _ownedBitmap;

    public SessionArtifactItem? Artifact
    {
        get => GetValue(ArtifactProperty);
        set => SetValue(ArtifactProperty, value);
    }

    public bool ShowRawSource
    {
        get => GetValue(ShowRawSourceProperty);
        set => SetValue(ShowRawSourceProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == ArtifactProperty || change.Property == ShowRawSourceProperty)
        {
            Rebuild();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (Child is null && Artifact is not null)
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

        var item = Artifact;
        if (item is null)
        {
            return;
        }

        var dimBrush = ResolveBrush("TextDim", "#475569");
        var mutedBrush = ResolveBrush("TextMuted", "#64748B");
        var codeBgBrush = ResolveBrush("BgCode", "#F6F8FA");
        var borderBrush = ResolveBrush("BorderSubtle", "#E2E8F0");
        var inlineCodeBgBrush = ResolveBrush("BgInlineCode", "#120F172A");
        var codeFgBrush = ResolveBrush("TextCode", "#1E293B");
        var linkBrush = ResolveBrush("TextLink", "#2563EB");
        var warnBgBrush = ResolveBrush("AccentNeedsYouBg", "#FFFBEB");
        var warnBorderBrush = ResolveBrush("AccentNeedsYouBorder", "#F6C96E");
        var warnFgBrush = ResolveBrush("AccentNeedsYou", "#D97706");

        if (item.IsImageArtifact)
        {
            if (TryLoadBitmap(item, out var bmp))
            {
                _ownedBitmap = bmp;
                var img = new Image
                {
                    Source = bmp,
                    MaxHeight = 620,
                    Stretch = Stretch.Uniform,
                    HorizontalAlignment = HorizontalAlignment.Left
                };
                var card = new Border { Child = img };
                card.Classes.Add("md-image-card");

                var caption = new TextBlock
                {
                    Text = $"{bmp.PixelSize.Width} × {bmp.PixelSize.Height} px",
                    FontSize = 11.5,
                    Foreground = mutedBrush
                };

                var stack = new StackPanel { Spacing = 8 };
                stack.Children.Add(card);
                stack.Children.Add(caption);
                Child = stack;
                return;
            }

            Child = BuildInfoCard(
                "Unable to decode image preview. Use Open to view it externally.",
                codeBgBrush,
                borderBrush,
                dimBrush);
            return;
        }

        if (item.IsMarkdownRenderable && !ShowRawSource)
        {
            var stack = new StackPanel { Spacing = 10 };
            if (item.IsTruncated)
            {
                stack.Children.Add(BuildNoticeBanner(
                    "Showing first 512 KB of file. Use Open to view the full document.",
                    warnBgBrush,
                    warnBorderBrush,
                    warnFgBrush));
            }

            stack.Children.Add(new SimpleMarkdownBlock
            {
                Markdown = item.Content
            });
            Child = stack;
            return;
        }

        if (item.HasTextContent)
        {
            var stack = new StackPanel { Spacing = 10 };
            if (item.IsTruncated)
            {
                stack.Children.Add(BuildNoticeBanner(
                    "Showing first 512 KB of file. Use Open to view the full file.",
                    warnBgBrush,
                    warnBorderBrush,
                    warnFgBrush));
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
                    inlineCodeBgBrush,
                    dimBrush,
                    linkBrush);
                stack.Children.Add(link);
            }

            var tb = new SelectableTextBlock
            {
                Text = item.Content,
                FontSize = 12.5,
                Foreground = codeFgBrush,
                LineHeight = 19,
                TextWrapping = TextWrapping.Wrap
            };
            if (TryResolveFont("AppMonoFont", out var monoFont))
            {
                tb.FontFamily = monoFont;
            }

            var codeCard = new Border
            {
                Background = codeBgBrush,
                BorderBrush = borderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14, 12),
                Child = tb
            };
            stack.Children.Add(codeCard);
            Child = stack;
            return;
        }

        if (!string.IsNullOrWhiteSpace(item.Url))
        {
            var link = new LinkSelectableTextBlock
            {
                FontSize = 13,
                Foreground = dimBrush,
                TextWrapping = TextWrapping.Wrap
            };
            link.SetInlineRuns(
                [new InlineSegment(InlineSegmentKind.Link, item.Url, item.Url)],
                codeFgBrush,
                inlineCodeBgBrush,
                dimBrush,
                linkBrush);
            Child = link;
            return;
        }

        var message = item.IsBinary
            ? "Binary file preview is not available in the app. Use Open to launch it in your default viewer."
            : item.HasFilePath && !item.ExistsOnDisk
                ? "This file is no longer present on disk."
                : "No previewable content available for this artifact.";
        Child = BuildInfoCard(message, codeBgBrush, borderBrush, dimBrush);
    }

    private static Border BuildNoticeBanner(string text, IBrush bg, IBrush border, IBrush fg) =>
        new()
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 7),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 11.5,
                Foreground = fg,
                TextWrapping = TextWrapping.Wrap
            }
        };

    private static Border BuildInfoCard(string text, IBrush bg, IBrush border, IBrush fg) =>
        new()
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12),
            Child = new TextBlock
            {
                Text = text,
                FontSize = 12.5,
                Foreground = fg,
                TextWrapping = TextWrapping.Wrap
            }
        };

    private static bool TryLoadBitmap(SessionArtifactItem item, out Bitmap bitmap)
    {
        bitmap = null!;
        if (!string.IsNullOrWhiteSpace(item.Base64Data) && TryDecodeBase64Bitmap(item.Base64Data, out bitmap))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath))
        {
            try
            {
                using var fs = new FileStream(item.FilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                bitmap = new Bitmap(fs);
                return true;
            }
            catch
            {
                bitmap = null!;
                return false;
            }
        }

        return false;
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

    private bool TryResolveFont(string key, out FontFamily fontFamily)
    {
        if (Application.Current is not null &&
            Application.Current.TryFindResource(key, ActualThemeVariant, out var resource) &&
            resource is FontFamily ff)
        {
            fontFamily = ff;
            return true;
        }

        fontFamily = FontFamily.Default;
        return false;
    }
}
