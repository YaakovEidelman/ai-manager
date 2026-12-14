namespace AiManager.Models;

public sealed class ShortcutItem
{
    public required string Category { get; init; }
    public required string ActionName { get; init; }
    public required string Description { get; init; }
    public required string Keys { get; init; }
    public string? ConfigKey { get; init; }
    public bool HasKeys => !string.IsNullOrWhiteSpace(Keys);
    public string DisplayKeys => HasKeys ? Keys : "unassigned";
    public bool HasConfigKey => !string.IsNullOrWhiteSpace(ConfigKey);
    public string ConfigKeyLabel => HasConfigKey ? ConfigKey! : "built-in";
}

public sealed class ShortcutGroup
{
    public required string Category { get; init; }
    public required IReadOnlyList<ShortcutItem> Items { get; init; }
}
