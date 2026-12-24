using AiManager.Models;

namespace AiManager.Services;

public sealed record UsageApplyResult(
    string? UpdatedModel,
    bool ContextWindowChanged,
    bool CostChanged,
    bool CacheStatsChanged);

public sealed class UsageAndCacheTracker
{
    private readonly Dictionary<string, int> _knownModelContextWindows = new(StringComparer.OrdinalIgnoreCase);
    private bool _hasExactContextWindow;

    public int ContextUsedTokens { get; private set; }
    public int ContextWindowTokens { get; private set; } = 200_000;
    public int LastInputTokens { get; private set; }
    public int LastCacheCreationTokens { get; private set; }
    public int LastCacheReadTokens { get; private set; }
    public double TotalCostUsd { get; private set; }
    public DateTimeOffset? LastCacheActivityUtc { get; private set; }
    public TimeSpan CacheTtl { get; private set; } = PromptCacheHelper.DefaultTtl;

    public static bool IsSyntheticModel(string? model) =>
        string.Equals(model?.Trim(), "<synthetic>", StringComparison.OrdinalIgnoreCase);

    public void Reset(string? modelName)
    {
        _hasExactContextWindow = false;
        _knownModelContextWindows.Clear();
        ContextUsedTokens = 0;
        LastInputTokens = 0;
        LastCacheCreationTokens = 0;
        LastCacheReadTokens = 0;
        LastCacheActivityUtc = null;
        CacheTtl = PromptCacheHelper.DefaultTtl;
        TotalCostUsd = 0;
        ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(modelName);
    }

    public void ResetForClear()
    {
        _hasExactContextWindow = false;
        ContextUsedTokens = 0;
        LastInputTokens = 0;
        LastCacheCreationTokens = 0;
        LastCacheReadTokens = 0;
        LastCacheActivityUtc = null;
        CacheTtl = PromptCacheHelper.DefaultTtl;
        TotalCostUsd = 0;
    }

    public bool TryResolveKnownContextWindow(string? model, Func<string?, string> formatShortModel, out int window)
    {
        window = 0;
        if (string.IsNullOrWhiteSpace(model) || _knownModelContextWindows.Count == 0)
        {
            return false;
        }

        if (_knownModelContextWindows.TryGetValue(model.Trim(), out window) && window > 0)
        {
            return true;
        }

        var targetShort = formatShortModel(model);
        foreach (var kv in _knownModelContextWindows)
        {
            if (kv.Value > 0 && string.Equals(formatShortModel(kv.Key), targetShort, StringComparison.OrdinalIgnoreCase))
            {
                window = kv.Value;
                return true;
            }
        }

        window = 0;
        return false;
    }

    public int ApplyModelContextWindow(string? model, Func<string?, string> formatShortModel)
    {
        if (TryResolveKnownContextWindow(model, formatShortModel, out var knownWindow))
        {
            _hasExactContextWindow = true;
            ContextWindowTokens = knownWindow;
        }
        else if (!_hasExactContextWindow)
        {
            ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(model);
        }

        return ContextWindowTokens;
    }

    public int OnManualModelChanged(string? model)
    {
        _hasExactContextWindow = false;
        ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(model);
        return ContextWindowTokens;
    }

    public void ApplyCompactBoundary(CompactBoundaryEvent compactEv)
    {
        LastInputTokens = 0;
        LastCacheCreationTokens = 0;
        LastCacheReadTokens = 0;
        LastCacheActivityUtc = null;
        CacheTtl = PromptCacheHelper.DefaultTtl;
        if (compactEv.PostTokens is > 0)
        {
            ContextUsedTokens = compactEv.PostTokens.Value;
        }
    }

    public UsageApplyResult ApplyUsageUpdate(
        UsageUpdateEvent u,
        string? currentModel,
        Func<string?, string> formatShortModel,
        Func<DateTimeOffset> utcNow)
    {
        if (u.IsSidechain && string.IsNullOrWhiteSpace(u.ParentToolUseId))
        {
            return new UsageApplyResult(null, false, false, false);
        }

        if (u.ModelContextWindows is not null)
        {
            foreach (var kv in u.ModelContextWindows)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !IsSyntheticModel(kv.Key) && kv.Value > 0)
                {
                    _knownModelContextWindows[kv.Key.Trim()] = kv.Value;
                }
            }
        }

        string? updatedModel = null;
        var prevWindow = ContextWindowTokens;
        var effectiveModel = currentModel;

        if (!string.IsNullOrWhiteSpace(u.Model) && !IsSyntheticModel(u.Model))
        {
            updatedModel = u.Model;
            effectiveModel = u.Model;
            if (u.ContextWindow is > 0 && (u.ModelContextWindows is null || u.ModelContextWindows.Count <= 1))
            {
                _knownModelContextWindows[u.Model.Trim()] = u.ContextWindow.Value;
            }

            if (TryResolveKnownContextWindow(u.Model, formatShortModel, out var knownWindow))
            {
                _hasExactContextWindow = true;
                ContextWindowTokens = knownWindow;
            }
            else if (!_hasExactContextWindow && !u.ContextWindow.HasValue)
            {
                ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(u.Model);
            }
        }

        if (TryResolveKnownContextWindow(effectiveModel, formatShortModel, out var exactForActive))
        {
            _hasExactContextWindow = true;
            ContextWindowTokens = exactForActive;
        }
        else if (u.ContextWindow is > 0 &&
                 (u.ModelContextWindows is null || u.ModelContextWindows.Count <= 1 || string.IsNullOrWhiteSpace(effectiveModel)))
        {
            _hasExactContextWindow = true;
            ContextWindowTokens = u.ContextWindow.Value;
        }

        var costChanged = false;
        if (u.TotalCostUsd.HasValue)
        {
            TotalCostUsd = u.TotalCostUsd.Value;
            costChanged = true;
        }

        var cacheStatsChanged = false;
        var totalIn = (u.InputTokens ?? 0) + (u.CacheCreationTokens ?? 0) + (u.CacheReadTokens ?? 0);
        if (totalIn > 0)
        {
            LastInputTokens = u.InputTokens ?? 0;
            LastCacheCreationTokens = u.CacheCreationTokens ?? 0;
            LastCacheReadTokens = u.CacheReadTokens ?? 0;
            CacheTtl = PromptCacheHelper.ResolveTtl(CacheTtl, u.Ephemeral5mCacheTokens, u.Ephemeral1hCacheTokens);
            LastCacheActivityUtc = u.Timestamp ?? utcNow();
            ContextUsedTokens = totalIn + (u.OutputTokens ?? 0);
            cacheStatsChanged = true;
        }

        return new UsageApplyResult(updatedModel, ContextWindowTokens != prevWindow, costChanged, cacheStatsChanged);
    }
}
