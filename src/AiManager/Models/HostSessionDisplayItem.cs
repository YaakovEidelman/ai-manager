namespace AiManager.Models;

public sealed class HostSessionDisplayItem
{
    public string AgentId { get; init; } = string.Empty;
    public string AgentName { get; init; } = string.Empty;
    public string WorkingDirectory { get; init; } = string.Empty;
    public string? ClaudeSessionId { get; init; }
    public bool IsRunning { get; init; }
    public string StatusText { get; init; } = string.Empty;
    public string BufferedLinesText { get; init; } = string.Empty;
    public string LastActivityText { get; init; } = string.Empty;
}
