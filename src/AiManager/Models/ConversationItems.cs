using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.Models;

public abstract partial class ConversationItem : ObservableObject
{
    public string? ParentToolUseId { get; init; }
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;
}

public sealed partial class UserMessageItem : ConversationItem
{
    public const int CollapseCharThreshold = 600;
    public const int CollapseLineThreshold = 10;
    public const int CollapsedPreviewMaxLines = 4;
    public const int CollapsedPreviewMaxChars = 280;

    public required string Text { get; init; }
    public bool IsSystemNotice { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    [NotifyPropertyChangedFor(nameof(ToggleTooltip))]
    [NotifyPropertyChangedFor(nameof(CollapsedToggleHint))]
    private bool _isExpanded = true;

    public int LineCount => CountLines(Text);

    public bool IsCollapsible => !IsSystemNotice && (Text.Length > CollapseCharThreshold || LineCount > CollapseLineThreshold);

    public string DisplayText => !IsCollapsible || IsExpanded ? Text : CollapsedPreviewText;

    public string CollapsedPreviewText => BuildCollapsedPreview(Text);

    public string ExpandChevron => IsExpanded ? "▾" : "▸";

    public string ToggleTooltip => IsExpanded ? "collapse long prompt" : "expand full prompt";

    public string CollapsedToggleHint => IsExpanded ? $"{LineCount} lines" : $"{LineCount} lines · {Text.Length:N0} chars";

    [RelayCommand]
    private void ToggleExpanded()
    {
        if (IsCollapsible)
        {
            IsExpanded = !IsExpanded;
        }
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var count = 1;
        for (var i = 0; i < normalized.Length; i++)
        {
            if (normalized[i] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private static string BuildCollapsedPreview(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        var normalized = text.Replace("\r\n", "\n").Replace("\r", "\n");
        var lines = normalized.Split('\n');
        var shortened = false;
        string preview;

        if (lines.Length > CollapsedPreviewMaxLines)
        {
            preview = string.Join('\n', lines.Take(CollapsedPreviewMaxLines));
            shortened = true;
        }
        else
        {
            preview = normalized;
        }

        if (preview.Length > CollapsedPreviewMaxChars)
        {
            preview = preview[..CollapsedPreviewMaxChars];
            shortened = true;
        }

        if (!shortened)
        {
            return preview;
        }

        return preview.TrimEnd() + "...";
    }
}

public sealed partial class LocalShellCommandItem : ConversationItem
{
    public required string Command { get; init; }
    public string WorkingDirectory { get; init; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutput))]
    private string _output = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private bool _isRunning = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private int? _exitCode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    [NotifyPropertyChangedFor(nameof(IsError))]
    private bool _isCancelled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    private bool _isExpanded = true;

    public Action? StopCallback { get; set; }

    public string PromptLine => $"! {Command}";
    public string ExpandChevron => IsExpanded ? "▾" : "▸";
    public bool HasOutput => !string.IsNullOrWhiteSpace(Output);
    public string StatusGlyph => IsRunning ? "◐" : IsCancelled ? "×" : ExitCode == 0 ? "✓" : "×";
    public string StatusText => IsRunning ? "running..." : IsCancelled ? "stopped" : ExitCode.HasValue ? $"exit {ExitCode.Value}" : "done";
    public bool IsError => !IsRunning && (IsCancelled || (ExitCode.HasValue && ExitCode.Value != 0));

    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }

    [RelayCommand]
    private void Stop()
    {
        StopCallback?.Invoke();
    }
}

public sealed partial class AssistantMessageItem : ConversationItem
{
    [ObservableProperty]
    private string _markdown = string.Empty;

    [ObservableProperty]
    private bool _isLiveReveal;

    public bool IsStreaming { get; set; }
    public int RevealedLength { get; set; }
    public double RevealedHeight { get; set; }
    public DateTimeOffset LastUpdatedUtc { get; set; } = DateTimeOffset.UtcNow;
    internal string? CachedParsedMarkdown { get; set; }
    internal IReadOnlyList<AiManager.Services.MarkdownBlock>? CachedParsedBlocks { get; set; }
}

public sealed partial class ResponseTimestampItem : ConversationItem
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormattedTime))]
    [NotifyPropertyChangedFor(nameof(FullTooltip))]
    private DateTimeOffset _completedAt = DateTimeOffset.UtcNow;

    public string FormattedTime => FormatLocalTime(CompletedAt);

    public string FullTooltip => FormatFullLocalTimestamp(CompletedAt);

    public static string FormatLocalTime(DateTimeOffset timestamp, CultureInfo? culture = null) =>
        timestamp.ToLocalTime().ToString("h:mm tt", culture ?? CultureInfo.InvariantCulture);

    public static string FormatFullLocalTimestamp(DateTimeOffset timestamp, CultureInfo? culture = null) =>
        timestamp.ToLocalTime().ToString("MMM d, yyyy \u00b7 h:mm:ss tt", culture ?? CultureInfo.InvariantCulture);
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
    public string? FilePath { get; init; }
    public string? WrittenContent { get; init; }
    public string? SubagentPrompt { get; init; }
    public string? SubagentType { get; init; }
    public bool SubagentRunInBackground { get; init; }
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
    public bool HasSubagentPrompt => !string.IsNullOrWhiteSpace(SubagentPrompt);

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
    [NotifyPropertyChangedFor(nameof(VisibleEntries))]
    private bool _isExpanded;

    public IReadOnlyList<ToolCallEntry>? VisibleEntries => IsExpanded ? Entries : null;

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

public sealed partial class CompactSummaryItem : ConversationItem
{
    public string Trigger { get; init; } = string.Empty;
    public int? PreTokens { get; init; }
    public int? DurationMs { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummaryContent))]
    [NotifyPropertyChangedFor(nameof(PrefixSymbol))]
    [NotifyPropertyChangedFor(nameof(SummaryLine))]
    private string _summaryContent = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PrefixSymbol))]
    [NotifyPropertyChangedFor(nameof(SummaryLine))]
    private bool _isExpanded;

    public bool HasSummaryContent => !string.IsNullOrWhiteSpace(SummaryContent);

    public string PrefixSymbol => !HasSummaryContent
        ? "\u00b7"
        : IsExpanded ? "\u25be" : "\u25b8";

    public string TitleText
    {
        get
        {
            var label = string.Equals(Trigger, "auto", StringComparison.OrdinalIgnoreCase)
                ? "auto-compacted conversation"
                : "conversation compacted";
            return PreTokens is > 0
                ? $"{label} \u00b7 from {FormatCompactTokens(PreTokens.Value)} tokens"
                : label;
        }
    }

    public string SummaryLine => $"{PrefixSymbol} {TitleText}";

    [RelayCommand]
    public void ToggleExpanded()
    {
        if (HasSummaryContent)
        {
            IsExpanded = !IsExpanded;
        }
    }

    private static string FormatCompactTokens(int tokens)
    {
        if (tokens >= 1_000_000)
        {
            return $"{tokens / 1_000_000.0:0.#}M";
        }

        if (tokens >= 1_000)
        {
            return $"{tokens / 1_000.0:0.#}k";
        }

        return tokens.ToString();
    }
}

public sealed partial class SlashCommandItem : ConversationItem
{
    public required string CommandName { get; init; }
    public string Arguments { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsErrorState))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusGlyph))]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    [NotifyPropertyChangedFor(nameof(IsErrorState))]
    private bool _isError;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadgeText))]
    private string _statusLabel = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutput))]
    [NotifyPropertyChangedFor(nameof(CanToggleExpanded))]
    private string _output = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    private bool _isExpanded = true;

    public string CommandLine => string.IsNullOrWhiteSpace(Arguments) ? CommandName : $"{CommandName} {Arguments}";
    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool HasOutput => !string.IsNullOrWhiteSpace(Output);
    public bool CanToggleExpanded => HasOutput;
    public bool IsErrorState => !IsRunning && IsError;
    public string StatusGlyph => IsRunning ? "\u25d0" : IsError ? "\u00d7" : "\u2713";
    public string StatusBadgeText => !string.IsNullOrWhiteSpace(StatusLabel)
        ? StatusLabel
        : (IsRunning ? "running..." : IsError ? "failed" : "done");
    public string ExpandChevron => IsExpanded ? "\u25be" : "\u25b8";

    [RelayCommand]
    public void ToggleExpanded()
    {
        if (HasOutput)
        {
            IsExpanded = !IsExpanded;
        }
    }
}

public sealed partial class PermissionPromptItem : ConversationItem
{
    private CancellationTokenSource? _autoApproveCts;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAutoApproveCountdown))]
    [NotifyPropertyChangedFor(nameof(AllowButtonLabel))]
    private int? _autoApproveRemainingSeconds;

    public bool HasAutoApproveCountdown => !IsResolved && AutoApproveRemainingSeconds.HasValue;

    public string AllowButtonLabel => !IsResolved && AutoApproveRemainingSeconds is > 0
        ? $"Allow ({AutoApproveRemainingSeconds}s)"
        : "Allow";

    public Func<PermissionPromptItem, bool, bool, Task>? RespondCallback { get; set; }

    partial void OnIsResolvedChanged(bool value)
    {
        if (value)
        {
            CancelAutoApprove();
        }

        OnPropertyChanged(nameof(HasAutoApproveCountdown));
        OnPropertyChanged(nameof(AllowButtonLabel));
    }

    public void AttachAutoApproveCancellation(CancellationTokenSource cts)
    {
        CancelAutoApprove();
        _autoApproveCts = cts;
    }

    public void CancelAutoApprove()
    {
        var cts = _autoApproveCts;
        _autoApproveCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }

            cts.Dispose();
        }

        AutoApproveRemainingSeconds = null;
    }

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

public sealed partial class QuestionOptionItem : ObservableObject
{
    public int Number { get; init; }
    public required string Label { get; init; }
    public string Description { get; init; } = string.Empty;
    public string? MarkdownPreview { get; init; }
    public bool MultiSelect { get; init; }

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool HasMarkdownPreview => !string.IsNullOrWhiteSpace(MarkdownPreview);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IndicatorGlyph))]
    private bool _isSelected;

    public string IndicatorGlyph => MultiSelect
        ? (IsSelected ? "\u2611" : "\u2610")
        : (IsSelected ? "\u25cf" : "\u25cb");

    public Action<QuestionOptionItem>? SelectCallback { get; set; }

    [RelayCommand]
    private void Select() => SelectCallback?.Invoke(this);
}

public sealed partial class QuestionStepItem : ObservableObject
{
    public int Index { get; init; }
    public required string Question { get; init; }
    public required string Header { get; init; }
    public bool MultiSelect { get; init; }
    public ObservableCollection<QuestionOptionItem> Options { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CustomIndicatorGlyph))]
    [NotifyPropertyChangedFor(nameof(HasAnswer))]
    [NotifyPropertyChangedFor(nameof(EffectiveAnswer))]
    [NotifyPropertyChangedFor(nameof(TabDisplay))]
    [NotifyPropertyChangedFor(nameof(ReviewAnswerText))]
    private bool _isCustomSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasAnswer))]
    [NotifyPropertyChangedFor(nameof(EffectiveAnswer))]
    [NotifyPropertyChangedFor(nameof(TabDisplay))]
    [NotifyPropertyChangedFor(nameof(ReviewAnswerText))]
    private string _customAnswer = string.Empty;

    [ObservableProperty]
    private bool _isActiveTab;

    public string SelectionHint => MultiSelect ? "select all that apply" : "choose one";
    public string CustomNumberText => $"{Options.Count + 1}.";
    public string CustomIndicatorGlyph => MultiSelect
        ? (IsCustomSelected ? "\u2611" : "\u2610")
        : (IsCustomSelected ? "\u25cf" : "\u25cb");
    public string TabDisplay => HasAnswer ? $"\u2713 {Header}" : Header;

    public string? ActiveOptionMarkdown =>
        Options.FirstOrDefault(o => o.IsSelected && o.HasMarkdownPreview)?.MarkdownPreview
        ?? Options.FirstOrDefault(o => o.HasMarkdownPreview)?.MarkdownPreview;

    public bool HasActiveMarkdown => !string.IsNullOrWhiteSpace(ActiveOptionMarkdown);

    public string EffectiveAnswer
    {
        get
        {
            if (!MultiSelect)
            {
                if (IsCustomSelected)
                {
                    return CustomAnswer.Trim();
                }

                return Options.FirstOrDefault(o => o.IsSelected)?.Label ?? string.Empty;
            }

            var selected = Options.Where(o => o.IsSelected).Select(o => o.Label).ToList();
            if (IsCustomSelected && !string.IsNullOrWhiteSpace(CustomAnswer))
            {
                selected.Add(CustomAnswer.Trim());
            }

            return string.Join(", ", selected);
        }
    }

    public bool HasAnswer => !string.IsNullOrWhiteSpace(EffectiveAnswer);
    public string ReviewAnswerText => HasAnswer ? EffectiveAnswer : "(unanswered)";

    public Action<QuestionStepItem>? TabSelectedCallback { get; set; }
    public Action? SelectionChangedCallback { get; set; }

    partial void OnCustomAnswerChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            if (!MultiSelect)
            {
                foreach (var opt in Options)
                {
                    opt.IsSelected = false;
                }
            }

            IsCustomSelected = true;
        }

        SelectionChangedCallback?.Invoke();
    }

    partial void OnIsCustomSelectedChanged(bool value)
    {
        SelectionChangedCallback?.Invoke();
    }

    public void ToggleOrSelectOption(QuestionOptionItem option)
    {
        if (MultiSelect)
        {
            option.IsSelected = !option.IsSelected;
        }
        else
        {
            foreach (var opt in Options)
            {
                opt.IsSelected = ReferenceEquals(opt, option);
            }

            IsCustomSelected = false;
        }

        OnPropertyChanged(nameof(HasAnswer));
        OnPropertyChanged(nameof(EffectiveAnswer));
        OnPropertyChanged(nameof(TabDisplay));
        OnPropertyChanged(nameof(ReviewAnswerText));
        OnPropertyChanged(nameof(ActiveOptionMarkdown));
        OnPropertyChanged(nameof(HasActiveMarkdown));
        SelectionChangedCallback?.Invoke();
    }

    [RelayCommand]
    public void ToggleCustomOption()
    {
        if (MultiSelect)
        {
            IsCustomSelected = !IsCustomSelected;
        }
        else
        {
            foreach (var opt in Options)
            {
                opt.IsSelected = false;
            }

            IsCustomSelected = true;
        }

        OnPropertyChanged(nameof(HasAnswer));
        OnPropertyChanged(nameof(EffectiveAnswer));
        OnPropertyChanged(nameof(TabDisplay));
        OnPropertyChanged(nameof(ReviewAnswerText));
        OnPropertyChanged(nameof(ActiveOptionMarkdown));
        OnPropertyChanged(nameof(HasActiveMarkdown));
        SelectionChangedCallback?.Invoke();
    }

    [RelayCommand]
    private void ActivateTab() => TabSelectedCallback?.Invoke(this);
}

public sealed partial class AskUserQuestionPromptItem : ConversationItem
{
    public required string RequestId { get; init; }
    public string? ToolUseId { get; init; }
    public JsonElement RawInput { get; init; }
    public ObservableCollection<QuestionStepItem> Questions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CurrentQuestion))]
    [NotifyPropertyChangedFor(nameof(IsOnReviewStep))]
    [NotifyPropertyChangedFor(nameof(IsOnQuestionStep))]
    [NotifyPropertyChangedFor(nameof(CanGoPrevious))]
    [NotifyPropertyChangedFor(nameof(PrimaryActionLabel))]
    [NotifyPropertyChangedFor(nameof(StepCounterText))]
    private int _currentStepIndex;

    [ObservableProperty]
    private bool _isResolved;

    [ObservableProperty]
    private string? _resolutionSummary;

    public bool HasMultipleQuestions => Questions.Count > 1;
    public int ReviewStepIndex => HasMultipleQuestions ? Questions.Count : -1;
    public bool IsOnReviewStep => HasMultipleQuestions && CurrentStepIndex >= Questions.Count;
    public bool IsOnQuestionStep => !IsOnReviewStep && CurrentStepIndex >= 0 && CurrentStepIndex < Questions.Count;
    public QuestionStepItem? CurrentQuestion => IsOnQuestionStep ? Questions[CurrentStepIndex] : null;
    public bool CanGoPrevious => CurrentStepIndex > 0;
    public string StepCounterText => IsOnReviewStep
        ? "review & submit"
        : HasMultipleQuestions
            ? $"{CurrentStepIndex + 1} / {Questions.Count}"
            : "question";
    public string PrimaryActionLabel => IsOnReviewStep || !HasMultipleQuestions
        ? "submit"
        : CurrentStepIndex == Questions.Count - 1
            ? "review \u2192"
            : "continue \u2192";

    public Func<AskUserQuestionPromptItem, Dictionary<string, string>, Task>? SubmitCallback { get; set; }
    public Func<AskUserQuestionPromptItem, Task>? CancelCallback { get; set; }

    public void InitializeSteps()
    {
        foreach (var q in Questions)
        {
            q.TabSelectedCallback = step => GoToStep(step.Index);
            foreach (var opt in q.Options)
            {
                opt.SelectCallback = selected => q.ToggleOrSelectOption(selected);
            }
        }

        GoToStep(0);
    }

    public void GoToStep(int index)
    {
        var maxIndex = HasMultipleQuestions ? Questions.Count : Math.Max(0, Questions.Count - 1);
        CurrentStepIndex = Math.Clamp(index, 0, maxIndex);
        for (var i = 0; i < Questions.Count; i++)
        {
            Questions[i].IsActiveTab = !IsOnReviewStep && i == CurrentStepIndex;
        }
    }

    public Dictionary<string, string> BuildAnswersMap()
    {
        var answers = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var q in Questions)
        {
            if (q.HasAnswer)
            {
                answers[q.Question] = q.EffectiveAnswer;
            }
        }

        return answers;
    }

    public string BuildSummaryText(bool cancelled)
    {
        if (cancelled)
        {
            return "cancelled";
        }

        var parts = Questions
            .Where(q => q.HasAnswer)
            .Select(q => $"{q.Header}: {q.EffectiveAnswer}")
            .ToList();

        return parts.Count > 0 ? string.Join(" \u00b7 ", parts) : "submitted (no answers selected)";
    }

    public void SelectOptionByNumber(int number)
    {
        if (CurrentQuestion is not { } q || number < 1)
        {
            return;
        }

        if (number <= q.Options.Count)
        {
            q.ToggleOrSelectOption(q.Options[number - 1]);
        }
        else if (number == q.Options.Count + 1)
        {
            q.ToggleCustomOption();
        }
    }

    [RelayCommand]
    public void PreviousStep()
    {
        if (CanGoPrevious)
        {
            GoToStep(CurrentStepIndex - 1);
        }
    }

    [RelayCommand]
    public void GoToReview()
    {
        if (HasMultipleQuestions)
        {
            GoToStep(Questions.Count);
        }
    }

    [RelayCommand]
    public Task ContinueOrSubmitAsync()
    {
        if (IsOnReviewStep || !HasMultipleQuestions)
        {
            return SubmitAsync();
        }

        GoToStep(CurrentStepIndex + 1);
        return Task.CompletedTask;
    }

    [RelayCommand]
    public Task SubmitAsync() => SubmitCallback?.Invoke(this, BuildAnswersMap()) ?? Task.CompletedTask;

    [RelayCommand]
    public Task CancelAsync() => CancelCallback?.Invoke(this) ?? Task.CompletedTask;
}

public sealed partial class AssistantAttachmentItem : ConversationItem
{
    public required string Kind { get; init; }
    public required string Title { get; init; }
    public string? MediaType { get; init; }
    public string? Base64Data { get; init; }
    public string? Url { get; init; }
    public string? TextContent { get; init; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    private bool _isExpanded;

    public string ExpandChevron => IsExpanded ? "▾" : "▸";
    public bool IsThinking => string.Equals(Kind, "thinking", StringComparison.OrdinalIgnoreCase);
    public bool IsImage => string.Equals(Kind, "image", StringComparison.OrdinalIgnoreCase);
    public bool IsMarkdownBody => string.Equals(Kind, "search_results", StringComparison.OrdinalIgnoreCase);
    public string HeaderText => string.IsNullOrWhiteSpace(MediaType) ? Title : $"{Title} ({MediaType})";

    [RelayCommand]
    private void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }
}

public sealed record TodoItemSnapshot(string Id, string Content, string? ActiveForm, string Status);

public sealed partial class TodoListItem : ObservableObject
{
    public string Id { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _content = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string? _activeForm;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCompleted))]
    [NotifyPropertyChangedFor(nameof(IsInProgress))]
    [NotifyPropertyChangedFor(nameof(IsPending))]
    [NotifyPropertyChangedFor(nameof(DisplayText))]
    private string _status = "pending";

    public bool IsCompleted => string.Equals(Status, "completed", StringComparison.OrdinalIgnoreCase);
    public bool IsInProgress => string.Equals(Status, "in_progress", StringComparison.OrdinalIgnoreCase);
    public bool IsPending => !IsCompleted && !IsInProgress;
    public string DisplayText => IsInProgress && !string.IsNullOrWhiteSpace(ActiveForm) ? ActiveForm! : Content;
}
