using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Media;

namespace AiManager.Controls;

public sealed class CopyIconButton : Button
{
    public static readonly StyledProperty<string> CopyTextProperty =
        AvaloniaProperty.Register<CopyIconButton, string>(nameof(CopyText), string.Empty);

    public static readonly StyledProperty<bool> IsCompactProperty =
        AvaloniaProperty.Register<CopyIconButton, bool>(nameof(IsCompact));

    public static readonly StyledProperty<string> CopyTooltipProperty =
        AvaloniaProperty.Register<CopyIconButton, string>(nameof(CopyTooltip), "copy");

    private readonly CopyIconGlyph _glyph;
    private CancellationTokenSource? _resetCts;

    public CopyIconButton()
    {
        MinWidth = 0;
        MinHeight = 0;
        Classes.Add("copy-icon-btn");
        ToolTip.SetTip(this, CopyTooltip);
        _glyph = new CopyIconGlyph(this);
        Content = _glyph;
    }

    public string CopyText
    {
        get => GetValue(CopyTextProperty);
        set => SetValue(CopyTextProperty, value);
    }

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        set => SetValue(IsCompactProperty, value);
    }

    public string CopyTooltip
    {
        get => GetValue(CopyTooltipProperty);
        set => SetValue(CopyTooltipProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(Button);

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsCompactProperty)
        {
            Classes.Set("compact", IsCompact);
            var size = IsCompact ? 11.5 : 13.5;
            _glyph.Width = size;
            _glyph.Height = size;
        }
        else if (change.Property == CopyTooltipProperty)
        {
            if (!_glyph.IsCopied)
            {
                ToolTip.SetTip(this, CopyTooltip);
            }
        }
        else if (change.Property == ForegroundProperty)
        {
            _glyph.InvalidateVisual();
        }
    }

    private bool _isAttached;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isAttached = false;
        _resetCts?.Cancel();
        _resetCts?.Dispose();
        _resetCts = null;
        _glyph.IsCopied = false;
        ToolTip.SetTip(this, CopyTooltip);
    }

    protected override async void OnClick()
    {
        base.OnClick();

        var text = CopyText;
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
        if (clipboard is null)
        {
            return;
        }

        try
        {
            await clipboard.SetTextAsync(text);
        }
        catch
        {
            return;
        }

        if (!_isAttached)
        {
            return;
        }

        _resetCts?.Cancel();
        _resetCts?.Dispose();
        var cts = new CancellationTokenSource();
        _resetCts = cts;

        _glyph.IsCopied = true;
        ToolTip.SetTip(this, "copied");

        try
        {
            await Task.Delay(1300, cts.Token);
            _glyph.IsCopied = false;
            ToolTip.SetTip(this, CopyTooltip);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed class CopyIconGlyph : Control
    {
        private readonly CopyIconButton _owner;
        private bool _isCopied;

        public CopyIconGlyph(CopyIconButton owner)
        {
            _owner = owner;
            Width = 13.5;
            Height = 13.5;
        }

        public bool IsCopied
        {
            get => _isCopied;
            set
            {
                if (_isCopied != value)
                {
                    _isCopied = value;
                    InvalidateVisual();
                }
            }
        }

        public override void Render(DrawingContext context)
        {
            base.Render(context);
            var w = Bounds.Width > 0 ? Bounds.Width : Width;
            var h = Bounds.Height > 0 ? Bounds.Height : Height;
            var s = Math.Min(w, h) / 14.0;
            var brush = _owner.Foreground ?? Brushes.Gray;
            var pen = new Pen(brush, Math.Max(1.0, 1.25 * s), lineCap: PenLineCap.Round)
            {
                LineJoin = PenLineJoin.Round
            };

            if (IsCopied)
            {
                context.DrawLine(pen, new Point(2.2 * s, 7.4 * s), new Point(5.6 * s, 10.8 * s));
                context.DrawLine(pen, new Point(5.6 * s, 10.8 * s), new Point(11.8 * s, 3.6 * s));
                return;
            }

            var frontRect = new RoundedRect(new Rect(4.6 * s, 1.6 * s, 7.6 * s, 8.2 * s), 1.3 * s);
            context.DrawRectangle(null, pen, frontRect);

            context.DrawLine(pen, new Point(2.0 * s, 4.4 * s), new Point(4.5 * s, 4.4 * s));
            context.DrawLine(pen, new Point(2.0 * s, 4.4 * s), new Point(2.0 * s, 12.2 * s));
            context.DrawLine(pen, new Point(2.0 * s, 12.2 * s), new Point(9.4 * s, 12.2 * s));
            context.DrawLine(pen, new Point(9.4 * s, 12.2 * s), new Point(9.4 * s, 9.9 * s));
        }
    }
}
