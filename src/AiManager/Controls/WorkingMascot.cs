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
        Width = 112;
        Height = 56;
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
        const double centerX = 48.0;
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
            var cx = centerX + Math.Cos(angle) * 22.0;
            var groundY = 47.5 + depth * 2.5;
            var scale = 0.90 + (depth + 1.0) * 0.05;
            var stepPhase = Math.Sin(cycle * 6.5);
            var walkBob = Math.Abs(stepPhase) * 1.2;
            var eyeShiftX = Math.Clamp(-Math.Sin(angle) * 1.8, -1.7, 1.7);
            var sway = Math.Sin(cycle * 2.2) * 0.7;
            return (cx, groundY, scale, stepPhase, walkBob, eyeShiftX, sway, false);
        }
        else
        {
            var pauseT = cycle - walkDuration;
            var cx = centerX + 22.0;
            const double groundY = 47.5;
            const double scale = 0.95;
            var eyeShiftX = Math.Sin(pauseT * 1.4) * 1.5;
            var sway = Math.Sin(pauseT * 2.2) * 1.2;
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
        const double midX = 44.0;
        var t = elapsed * 1.6;
        var sinCycle = Math.Sin(t * 4.6);
        var hop = Math.Max(0, sinCycle) * 8.5;
        var sway = Math.Sin(t * 2.4) * 3.4;
        var squash = sinCycle < 0 ? -sinCycle * 1.3 : 0;

        var bodyW = 26.5 + squash * 2.2;
        var bodyH = 21.0 - squash * 1.8;
        var cx = midX + sway;
        var bottomY = 48.0 - hop;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        var shadowRadiusX = Math.Max(5.5, 12.2 - hop * 0.65);
        context.DrawEllipse(shadowBrush, null, new Point(midX + sway * 0.35, 51.4), shadowRadiusX, 2.4);

        var legPen = new Pen(primaryBrush, 2.8, lineCap: PenLineCap.Round);
        var kick = hop > 0.8 ? Math.Sin(t * 4.6 + 0.7) * 3.0 : 0;
        var leftFootLift = Math.Max(0, kick);
        var rightFootLift = Math.Max(0, -kick);
        var stanceSpread = 6.8 + Math.Abs(Math.Sin(t * 2.4)) * 1.4;
        context.DrawLine(legPen, new Point(cx - 5.4, bottomY - 0.6), new Point(cx - stanceSpread, bottomY + 4.0 - leftFootLift));
        context.DrawLine(legPen, new Point(cx + 5.4, bottomY - 0.6), new Point(cx + stanceSpread, bottomY + 4.0 - rightFootLift));

        var antTipX = cx + sway * 0.85;
        var antTipY = topY - 6.8;
        var antPen = new Pen(dimBrush, 2.0, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.8), new Point(antTipX, antTipY));
        context.DrawEllipse(accentBrush, null, new Point(antTipX, antTipY), 2.8, 2.8);

        var bodyRect = new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 6.5);
        context.DrawRectangle(primaryBrush, null, bodyRect);

        var eyeY = topY + bodyH * 0.38;
        var isRockFace = (t % 3.4) > 1.8 && (t % 3.4) < 3.1;
        var isBlinking = !isRockFace && (t % 2.9) > 2.75;
        var eyePen = new Pen(bgBrush, 1.9, lineCap: PenLineCap.Round) { LineJoin = PenLineJoin.Round };

        if (isRockFace)
        {
            context.DrawLine(eyePen, new Point(cx - 6.8, eyeY - 1.7), new Point(cx - 3.3, eyeY));
            context.DrawLine(eyePen, new Point(cx - 6.8, eyeY + 1.7), new Point(cx - 3.3, eyeY));
            context.DrawLine(eyePen, new Point(cx + 6.8, eyeY - 1.7), new Point(cx + 3.3, eyeY));
            context.DrawLine(eyePen, new Point(cx + 6.8, eyeY + 1.7), new Point(cx + 3.3, eyeY));
        }
        else if (isBlinking)
        {
            context.DrawLine(eyePen, new Point(cx - 6.8, eyeY), new Point(cx - 2.8, eyeY));
            context.DrawLine(eyePen, new Point(cx + 2.8, eyeY), new Point(cx + 6.8, eyeY));
        }
        else
        {
            context.DrawEllipse(bgBrush, null, new Point(cx - 4.9, eyeY), 1.9, 2.5);
            context.DrawEllipse(bgBrush, null, new Point(cx + 4.9, eyeY), 1.9, 2.5);
        }

        var guitarPivot = new Point(cx + 2.0, topY + bodyH * 0.72);
        var guitarAngle = (-25.0 + Math.Sin(t * 4.8) * 11.0) * Math.PI / 180.0;
        var strumPhase = elapsed * 24.0;
        var strumOffset = Math.Sin(strumPhase) * 4.0;
        var fretSlide = Math.Sin(elapsed * 7.5) * 2.4;

        DrawStratocaster(context, guitarPivot, guitarAngle, 1.18, true, strumPhase, accentBrush, primaryBrush, dimBrush, bgBrush);

        var strumTarget = ToWorld(guitarPivot, guitarAngle, 1.18, -3.0, strumOffset);
        var fretTarget = ToWorld(guitarPivot, guitarAngle, 1.18, 10.5 + fretSlide, 0.5);
        var armPen = new Pen(primaryBrush, 2.5, lineCap: PenLineCap.Round);
        context.DrawLine(armPen, new Point(leftX + 1.5, topY + bodyH * 0.56), strumTarget);
        context.DrawLine(armPen, new Point(leftX + bodyW - 1.5, topY + bodyH * 0.54), fretTarget);
        context.DrawEllipse(bgBrush, null, strumTarget, 1.5, 1.5);
        context.DrawEllipse(primaryBrush, null, strumTarget, 1.05, 1.05);
        context.DrawEllipse(primaryBrush, null, fretTarget, 1.2, 1.2);

        for (var i = 0; i < 4; i++)
        {
            var progress = (elapsed * 0.78 + i * 0.25) % 1.0;
            var alpha = ComputeFadeAlpha(progress, 0.15, 0.65, 235);
            if (alpha <= 8)
            {
                continue;
            }

            var originX = midX + 12.0 + (i % 2) * 6.0;
            var originY = 28.0 - hop * 0.45;
            var noteX = Math.Clamp(originX + progress * 30.0 + Math.Sin(progress * 9.0 + i * 1.7) * 4.0, 6.0, 104.0);
            var noteY = Math.Clamp(originY - progress * 24.0, 5.0, 48.0);
            var baseBrush = i % 2 == 0 ? accentBrush : primaryBrush;
            var noteBrush = WithAlpha(baseBrush, alpha);
            DrawMusicalNote(context, new Point(noteX, noteY), 1.95, i % 2 == 1, Math.Sin(progress * 6.0 + i) * 0.2, noteBrush);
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

        var bodyW = (25.5 + sway * 0.5) * scale;
        var bodyH = (20.0 - sway * 0.5) * scale;
        var bottomY = groundY - walkBob;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        context.DrawEllipse(shadowBrush, null, new Point(cx, groundY + 3.4), 10.2 * scale, 2.2 * scale);

        var legPen = new Pen(dimBrush, 2.5 * scale, lineCap: PenLineCap.Round);
        var leftLift = Math.Max(0, stepPhase) * 2.5 * scale;
        var rightLift = Math.Max(0, -stepPhase) * 2.5 * scale;
        var legSpread = (4.8 + Math.Abs(stepPhase) * 1.0) * scale;
        context.DrawLine(legPen, new Point(cx - 4.6 * scale, bottomY - 0.6), new Point(cx - legSpread, bottomY + 3.8 * scale - leftLift));
        context.DrawLine(legPen, new Point(cx + 4.6 * scale, bottomY - 0.6), new Point(cx + legSpread, bottomY + 3.8 * scale - rightLift));

        var antLean = isPaused ? -1.2 * scale : -eyeShiftX * 0.9;
        var antTipX = cx + antLean;
        var antTipY = topY - 5.6 * scale;
        var antPen = new Pen(dimBrush, 1.85 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.8), new Point(antTipX, antTipY));
        context.DrawEllipse(dimBrush, null, new Point(antTipX, antTipY), 2.3 * scale, 2.3 * scale);

        var bodyRect = new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 6.2 * scale);
        context.DrawRectangle(primaryBrush, null, bodyRect);

        var eyeY = topY + bodyH * 0.39;
        if (isPaused)
        {
            var eyePen = new Pen(bgBrush, 1.85 * scale, lineCap: PenLineCap.Round);
            context.DrawLine(eyePen, new Point(cx - 6.4 * scale + eyeShiftX, eyeY), new Point(cx - 2.6 * scale + eyeShiftX, eyeY));
            context.DrawLine(eyePen, new Point(cx + 2.6 * scale + eyeShiftX, eyeY), new Point(cx + 6.4 * scale + eyeShiftX, eyeY));
        }
        else
        {
            context.DrawEllipse(bgBrush, null, new Point(cx - 4.6 * scale + eyeShiftX, eyeY), 1.75 * scale, 2.15 * scale);
            context.DrawEllipse(bgBrush, null, new Point(cx + 4.6 * scale + eyeShiftX, eyeY), 1.75 * scale, 2.15 * scale);
        }

        var guitarPivot = new Point(cx + 1.6 * scale, topY + bodyH * 0.74);
        var guitarAngle = (-20.0 + Math.Sin(elapsed * 2.2) * 3.5) * Math.PI / 180.0;
        var strumPhase = elapsed * 4.6;
        var strumOffset = Math.Sin(strumPhase) * 2.3;
        var fretSlide = Math.Sin(elapsed * 1.8) * 1.2;

        var idleGuitarBrush = WithAlpha(accentBrush, 205);
        DrawStratocaster(context, guitarPivot, guitarAngle, 1.08 * scale, false, strumPhase, idleGuitarBrush, primaryBrush, dimBrush, bgBrush);

        var strumTarget = ToWorld(guitarPivot, guitarAngle, 1.08 * scale, -3.0, strumOffset);
        var fretTarget = ToWorld(guitarPivot, guitarAngle, 1.08 * scale, 10.0 + fretSlide, 0.5);
        var armPen = new Pen(dimBrush, 2.25 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(armPen, new Point(leftX + 1.2, topY + bodyH * 0.58), strumTarget);
        context.DrawLine(armPen, new Point(leftX + bodyW - 1.2, topY + bodyH * 0.56), fretTarget);
        context.DrawEllipse(dimBrush, null, strumTarget, 1.15 * scale, 1.15 * scale);
        context.DrawEllipse(dimBrush, null, fretTarget, 1.15 * scale, 1.15 * scale);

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
            var originX = spawnPose.Cx + 6.0 * spawnPose.Scale;
            var originY = spawnPose.GroundY - spawnPose.WalkBob - 13.0 * spawnPose.Scale;

            var noteX = Math.Clamp(originX + Math.Sin(progress * 5.0 + i * 2.1) * 5.0 + progress * 9.0, 6.0, 104.0);
            var noteY = Math.Clamp(originY - progress * 21.0, 5.0, 48.0);
            var baseBrush = i == 0 ? dimBrush : mutedBrush;
            var noteBrush = WithAlpha(baseBrush, alpha);
            DrawMusicalNote(context, new Point(noteX, noteY), 1.75, i == 1, Math.Sin(progress * 3.0 + i) * 0.12, noteBrush);
        }
    }

    private static void DrawStratocaster(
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

        Point S(double x, double y) => new(x * scale, y * scale);

        var bodyGeom = new StreamGeometry();
        using (var g = bodyGeom.Open())
        {
            g.BeginFigure(S(2.2, -1.5), isFilled: true);
            g.QuadraticBezierTo(S(3.2, -4.4), S(6.0, -4.6));
            g.QuadraticBezierTo(S(6.5, -5.8), S(2.2, -5.6));
            g.QuadraticBezierTo(S(-0.2, -4.2), S(-2.0, -4.1));
            g.QuadraticBezierTo(S(-4.2, -5.8), S(-6.8, -5.8));
            g.QuadraticBezierTo(S(-10.5, -5.2), S(-10.2, -2.0));
            g.LineTo(S(-10.2, 2.6));
            g.QuadraticBezierTo(S(-9.6, 6.6), S(-6.2, 6.4));
            g.QuadraticBezierTo(S(-3.5, 6.2), S(-1.2, 4.4));
            g.QuadraticBezierTo(S(1.6, 5.4), S(4.2, 4.8));
            g.QuadraticBezierTo(S(4.6, 3.6), S(2.2, 1.5));
            g.EndFigure(isClosed: true);
        }

        var outlinePen = new Pen(primaryBrush, 1.35 * scale, lineCap: PenLineCap.Round) { LineJoin = PenLineJoin.Round };
        context.DrawGeometry(bodyBrush, outlinePen, bodyGeom);

        var pickguardGeom = new StreamGeometry();
        using (var g = pickguardGeom.Open())
        {
            g.BeginFigure(S(1.8, -1.4), isFilled: true);
            g.QuadraticBezierTo(S(3.6, -3.5), S(4.6, -4.0));
            g.QuadraticBezierTo(S(1.8, -4.3), S(-1.4, -3.2));
            g.QuadraticBezierTo(S(-5.6, -3.6), S(-6.6, -1.2));
            g.QuadraticBezierTo(S(-6.4, 2.8), S(-3.2, 3.8));
            g.QuadraticBezierTo(S(-0.4, 4.4), S(1.8, 1.4));
            g.EndFigure(isClosed: true);
        }

        var pickguardPen = new Pen(dimBrush, 0.55 * scale, lineCap: PenLineCap.Round) { LineJoin = PenLineJoin.Round };
        context.DrawGeometry(bgBrush, pickguardPen, pickguardGeom);

        var pickupPen = new Pen(primaryBrush, 1.25 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(pickupPen, S(0.4, -1.8), S(0.4, 1.8));
        context.DrawLine(pickupPen, S(-2.2, -1.8), S(-2.2, 1.8));
        context.DrawLine(pickupPen, S(-4.6, -1.7), S(-5.5, 1.7));

        var bridgePen = new Pen(dimBrush, 1.35 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(bridgePen, S(-7.2, -1.9), S(-7.2, 1.9));

        var whammyPen = new Pen(dimBrush, 0.85 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(whammyPen, S(-7.2, 1.5), S(-9.0, 3.6));

        var neckPen = new Pen(primaryBrush, 2.4 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(neckPen, S(1.8, 0), S(17.2, 0));

        var fretPen = new Pen(dimBrush, 0.95 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(fretPen, S(2.4, 0), S(16.6, 0));

        var headstockGeom = new StreamGeometry();
        using (var g = headstockGeom.Open())
        {
            g.BeginFigure(S(16.8, -1.3), isFilled: true);
            g.QuadraticBezierTo(S(19.2, -3.2), S(21.8, -3.1));
            g.QuadraticBezierTo(S(23.5, -2.0), S(22.6, -0.5));
            g.QuadraticBezierTo(S(21.4, 1.1), S(19.5, 1.3));
            g.LineTo(S(16.8, 1.2));
            g.EndFigure(isClosed: true);
        }

        context.DrawGeometry(primaryBrush, null, headstockGeom);
        for (var peg = 0; peg < 4; peg++)
        {
            context.DrawEllipse(dimBrush, null, S(18.0 + peg * 1.1, -1.9 - peg * 0.2), 0.35 * scale, 0.35 * scale);
        }

        var stringPen = new Pen(bgBrush, 0.55 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(stringPen, S(-7.0, -0.45), S(17.0, -0.45));
        context.DrawLine(stringPen, S(-7.0, 0.45), S(17.0, 0.45));

        if (isRock && Math.Abs(Math.Cos(strumPhase)) > 0.65)
        {
            var tickPen = new Pen(bodyBrush, 1.15 * scale, lineCap: PenLineCap.Round);
            context.DrawLine(tickPen, S(-2.6, -6.2), S(-1.3, -7.8));
            context.DrawLine(tickPen, S(-2.6, 6.4), S(-1.3, 8.0));
        }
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

        var stemPen = new Pen(brush, 1.1, lineCap: PenLineCap.Round);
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

            var beamPen = new Pen(brush, 1.6, lineCap: PenLineCap.Round);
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
