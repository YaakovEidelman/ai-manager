using System.Collections.ObjectModel;
using System.Collections.Specialized;
using AiManager.Models;
using AiManager.Services;
using Avalonia;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class SubagentViewModel : ObservableObject
{
    private const int MaxRawJsonEntries = 500;
    private readonly ConversationBuilder _builder = new(acceptSubagentEvents: true);
    private readonly TodoListTracker _todoTracker = new();
    private bool _transcriptLoaded;
    private bool _hasExactContextWindow;
    private int _rawJsonSequence;

    public SubagentViewModel(
        AgentViewModel parent,
        string toolUseId,
        string taskId,
        string name,
        string subagentType,
        int spawnDepth,
        string? transcriptFilePath = null)
    {
        Parent = parent;
        ToolUseId = toolUseId;
        TaskId = taskId;
        _name = string.IsNullOrWhiteSpace(name) ? subagentType : name;
        _subagentType = string.IsNullOrWhiteSpace(subagentType) ? "Agent" : subagentType;
        SpawnDepth = Math.Max(1, spawnDepth);
        TranscriptFilePath = transcriptFilePath;
        _contextWindowTokens = parent.ContextWindowTokens > 0
            ? parent.ContextWindowTokens
            : ClaudeProtocol.InferContextWindowFromModel(parent.ModelName);
        Items.CollectionChanged += OnItemsCollectionChanged;
    }

    public AgentViewModel Parent { get; }
    public string ToolUseId { get; set; }
    public string TaskId { get; set; }
    public int SpawnDepth { get; set; }
    public string? TranscriptFilePath { get; set; }
    public bool IsBackground { get; set; }
    public string? ParentSubagentId { get; set; }
    public string? InitialPrompt { get; private set; }
    public string DraftInput { get; set; } = string.Empty;
    public ConversationScrollState ScrollState { get; } = new();
    private DateTimeOffset _initialPromptTimestamp = DateTimeOffset.UtcNow;

    public Func<DateTimeOffset> UtcNowProvider { get; set; } = static () => DateTimeOffset.UtcNow;
    public DateTimeOffset? LastCacheActivityUtc { get; private set; }
    public TimeSpan CacheTtl { get; private set; } = PromptCacheHelper.DefaultTtl;

    public ObservableCollection<ConversationItem> Items { get; } = [];
    public ObservableCollection<UserMessageDotViewModel> UserMessageDots { get; } = [];
    public ObservableCollection<SubagentViewModel> ChildSubagents { get; } = [];
    public ObservableCollection<SubagentViewModel> VisibleChildSubagents { get; } = [];
    public ObservableCollection<RawJsonEntry> RawJsonEntries { get; } = [];
    public ObservableCollection<RawJsonRailItem> RawJsonRailItems { get; } = [];
    public ObservableCollection<TodoListItem> TodoItems => _todoTracker.Items;
    public bool HasTodoItems => _todoTracker.HasItems;
    public bool IsTodoPanelVisible => HasTodoItems && !IsTodoPanelDismissed;
    public string TodoProgressText => _todoTracker.GetProgressText();
    public string TodoActiveSummary => _todoTracker.GetActiveSummary();
    public string TodoExpandChevron => IsTodoPanelExpanded ? "\u25be" : "\u25b8";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TodoExpandChevron))]
    private bool _isTodoPanelExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsTodoPanelVisible))]
    private bool _isTodoPanelDismissed;

    [RelayCommand]
    private void ToggleTodoPanel() => IsTodoPanelExpanded = !IsTodoPanelExpanded;

    [RelayCommand]
    private void DismissTodoPanel() => IsTodoPanelDismissed = true;

    private void NotifyTodoStateChanged()
    {
        OnPropertyChanged(nameof(HasTodoItems));
        OnPropertyChanged(nameof(IsTodoPanelVisible));
        OnPropertyChanged(nameof(TodoProgressText));
        OnPropertyChanged(nameof(TodoActiveSummary));
    }

    public bool ApplyTodoEvent(ClaudeEvent ev)
    {
        switch (ev)
        {
            case TodoListReplacedEvent todoEv:
                _todoTracker.ApplyReplaced(todoEv.Todos);
                IsTodoPanelDismissed = false;
                NotifyTodoStateChanged();
                return true;

            case TaskItemCreatedEvent createEv:
                _todoTracker.ApplyTaskCreated(createEv.ToolUseId, createEv.Subject, createEv.ActiveForm);
                IsTodoPanelDismissed = false;
                NotifyTodoStateChanged();
                return true;

            case TaskItemUpdatedEvent updateEv:
                if (_todoTracker.ApplyTaskUpdated(updateEv.TaskId, updateEv.Status, updateEv.Subject, updateEv.ActiveForm))
                {
                    NotifyTodoStateChanged();
                }
                return true;

            case ToolResultEvent resEv:
                if (_todoTracker.ApplyTaskCreateResult(resEv.ToolUseId, resEv.Preview))
                {
                    NotifyTodoStateChanged();
                    return true;
                }
                return false;

            default:
                return false;
        }
    }
    public bool HasRawJsonEntries => RawJsonEntries.Count > 0;
    public string RawJsonCountText => RawJsonEntries.Count.ToString();
    public string RawJsonButtonLabel => HasRawJsonEntries ? $"raw json ({RawJsonEntries.Count})" : "raw json";
    public event Action<RawJsonEntry>? RawJsonEntryAdded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    [NotifyPropertyChangedFor(nameof(IndentMargin))]
    [NotifyPropertyChangedFor(nameof(HasParentSubagent))]
    [NotifyPropertyChangedFor(nameof(ParentBreadcrumb))]
    [NotifyPropertyChangedFor(nameof(RibbonDisplayName))]
    private SubagentViewModel? _parentSubagent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    [NotifyPropertyChangedFor(nameof(HasExpandedChildSubagents))]
    private bool _isChildrenExpanded;

    public bool HasChildSubagents => ChildSubagents.Count > 0;
    public bool HasVisibleChildSubagents => VisibleChildSubagents.Count > 0;
    public bool HasExpandedChildSubagents => VisibleChildSubagents.Count > 0 && IsChildrenExpanded;
    public string ExpandChevron => IsChildrenExpanded ? "\u25be" : "\u25b8";
    public string ChildSubagentsHeaderText => VisibleChildSubagents.Count == 1 ? "1 subagent" : $"{VisibleChildSubagents.Count} subagents";
    public bool HasWorkingChildSubagent => ChildSubagents.Any(HasWorkingInSubtree);
    public bool HasNeedsYouChildSubagent => ChildSubagents.Any(HasNeedsYouInSubtree);
    public bool HasUserMessageDots => UserMessageDots.Count > 0;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UserMessageCounterText))]
    private int _totalUserMessages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UserMessageCounterText))]
    private int _activeUserMessageNumber;

    public string UserMessageCounterText => TotalUserMessages > 0
        ? $"{Math.Clamp(ActiveUserMessageNumber, 1, TotalUserMessages)}/{TotalUserMessages}"
        : string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderName))]
    [NotifyPropertyChangedFor(nameof(HeaderNameTooltip))]
    [NotifyPropertyChangedFor(nameof(RibbonDisplayName))]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderSubtitle))]
    private string _subagentType;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    [NotifyPropertyChangedFor(nameof(IsNeedsYou))]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(IsDone))]
    [NotifyPropertyChangedFor(nameof(CardPreviewText))]
    private AgentStatus _status = AgentStatus.Working;

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSummary))]
    [NotifyPropertyChangedFor(nameof(CardPreviewText))]
    private string? _summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    private bool _hasPendingQuestion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextRemainingTokens))]
    [NotifyPropertyChangedFor(nameof(ContextUsedPercent))]
    [NotifyPropertyChangedFor(nameof(ContextRemainingPercent))]
    [NotifyPropertyChangedFor(nameof(IsContextHigh))]
    [NotifyPropertyChangedFor(nameof(ContextBarWidth))]
    [NotifyPropertyChangedFor(nameof(ContextShortText))]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private int _contextUsedTokens;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextRemainingTokens))]
    [NotifyPropertyChangedFor(nameof(ContextUsedPercent))]
    [NotifyPropertyChangedFor(nameof(ContextRemainingPercent))]
    [NotifyPropertyChangedFor(nameof(IsContextHigh))]
    [NotifyPropertyChangedFor(nameof(ContextBarWidth))]
    [NotifyPropertyChangedFor(nameof(ContextShortText))]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private int _contextWindowTokens = 200_000;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShortModelLabel))]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private string? _modelName;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastTotalInputTokens))]
    [NotifyPropertyChangedFor(nameof(LastUncachedTokens))]
    [NotifyPropertyChangedFor(nameof(HasCacheStats))]
    [NotifyPropertyChangedFor(nameof(CacheHitPercent))]
    [NotifyPropertyChangedFor(nameof(IsCacheUncachedWarning))]
    [NotifyPropertyChangedFor(nameof(CacheStatusText))]
    [NotifyPropertyChangedFor(nameof(CacheTooltip))]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private int _lastInputTokens;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastTotalInputTokens))]
    [NotifyPropertyChangedFor(nameof(LastUncachedTokens))]
    [NotifyPropertyChangedFor(nameof(HasCacheStats))]
    [NotifyPropertyChangedFor(nameof(CacheHitPercent))]
    [NotifyPropertyChangedFor(nameof(IsCacheUncachedWarning))]
    [NotifyPropertyChangedFor(nameof(CacheStatusText))]
    [NotifyPropertyChangedFor(nameof(CacheTooltip))]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private int _lastCacheCreationTokens;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LastTotalInputTokens))]
    [NotifyPropertyChangedFor(nameof(HasCacheStats))]
    [NotifyPropertyChangedFor(nameof(CacheHitPercent))]
    [NotifyPropertyChangedFor(nameof(IsCacheUncachedWarning))]
    [NotifyPropertyChangedFor(nameof(CacheStatusText))]
    [NotifyPropertyChangedFor(nameof(CacheTooltip))]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private int _lastCacheReadTokens;

    public string StatusSymbol => Status switch
    {
        AgentStatus.NeedsYou => HasPendingQuestion ? "?" : "\u25cf",
        AgentStatus.Working => "\u25d0",
        _ => "\u2713"
    };

    public bool IsNeedsYou => Status == AgentStatus.NeedsYou;
    public bool IsWorking => Status == AgentStatus.Working;
    public bool IsDone => Status == AgentStatus.Done;
    public bool HasSummary => !string.IsNullOrWhiteSpace(Summary);
    public string HeaderName => AgentViewModel.FormatHeaderName(Name);
    public string? HeaderNameTooltip => AgentViewModel.IsHeaderNameTruncated(Name) ? Name : null;
    public string HeaderSubtitle => ParentSubagent is not null
        ? $"{SubagentType} \u00b7 child of {ParentSubagent.Name}"
        : $"{SubagentType} \u00b7 child of {Parent.Name}";
    public bool HasParentSubagent => ParentSubagent is not null;
    public string ParentBreadcrumb => ParentSubagent is not null ? $"\u21b3 inside {ParentSubagent.Name}" : string.Empty;
    public string RibbonDisplayName => ParentSubagent is not null ? $"\u21b3 {Name}" : Name;
    public string CardPreviewText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Summary))
            {
                return CollapsePreview(Summary, 120);
            }

            if (!string.IsNullOrWhiteSpace(InitialPrompt))
            {
                return CollapsePreview(InitialPrompt, 120);
            }

            return IsNeedsYou ? "waiting for input" : IsWorking ? "working..." : "completed";
        }
    }

    private static string CollapsePreview(string text, int maxLength)
    {
        var singleLine = string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        if (singleLine.Length <= maxLength)
        {
            return singleLine;
        }

        return singleLine[..(maxLength - 3)].TrimEnd() + "...";
    }
    public string SubagentStatusBadge => $"subagent \u00b7 {SubagentType}";
    public string ParentNameLabel => $"parent: {Parent.HeaderName}";
    public string RoutingHint => $"messages here go to {Parent.HeaderName} about subagent \"{HeaderName}\"";
    public Thickness IndentMargin => new(ParentSubagent is null && SpawnDepth > 1 ? Math.Min(3, SpawnDepth - 1) * 10 : 0, 0, 0, 0);

    public int ContextRemainingTokens => Math.Max(0, ContextWindowTokens - ContextUsedTokens);
    public int ContextUsedPercent => ContextWindowTokens > 0
        ? (int)Math.Clamp(Math.Round(ContextUsedTokens * 100.0 / ContextWindowTokens), 0, 100)
        : 0;
    public int ContextRemainingPercent => Math.Max(0, 100 - ContextUsedPercent);
    public bool IsContextHigh => ContextUsedPercent >= 75;
    public double ContextBarWidth => ContextWindowTokens > 0
        ? Math.Clamp(ContextUsedTokens / (double)ContextWindowTokens, 0.0, 1.0) * AgentViewModel.ContextBarTrackWidth
        : 0.0;
    public string ContextShortText =>
        $"{AgentViewModel.FormatTokens(ContextUsedTokens)} / {AgentViewModel.FormatTokens(ContextWindowTokens)} \u00b7 {AgentViewModel.FormatTokens(ContextRemainingTokens)} left ({ContextRemainingPercent}%)";
    public string ShortModelLabel => AgentViewModel.FormatShortModel(ModelName ?? Parent.ModelName);
    public int LastTotalInputTokens => LastInputTokens + LastCacheCreationTokens + LastCacheReadTokens;
    public int LastUncachedTokens => LastInputTokens + LastCacheCreationTokens;
    public bool HasCacheStats => LastTotalInputTokens > 0;
    public int CacheHitPercent => LastTotalInputTokens > 0
        ? (int)Math.Clamp(Math.Round(LastCacheReadTokens * 100.0 / LastTotalInputTokens), 0, 100)
        : 0;
    public bool IsCacheExpired => PromptCacheHelper.IsExpired(HasCacheStats, LastCacheActivityUtc, CacheTtl, UtcNowProvider());
    public bool IsCacheUncachedWarning => HasCacheStats &&
        (IsCacheExpired || LastCacheReadTokens == 0 || CacheHitPercent < 80 || LastInputTokens >= 2_000);
    public string CacheStatusText => PromptCacheHelper.FormatCacheStatusText(
        HasCacheStats,
        IsCacheExpired,
        IsCacheUncachedWarning,
        CacheHitPercent,
        LastUncachedTokens,
        AgentViewModel.FormatTokens);
    public string CacheTooltip => PromptCacheHelper.FormatCacheTooltip(
        HasCacheStats,
        IsCacheExpired,
        LastCacheActivityUtc,
        CacheTtl,
        UtcNowProvider(),
        LastCacheReadTokens,
        LastCacheCreationTokens,
        LastInputTokens,
        LastTotalInputTokens,
        CacheHitPercent,
        LastUncachedTokens);
    public string ContextTooltip
    {
        get
        {
            var effectiveModel = ModelName ?? Parent.ModelName;
            var lines = new List<string>
            {
                $"used: {ContextUsedTokens:N0} tokens ({ContextUsedPercent}%)",
                $"left: {ContextRemainingTokens:N0} tokens ({ContextRemainingPercent}%)",
                $"window: {ContextWindowTokens:N0} tokens"
            };
            if (HasCacheStats)
            {
                var now = UtcNowProvider();
                if (IsCacheExpired && LastCacheActivityUtc is DateTimeOffset ts)
                {
                    lines.Add($"cache: expired ({PromptCacheHelper.FormatDuration(now - ts)} ago \u00b7 {PromptCacheHelper.FormatTtlWindow(CacheTtl)} window)");
                }
                else if (LastCacheActivityUtc.HasValue)
                {
                    var rem = PromptCacheHelper.GetRemaining(LastCacheActivityUtc, CacheTtl, now);
                    lines.Add($"cache: warm (~{PromptCacheHelper.FormatDuration(rem)} left of {PromptCacheHelper.FormatTtlWindow(CacheTtl)})");
                }

                lines.Add($"cache read: {LastCacheReadTokens:N0} ({CacheHitPercent}%)");
                lines.Add($"uncached: {LastUncachedTokens:N0} (write {LastCacheCreationTokens:N0}, input {LastInputTokens:N0})");
            }

            if (!string.IsNullOrWhiteSpace(effectiveModel))
            {
                lines.Add($"model: {effectiveModel}");
            }

            return string.Join(Environment.NewLine, lines);
        }
    }

    public void NotifyCacheClockChanged()
    {
        if (!HasCacheStats)
        {
            return;
        }

        OnPropertyChanged(nameof(IsCacheExpired));
        OnPropertyChanged(nameof(IsCacheUncachedWarning));
        OnPropertyChanged(nameof(CacheStatusText));
        OnPropertyChanged(nameof(CacheTooltip));
        OnPropertyChanged(nameof(ContextTooltip));
    }

    public event Action<SubagentViewModel>? ConversationUpdated;

    public void SetInitialPrompt(string? prompt, DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(prompt))
        {
            return;
        }

        var trimmed = prompt.Trim();
        InitialPrompt = trimmed;
        _initialPromptTimestamp = timestamp;
        OnPropertyChanged(nameof(CardPreviewText));

        if (Items.OfType<UserMessageItem>().Any(u => string.Equals(u.Text.Trim(), trimmed, StringComparison.Ordinal)))
        {
            return;
        }

        Items.Insert(0, new UserMessageItem
        {
            Text = trimmed,
            ParentToolUseId = ToolUseId,
            Timestamp = timestamp
        });
        ConversationUpdated?.Invoke(this);
    }

    public void ApplyEvent(ClaudeEvent ev, bool enableLiveReveal = false)
    {
        _transcriptLoaded = true;
        if (ev is UserTextEvent userEv &&
            Items.OfType<UserMessageItem>().Any(u => string.Equals(u.Text.Trim(), userEv.Text.Trim(), StringComparison.Ordinal)))
        {
            return;
        }

        _builder.EnableLiveReveal = enableLiveReveal;
        _builder.Apply(Items, ev);
        ApplyTodoEvent(ev);
        if (ev is CompactBoundaryEvent compactEv)
        {
            ApplyCompactBoundary(compactEv);
        }

        ConversationUpdated?.Invoke(this);
    }

    public void FinalizeStreaming()
    {
        _builder.FinalizeStreaming();
    }

    public void CompletePendingTurn(DateTimeOffset? overrideTimestamp = null)
    {
        _builder.CompletePendingTurn(Items, overrideTimestamp, markAsTrailing: false);
    }

    public void ApplyCompactBoundary(CompactBoundaryEvent compactEv)
    {
        LastInputTokens = 0;
        LastCacheCreationTokens = 0;
        LastCacheReadTokens = 0;
        LastCacheActivityUtc = null;
        CacheTtl = PromptCacheHelper.DefaultTtl;
        if (compactEv.PostTokens is > 0)
        {
            ContextUsedTokens = compactEv.PostTokens.Value;
        }
    }

    public void ApplyUsageUpdate(UsageUpdateEvent u)
    {
        if (!string.IsNullOrWhiteSpace(u.Model) && !AgentViewModel.IsSyntheticModel(u.Model))
        {
            ModelName = u.Model;
            if (!_hasExactContextWindow && !u.ContextWindow.HasValue)
            {
                ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(u.Model);
            }
        }

        if (u.ContextWindow is > 0)
        {
            _hasExactContextWindow = true;
            ContextWindowTokens = u.ContextWindow.Value;
        }

        var totalIn = (u.InputTokens ?? 0) + (u.CacheCreationTokens ?? 0) + (u.CacheReadTokens ?? 0);
        if (totalIn > 0)
        {
            LastInputTokens = u.InputTokens ?? 0;
            LastCacheCreationTokens = u.CacheCreationTokens ?? 0;
            LastCacheReadTokens = u.CacheReadTokens ?? 0;
            CacheTtl = PromptCacheHelper.ResolveTtl(CacheTtl, u.Ephemeral5mCacheTokens, u.Ephemeral1hCacheTokens);
            LastCacheActivityUtc = u.Timestamp ?? UtcNowProvider();
            ContextUsedTokens = totalIn + (u.OutputTokens ?? 0);
            NotifyCacheClockChanged();
        }
    }

    public void EnsureTranscriptLoaded()
    {
        if (_transcriptLoaded)
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(TranscriptFilePath) || !File.Exists(TranscriptFilePath))
        {
            if (Items.Count > 0)
            {
                _transcriptLoaded = true;
            }

            return;
        }

        _transcriptLoaded = true;
        _hasExactContextWindow = false;
        ContextUsedTokens = 0;
        LastInputTokens = 0;
        LastCacheCreationTokens = 0;
        LastCacheReadTokens = 0;
        LastCacheActivityUtc = null;
        CacheTtl = PromptCacheHelper.DefaultTtl;
        ContextWindowTokens = Parent.ContextWindowTokens > 0
            ? Parent.ContextWindowTokens
            : ClaudeProtocol.InferContextWindowFromModel(ModelName ?? Parent.ModelName);
        RawJsonEntries.Clear();
        RawJsonRailItems.Clear();
        _todoTracker.Clear();
        IsTodoPanelDismissed = false;
        NotifyTodoStateChanged();
        Interlocked.Exchange(ref _rawJsonSequence, 0);
        var pendingLines = new Queue<string>(MaxRawJsonEntries + 1);
        var totalLines = 0;
        TranscriptLoader.LoadFromFile(TranscriptFilePath, Items, _builder, ev =>
        {
            if (ev is UsageUpdateEvent usageEv)
            {
                ApplyUsageUpdate(usageEv);
            }
            else if (ev is CompactBoundaryEvent compactEv)
            {
                ApplyCompactBoundary(compactEv);
            }
            else
            {
                ApplyTodoEvent(ev);
            }
        }, line =>
        {
            totalLines++;
            pendingLines.Enqueue(line);
            if (pendingLines.Count > MaxRawJsonEntries)
            {
                pendingLines.Dequeue();
            }
        });
        Interlocked.Exchange(ref _rawJsonSequence, totalLines);
        var seq = totalLines - pendingLines.Count;
        foreach (var line in pendingLines)
        {
            RawJsonEntries.Add(RawJsonEntry.Parse(line, ++seq));
        }

        foreach (var railItem in RawJsonRailItem.BuildRailItems(RawJsonEntries))
        {
            RawJsonRailItems.Add(railItem);
        }

        OnPropertyChanged(nameof(HasRawJsonEntries));
        OnPropertyChanged(nameof(RawJsonCountText));
        OnPropertyChanged(nameof(RawJsonButtonLabel));
        if (!string.IsNullOrWhiteSpace(InitialPrompt) &&
            !Items.OfType<UserMessageItem>().Any(u => string.Equals(u.Text.Trim(), InitialPrompt, StringComparison.Ordinal)))
        {
            Items.Insert(0, new UserMessageItem
            {
                Text = InitialPrompt,
                ParentToolUseId = ToolUseId,
                Timestamp = _initialPromptTimestamp
            });
        }

        ConversationUpdated?.Invoke(this);
    }

    [RelayCommand]
    public void ToggleChildrenExpanded()
    {
        if (VisibleChildSubagents.Count > 0)
        {
            IsChildrenExpanded = !IsChildrenExpanded;
        }
    }

    public void RefreshVisibleChildren(bool showCompleted)
    {
        foreach (var child in ChildSubagents)
        {
            child.RefreshVisibleChildren(showCompleted);
        }

        var desired = ChildSubagents
            .Where(c => showCompleted || !c.IsDone || c.HasVisibleChildSubagents)
            .ToList();
        SyncCollection(VisibleChildSubagents, desired);
        if (VisibleChildSubagents.Count == 0 && IsChildrenExpanded)
        {
            IsChildrenExpanded = false;
        }

        OnPropertyChanged(nameof(HasChildSubagents));
        OnPropertyChanged(nameof(HasVisibleChildSubagents));
        OnPropertyChanged(nameof(HasExpandedChildSubagents));
        OnPropertyChanged(nameof(ChildSubagentsHeaderText));
        OnPropertyChanged(nameof(HasWorkingChildSubagent));
        OnPropertyChanged(nameof(HasNeedsYouChildSubagent));
    }

    public static bool HasWorkingInSubtree(SubagentViewModel subagent)
    {
        return subagent.IsWorking || subagent.ChildSubagents.Any(HasWorkingInSubtree);
    }

    public static bool HasNeedsYouInSubtree(SubagentViewModel subagent)
    {
        return subagent.IsNeedsYou || subagent.ChildSubagents.Any(HasNeedsYouInSubtree);
    }

    private static void SyncCollection(ObservableCollection<SubagentViewModel> target, List<SubagentViewModel> desired)
    {
        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            if (i < target.Count && ReferenceEquals(target[i], item))
            {
                continue;
            }

            var existingIndex = target.IndexOf(item);
            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
            }
            else
            {
                target.Insert(i, item);
            }
        }
    }

    [RelayCommand]
    private Task StopAsync()
    {
        if (string.IsNullOrWhiteSpace(TaskId))
        {
            return Task.CompletedTask;
        }

        return Parent.StopTaskAsync(TaskId);
    }

    public void SetActiveUserMessageIndex(int index)
    {
        var match = UserMessageDots.FirstOrDefault(d => d.Index == index);
        SetActiveUserMessage(index, match?.EndMessageIndex ?? TotalUserMessages);
    }

    public void SetActiveUserMessage(int dotIndex, int messageNumber)
    {
        foreach (var dot in UserMessageDots)
        {
            dot.IsActive = dot.Index == dotIndex;
        }

        ActiveUserMessageNumber = TotalUserMessages > 0
            ? Math.Clamp(messageNumber, 1, TotalUserMessages)
            : 0;
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UserMessageDots.Clear();
        foreach (var dot in UserMessageDotViewModel.BuildDots(Items))
        {
            UserMessageDots.Add(dot);
        }

        TotalUserMessages = UserMessageDots.Count > 0 ? UserMessageDots[^1].EndMessageIndex : 0;
        ActiveUserMessageNumber = TotalUserMessages;
        if (UserMessageDots.Count > 0)
        {
            UserMessageDots[^1].IsActive = true;
        }

        OnPropertyChanged(nameof(HasUserMessageDots));
    }

    public void RecordRawJsonLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        var seq = Interlocked.Increment(ref _rawJsonSequence);
        var entry = RawJsonEntry.Parse(line, seq);
        RawJsonEntries.Add(entry);
        while (RawJsonEntries.Count > MaxRawJsonEntries)
        {
            RawJsonEntries.RemoveAt(0);
        }

        RawJsonRailItems.Add(new RawJsonRailItem
        {
            Entry = entry,
            TooltipText = entry.TooltipText,
            IsLlmOutput = entry.IsLlmOutput
        });
        while (RawJsonRailItems.Count > 12)
        {
            RawJsonRailItems.RemoveAt(0);
        }

        OnPropertyChanged(nameof(HasRawJsonEntries));
        OnPropertyChanged(nameof(RawJsonCountText));
        OnPropertyChanged(nameof(RawJsonButtonLabel));
        RawJsonEntryAdded?.Invoke(entry);
    }
}
