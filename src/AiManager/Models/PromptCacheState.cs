namespace AiManager.Models;

public static class PromptCacheHelper
{
    public static readonly TimeSpan DefaultTtl = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ExtendedTtl = TimeSpan.FromHours(1);

    public static TimeSpan ResolveTtl(TimeSpan currentTtl, int? ephemeral5mTokens, int? ephemeral1hTokens)
    {
        var tokens1h = ephemeral1hTokens ?? 0;
        var tokens5m = ephemeral5mTokens ?? 0;
        if (tokens1h > 0 && tokens1h >= tokens5m)
        {
            return ExtendedTtl;
        }

        if (tokens5m > 0)
        {
            return DefaultTtl;
        }

        return currentTtl > TimeSpan.Zero ? currentTtl : DefaultTtl;
    }

    public static bool IsExpired(bool hasStats, DateTimeOffset? lastActivityUtc, TimeSpan ttl, DateTimeOffset nowUtc)
    {
        if (!hasStats || lastActivityUtc is not DateTimeOffset ts)
        {
            return false;
        }

        var effectiveTtl = ttl > TimeSpan.Zero ? ttl : DefaultTtl;
        return (nowUtc - ts) >= effectiveTtl;
    }

    public static TimeSpan GetRemaining(DateTimeOffset? lastActivityUtc, TimeSpan ttl, DateTimeOffset nowUtc)
    {
        if (lastActivityUtc is not DateTimeOffset ts)
        {
            return TimeSpan.Zero;
        }

        var effectiveTtl = ttl > TimeSpan.Zero ? ttl : DefaultTtl;
        var remaining = (ts + effectiveTtl) - nowUtc;
        return remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
    }

    public static string FormatDuration(TimeSpan span)
    {
        if (span < TimeSpan.Zero)
        {
            span = TimeSpan.Zero;
        }

        if (span.TotalMinutes < 1)
        {
            return "<1m";
        }

        if (span.TotalHours < 1)
        {
            return $"{(int)Math.Floor(span.TotalMinutes)}m";
        }

        if (span.TotalDays >= 1)
        {
            var days = (int)Math.Floor(span.TotalDays);
            var hours = span.Hours;
            return hours > 0 ? $"{days}d {hours}h" : $"{days}d";
        }

        var totalHours = (int)Math.Floor(span.TotalHours);
        var mins = span.Minutes;
        return mins > 0 ? $"{totalHours}h {mins}m" : $"{totalHours}h";
    }

    public static string FormatTtlWindow(TimeSpan ttl)
    {
        return ttl >= TimeSpan.FromHours(1)
            ? "1h"
            : $"{(int)Math.Max(1, Math.Round(ttl.TotalMinutes))}m";
    }

    public static string FormatCacheStatusText(
        bool hasStats,
        bool isExpired,
        bool isWarning,
        int hitPercent,
        int uncachedTokens,
        Func<int, string> formatTokens)
    {
        if (!hasStats)
        {
            return string.Empty;
        }

        if (isExpired)
        {
            return "cache expired";
        }

        if (isWarning)
        {
            return $"{formatTokens(uncachedTokens)} uncached";
        }

        return $"{hitPercent}% cached";
    }

    public static string FormatCacheTooltip(
        bool hasStats,
        bool isExpired,
        DateTimeOffset? lastActivityUtc,
        TimeSpan ttl,
        DateTimeOffset nowUtc,
        int cacheReadTokens,
        int cacheCreationTokens,
        int inputTokens,
        int totalInputTokens,
        int hitPercent,
        int uncachedTokens)
    {
        if (!hasStats)
        {
            return string.Empty;
        }

        var lines = new List<string>();
        if (lastActivityUtc is DateTimeOffset ts)
        {
            if (isExpired)
            {
                lines.Add($"cache expired ({FormatDuration(nowUtc - ts)} since last turn \u00b7 {FormatTtlWindow(ttl)} window)");
                lines.Add($"next turn will re-cache ~{totalInputTokens:N0} tokens");
            }
            else
            {
                lines.Add($"cache warm (~{FormatDuration(GetRemaining(ts, ttl, nowUtc))} left of {FormatTtlWindow(ttl)} window)");
            }
        }

        lines.Add($"cache read: {cacheReadTokens:N0} ({hitPercent}%)");
        lines.Add($"cache write: {cacheCreationTokens:N0}");
        lines.Add($"uncached input: {inputTokens:N0}");
        lines.Add($"total uncached: {uncachedTokens:N0}");
        return string.Join(Environment.NewLine, lines);
    }
}
