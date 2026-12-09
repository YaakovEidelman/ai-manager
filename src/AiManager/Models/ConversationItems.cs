using System.Collections.ObjectModel;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.Models;

public abstract partial class ConversationItem : ObservableObject
{
    public string? ParentToolUseId { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

public sealed class UserMessageItem : ConversationItem
{
    public required string Text { get; init; }
    public bool IsSystemNotice { get; init; }
}

public sealed partial class AssistantMessageItem : ConversationItem
{
    [ObservableProperty]
    private string _markdown = string.Empty;
}

public enum ToolCategory
{
    Read,
    Search,
    Command,
    Edit,
    Subagent,
    Other
}

public sealed partial class ToolCallEntry : ObservableObject
{
    public required string ToolUseId { get; init; }
    public string? ParentToolUseId { get; init; }
    public required string ToolName { get; init; }
    public ToolCategory Category { get; init; }
    public string Target { get; init; } = string.Empty;
    public int AddedLines { get; init; }
    public int RemovedLines { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    private bool _isCompleted;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    private bool _isError;

    [ObservableProperty]
    private string? _resultPreview;

    public string StatusGlyph => IsError ? "×" : IsCompleted ? "✓" : "◐";

    public bool IsCommand => Category == ToolCategory.Command && !string.IsNullOrWhiteSpace(Target);

    public string DisplayLine
    {
        get
        {
            var indent = ParentToolUseId is not null ? "  " : string.Empty;
            if (Category == ToolCategory.Edit && (AddedLines > 0 || RemovedLines > 0))
            {
                return $"{indent}{ToolName} {Target} +{AddedLines} \u2212{RemovedLines}".TrimEnd();
            }

            if (Category == ToolCategory.Subagent)
            {
                return string.IsNullOrWhiteSpace(Target)
                    ? $"{indent}Subagent ({ToolName})"
                    : $"{indent}Subagent ({ToolName}) {Target}";
            }

            return string.IsNullOrWhiteSpace(Target)
                ? $"{indent}{ToolName}"
                : $"{indent}{ToolName} {Target}";
        }
    }
}

public sealed partial class ToolActivityGroupItem : ConversationItem
{
    public ObservableCollection<ToolCallEntry> Entries { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrefixSymbol))]
    [NotifyPropertyChangedFor(nameof(SummaryLine))]
    private bool _isExpanded;

    public string PrefixSymbol => IsExpanded ? "▾" : "▸";

    public string SummaryText
    {
        get
        {
            var source = Entries.Any(e => e.ParentToolUseId is null)
                ? Entries.Where(e => e.ParentToolUseId is null).ToList()
                : Entries.ToList();

            var reads = source.Count(e => e.Category == ToolCategory.Read);
            var searches = source.Count(e => e.Category == ToolCategory.Search);
            var commands = source.Count(e => e.Category == ToolCategory.Command);
            var edits = source.Where(e => e.Category == ToolCategory.Edit).ToList();
            var subagents = source.Count(e => e.Category == ToolCategory.Subagent);
            var others = source.Count(e => e.Category == ToolCategory.Other);

            var parts = new List<string>();
            if (reads > 0)
            {
                parts.Add(reads == 1 ? "read 1 file" : $"read {reads} files");
            }

            if (searches > 0)
            {
                parts.Add(searches == 1 ? "searched 1 time" : $"searched {searches} times");
            }

            if (commands > 0)
            {
                parts.Add(commands == 1 ? "ran 1 command" : $"ran {commands} commands");
            }

            if (edits.Count > 0)
            {
                var distinctTargets = edits
                    .Select(e => e.Target)
                    .Where(t => !string.IsNullOrWhiteSpace(t))
                    .Distinct(StringComparer.Ordinal)
                    .Count();
                var fileCount = distinctTargets > 0 ? distinctTargets : edits.Count;
                var added = edits.Sum(e => e.AddedLines);
                var removed = edits.Sum(e => e.RemovedLines);
                var fileWord = fileCount == 1 ? "file" : "files";
                var diffPart = (added > 0 || removed > 0) ? $" +{added} \u2212{removed}" : string.Empty;
                parts.Add($"edited {fileCount} {fileWord}{diffPart}");
            }

            if (subagents > 0)
            {
                parts.Add(subagents == 1 ? "ran 1 subagent" : $"ran {subagents} subagents");
            }

            if (others > 0)
            {
                parts.Add(others == 1 ? "used 1 tool" : $"used {others} tools");
            }

            return parts.Count > 0 ? string.Join(", ", parts) : "working";
        }
    }

    public string SummaryLine => $"{PrefixSymbol} {SummaryText}";

    public void AddOrUpdateEntry(ToolCallEntry entry)
    {
        var existingIndex = -1;
        for (var i = 0; i < Entries.Count; i++)
        {
            if (Entries[i].ToolUseId == entry.ToolUseId)
            {
                existingIndex = i;
                break;
            }
        }

        if (existingIndex >= 0)
        {
            Entries[existingIndex] = entry;
        }
        else
        {
            Entries.Add(entry);
        }

        OnPropertyChanged(nameof(SummaryText));
        OnPropertyChanged(nameof(SummaryLine));
    }

    public bool MarkCompleted(string toolUseId, bool isError, string? preview)
    {
        foreach (var entry in Entries)
        {
            if (entry.ToolUseId == toolUseId)
            {
                entry.IsCompleted = true;
                entry.IsError = isError;
                entry.ResultPreview = preview;
                return true;
            }
        }

        return false;
    }

    [RelayCommand]
    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }
}

public sealed partial class PermissionPromptItem : ConversationItem
{
    public required string RequestId { get; init; }
    public string? ToolUseId { get; init; }
    public required string ToolName { get; init; }
    public required string PromptText { get; init; }
    public JsonElement RawInput { get; init; }
    public JsonElement? PermissionSuggestions { get; init; }

    [ObservableProperty]
    private bool _isResolved;

    [ObservableProperty]
    private string? _resolutionText;

    public Func<PermissionPromptItem, bool, bool, Task>? RespondCallback { get; set; }

    [RelayCommand]
    private Task AllowAsync() => RespondCallback?.Invoke(this, true, false) ?? Task.CompletedTask;

    [RelayCommand]
    private Task AlwaysAsync() => RespondCallback?.Invoke(this, true, true) ?? Task.CompletedTask;

    [RelayCommand]
    private Task DenyAsync() => RespondCallback?.Invoke(this, false, false) ?? Task.CompletedTask;
}

public sealed partial class SkillPromptItem : ConversationItem
{
    public required string SkillName { get; init; }
    public required string Content { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrefixSymbol))]
    [NotifyPropertyChangedFor(nameof(SummaryLine))]
    private bool _isExpanded;

    public string PrefixSymbol => IsExpanded ? "\u25be" : "\u25b8";

    public string SummaryLine => $"{PrefixSymbol} skill: {SkillName}";

    [RelayCommand]
    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }
}
