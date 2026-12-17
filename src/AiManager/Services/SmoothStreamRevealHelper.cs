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
}
