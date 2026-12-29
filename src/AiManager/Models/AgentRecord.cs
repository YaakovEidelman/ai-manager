namespace AiManager.Models;

public sealed class AgentRecord
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string WorkingDirectory { get; set; } = string.Empty;
    public string? SessionId { get; set; }
    public AgentStatus Status { get; set; } = AgentStatus.Done;
    public string? ParentAgentId { get; set; }
    public string? ParentToolUseId { get; set; }
    public string? WorktreePath { get; set; }
    public string? PermissionMode { get; set; }
    public string? Model { get; set; }
    public string? EffortLevel { get; set; }
    public string? GroupName { get; set; }
    public string? Notes { get; set; }
    public string? DraftInput { get; set; }
    public Dictionary<string, string>? Environment { get; set; }
    public bool IsViewed { get; set; } = true;
    public bool IsFork { get; set; }
    public bool IsSubagentsExpanded { get; set; }
    public bool ShowCompletedSubagents { get; set; }
    public List<string>? ExpandedSubagentIds { get; set; }
    public List<string>? DismissedSubagentIds { get; set; }
    public List<string>? AdditionalDirectories { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAtUtc { get; set; } = DateTimeOffset.UtcNow;
    public DateTimeOffset? LastViewedAtUtc { get; set; }
}
