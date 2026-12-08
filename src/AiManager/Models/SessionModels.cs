namespace AiManager.Models;

public sealed class SessionMetadata
{
    public string SessionId { get; set; } = string.Empty;
    public string? Name { get; set; }
    public string? Description { get; set; }
    public bool IsArchived { get; set; }
    public DateTimeOffset? ArchivedAtUtc { get; set; }
    public string? OriginalProjectFolderName { get; set; }
    public string? BridgeSessionId { get; set; }
}

public sealed class SessionCacheEntry
{
    public string FilePath { get; set; } = string.Empty;
    public long FileSizeBytes { get; set; }
    public long LastWriteTimeUtcTicks { get; set; }
    public string SessionId { get; set; } = string.Empty;
    public string ProjectFolderName { get; set; } = string.Empty;
    public string? WorkingDirectory { get; set; }
    public string? GitBranch { get; set; }
    public string? FirstPrompt { get; set; }
    public string? LastPrompt { get; set; }
    public string? CustomTitle { get; set; }
    public string? BridgeSessionId { get; set; }
    public DateTimeOffset CreatedAtUtc { get; set; }
    public DateTimeOffset ModifiedAtUtc { get; set; }
}

public sealed class DiscoveredSession
{
    public string SessionId { get; init; } = string.Empty;
    public string FilePath { get; init; } = string.Empty;
    public string ProjectFolderName { get; init; } = string.Empty;
    public string? WorkingDirectory { get; init; }
    public string? GitBranch { get; init; }
    public long FileSizeBytes { get; init; }
    public DateTimeOffset CreatedAtUtc { get; init; }
    public DateTimeOffset ModifiedAtUtc { get; init; }
    public string? FirstPrompt { get; init; }
    public string? LastPrompt { get; init; }
    public string? CustomTitle { get; init; }
    public string? BridgeSessionId { get; init; }
    public string? UserName { get; set; }
    public string? UserDescription { get; set; }
    public bool IsArchived { get; set; }
    public DateTimeOffset? ArchivedAtUtc { get; set; }
}

public sealed record DeleteSessionResult(bool DeletedLocally, string? RemoteBridgeSessionId);
