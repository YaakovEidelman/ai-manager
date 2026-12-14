namespace AiManager.Models;

public enum PermissionScopeTarget
{
    ProjectLocal,
    ProjectShared,
    Global
}

public enum PermissionRuleKind
{
    Allow,
    Ask,
    Deny
}

public sealed class BlockedPermissionRecord
{
    public required string Id { get; init; }
    public required string ToolName { get; init; }
    public string Target { get; init; } = string.Empty;
    public string Reason { get; init; } = string.Empty;
    public required string ExactRule { get; init; }
    public string? BroadRule { get; init; }
    public DateTimeOffset Timestamp { get; set; } = DateTimeOffset.UtcNow;

    public bool HasTarget => !string.IsNullOrWhiteSpace(Target);
    public bool HasReason => !string.IsNullOrWhiteSpace(Reason);
    public bool HasBroadRule => !string.IsNullOrWhiteSpace(BroadRule) && !string.Equals(BroadRule, ExactRule, StringComparison.Ordinal);
    public string SummaryLine => HasTarget ? $"{ToolName}: {Target}" : ToolName;
}

public sealed class PermissionRuleEntry
{
    public required string Rule { get; init; }
    public required PermissionRuleKind Kind { get; init; }
    public required PermissionScopeTarget Scope { get; init; }
    public required string FilePath { get; init; }
    public bool HasConflict { get; set; }

    public string KindLabel => Kind switch
    {
        PermissionRuleKind.Allow => "allow",
        PermissionRuleKind.Ask => "ask",
        _ => "deny"
    };

    public string ScopeLabel => Scope switch
    {
        PermissionScopeTarget.ProjectLocal => "project local",
        PermissionScopeTarget.ProjectShared => "project shared",
        _ => "global"
    };

    public bool IsDeny => Kind == PermissionRuleKind.Deny;
    public bool IsAllow => Kind == PermissionRuleKind.Allow;
}

public sealed class PermissionConflictItem
{
    public required PermissionRuleEntry AllowRule { get; init; }
    public required PermissionRuleEntry DenyRule { get; init; }
    public required string Summary { get; init; }
    public string Detail => $"deny ({DenyRule.ScopeLabel}) overrides allow ({AllowRule.ScopeLabel})";
}

public sealed class BlockedPermissionItemViewModel
{
    public required BlockedPermissionRecord Record { get; init; }
    public bool IsAlreadyAllowed { get; init; }
    public PermissionRuleEntry? ConflictingDenyRule { get; init; }

    public string ExactRule => Record.ExactRule;
    public string? BroadRule => Record.BroadRule;
    public bool HasBroadRule => Record.HasBroadRule;
    public bool HasConflictingDeny => ConflictingDenyRule is not null;
    public bool CanAddAllow => !IsAlreadyAllowed && !HasConflictingDeny;
    public string SummaryLine => Record.SummaryLine;
    public string Reason => Record.Reason;
    public bool HasReason => Record.HasReason;

    public string StatusText => HasConflictingDeny
        ? $"blocked by deny ({ConflictingDenyRule!.ScopeLabel})"
        : IsAlreadyAllowed
            ? "allowed in settings"
            : "blocked";
}
