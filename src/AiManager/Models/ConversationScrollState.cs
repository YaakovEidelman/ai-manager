namespace AiManager.Models;

public sealed class ConversationScrollState
{
    public const double BottomSnapTolerance = 40.0;

    public bool HasSavedPosition { get; private set; }
    public double OffsetY { get; private set; }
    public bool IsPinnedToBottom { get; private set; } = true;
    public double BottomSpacerHeight { get; private set; }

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
    }

    public void Reset()
    {
        HasSavedPosition = false;
        OffsetY = 0;
        IsPinnedToBottom = true;
        BottomSpacerHeight = 0;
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
}
