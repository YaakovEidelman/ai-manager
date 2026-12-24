namespace AiManager.Models;

public sealed class AppConfig
{
    public string? Terminal { get; set; }
    public string? ClaudePath { get; set; }
    public string? LastFolder { get; set; }
    public bool? DisableHooks { get; set; }
    public bool? EnableChrome { get; set; }
    public bool? AutoRemoteControl { get; set; }
    public string? PermissionMode { get; set; }
    public Dictionary<string, string>? Environment { get; set; }
    public Dictionary<string, string>? BedrockEnvironment { get; set; }
    public Dictionary<string, string>? Keybindings { get; set; }
    public List<string>? Groups { get; set; }
    public bool? IsSidebarOpen { get; set; }
    public double? UiScale { get; set; }
    public string? LastSelectedAgentId { get; set; }
    public string? LastSelectedSubagentId { get; set; }
    public bool? AutoApprovePermissions { get; set; }
    public int? AutoApprovePermissionDelaySeconds { get; set; }
    public string? VoiceMode { get; set; }
    public string? WhisperModel { get; set; }
    public bool? NotifyOnAgentDone { get; set; }
    public bool? NotifyOnAgentNeedsYou { get; set; }
    public bool? NotifySoundEnabled { get; set; }
    public bool? NotifyOnlyWhenUnfocused { get; set; }
}
