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
        Width = 88;
        Height = 44;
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
                : TimeSpan.FromMilliseconds(45);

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

    public static (double Cx, double GroundY, double Scale, double StepPhase, double WalkBob, double EyeShiftX, double Sway, bool IsPaused) ComputeIdlePose(double elapsed)
    {
        const double centerX = 38.0;
        const double walkDuration = 8.0;
        const double cycleDuration = 11.5;
        var cycle = elapsed % cycleDuration;
        if (cycle < 0)
        {
            cycle += cycleDuration;
        }

        if (cycle < walkDuration)
        {
            var angle = (cycle / walkDuration) * Math.PI * 2.0;
            var depth = Math.Sin(angle);
            var cx = centerX + Math.Cos(angle) * 18.0;
            var groundY = 36.5 + depth * 2.2;
            var scale = 0.90 + (depth + 1.0) * 0.05;
            var stepPhase = Math.Sin(cycle * 6.5);
            var walkBob = Math.Abs(stepPhase) * 1.0;
            var eyeShiftX = Math.Clamp(-Math.Sin(angle) * 1.5, -1.4, 1.4);
            var sway = Math.Sin(cycle * 2.2) * 0.6;
            return (cx, groundY, scale, stepPhase, walkBob, eyeShiftX, sway, false);
        }
        else
        {
            var pauseT = cycle - walkDuration;
            var cx = centerX + 18.0;
            const double groundY = 36.5;
            const double scale = 0.95;
            var eyeShiftX = Math.Sin(pauseT * 1.4) * 1.2;
            var sway = Math.Sin(pauseT * 2.2) * 1.0;
            return (cx, groundY, scale, 0, 0, eyeShiftX, sway, true);
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        var primaryBrush = ResolveBrush("TextPrimary", "#1B1E23");
        var dimBrush = ResolveBrush("TextDim", "#666D76");
        var mutedBrush = ResolveBrush("TextMuted", "#9298A0");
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
            RenderIdle(context, elapsed, primaryBrush, dimBrush, mutedBrush, bgBrush, shadowBrush, accentBrush);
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
        const double midX = 35.0;
        var t = elapsed * 1.6;
        var sinCycle = Math.Sin(t * 4.6);
        var hop = Math.Max(0, sinCycle) * 7.2;
        var sway = Math.Sin(t * 2.4) * 2.8;
        var squash = sinCycle < 0 ? -sinCycle * 1.1 : 0;

        var bodyW = 20.5 + squash * 1.8;
        var bodyH = 16.0 - squash * 1.4;
        var cx = midX + sway;
        var bottomY = 37.0 - hop;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        var shadowRadiusX = Math.Max(4.0, 9.5 - hop * 0.55);
        context.DrawEllipse(shadowBrush, null, new Point(midX + sway * 0.35, 39.8), shadowRadiusX, 2.0);

        var legPen = new Pen(primaryBrush, 2.3, lineCap: PenLineCap.Round);
        var kick = hop > 0.8 ? Math.Sin(t * 4.6 + 0.7) * 2.4 : 0;
        var leftFootLift = Math.Max(0, kick);
        var rightFootLift = Math.Max(0, -kick);
        var stanceSpread = 5.4 + Math.Abs(Math.Sin(t * 2.4)) * 1.2;
        context.DrawLine(legPen, new Point(cx - 4.2, bottomY - 0.5), new Point(cx - stanceSpread, bottomY + 3.2 - leftFootLift));
        context.DrawLine(legPen, new Point(cx + 4.2, bottomY - 0.5), new Point(cx + stanceSpread, bottomY + 3.2 - rightFootLift));

        var antTipX = cx + sway * 0.85;
        var antTipY = topY - 5.4;
        var antPen = new Pen(dimBrush, 1.7, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.8), new Point(antTipX, antTipY));
        context.DrawEllipse(accentBrush, null, new Point(antTipX, antTipY), 2.3, 2.3);

        var bodyRect = new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 5.0);
        context.DrawRectangle(primaryBrush, null, bodyRect);

        var eyeY = topY + bodyH * 0.38;
        var isRockFace = (t % 3.4) > 1.8 && (t % 3.4) < 3.1;
        var isBlinking = !isRockFace && (t % 2.9) > 2.75;
        var eyePen = new Pen(bgBrush, 1.6, lineCap: PenLineCap.Round) { LineJoin = PenLineJoin.Round };

        if (isRockFace)
        {
            context.DrawLine(eyePen, new Point(cx - 5.2, eyeY - 1.3), new Point(cx - 2.6, eyeY));
            context.DrawLine(eyePen, new Point(cx - 5.2, eyeY + 1.3), new Point(cx - 2.6, eyeY));
            context.DrawLine(eyePen, new Point(cx + 5.2, eyeY - 1.3), new Point(cx + 2.6, eyeY));
            context.DrawLine(eyePen, new Point(cx + 5.2, eyeY + 1.3), new Point(cx + 2.6, eyeY));
        }
        else if (isBlinking)
        {
            context.DrawLine(eyePen, new Point(cx - 5.4, eyeY), new Point(cx - 2.2, eyeY));
            context.DrawLine(eyePen, new Point(cx + 2.2, eyeY), new Point(cx + 5.4, eyeY));
        }
        else
        {
            context.DrawEllipse(bgBrush, null, new Point(cx - 3.8, eyeY), 1.5, 2.0);
            context.DrawEllipse(bgBrush, null, new Point(cx + 3.8, eyeY), 1.5, 2.0);
        }

        var guitarPivot = new Point(cx + 1.5, topY + bodyH * 0.72);
        var guitarAngle = (-25.0 + Math.Sin(t * 4.8) * 11.0) * Math.PI / 180.0;
        var strumPhase = elapsed * 24.0;
        var strumOffset = Math.Sin(strumPhase) * 3.4;
        var fretSlide = Math.Sin(elapsed * 7.5) * 2.2;

        DrawGuitar(context, guitarPivot, guitarAngle, 1.05, true, strumPhase, accentBrush, primaryBrush, dimBrush, bgBrush);

        var strumTarget = ToWorld(guitarPivot, guitarAngle, 1.05, -3.2, strumOffset);
        var fretTarget = ToWorld(guitarPivot, guitarAngle, 1.05, 8.5 + fretSlide, 0.4);
        var armPen = new Pen(primaryBrush, 2.1, lineCap: PenLineCap.Round);
        context.DrawLine(armPen, new Point(leftX + 1.2, topY + bodyH * 0.56), strumTarget);
        context.DrawLine(armPen, new Point(leftX + bodyW - 1.2, topY + bodyH * 0.54), fretTarget);
        context.DrawEllipse(bgBrush, null, strumTarget, 1.3, 1.3);
        context.DrawEllipse(primaryBrush, null, strumTarget, 0.9, 0.9);
        context.DrawEllipse(primaryBrush, null, fretTarget, 1.0, 1.0);

        for (var i = 0; i < 4; i++)
        {
            var progress = (elapsed * 0.78 + i * 0.25) % 1.0;
            var alpha = ComputeFadeAlpha(progress, 0.15, 0.65, 235);
            if (alpha <= 8)
            {
                continue;
            }

            var originX = midX + 8.0 + (i % 2) * 5.0;
            var originY = 23.0 - hop * 0.4;
            var noteX = Math.Clamp(originX + progress * 24.0 + Math.Sin(progress * 9.0 + i * 1.7) * 3.2, 6.0, 82.0);
            var noteY = Math.Clamp(originY - progress * 19.5, 4.0, 38.0);
            var baseBrush = i % 2 == 0 ? accentBrush : primaryBrush;
            var noteBrush = WithAlpha(baseBrush, alpha);
            DrawMusicalNote(context, new Point(noteX, noteY), 1.65, i % 2 == 1, Math.Sin(progress * 6.0 + i) * 0.2, noteBrush);
        }
    }

    private static void RenderIdle(
        DrawingContext context,
        double elapsed,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush mutedBrush,
        IBrush bgBrush,
        IBrush shadowBrush,
        IBrush accentBrush)
    {
        var pose = ComputeIdlePose(elapsed);
        var cx = pose.Cx;
        var groundY = pose.GroundY;
        var scale = pose.Scale;
        var stepPhase = pose.StepPhase;
        var walkBob = pose.WalkBob;
        var eyeShiftX = pose.EyeShiftX;
        var sway = pose.Sway;
        var isPaused = pose.IsPaused;

        var bodyW = (19.5 + sway * 0.4) * scale;
        var bodyH = (15.2 - sway * 0.4) * scale;
        var bottomY = groundY - walkBob;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        context.DrawEllipse(shadowBrush, null, new Point(cx, groundY + 2.8), 7.8 * scale, 1.8 * scale);

        var legPen = new Pen(dimBrush, 2.05 * scale, lineCap: PenLineCap.Round);
        var leftLift = Math.Max(0, stepPhase) * 2.0 * scale;
        var rightLift = Math.Max(0, -stepPhase) * 2.0 * scale;
        var legSpread = (3.8 + Math.Abs(stepPhase) * 0.8) * scale;
        context.DrawLine(legPen, new Point(cx - 3.6 * scale, bottomY - 0.5), new Point(cx - legSpread, bottomY + 3.0 * scale - leftLift));
        context.DrawLine(legPen, new Point(cx + 3.6 * scale, bottomY - 0.5), new Point(cx + legSpread, bottomY + 3.0 * scale - rightLift));

        var antLean = isPaused ? -1.0 * scale : -eyeShiftX * 0.9;
        var antTipX = cx + antLean;
        var antTipY = topY - 4.4 * scale;
        var antPen = new Pen(dimBrush, 1.55 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.6), new Point(antTipX, antTipY));
        context.DrawEllipse(dimBrush, null, new Point(antTipX, antTipY), 1.9 * scale, 1.9 * scale);

        var bodyRect = new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 4.8 * scale);
        context.DrawRectangle(primaryBrush, null, bodyRect);

        var eyeY = topY + bodyH * 0.39;
        if (isPaused)
        {
            var eyePen = new Pen(bgBrush, 1.55 * scale, lineCap: PenLineCap.Round);
            context.DrawLine(eyePen, new Point(cx - 5.0 * scale + eyeShiftX, eyeY), new Point(cx - 2.0 * scale + eyeShiftX, eyeY));
            context.DrawLine(eyePen, new Point(cx + 2.0 * scale + eyeShiftX, eyeY), new Point(cx + 5.0 * scale + eyeShiftX, eyeY));
        }
        else
        {
            context.DrawEllipse(bgBrush, null, new Point(cx - 3.6 * scale + eyeShiftX, eyeY), 1.35 * scale, 1.65 * scale);
            context.DrawEllipse(bgBrush, null, new Point(cx + 3.6 * scale + eyeShiftX, eyeY), 1.35 * scale, 1.65 * scale);
        }

        var guitarPivot = new Point(cx + 1.2 * scale, topY + bodyH * 0.74);
        var guitarAngle = (-20.0 + Math.Sin(elapsed * 2.2) * 3.5) * Math.PI / 180.0;
        var strumPhase = elapsed * 4.6;
        var strumOffset = Math.Sin(strumPhase) * 1.9;
        var fretSlide = Math.Sin(elapsed * 1.8) * 1.0;

        var idleGuitarBrush = WithAlpha(accentBrush, 200);
        DrawGuitar(context, guitarPivot, guitarAngle, 0.96 * scale, false, strumPhase, idleGuitarBrush, primaryBrush, dimBrush, bgBrush);

        var strumTarget = ToWorld(guitarPivot, guitarAngle, 0.96 * scale, -3.2, strumOffset);
        var fretTarget = ToWorld(guitarPivot, guitarAngle, 0.96 * scale, 8.2 + fretSlide, 0.4);
        var armPen = new Pen(dimBrush, 1.85 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(armPen, new Point(leftX + 1.0, topY + bodyH * 0.58), strumTarget);
        context.DrawLine(armPen, new Point(leftX + bodyW - 1.0, topY + bodyH * 0.56), fretTarget);
        context.DrawEllipse(dimBrush, null, strumTarget, 0.95 * scale, 0.95 * scale);
        context.DrawEllipse(dimBrush, null, fretTarget, 0.95 * scale, 0.95 * scale);

        const double noteSpeed = 0.32;
        for (var i = 0; i < 2; i++)
        {
            var progress = (elapsed * noteSpeed + i * 0.5) % 1.0;
            var alpha = ComputeFadeAlpha(progress, 0.18, 0.65, 195);
            if (alpha <= 8)
            {
                continue;
            }

            var spawnElapsed = elapsed - progress / noteSpeed;
            var spawnPose = ComputeIdlePose(spawnElapsed < 0 ? 0 : spawnElapsed);
            var originX = spawnPose.Cx + 4.0 * spawnPose.Scale;
            var originY = spawnPose.GroundY - spawnPose.WalkBob - 10.0 * spawnPose.Scale;

            var noteX = Math.Clamp(originX + Math.Sin(progress * 5.0 + i * 2.1) * 4.0 + progress * 7.5, 6.0, 82.0);
            var noteY = Math.Clamp(originY - progress * 16.5, 4.0, 38.0);
            var baseBrush = i == 0 ? dimBrush : mutedBrush;
            var noteBrush = WithAlpha(baseBrush, alpha);
            DrawMusicalNote(context, new Point(noteX, noteY), 1.45, i == 1, Math.Sin(progress * 3.0 + i) * 0.12, noteBrush);
        }
    }

    private static void DrawGuitar(
        DrawingContext context,
        Point pivot,
        double angleRad,
        double scale,
        bool isRock,
        double strumPhase,
        IBrush bodyBrush,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush bgBrush)
    {
        using var translateState = context.PushTransform(Matrix.CreateTranslation(pivot.X, pivot.Y));
        using var rotateState = context.PushTransform(Matrix.CreateRotation(angleRad));

        var neckPen = new Pen(primaryBrush, 2.2 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(neckPen, new Point(1.6 * scale, 0), new Point(14.2 * scale, 0));

        var fretPen = new Pen(dimBrush, 0.9 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(fretPen, new Point(2.2 * scale, 0), new Point(13.6 * scale, 0));

        var headstockRect = new RoundedRect(new Rect(13.8 * scale, -1.55 * scale, 3.2 * scale, 3.1 * scale), 0.7 * scale);
        context.DrawRectangle(primaryBrush, null, headstockRect);
        context.DrawEllipse(bgBrush, null, new Point(15.0 * scale, -0.7 * scale), 0.35 * scale, 0.35 * scale);
        context.DrawEllipse(bgBrush, null, new Point(15.0 * scale, 0.7 * scale), 0.35 * scale, 0.35 * scale);

        var outlinePen = new Pen(primaryBrush, 1.3 * scale);
        var lowerCenter = new Point(-5.2 * scale, 0.2 * scale);
        var upperCenter = new Point(-0.4 * scale, 0.0);
        context.DrawEllipse(bodyBrush, outlinePen, lowerCenter, 4.5 * scale, 3.9 * scale);
        context.DrawEllipse(bodyBrush, outlinePen, upperCenter, 3.3 * scale, 2.9 * scale);
        context.DrawEllipse(bodyBrush, null, lowerCenter, 4.0 * scale, 3.4 * scale);
        context.DrawEllipse(bodyBrush, null, upperCenter, 2.8 * scale, 2.4 * scale);

        if (isRock)
        {
            context.DrawEllipse(bgBrush, null, new Point(-1.4 * scale, 1.5 * scale), 1.8 * scale, 0.9 * scale);
            var pickupPen = new Pen(primaryBrush, 1.15 * scale, lineCap: PenLineCap.Round);
            context.DrawLine(pickupPen, new Point(-4.4 * scale, -1.2 * scale), new Point(-4.4 * scale, 1.2 * scale));
            context.DrawLine(pickupPen, new Point(-2.0 * scale, -1.2 * scale), new Point(-2.0 * scale, 1.2 * scale));

            if (Math.Abs(Math.Cos(strumPhase)) > 0.65)
            {
                var tickPen = new Pen(bodyBrush, 1.1 * scale, lineCap: PenLineCap.Round);
                context.DrawLine(tickPen, new Point(-3.0 * scale, -5.0 * scale), new Point(-1.8 * scale, -6.4 * scale));
                context.DrawLine(tickPen, new Point(-3.0 * scale, 5.2 * scale), new Point(-1.8 * scale, 6.6 * scale));
            }
        }
        else
        {
            context.DrawEllipse(primaryBrush, null, new Point(-2.6 * scale, 0.1 * scale), 1.35 * scale, 1.35 * scale);
            var bridgePen = new Pen(primaryBrush, 1.1 * scale, lineCap: PenLineCap.Round);
            context.DrawLine(bridgePen, new Point(-6.3 * scale, -1.3 * scale), new Point(-6.3 * scale, 1.5 * scale));
        }

        var stringPen = new Pen(bgBrush, 0.65 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(stringPen, new Point(-5.8 * scale, 0), new Point(13.6 * scale, 0));
    }

    private static void DrawMusicalNote(
        DrawingContext context,
        Point pos,
        double size,
        bool isDouble,
        double tiltRad,
        IBrush brush)
    {
        using var translateState = context.PushTransform(Matrix.CreateTranslation(pos.X, pos.Y));
        using var rotateState = context.PushTransform(Matrix.CreateRotation(tiltRad));

        var stemPen = new Pen(brush, 1.05, lineCap: PenLineCap.Round);
        if (!isDouble)
        {
            context.DrawEllipse(brush, null, new Point(0, 0), size * 1.0, size * 0.72);
            var stemTop = new Point(size * 0.85, -size * 3.1);
            context.DrawLine(stemPen, new Point(size * 0.85, -size * 0.1), stemTop);
            context.DrawLine(stemPen, stemTop, new Point(size * 2.2, -size * 1.9));
        }
        else
        {
            var dx = size * 2.25;
            var dy = -size * 0.45;
            context.DrawEllipse(brush, null, new Point(0, 0), size * 0.9, size * 0.66);
            context.DrawEllipse(brush, null, new Point(dx, dy), size * 0.9, size * 0.66);

            var top1 = new Point(size * 0.75, -size * 3.0);
            var top2 = new Point(dx + size * 0.75, dy - size * 3.0);
            context.DrawLine(stemPen, new Point(size * 0.75, -size * 0.1), top1);
            context.DrawLine(stemPen, new Point(dx + size * 0.75, dy - size * 0.1), top2);

            var beamPen = new Pen(brush, 1.55, lineCap: PenLineCap.Round);
            context.DrawLine(beamPen, top1, top2);
        }
    }

    private static Point ToWorld(Point pivot, double angleRad, double scale, double lx, double ly)
    {
        var cos = Math.Cos(angleRad);
        var sin = Math.Sin(angleRad);
        var sx = lx * scale;
        var sy = ly * scale;
        return new Point(
            pivot.X + sx * cos - sy * sin,
            pivot.Y + sx * sin + sy * cos);
    }

    private static byte ComputeFadeAlpha(double progress, double fadeInEnd, double fadeOutStart, byte maxAlpha)
    {
        if (progress < fadeInEnd)
        {
            return (byte)Math.Clamp((progress / fadeInEnd) * maxAlpha, 0, 255);
        }

        if (progress > fadeOutStart)
        {
            var t = 1.0 - (progress - fadeOutStart) / (1.0 - fadeOutStart);
            return (byte)Math.Clamp(t * maxAlpha, 0, 255);
        }

        return maxAlpha;
    }

    private static IBrush WithAlpha(IBrush brush, byte alpha)
    {
        var color = brush is ISolidColorBrush solid
            ? solid.Color
            : Color.Parse("#1B1E23");
        return new SolidColorBrush(Color.FromArgb(alpha, color.R, color.G, color.B));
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
