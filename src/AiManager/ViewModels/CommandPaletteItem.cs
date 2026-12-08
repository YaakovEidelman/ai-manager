namespace AiManager.ViewModels;

public sealed record CommandPaletteItem(
    string Title,
    string Shortcut,
    string Keywords,
    Action Execute);
