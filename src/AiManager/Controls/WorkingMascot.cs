using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;

namespace AiManager.Controls;

public sealed class WorkingMascot : Control
{
    public static readonly StyledProperty<bool> IsActiveProperty =
        AvaloniaProperty.Register<WorkingMascot, bool>(nameof(IsActive));

    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _stopwatch = new();
    private bool _isAttached;

    static WorkingMascot()
    {
        AffectsRender<WorkingMascot>(IsActiveProperty);
    }

    public WorkingMascot()
    {
        Width = 52;
        Height = 28;
        _timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(33)
        };
        _timer.Tick += OnTimerTick;
    }

    public bool IsActive
    {
        get => GetValue(IsActiveProperty);
        set => SetValue(IsActiveProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttached = true;
        UpdateTimerState();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _isAttached = false;
        StopTimer();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsActiveProperty || change.Property == IsVisibleProperty)
        {
            UpdateTimerState();
        }
    }

    private void UpdateTimerState()
    {
        if (_isAttached && IsVisible)
        {
            _timer.Interval = IsActive
                ? TimeSpan.FromMilliseconds(33)
                : TimeSpan.FromMilliseconds(55);

            if (!_stopwatch.IsRunning)
            {
                _stopwatch.Start();
            }

            if (!_timer.IsEnabled)
            {
                _timer.Start();
            }
        }
        else
        {
            StopTimer();
        }
    }

    private void StopTimer()
    {
        if (_timer.IsEnabled)
        {
            _timer.Stop();
        }

        if (_stopwatch.IsRunning)
        {
            _stopwatch.Stop();
        }
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        InvalidateVisual();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var primaryBrush = ResolveBrush("TextPrimary", "#1B1E23");
        var dimBrush = ResolveBrush("TextDim", "#666D76");
        var bgBrush = ResolveBrush("BgMain", "#FAFAF8");
        var shadowBrush = ResolveBrush("BorderHover", "#CECEC6");
        var accentBrush = ResolveBrush("AccentNeedsYou", "#B86A0B");

        var elapsed = _stopwatch.Elapsed.TotalSeconds;
        if (IsActive)
        {
            RenderWorking(context, elapsed, primaryBrush, dimBrush, bgBrush, shadowBrush, accentBrush);
        }
        else
        {
            RenderIdle(context, elapsed, primaryBrush, dimBrush, bgBrush, shadowBrush);
        }
    }

    private static void RenderWorking(
        DrawingContext context,
        double elapsed,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush bgBrush,
        IBrush shadowBrush,
        IBrush accentBrush)
    {
        const double midX = 26.0;
        var t = elapsed * 1.45;
        var sinCycle = Math.Sin(t * 4.2);
        var hop = Math.Max(0, sinCycle) * 5.8;
        var sway = Math.Sin(t * 2.1) * 1.6;
        var squash = sinCycle < 0 ? -sinCycle * 0.9 : 0;

        var bodyW = 14.0 + squash * 1.4;
        var bodyH = 11.0 - squash * 1.1;
        var cx = midX + sway;
        var bottomY = 23.0 - hop;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        var shadowRadiusX = Math.Max(2.5, 6.5 - hop * 0.45);
        context.DrawEllipse(shadowBrush, null, new Point(midX + sway * 0.35, 25.5), shadowRadiusX, 1.5);

        var limbPen = new Pen(primaryBrush, 1.8, lineCap: PenLineCap.Round);
        var leftFootLift = hop > 1.0 ? Math.Max(0, Math.Sin(t * 4.2 + 0.6)) * 1.6 : 0;
        var rightFootLift = hop > 1.0 ? Math.Max(0, -Math.Sin(t * 4.2 + 0.6)) * 1.6 : 0;
        context.DrawLine(limbPen, new Point(cx - 3.0, bottomY - 0.4), new Point(cx - 3.3, bottomY + 2.2 - leftFootLift));
        context.DrawLine(limbPen, new Point(cx + 3.0, bottomY - 0.4), new Point(cx + 3.3, bottomY + 2.2 - rightFootLift));

        var leftArmLift = hop * 0.55 + Math.Sin(t * 4.2) * 1.8;
        var rightArmLift = hop * 0.55 - Math.Sin(t * 4.2) * 1.8;
        context.DrawLine(limbPen, new Point(leftX + 0.6, topY + bodyH * 0.52), new Point(leftX - 3.2, topY + bodyH * 0.4 - leftArmLift));
        context.DrawLine(limbPen, new Point(leftX + bodyW - 0.6, topY + bodyH * 0.52), new Point(leftX + bodyW + 3.2, topY + bodyH * 0.4 - rightArmLift));

        var antTipX = cx + sway * 0.7;
        var antTipY = topY - 4.0;
        var antPen = new Pen(dimBrush, 1.4, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.6), new Point(antTipX, antTipY));
        context.DrawEllipse(accentBrush, null, new Point(antTipX, antTipY), 1.8, 1.8);

        var bodyRect = new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 3.5);
        context.DrawRectangle(primaryBrush, null, bodyRect);

        var eyeY = topY + bodyH * 0.46;
        var isBlinking = (t % 2.8) > 2.66;
        if (isBlinking)
        {
            var eyePen = new Pen(bgBrush, 1.4, lineCap: PenLineCap.Round);
            context.DrawLine(eyePen, new Point(cx - 4.0, eyeY), new Point(cx - 1.8, eyeY));
            context.DrawLine(eyePen, new Point(cx + 1.8, eyeY), new Point(cx + 4.0, eyeY));
        }
        else
        {
            context.DrawEllipse(bgBrush, null, new Point(cx - 2.9, eyeY), 1.15, 1.5);
            context.DrawEllipse(bgBrush, null, new Point(cx + 2.9, eyeY), 1.15, 1.5);
        }
    }

    private static void RenderIdle(
        DrawingContext context,
        double elapsed,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush bgBrush,
        IBrush shadowBrush)
    {
        const double centerX = 26.0;
        const double walkDuration = 7.0;
        const double cycleDuration = 10.5;
        var cycle = elapsed % cycleDuration;

        double cx;
        double groundY;
        double scale;
        double stepPhase;
        double walkBob;
        double eyeShiftX;
        double sigh;
        bool isPaused = cycle >= walkDuration;

        if (!isPaused)
        {
            var angle = (cycle / walkDuration) * Math.PI * 2.0;
            var depth = Math.Sin(angle);
            cx = centerX + Math.Cos(angle) * 15.0;
            groundY = 23.0 + depth * 1.8;
            scale = 0.88 + (depth + 1.0) * 0.06;
            stepPhase = Math.Sin(cycle * 9.0);
            walkBob = Math.Abs(stepPhase) * 0.7;
            eyeShiftX = Math.Clamp(-Math.Sin(angle) * 1.1, -1.0, 1.0);
            sigh = 0;
        }
        else
        {
            var pauseT = cycle - walkDuration;
            cx = centerX + 15.0;
            groundY = 23.0;
            scale = 0.94;
            stepPhase = 0;
            walkBob = 0;
            eyeShiftX = Math.Sin(pauseT * 1.7) * 1.2;
            sigh = Math.Sin(pauseT * 1.8) * 0.35;
        }

        var bodyW = (13.6 + sigh * 0.8) * scale;
        var bodyH = (10.6 - sigh * 0.9) * scale;
        var bottomY = groundY - walkBob;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        context.DrawEllipse(shadowBrush, null, new Point(cx, groundY + 2.3), 5.6 * scale, 1.3 * scale);

        var limbPen = new Pen(dimBrush, 1.65 * scale, lineCap: PenLineCap.Round);
        var leftLift = Math.Max(0, stepPhase) * 1.5 * scale;
        var rightLift = Math.Max(0, -stepPhase) * 1.5 * scale;
        var legSpread = (2.8 + Math.Abs(stepPhase) * 0.6) * scale;
        context.DrawLine(limbPen, new Point(cx - 2.6 * scale, bottomY - 0.4), new Point(cx - legSpread, bottomY + 2.2 * scale - leftLift));
        context.DrawLine(limbPen, new Point(cx + 2.6 * scale, bottomY - 0.4), new Point(cx + legSpread, bottomY + 2.2 * scale - rightLift));

        var armSwing = stepPhase * 1.2 * scale;
        context.DrawLine(limbPen, new Point(leftX + 0.5, topY + bodyH * 0.58), new Point(leftX - 2.0 * scale, topY + bodyH * 0.85 + armSwing));
        context.DrawLine(limbPen, new Point(leftX + bodyW - 0.5, topY + bodyH * 0.58), new Point(leftX + bodyW + 2.0 * scale, topY + bodyH * 0.85 - armSwing));

        var antLean = isPaused ? -0.8 * scale : -eyeShiftX * 0.8;
        var antTipX = cx + antLean;
        var antTipY = topY - 3.2 * scale;
        var antPen = new Pen(dimBrush, 1.25 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.5), new Point(antTipX, antTipY));
        context.DrawEllipse(dimBrush, null, new Point(antTipX, antTipY), 1.45 * scale, 1.45 * scale);

        var bodyRect = new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 3.3 * scale);
        context.DrawRectangle(primaryBrush, null, bodyRect);

        var eyeY = topY + bodyH * 0.48;
        if (isPaused)
        {
            var eyePen = new Pen(bgBrush, 1.3 * scale, lineCap: PenLineCap.Round);
            context.DrawLine(eyePen, new Point(cx - 3.6 * scale + eyeShiftX, eyeY), new Point(cx - 1.4 * scale + eyeShiftX, eyeY));
            context.DrawLine(eyePen, new Point(cx + 1.4 * scale + eyeShiftX, eyeY), new Point(cx + 3.6 * scale + eyeShiftX, eyeY));
        }
        else
        {
            context.DrawEllipse(bgBrush, null, new Point(cx - 2.6 * scale + eyeShiftX, eyeY), 1.0 * scale, 1.15 * scale);
            context.DrawEllipse(bgBrush, null, new Point(cx + 2.6 * scale + eyeShiftX, eyeY), 1.0 * scale, 1.15 * scale);
        }
    }

    private IBrush ResolveBrush(string key, string fallbackHex)
    {
        if (this.TryFindResource(key, out var val) && val is IBrush brush)
        {
            return brush;
        }

        return new SolidColorBrush(Color.Parse(fallbackHex));
    }
}
