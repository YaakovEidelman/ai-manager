using AiManager.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.Models;

public sealed partial class ChatSearchResultItem : ObservableObject
{
    public required string Id { get; init; }
    public required string ChatTitle { get; init; }
    public string? SubagentName { get; init; }
    public string? WorkingDirectory { get; init; }
    public string FolderShortName { get; init; } = string.Empty;
    public required string SourceLabel { get; init; }
    public bool IsAccentBadge { get; init; }
    public bool IsMarkdownContent { get; init; }
    public required string Snippet { get; init; }
    public required string FullText { get; init; }
    public DateTimeOffset? Timestamp { get; init; }
    public AgentViewModel? Agent { get; init; }
    public SubagentViewModel? Subagent { get; init; }
    public ConversationItem? TargetItem { get; init; }
    public DiscoveredSession? HistorySession { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    public bool IsHistoryResult => Agent is null && HistorySession is not null;
    public string JumpActionLabel => IsHistoryResult ? "Open session" : "Jump to chat";
    public string HeaderTitle => string.IsNullOrWhiteSpace(SubagentName)
        ? ChatTitle
        : $"{ChatTitle} \u203a {SubagentName}";
    public bool CanRenderMarkdown => IsMarkdownContent && !string.IsNullOrWhiteSpace(FullText);
    public bool HasWorkingDirectory => !string.IsNullOrWhiteSpace(WorkingDirectory);

    public string MetaLine
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(FolderShortName))
            {
                parts.Add(FolderShortName);
            }

            parts.Add(SourceLabel);
            if (Timestamp.HasValue)
            {
                parts.Add(FormatTimestamp(Timestamp.Value));
            }

            return string.Join(" \u00b7 ", parts);
        }
    }

    private static string FormatTimestamp(DateTimeOffset utcTime)
    {
        var local = utcTime.ToLocalTime();
        var now = DateTimeOffset.Now;
        if (local.Date == now.Date)
        {
            return local.ToString("HH:mm");
        }

        if (local.Year == now.Year)
        {
            return local.ToString("MMM d HH:mm");
        }

        return local.ToString("yyyy-MM-dd");
    }
}
