using System.Text.Json;

namespace AiManager.Host;

public static class HostProtocol
{
    public const int ProtocolVersion = 1;

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}

public sealed class HostRequest
{
    public string RequestId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? ClientId { get; set; }
    public string? AgentId { get; set; }
    public string? Line { get; set; }
    public string? UserMessageText { get; set; }
    public string? ResolvedRequestId { get; set; }
    public HostStartSessionArgs? StartArgs { get; set; }
}

public sealed class HostStartSessionArgs
{
    public string AgentId { get; set; } = string.Empty;
    public string ClaudePath { get; set; } = string.Empty;
    public string WorkingDirectory { get; set; } = string.Empty;
    public string? ResumeSessionId { get; set; }
    public bool DisableHooks { get; set; } = true;
    public bool ForkSession { get; set; }
    public string? PermissionMode { get; set; }
    public Dictionary<string, string>? ExtraEnvironment { get; set; }
    public bool EnableChrome { get; set; } = true;
    public string? Model { get; set; }
    public string? EffortLevel { get; set; }
    public List<string>? AdditionalDirectories { get; set; }
    public List<string>? RawCommandArgs { get; set; }
}

public sealed class HostBufferedStdinEvent
{
    public string Kind { get; set; } = string.Empty;
    public string? UserMessageText { get; set; }
    public string? ResolvedRequestId { get; set; }
    public DateTimeOffset TimestampUtc { get; set; }
}

public sealed class HostSessionSummary
{
    public string AgentId { get; set; } = string.Empty;
    public string? ClaudeSessionId { get; set; }
    public string WorkingDirectory { get; set; } = string.Empty;
    public bool IsRunning { get; set; }
    public int? ExitCode { get; set; }
    public int BufferedLineCount { get; set; }
    public DateTimeOffset LastActivityUtc { get; set; }
}

public sealed class HostAttachPayload
{
    public string AgentId { get; set; } = string.Empty;
    public string? ClaudeSessionId { get; set; }
    public bool IsRunning { get; set; }
    public int? ExitCode { get; set; }
    public string? RecentStderr { get; set; }
    public List<string> BufferedLines { get; set; } = [];
    public List<HostBufferedStdinEvent> BufferedStdinEvents { get; set; } = [];
}

public sealed class HostMessage
{
    public string Kind { get; set; } = string.Empty;
    public string? RequestId { get; set; }
    public bool Ok { get; set; }
    public string? Error { get; set; }
    public string? EventType { get; set; }
    public string? AgentId { get; set; }
    public string? Line { get; set; }
    public int? ExitCode { get; set; }
    public string? Stderr { get; set; }
    public int? HostPid { get; set; }
    public int? ProtocolVersion { get; set; }
    public int? ActiveSessionCount { get; set; }
    public string? SourceClientId { get; set; }
    public List<HostSessionSummary>? Sessions { get; set; }
    public HostAttachPayload? Attach { get; set; }
    public HostBufferedStdinEvent? StdinEvent { get; set; }
}
