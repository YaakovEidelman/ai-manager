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
        Width = 352;
        Height = 64;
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

    public static (double BassX, double DrumsX, double GuitarX, double KeysX) BandStagePositions => (46.0, 114.0, 178.0, 282.0);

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
        if (!IsEffectivelyVisible)
        {
            return;
        }

        InvalidateVisual();
    }

    public static (double Cx, double GroundY, double Scale, double StepPhase, double WalkBob, double EyeShiftX, double Sway, bool IsPaused) ComputeIdlePose(double elapsed)
    {
        var centerX = BandStagePositions.GuitarX;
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
            var cx = centerX + Math.Cos(angle) * 14.0;
            var groundY = 55.0 + depth * 2.0;
            var scale = 0.92 + (depth + 1.0) * 0.04;
            var stepPhase = Math.Sin(cycle * 6.5);
            var walkBob = Math.Abs(stepPhase) * 1.1;
            var eyeShiftX = Math.Clamp(-Math.Sin(angle) * 1.8, -1.7, 1.7);
            var sway = Math.Sin(cycle * 2.2) * 0.7;
            return (cx, groundY, scale, stepPhase, walkBob, eyeShiftX, sway, false);
        }
        else
        {
            var pauseT = cycle - walkDuration;
            var cx = centerX + 14.0;
            const double groundY = 55.0;
            const double scale = 0.96;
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
        var bassBrush = new SolidColorBrush(Color.Parse("#4A6278"));

        var elapsed = _stopwatch.Elapsed.TotalSeconds;
        var isRock = IsActive;

        RenderDrummer(context, elapsed, isRock, primaryBrush, dimBrush, mutedBrush, bgBrush, shadowBrush, accentBrush);
        RenderBassist(context, elapsed, isRock, primaryBrush, dimBrush, bgBrush, shadowBrush, accentBrush, bassBrush);
        RenderKeyboardist(context, elapsed, isRock, primaryBrush, dimBrush, bgBrush, shadowBrush, accentBrush);

        if (isRock)
        {
            RenderWorkingGuitarist(context, elapsed, primaryBrush, dimBrush, bgBrush, shadowBrush, accentBrush);
        }
        else
        {
            RenderIdleGuitarist(context, elapsed, primaryBrush, dimBrush, bgBrush, shadowBrush, accentBrush);
        }

        RenderBandNotes(context, elapsed, isRock, primaryBrush, dimBrush, mutedBrush, accentBrush, bassBrush);
    }

    private static void RenderDrummer(
        DrawingContext context,
        double elapsed,
        bool isRock,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush mutedBrush,
        IBrush bgBrush,
        IBrush shadowBrush,
        IBrush accentBrush)
    {
        var baseX = BandStagePositions.DrumsX;
        const double groundY = 48.0;
        const double scale = 0.84;

        var t = isRock ? elapsed * 1.6 : elapsed * 0.65;
        var beatPhase = isRock ? t * 4.6 : t * 3.1;
        var leftHit = Math.Sin(beatPhase);
        var rightHit = -Math.Sin(beatPhase);
        var crashTrigger = isRock && ((elapsed * 1.45) % 2.0 > 1.72);
        var kickPulse = isRock
            ? Math.Max(0, Math.Sin(beatPhase)) * 1.3
            : Math.Max(0, Math.Sin(beatPhase)) * 0.35;

        var headBob = isRock ? Math.Abs(Math.Sin(beatPhase)) * 2.4 : Math.Sin(beatPhase * 0.5) * 0.6;
        var cx = baseX + (isRock ? Math.Sin(t * 2.4) * 1.2 : Math.Sin(t * 1.1) * 0.5);
        var bodyW = 20.5 * scale;
        var bodyH = 15.5 * scale;
        var topY = 20.0 + headBob;
        var leftX = cx - bodyW / 2.0;

        context.DrawEllipse(shadowBrush, null, new Point(baseX, groundY + 2.5), 24.0, 2.2);

        var antTipX = cx + (isRock ? Math.Sin(t * 4.0) * 1.6 : -0.6);
        var antTipY = topY - 4.4;
        var antPen = new Pen(dimBrush, 1.5, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.6), new Point(antTipX, antTipY));
        context.DrawEllipse(isRock ? accentBrush : dimBrush, null, new Point(antTipX, antTipY), 1.9, 1.9);

        var bodyBrush = isRock ? primaryBrush : dimBrush;
        context.DrawRectangle(bodyBrush, null, new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 4.8));

        var eyeY = topY + bodyH * 0.38;
        DrawRobotEyes(
            context,
            cx,
            eyeY,
            scale * 0.9,
            isRock && crashTrigger,
            !isRock && (elapsed % 3.6) > 3.2,
            0,
            bgBrush);

        var standPen = new Pen(dimBrush, 1.25, lineCap: PenLineCap.Round);
        var rimPen = new Pen(primaryBrush, 1.35, lineCap: PenLineCap.Round);

        var hiHatX = baseX - 20.5;
        var hiHatY = 30.5;
        context.DrawLine(standPen, new Point(hiHatX, hiHatY), new Point(hiHatX, groundY + 1.0));
        context.DrawLine(standPen, new Point(hiHatX - 2.5, groundY + 1.5), new Point(hiHatX, groundY - 2.0));
        context.DrawLine(standPen, new Point(hiHatX + 2.5, groundY + 1.5), new Point(hiHatX, groundY - 2.0));
        var hiHatGap = isRock ? Math.Max(0, Math.Sin(beatPhase * 2.0)) * 1.4 : 0.4;
        var cymbalBrush = isRock ? accentBrush : dimBrush;
        var cymbalPen = new Pen(cymbalBrush, 1.45, lineCap: PenLineCap.Round);
        context.DrawLine(cymbalPen, new Point(hiHatX - 5.2, hiHatY - hiHatGap), new Point(hiHatX + 5.2, hiHatY - hiHatGap));
        context.DrawLine(cymbalPen, new Point(hiHatX - 5.2, hiHatY + 1.1), new Point(hiHatX + 5.2, hiHatY + 1.1));

        var crashX = baseX + 22.5;
        var crashY = 25.5;
        context.DrawLine(standPen, new Point(crashX, crashY), new Point(crashX, groundY + 1.0));
        context.DrawLine(standPen, new Point(crashX - 3.0, groundY + 1.5), new Point(crashX, groundY - 2.2));
        context.DrawLine(standPen, new Point(crashX + 3.0, groundY + 1.5), new Point(crashX, groundY - 2.2));
        var crashTilt = crashTrigger ? Math.Sin(elapsed * 42.0) * 2.6 : Math.Sin(t * 2.0) * 0.4;
        context.DrawLine(cymbalPen, new Point(crashX - 7.5, crashY + 1.4 - crashTilt), new Point(crashX + 7.5, crashY - 1.4 + crashTilt));
        if (crashTrigger)
        {
            var sparkPen = new Pen(accentBrush, 1.1, lineCap: PenLineCap.Round);
            context.DrawLine(sparkPen, new Point(crashX - 6.0, crashY - 4.5), new Point(crashX - 8.5, crashY - 7.0));
            context.DrawLine(sparkPen, new Point(crashX + 5.5, crashY - 4.5), new Point(crashX + 8.0, crashY - 7.0));
        }

        var snareX = baseX - 11.5;
        var snareY = 38.0;
        context.DrawLine(standPen, new Point(snareX, snareY + 4.0), new Point(snareX, groundY + 1.0));
        context.DrawRectangle(bgBrush, rimPen, new RoundedRect(new Rect(snareX - 5.5, snareY, 11.0, 4.6), 1.4));

        var floorTomX = baseX + 12.5;
        var floorTomY = 37.5;
        context.DrawLine(standPen, new Point(floorTomX - 4.0, floorTomY + 7.5), new Point(floorTomX - 4.5, groundY + 1.5));
        context.DrawLine(standPen, new Point(floorTomX + 4.0, floorTomY + 7.5), new Point(floorTomX + 4.5, groundY + 1.5));
        context.DrawRectangle(mutedBrush, rimPen, new RoundedRect(new Rect(floorTomX - 5.2, floorTomY, 10.4, 8.2), 1.8));

        context.DrawRectangle(mutedBrush, rimPen, new RoundedRect(new Rect(baseX - 4.4, 30.0, 8.8, 5.2), 1.6));

        var kickR = 9.0 + kickPulse;
        var kickCenter = new Point(baseX, groundY - kickR + 1.2);
        context.DrawEllipse(bgBrush, new Pen(primaryBrush, 1.9), kickCenter, kickR, kickR);
        context.DrawEllipse(null, new Pen(dimBrush, 0.9), kickCenter, kickR * 0.62, kickR * 0.62);
        context.DrawEllipse(isRock ? accentBrush : dimBrush, null, kickCenter, 1.6, 1.6);

        var armPen = new Pen(primaryBrush, 1.8, lineCap: PenLineCap.Round);
        var stickPen = new Pen(isRock ? accentBrush : dimBrush, 1.35, lineCap: PenLineCap.Round);

        var leftShoulder = new Point(leftX + 1.2, topY + bodyH * 0.56);
        var leftHand = new Point(snareX + 1.0, 31.5 - Math.Max(0, leftHit) * (isRock ? 5.5 : 2.2));
        var leftStickTarget = isRock
            ? new Point(snareX - (leftHit > 0.3 ? 1.5 : 8.5), leftHit > 0.3 ? 37.5 : 30.0)
            : new Point(hiHatX + 1.5, hiHatY - 1.0 - Math.Max(0, leftHit) * 2.2);

        var rightShoulder = new Point(leftX + bodyW - 1.2, topY + bodyH * 0.56);
        var rightHand = new Point(floorTomX - 2.0, 31.5 - Math.Max(0, rightHit) * (isRock ? 5.8 : 2.2));
        var rightStickTarget = crashTrigger
            ? new Point(crashX - 2.5, crashY - 0.5)
            : new Point(snareX + 3.5 + (isRock ? 8.0 : 0), isRock ? 35.5 - Math.Max(0, rightHit) * 4.0 : snareY - Math.Max(0, rightHit) * 2.0);

        context.DrawLine(armPen, leftShoulder, leftHand);
        context.DrawLine(armPen, rightShoulder, rightHand);
        context.DrawLine(stickPen, leftHand, leftStickTarget);
        context.DrawLine(stickPen, rightHand, rightStickTarget);
        context.DrawEllipse(primaryBrush, null, leftStickTarget, 1.1, 1.1);
        context.DrawEllipse(primaryBrush, null, rightStickTarget, 1.1, 1.1);
    }

    private static void RenderBassist(
        DrawingContext context,
        double elapsed,
        bool isRock,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush bgBrush,
        IBrush shadowBrush,
        IBrush accentBrush,
        IBrush bassBrush)
    {
        var baseX = BandStagePositions.BassX;
        const double groundY = 55.0;
        const double scale = 0.88;

        var t = isRock ? elapsed * 1.6 : elapsed * 0.75;
        var groove = Math.Sin(t * 2.3);
        var bounce = isRock ? Math.Max(0, Math.Sin(t * 4.6 + 0.4)) * 3.8 : Math.Abs(groove) * 0.9;
        var sway = isRock ? Math.Sin(t * 2.3) * 2.4 : groove * 1.6;
        var cx = baseX + sway;

        var bodyW = 22.8 * scale;
        var bodyH = (isRock ? 18.0 - Math.Max(0, Math.Sin(t * 4.6)) * 0.8 : 17.6) * scale;
        var bottomY = groundY - bounce - 3.0;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        context.DrawEllipse(shadowBrush, null, new Point(baseX + sway * 0.35, groundY + 1.4), 9.6 - bounce * 0.4, 2.0);

        var legPen = new Pen(isRock ? primaryBrush : dimBrush, 2.35 * scale, lineCap: PenLineCap.Round);
        var tap = isRock ? Math.Max(0, Math.Sin(t * 4.6)) * 1.8 : Math.Max(0, Math.Sin(elapsed * 3.2)) * 1.1;
        var spread = (isRock ? 5.6 : 4.2) * scale;
        context.DrawLine(legPen, new Point(cx - 4.0 * scale, bottomY - 0.5), new Point(cx - spread, groundY - 0.2));
        context.DrawLine(legPen, new Point(cx + 4.0 * scale, bottomY - 0.5), new Point(cx + spread, groundY - 0.2 - tap));

        var antTipX = cx + sway * 0.55;
        var antTipY = topY - 5.2 * scale;
        var antPen = new Pen(dimBrush, 1.7 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.6), new Point(antTipX, antTipY));
        context.DrawEllipse(isRock ? accentBrush : dimBrush, null, new Point(antTipX, antTipY), 2.1 * scale, 2.1 * scale);

        context.DrawRectangle(primaryBrush, null, new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 5.6 * scale));

        var eyeY = topY + bodyH * 0.38;
        var isRockFace = isRock && (t % 3.8) > 2.3;
        var isBlink = !isRockFace && (t % 3.2) > 3.0;
        var look = isRock ? 0.6 : Math.Sin(elapsed * 1.1) * 0.8;
        DrawRobotEyes(context, cx, eyeY, 0.84 * scale, isRockFace, isBlink, look, bgBrush);

        var bassPivot = new Point(cx + 1.4 * scale, topY + bodyH * 0.72);
        var bassAngle = (isRock ? -28.0 + Math.Sin(t * 4.6) * 7.5 : -22.0 + Math.Sin(elapsed * 2.0) * 2.5) * Math.PI / 180.0;
        var bassScale = (isRock ? 0.96 : 0.92) * scale;
        var pluckY = Math.Sin(isRock ? elapsed * 18.0 : elapsed * 5.2) * (isRock ? 2.6 : 1.5);
        var fretX = 11.0 + Math.Sin(isRock ? elapsed * 5.0 : elapsed * 1.6) * 2.2;

        var effectiveBassBrush = isRock ? bassBrush : WithAlpha(bassBrush, 200);
        DrawBassGuitar(context, bassPivot, bassAngle, bassScale, effectiveBassBrush, primaryBrush, dimBrush, bgBrush);

        var pluckTarget = ToWorld(bassPivot, bassAngle, bassScale, -3.0, pluckY);
        var fretTarget = ToWorld(bassPivot, bassAngle, bassScale, fretX, 0.5);
        var armPen = new Pen(isRock ? primaryBrush : dimBrush, 2.1 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(armPen, new Point(leftX + 1.2, topY + bodyH * 0.56), pluckTarget);
        context.DrawLine(armPen, new Point(leftX + bodyW - 1.2, topY + bodyH * 0.54), fretTarget);
        context.DrawEllipse(primaryBrush, null, pluckTarget, 1.0, 1.0);
        context.DrawEllipse(primaryBrush, null, fretTarget, 1.0, 1.0);
    }

    private static void DrawBassGuitar(
        DrawingContext context,
        Point pivot,
        double angleRad,
        double scale,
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
            g.BeginFigure(S(2.0, -1.4), isFilled: true);
            g.QuadraticBezierTo(S(3.4, -4.6), S(6.6, -4.6));
            g.QuadraticBezierTo(S(6.4, -5.8), S(1.8, -5.4));
            g.QuadraticBezierTo(S(-0.8, -4.0), S(-2.6, -4.0));
            g.QuadraticBezierTo(S(-5.0, -5.8), S(-7.8, -5.6));
            g.QuadraticBezierTo(S(-11.4, -4.8), S(-10.8, -1.6));
            g.LineTo(S(-10.6, 2.6));
            g.QuadraticBezierTo(S(-9.8, 6.4), S(-6.0, 6.2));
            g.QuadraticBezierTo(S(-3.2, 6.0), S(-1.0, 4.2));
            g.QuadraticBezierTo(S(1.4, 5.0), S(4.0, 4.4));
            g.QuadraticBezierTo(S(4.2, 3.2), S(2.0, 1.4));
            g.EndFigure(isClosed: true);
        }

        var outlinePen = new Pen(primaryBrush, 1.25 * scale, lineCap: PenLineCap.Round) { LineJoin = PenLineJoin.Round };
        context.DrawGeometry(bodyBrush, outlinePen, bodyGeom);

        var pickguardGeom = new StreamGeometry();
        using (var g = pickguardGeom.Open())
        {
            g.BeginFigure(S(1.5, -1.2), isFilled: true);
            g.QuadraticBezierTo(S(3.2, -3.2), S(4.2, -3.6));
            g.QuadraticBezierTo(S(1.0, -3.8), S(-2.0, -2.8));
            g.QuadraticBezierTo(S(-6.2, -3.0), S(-6.6, -0.4));
            g.QuadraticBezierTo(S(-6.0, 3.0), S(-2.8, 3.6));
            g.QuadraticBezierTo(S(0.0, 3.8), S(1.5, 1.2));
            g.EndFigure(isClosed: true);
        }

        context.DrawGeometry(bgBrush, new Pen(dimBrush, 0.5 * scale), pickguardGeom);

        var pickupPen = new Pen(primaryBrush, 1.4 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(pickupPen, S(-1.8, -1.9), S(-1.8, -0.1));
        context.DrawLine(pickupPen, S(-2.9, 0.1), S(-2.9, 1.9));
        context.DrawLine(new Pen(dimBrush, 1.4 * scale, lineCap: PenLineCap.Round), S(-7.4, -1.8), S(-7.4, 1.8));

        context.DrawLine(new Pen(primaryBrush, 2.2 * scale, lineCap: PenLineCap.Round), S(1.6, 0), S(20.5, 0));
        context.DrawLine(new Pen(dimBrush, 0.85 * scale, lineCap: PenLineCap.Round), S(2.2, 0), S(19.8, 0));

        var headstockGeom = new StreamGeometry();
        using (var g = headstockGeom.Open())
        {
            g.BeginFigure(S(20.0, -1.3), isFilled: true);
            g.QuadraticBezierTo(S(22.6, -3.2), S(25.2, -2.8));
            g.QuadraticBezierTo(S(26.4, -1.5), S(25.4, 0.0));
            g.QuadraticBezierTo(S(24.0, 1.3), S(22.2, 1.3));
            g.LineTo(S(20.0, 1.2));
            g.EndFigure(isClosed: true);
        }

        context.DrawGeometry(primaryBrush, null, headstockGeom);
        for (var peg = 0; peg < 4; peg++)
        {
            context.DrawEllipse(dimBrush, null, S(21.0 + peg * 1.15, -2.5 - peg * 0.15), 0.55 * scale, 0.55 * scale);
        }

        var stringPen = new Pen(bgBrush, 0.7 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(stringPen, S(-7.2, -0.55), S(20.2, -0.55));
        context.DrawLine(stringPen, S(-7.2, 0.55), S(20.2, 0.55));
    }

    private static void RenderKeyboardist(
        DrawingContext context,
        double elapsed,
        bool isRock,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush bgBrush,
        IBrush shadowBrush,
        IBrush accentBrush)
    {
        var baseX = BandStagePositions.KeysX;
        const double groundY = 56.0;
        const double scale = 0.88;

        var t = isRock ? elapsed * 1.6 : elapsed * 0.7;
        var bounce = isRock ? Math.Abs(Math.Sin(t * 4.6 + 0.8)) * 3.8 : Math.Sin(t * 1.8) * 0.6;
        var sway = isRock ? Math.Sin(t * 2.5) * 2.8 : Math.Sin(t * 1.1) * 1.8;
        var cx = baseX + sway;

        var bodyW = 22.8 * scale;
        var bodyH = 16.8 * scale;
        var topY = 19.5 - bounce;
        var leftX = cx - bodyW / 2.0;

        context.DrawEllipse(shadowBrush, null, new Point(baseX, groundY + 1.5), 25.0, 2.2);

        var antTipX = cx + sway * 0.45;
        var antTipY = topY - 4.8 * scale;
        var antPen = new Pen(dimBrush, 1.65 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(antPen, new Point(cx, topY + 0.6), new Point(antTipX, antTipY));
        context.DrawEllipse(isRock ? accentBrush : dimBrush, null, new Point(antTipX, antTipY), 2.05 * scale, 2.05 * scale);

        context.DrawRectangle(primaryBrush, null, new RoundedRect(new Rect(leftX, topY, bodyW, bodyH), 5.4 * scale));

        var eyeY = topY + bodyH * 0.38;
        var isRockFace = isRock && (t % 3.2) > 1.7;
        var isBlink = !isRockFace && (t % 3.4) > 3.1;
        DrawRobotEyes(context, cx, eyeY, 0.82 * scale, isRockFace, isBlink, 0, bgBrush);

        const double kbW = 62.0;
        const double kbH = 9.0;
        var kbLeft = baseX - kbW / 2.0;
        const double kbTop = 39.0;

        var standPen = new Pen(dimBrush, 1.9, lineCap: PenLineCap.Round);
        context.DrawLine(standPen, new Point(kbLeft + 11.0, kbTop + kbH - 1.0), new Point(baseX + 20.0, groundY + 0.5));
        context.DrawLine(standPen, new Point(kbLeft + kbW - 11.0, kbTop + kbH - 1.0), new Point(baseX - 20.0, groundY + 0.5));
        context.DrawLine(standPen, new Point(baseX - 22.0, groundY + 0.5), new Point(baseX - 15.0, groundY + 0.5));
        context.DrawLine(standPen, new Point(baseX + 15.0, groundY + 0.5), new Point(baseX + 22.0, groundY + 0.5));

        context.DrawRectangle(primaryBrush, null, new RoundedRect(new Rect(kbLeft, kbTop, kbW, kbH), 2.2));

        var keybedRect = new Rect(kbLeft + 2.5, kbTop + 2.0, kbW - 5.0, kbH - 3.5);
        context.DrawRectangle(bgBrush, null, new RoundedRect(keybedRect, 1.0));

        const int whiteCount = 10;
        var keyW = keybedRect.Width / whiteCount;

        var leftPlayOffset = isRock
            ? Math.Sin(elapsed * 7.2) * 8.5
            : Math.Sin(elapsed * 1.9) * 5.0;
        var rightPlayOffset = isRock
            ? Math.Sin(elapsed * 9.5 + 1.1) * 10.5
            : Math.Sin(elapsed * 2.4 + 0.8) * 6.5;

        var leftHandX = Math.Clamp(baseX - 14.0 + leftPlayOffset, keybedRect.X + 3.0, baseX - 3.0);
        var rightHandX = Math.Clamp(baseX + 12.0 + rightPlayOffset, baseX + 3.0, keybedRect.Right - 3.0);

        var pressBrush = isRock ? WithAlpha(accentBrush, 165) : WithAlpha(accentBrush, 95);
        foreach (var handX in new[] { leftHandX, rightHandX })
        {
            var idx = Math.Clamp((int)((handX - keybedRect.X) / keyW), 0, whiteCount - 1);
            var pressedRect = new Rect(keybedRect.X + idx * keyW, keybedRect.Y, keyW, keybedRect.Height);
            context.DrawRectangle(pressBrush, null, pressedRect);
        }

        var dividerPen = new Pen(dimBrush, 0.55);
        for (var k = 1; k < whiteCount; k++)
        {
            var kx = keybedRect.X + k * keyW;
            context.DrawLine(dividerPen, new Point(kx, keybedRect.Y), new Point(kx, keybedRect.Bottom));
        }

        for (var k = 0; k < whiteCount - 1; k++)
        {
            var mod = k % 7;
            if (mod == 2 || mod == 6)
            {
                continue;
            }

            var bx = keybedRect.X + (k + 1) * keyW - keyW * 0.3;
            context.DrawRectangle(primaryBrush, null, new Rect(bx, keybedRect.Y, keyW * 0.58, keybedRect.Height * 0.58));
        }

        var leftTap = isRock ? Math.Abs(Math.Sin(elapsed * 14.0)) * 2.6 : Math.Abs(Math.Sin(elapsed * 4.0)) * 1.1;
        var rightTap = isRock ? Math.Abs(Math.Cos(elapsed * 16.0)) * 2.8 : Math.Abs(Math.Cos(elapsed * 4.5)) * 1.2;

        var leftTarget = new Point(leftHandX, keybedRect.Y + 1.8 - leftTap);
        var rightTarget = new Point(rightHandX, keybedRect.Y + 1.8 - rightTap);
        var armPen = new Pen(isRock ? primaryBrush : dimBrush, 2.0 * scale, lineCap: PenLineCap.Round);
        context.DrawLine(armPen, new Point(leftX + 1.2, topY + bodyH * 0.58), leftTarget);
        context.DrawLine(armPen, new Point(leftX + bodyW - 1.2, topY + bodyH * 0.58), rightTarget);
        context.DrawEllipse(primaryBrush, null, leftTarget, 1.15, 1.15);
        context.DrawEllipse(primaryBrush, null, rightTarget, 1.15, 1.15);
    }

    private static void RenderWorkingGuitarist(
        DrawingContext context,
        double elapsed,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush bgBrush,
        IBrush shadowBrush,
        IBrush accentBrush)
    {
        var midX = BandStagePositions.GuitarX;
        var t = elapsed * 1.6;
        var sinCycle = Math.Sin(t * 4.6);
        var hop = Math.Max(0, sinCycle) * 8.5;
        var sway = Math.Sin(t * 2.4) * 3.4;
        var squash = sinCycle < 0 ? -sinCycle * 1.3 : 0;

        var bodyW = 26.5 + squash * 2.2;
        var bodyH = 21.0 - squash * 1.8;
        var cx = midX + sway;
        var bottomY = 55.0 - hop;
        var topY = bottomY - bodyH;
        var leftX = cx - bodyW / 2.0;

        var shadowRadiusX = Math.Max(5.5, 12.2 - hop * 0.65);
        context.DrawEllipse(shadowBrush, null, new Point(midX + sway * 0.35, 58.6), shadowRadiusX, 2.4);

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
        DrawRobotEyes(context, cx, eyeY, 1.0, isRockFace, isBlinking, 0, bgBrush);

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
    }

    private static void RenderIdleGuitarist(
        DrawingContext context,
        double elapsed,
        IBrush primaryBrush,
        IBrush dimBrush,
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
        DrawRobotEyes(context, cx, eyeY, 0.94 * scale, false, isPaused, eyeShiftX, bgBrush);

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
    }

    private static void RenderBandNotes(
        DrawingContext context,
        double elapsed,
        bool isRock,
        IBrush primaryBrush,
        IBrush dimBrush,
        IBrush mutedBrush,
        IBrush accentBrush,
        IBrush bassBrush)
    {
        var pos = BandStagePositions;

        if (isRock)
        {
            var origins = new[]
            {
                (X: pos.GuitarX + 16.0, Y: 30.0, Brush: accentBrush, Size: 2.05),
                (X: pos.GuitarX + 20.0, Y: 28.0, Brush: primaryBrush, Size: 1.95),
                (X: pos.GuitarX + 10.0, Y: 26.0, Brush: accentBrush, Size: 1.85),
                (X: pos.BassX + 12.0, Y: 30.0, Brush: bassBrush, Size: 1.7),
                (X: pos.DrumsX + 18.0, Y: 22.0, Brush: accentBrush, Size: 1.65),
                (X: pos.KeysX - 18.0, Y: 30.0, Brush: primaryBrush, Size: 1.75),
                (X: pos.KeysX + 16.0, Y: 28.0, Brush: accentBrush, Size: 1.75)
            };

            for (var i = 0; i < origins.Length; i++)
            {
                var progress = (elapsed * 0.78 + i * 0.143) % 1.0;
                var alpha = ComputeFadeAlpha(progress, 0.15, 0.65, 235);
                if (alpha <= 8)
                {
                    continue;
                }

                var origin = origins[i];
                var noteX = Math.Clamp(origin.X + progress * 22.0 + Math.Sin(progress * 9.0 + i * 1.7) * 4.5, 6.0, 344.0);
                var noteY = Math.Clamp(origin.Y - progress * 24.0, 4.0, 54.0);
                var noteBrush = WithAlpha(origin.Brush, alpha);
                DrawMusicalNote(context, new Point(noteX, noteY), origin.Size, i % 2 == 1, Math.Sin(progress * 6.0 + i) * 0.2, noteBrush);
            }
        }
        else
        {
            const double noteSpeed = 0.30;
            for (var i = 0; i < 4; i++)
            {
                var progress = (elapsed * noteSpeed + i * 0.25) % 1.0;
                var alpha = ComputeFadeAlpha(progress, 0.18, 0.65, 190);
                if (alpha <= 8)
                {
                    continue;
                }

                double originX;
                double originY;
                if (i < 2)
                {
                    var spawnElapsed = elapsed - progress / noteSpeed;
                    var spawnPose = ComputeIdlePose(spawnElapsed < 0 ? 0 : spawnElapsed);
                    originX = spawnPose.Cx + 8.0 * spawnPose.Scale;
                    originY = spawnPose.GroundY - spawnPose.WalkBob - 14.0 * spawnPose.Scale;
                }
                else if (i == 2)
                {
                    originX = pos.BassX + 10.0;
                    originY = 30.0;
                }
                else
                {
                    originX = pos.KeysX + 14.0;
                    originY = 28.0;
                }

                var noteX = Math.Clamp(originX + Math.Sin(progress * 5.0 + i * 2.1) * 5.0 + progress * 8.0, 6.0, 344.0);
                var noteY = Math.Clamp(originY - progress * 21.0, 4.0, 54.0);
                var baseBrush = i % 2 == 0 ? dimBrush : mutedBrush;
                var noteBrush = WithAlpha(baseBrush, alpha);
                DrawMusicalNote(context, new Point(noteX, noteY), i < 2 ? 1.75 : 1.5, i % 2 == 1, Math.Sin(progress * 3.0 + i) * 0.12, noteBrush);
            }
        }
    }

    private static void DrawRobotEyes(
        DrawingContext context,
        double cx,
        double eyeY,
        double scale,
        bool isRockFace,
        bool isClosed,
        double lookOffsetX,
        IBrush bgBrush)
    {
        var eyePen = new Pen(bgBrush, 1.85 * scale, lineCap: PenLineCap.Round) { LineJoin = PenLineJoin.Round };
        if (isRockFace)
        {
            context.DrawLine(eyePen, new Point(cx - 6.8 * scale, eyeY - 1.7 * scale), new Point(cx - 3.3 * scale, eyeY));
            context.DrawLine(eyePen, new Point(cx - 6.8 * scale, eyeY + 1.7 * scale), new Point(cx - 3.3 * scale, eyeY));
            context.DrawLine(eyePen, new Point(cx + 6.8 * scale, eyeY - 1.7 * scale), new Point(cx + 3.3 * scale, eyeY));
            context.DrawLine(eyePen, new Point(cx + 6.8 * scale, eyeY + 1.7 * scale), new Point(cx + 3.3 * scale, eyeY));
        }
        else if (isClosed)
        {
            context.DrawLine(eyePen, new Point(cx - 6.6 * scale + lookOffsetX, eyeY), new Point(cx - 2.7 * scale + lookOffsetX, eyeY));
            context.DrawLine(eyePen, new Point(cx + 2.7 * scale + lookOffsetX, eyeY), new Point(cx + 6.6 * scale + lookOffsetX, eyeY));
        }
        else
        {
            context.DrawEllipse(bgBrush, null, new Point(cx - 4.9 * scale + lookOffsetX, eyeY), 1.9 * scale, 2.4 * scale);
            context.DrawEllipse(bgBrush, null, new Point(cx + 4.9 * scale + lookOffsetX, eyeY), 1.9 * scale, 2.4 * scale);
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
