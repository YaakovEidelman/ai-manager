namespace AiManager.Models;

public readonly record struct UserMessageNavTarget(int? MessageIndex, bool ScrollToBottom);

public sealed class ConversationScrollState
{
    public const double BottomSnapTolerance = 40.0;
    public const double KeyboardScrollLineStep = 44.0;
    public const double KeyboardScrollMaxLead = 176.0;

    public bool HasSavedPosition { get; private set; }
    public double OffsetY { get; private set; }
    public bool IsPinnedToBottom { get; private set; } = true;
    public double BottomSpacerHeight { get; private set; }
    public int? NavMessageIndex { get; set; }
    public int? SavedWindowStartIndex { get; set; }

    public void Capture(double offsetY, double maxScrollY, double bottomSpacerHeight)
    {
        var clampedOffset = Math.Max(0, offsetY);
        var clampedMax = Math.Max(0, maxScrollY);
        var clampedSpacer = Math.Max(0, bottomSpacerHeight);

        HasSavedPosition = true;
        OffsetY = clampedOffset;
        BottomSpacerHeight = clampedSpacer;
        IsPinnedToBottom = clampedSpacer <= 0.5 &&
                           (clampedMax <= 0.5 || clampedOffset >= clampedMax - BottomSnapTolerance);
    }

    public void PinToBottom()
    {
        HasSavedPosition = true;
        IsPinnedToBottom = true;
        BottomSpacerHeight = 0;
        NavMessageIndex = null;
        SavedWindowStartIndex = null;
    }

    public void UnpinAt(double offsetY, double bottomSpacerHeight)
    {
        HasSavedPosition = true;
        OffsetY = Math.Max(0, offsetY);
        BottomSpacerHeight = Math.Max(0, bottomSpacerHeight);
        IsPinnedToBottom = false;
        NavMessageIndex = null;
    }

    public bool ApplyScrollDelta(
        double offsetDeltaY,
        double extentDeltaY,
        double offsetY,
        double maxScrollY,
        double bottomSpacerHeight,
        double viewportDeltaY = 0)
    {
        var clampedOffset = Math.Max(0, offsetY);
        var clampedMax = Math.Max(0, maxScrollY);
        var clampedSpacer = Math.Max(0, bottomSpacerHeight);

        if (offsetDeltaY < -0.5)
        {
            var maxScrollShrank = extentDeltaY < -0.5 || viewportDeltaY > 0.5;
            var clampedByShrink = maxScrollShrank &&
                                 clampedSpacer <= 0.5 &&
                                 clampedOffset >= clampedMax - BottomSnapTolerance;
            if (clampedByShrink && IsPinnedToBottom)
            {
                HasSavedPosition = true;
                OffsetY = clampedOffset;
                BottomSpacerHeight = 0;
                return false;
            }

            UnpinAt(clampedOffset, clampedSpacer);
            return false;
        }

        if (offsetDeltaY > 0.5)
        {
            NavMessageIndex = null;
            if (IsPinnedToBottom && clampedSpacer <= 0.5)
            {
                HasSavedPosition = true;
                OffsetY = clampedOffset;
                BottomSpacerHeight = 0;
                return clampedMax > clampedOffset + 0.5;
            }

            Capture(clampedOffset, clampedMax, clampedSpacer);
            return false;
        }

        if (IsPinnedToBottom && clampedSpacer <= 0.5)
        {
            return clampedMax > clampedOffset + 0.5;
        }

        if (!IsPinnedToBottom)
        {
            BottomSpacerHeight = clampedSpacer;
        }

        return false;
    }

    public void CaptureForSlotDeactivation(double offsetY, double maxScrollY, double bottomSpacerHeight)
    {
        if (IsPinnedToBottom)
        {
            HasSavedPosition = true;
            IsPinnedToBottom = true;
            BottomSpacerHeight = 0;
            return;
        }

        HasSavedPosition = true;
        OffsetY = Math.Max(0, offsetY);
        BottomSpacerHeight = Math.Max(0, bottomSpacerHeight);
        IsPinnedToBottom = false;
    }

    public void Reset()
    {
        HasSavedPosition = false;
        OffsetY = 0;
        IsPinnedToBottom = true;
        BottomSpacerHeight = 0;
        NavMessageIndex = null;
        SavedWindowStartIndex = null;
    }

    public double ResolveRestoreOffset(double maxScrollY)
    {
        var clampedMax = Math.Max(0, maxScrollY);
        if (!HasSavedPosition || IsPinnedToBottom)
        {
            return clampedMax;
        }

        return Math.Clamp(OffsetY, 0, clampedMax);
    }

    public static double ComputeNextSmoothScrollY(double currentY, double targetY, double dtSeconds = 1.0 / 60.0)
    {
        var delta = targetY - currentY;
        if (delta <= 0.5)
        {
            return targetY;
        }

        var clampedDt = Math.Clamp(dtSeconds, 0.004, 0.05);
        var factor = 1.0 - Math.Exp(-clampedDt * 14.0);
        var minStep = Math.Max(0.75, clampedDt * 120.0);
        var step = Math.Max(minStep, delta * factor);
        return Math.Min(targetY, currentY + step);
    }

    public static double ComputeNextKeyboardScrollTargetY(
        double currentY,
        double existingTargetY,
        bool isKeyboardScrollActive,
        int existingDirection,
        int direction,
        double maxScrollY,
        double step = KeyboardScrollLineStep,
        double maxLead = KeyboardScrollMaxLead)
    {
        var clampedMax = Math.Max(0.0, maxScrollY);
        var dir = direction >= 0 ? 1 : -1;
        var baseY = isKeyboardScrollActive && existingDirection == dir ? existingTargetY : currentY;
        var proposed = baseY + (dir * step);
        var leadClamped = Math.Clamp(proposed, currentY - maxLead, currentY + maxLead);
        return Math.Clamp(leadClamped, 0.0, clampedMax);
    }

    public static double ComputeNextKeyboardScrollY(double currentY, double targetY, double dtSeconds = 1.0 / 60.0)
    {
        var delta = targetY - currentY;
        if (Math.Abs(delta) <= 0.5)
        {
            return targetY;
        }

        var clampedDt = Math.Clamp(dtSeconds, 0.004, 0.05);
        var factor = 1.0 - Math.Exp(-clampedDt * 22.0);
        var minStep = Math.Max(1.0, clampedDt * 180.0);
        var magnitude = Math.Max(minStep, Math.Abs(delta) * factor);
        if (magnitude >= Math.Abs(delta))
        {
            return targetY;
        }

        return currentY + (Math.Sign(delta) * magnitude);
    }

    public static UserMessageNavTarget ResolveUserMessageNavigation(
        int messageCount,
        int direction,
        int? currentNavIndex,
        IReadOnlyList<double> messageTargetYs,
        double scrollOffsetY,
        double bottomScrollY,
        double spacerHeight,
        double snapTolerance = 24.0)
    {
        if (messageCount <= 0)
        {
            return direction > 0 ? new(null, true) : new(null, false);
        }

        if (currentNavIndex is int idx && idx >= 0 && idx < messageCount)
        {
            if (direction < 0)
            {
                return new(Math.Max(0, idx - 1), false);
            }

            return idx < messageCount - 1
                ? new(idx + 1, false)
                : new(null, true);
        }

        var atBottom = spacerHeight <= 0.5 && scrollOffsetY >= bottomScrollY - snapTolerance;
        if (direction < 0)
        {
            if (atBottom)
            {
                var last = messageCount - 1;
                if (messageTargetYs.Count == messageCount &&
                    Math.Abs(messageTargetYs[last] - scrollOffsetY) <= snapTolerance &&
                    last > 0)
                {
                    return new(last - 1, false);
                }

                return new(last, false);
            }

            if (messageTargetYs.Count == messageCount)
            {
                for (var i = messageCount - 1; i >= 0; i--)
                {
                    if (messageTargetYs[i] < scrollOffsetY - snapTolerance)
                    {
                        return new(i, false);
                    }
                }
            }

            return new(0, false);
        }

        if (atBottom)
        {
            return new(null, true);
        }

        if (messageTargetYs.Count == messageCount)
        {
            for (var i = 0; i < messageCount; i++)
            {
                if (messageTargetYs[i] > scrollOffsetY + snapTolerance)
                {
                    return new(i, false);
                }
            }
        }

        return new(null, true);
    }
}
