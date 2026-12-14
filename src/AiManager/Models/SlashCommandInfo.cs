namespace AiManager.Models;

public sealed record SlashCommandInfo(string Name, string Description, string ArgumentHint, string Source = "")
{
    public bool HasSource => !string.IsNullOrWhiteSpace(Source);
    public string DisplayName => $"/{Name}";
}
