using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.Models;

public sealed partial class ShortcutItem : ObservableObject
{
    public required string Category { get; init; }
    public required string ActionName { get; init; }
    public required string Description { get; init; }
    public required string Keys { get; init; }
    public AppAction? Action { get; init; }
    public string? ConfigKey { get; init; }
    public string DefaultKeys { get; init; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ButtonLabel))]
    private bool _isCapturing;

    public bool HasKeys => !string.IsNullOrWhiteSpace(Keys);
    public string DisplayKeys => HasKeys ? Keys : "unassigned";
    public bool HasConfigKey => !string.IsNullOrWhiteSpace(ConfigKey);
    public string ConfigKeyLabel => HasConfigKey ? ConfigKey! : "built-in";
    public bool IsCustomized => HasConfigKey && !string.Equals(Keys, DefaultKeys, StringComparison.OrdinalIgnoreCase);
    public string ButtonLabel => IsCapturing ? "press keys..." : DisplayKeys;
}

public sealed class ShortcutGroup
{
    public required string Category { get; init; }
    public required IReadOnlyList<ShortcutItem> Items { get; init; }
}
