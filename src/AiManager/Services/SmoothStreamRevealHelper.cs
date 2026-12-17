namespace AiManager.Services;

public static class SmoothStreamRevealHelper
{
    public static int ComputeNextRevealLength(string? target, int currentLength)
    {
        if (string.IsNullOrEmpty(target))
        {
            return 0;
        }

        var safeCurrent = Math.Max(0, currentLength);
        if (safeCurrent >= target.Length)
        {
            return target.Length;
        }

        var remaining = target.Length - safeCurrent;
        var step = Math.Max(8, (int)Math.Ceiling(remaining * 0.22));
        var next = Math.Min(target.Length, safeCurrent + step);
        if (next < target.Length && char.IsHighSurrogate(target[next - 1]))
        {
            next++;
        }

        return next;
    }

    public static double ComputeNextRevealHeight(double currentHeight, double targetHeight, double dtSeconds = 1.0 / 60.0)
    {
        var remaining = targetHeight - currentHeight;
        if (remaining <= 0.5)
        {
            return targetHeight;
        }

        var clampedDt = Math.Clamp(dtSeconds, 0.004, 0.05);
        var factor = 1.0 - Math.Exp(-clampedDt * 10.0);
        var minStep = Math.Max(1.2, clampedDt * 180.0);
        var step = Math.Max(minStep, remaining * factor);
        return Math.Min(targetHeight, currentHeight + step);
    }
}
