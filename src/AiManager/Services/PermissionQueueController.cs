using System.Collections.ObjectModel;
using AiManager.Models;

namespace AiManager.Services;

public sealed class PermissionQueueController
{
    private readonly List<PermissionPromptItem> _pending = [];

    public ObservableCollection<BlockedPermissionRecord> Blocked { get; } = [];
    public IReadOnlyList<PermissionPromptItem> Pending => _pending;

    public bool HasAnyUnresolved() => _pending.Any(p => !p.IsResolved);

    public PermissionPromptItem? FirstUnresolved() => _pending.FirstOrDefault(p => !p.IsResolved);

    public bool ContainsRequest(string? requestId) =>
        !string.IsNullOrWhiteSpace(requestId) &&
        _pending.Any(p => string.Equals(p.RequestId, requestId, StringComparison.Ordinal));

    public bool TryAddPending(PermissionPromptItem prompt)
    {
        if (ContainsRequest(prompt.RequestId))
        {
            return false;
        }

        _pending.Add(prompt);
        return true;
    }

    public bool RemovePending(PermissionPromptItem prompt) => _pending.Remove(prompt);

    public IReadOnlyList<PermissionPromptItem> ResolveByRequestId(string requestId, string resolutionText = "resolved")
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return [];
        }

        var matched = new List<PermissionPromptItem>();
        foreach (var prompt in _pending.Where(p => string.Equals(p.RequestId, requestId, StringComparison.Ordinal)).ToList())
        {
            prompt.CancelAutoApprove();
            if (!prompt.IsResolved)
            {
                prompt.IsResolved = true;
                prompt.ResolutionText = resolutionText;
                matched.Add(prompt);
            }

            _pending.Remove(prompt);
        }

        return matched;
    }

    public IReadOnlyList<PermissionPromptItem> ResolveByToolUseId(string toolUseId, string resolutionText = "resolved")
    {
        if (string.IsNullOrWhiteSpace(toolUseId))
        {
            return [];
        }

        var matched = new List<PermissionPromptItem>();
        foreach (var prompt in _pending.Where(p => string.Equals(p.ToolUseId, toolUseId, StringComparison.Ordinal)).ToList())
        {
            prompt.CancelAutoApprove();
            if (!prompt.IsResolved)
            {
                prompt.IsResolved = true;
                prompt.ResolutionText = resolutionText;
                matched.Add(prompt);
            }

            _pending.Remove(prompt);
        }

        return matched;
    }

    public int PruneResolved() => _pending.RemoveAll(p => p.IsResolved);

    public IReadOnlyList<PermissionPromptItem> ClearForSubagent(string subagentKey)
    {
        if (string.IsNullOrWhiteSpace(subagentKey))
        {
            return [];
        }

        var matched = new List<PermissionPromptItem>();
        foreach (var prompt in _pending.ToList())
        {
            if (string.Equals(prompt.ParentToolUseId, subagentKey, StringComparison.Ordinal))
            {
                prompt.CancelAutoApprove();
                _pending.Remove(prompt);
                matched.Add(prompt);
            }
        }

        return matched;
    }

    public void CancelAllAutoApprove()
    {
        foreach (var prompt in _pending)
        {
            prompt.CancelAutoApprove();
        }
    }

    public void PruneParentTurnAndCancelAutoApprove(Func<PermissionPromptItem, bool>? shouldKeep = null)
    {
        foreach (var prompt in _pending.ToList())
        {
            var keep = shouldKeep is not null
                ? shouldKeep(prompt)
                : (!prompt.IsResolved && !string.IsNullOrWhiteSpace(prompt.ParentToolUseId));
            if (!keep)
            {
                prompt.CancelAutoApprove();
                _pending.Remove(prompt);
            }
        }
    }

    public void ClearAllPending()
    {
        CancelAllAutoApprove();
        _pending.Clear();
    }

    public bool HasUnresolvedForSubagent(string? toolUseId, string? taskId) =>
        _pending.Any(p =>
            !p.IsResolved &&
            !string.IsNullOrWhiteSpace(p.ParentToolUseId) &&
            (string.Equals(p.ParentToolUseId, toolUseId, StringComparison.Ordinal) ||
             (!string.IsNullOrWhiteSpace(taskId) && string.Equals(p.ParentToolUseId, taskId, StringComparison.Ordinal))));

    public bool RecordBlocked(
        string toolName,
        string? target,
        string? reason,
        string? toolUseId,
        DateTimeOffset timestamp)
    {
        var cleanTool = string.IsNullOrWhiteSpace(toolName) ? "Unknown" : toolName.Trim();
        var cleanTarget = (target ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        var cleanReason = (reason ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        var (exactRule, broadRule) = ClaudePermissionsService.BuildSuggestedRules(cleanTool, cleanTarget);

        foreach (var existing in Blocked)
        {
            if (string.Equals(existing.ExactRule, exactRule, StringComparison.OrdinalIgnoreCase))
            {
                existing.Timestamp = timestamp;
                return false;
            }
        }

        Blocked.Add(new BlockedPermissionRecord
        {
            Id = !string.IsNullOrWhiteSpace(toolUseId) ? toolUseId : Guid.NewGuid().ToString("N")[..10],
            ToolName = cleanTool,
            Target = cleanTarget,
            Reason = cleanReason,
            ExactRule = exactRule,
            BroadRule = broadRule,
            Timestamp = timestamp
        });
        return true;
    }

    public void ClearBlocked() => Blocked.Clear();
}
