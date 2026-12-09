using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.Models;

public sealed partial class PromptSourceItem : ObservableObject
{
    public required int Order { get; init; }
    public required string Title { get; init; }
    public required string Scope { get; init; }
    public required string LoadBehavior { get; init; }
    public string? FilePath { get; init; }
    public required string DisplayPath { get; init; }
    public required string Content { get; init; }
    public required int LineCount { get; init; }
    public required int EstimatedTokens { get; init; }
    public int IndentDepth { get; init; }
    public bool IsAccentScope { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    public bool HasFilePath => !string.IsNullOrWhiteSpace(FilePath);
    public string OrderLabel => $"{Order:D2}";
    public string MetaSummary => $"{Scope} · {LoadBehavior} · {LineCount} lines · ~{FormatTokens(EstimatedTokens)}";
    public string DetailHeader => $"{Title}  ({Scope} · {LoadBehavior} · {LineCount} lines · ~{FormatTokens(EstimatedTokens)})";
    public Thickness IndentMargin => new(IndentDepth * 14, 0, 0, 0);

    private static string FormatTokens(int tokens)
    {
        return tokens >= 1000 ? $"{tokens / 1000.0:0.0}k tok" : $"{tokens} tok";
    }
}
