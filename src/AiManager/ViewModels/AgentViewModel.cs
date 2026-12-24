using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class AgentViewModel : ObservableObject
{
    private readonly ConversationBuilder _builder = new();
    private readonly TodoListTracker _todoTracker = new();
    private readonly Action<Action> _dispatch;
    private readonly Action<AgentViewModel> _onChanged;
    private readonly Action<List<SlashCommandInfo>> _onSlashCommands;
    private readonly Action<List<ModelOptionInfo>>? _onAvailableModels;
    private readonly Func<AgentHostClient?>? _getHostClient;
    private readonly Func<(bool Enabled, int DelaySeconds)>? _getAutoApproveSettings;
    private readonly Func<AgentViewModel, Task>? _onModelSwitchNeedsRestart;
    private string? _pendingExpectedResolvedModel;
    private int _pendingSilentEffortTurns;
    private string? _queuedSilentEffortLevel;
    private readonly Dictionary<string, (string ToolName, string Target)> _toolMetaById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Prompt, DateTimeOffset Timestamp)> _subagentPromptByToolUseId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _subagentParentByToolUseId = new(StringComparer.Ordinal);
    private readonly List<RunningShellHandle> _activeLocalShells = [];
    private readonly List<PermissionPromptItem> _pendingPermissions = [];
    private const int MaxLocalShellOutputChars = 64 * 1024;
    private const int MaxRawJsonEntries = 500;
    private int _rawJsonSequence;
    private ClaudeAgentProcess? _process;
    private bool _stoppingIntentional;
    private bool _hasExactContextWindow;
    private readonly Dictionary<string, int> _knownModelContextWindows = new(StringComparer.OrdinalIgnoreCase);
    private bool? _autoRemoteControlPreference;
    private bool _announceNextRemoteUrl;
    private bool _sendNextQueuedOnTurnEnd;
    private bool _deferredAutoDequeue;
    private bool _isReplayingHostBuffer;
    private string? _lastClaudePath;
    private bool _lastDisableHooks = true;
    private string? _lastDefaultPermissionMode;
    private IReadOnlyDictionary<string, string>? _lastGlobalEnvironment;
    private bool _lastEnableChrome = true;
    private bool? _lastAutoRemoteControl;
    private string _draftInput = string.Empty;
    private SlashCommandItem? _activeSlashCommandItem;
    private int _activeSlashItemIndex = -1;
    private readonly HashSet<string> _restoredExpandedSubagentIds;
    private readonly HashSet<string> _dismissedSubagentIds;
    private bool _restoreExpandedWhenSubagentsAppear;
    private bool _isAutoCollapsingSubagents;
    private bool _isLoadingTranscript;
    private bool _isSyncingSubagentPersistence;
    private CancellationTokenSource? _interruptAckGraceCts;

    public TimeSpan InterruptAckGraceDelay { get; set; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan AutoApproveTickInterval { get; set; } = TimeSpan.FromSeconds(1);
    public Func<DateTimeOffset> UtcNowProvider { get; set; } = static () => DateTimeOffset.UtcNow;
    public DateTimeOffset? LastCacheActivityUtc { get; private set; }
    public TimeSpan CacheTtl { get; private set; } = PromptCacheHelper.DefaultTtl;

    public AgentViewModel(
        AgentRecord record,
        Action<AgentViewModel> onChanged,
        Action<List<SlashCommandInfo>> onSlashCommands,
        Action<Action>? dispatch = null,
        Action<List<ModelOptionInfo>>? onAvailableModels = null,
        Func<AgentHostClient?>? getHostClient = null,
        Func<(bool Enabled, int DelaySeconds)>? getAutoApproveSettings = null,
        Func<AgentViewModel, Task>? onModelSwitchNeedsRestart = null)
    {
        Record = record;
        _onChanged = onChanged;
        _onSlashCommands = onSlashCommands;
        _onAvailableModels = onAvailableModels;
        _getHostClient = getHostClient;
        _getAutoApproveSettings = getAutoApproveSettings;
        _onModelSwitchNeedsRestart = onModelSwitchNeedsRestart;
        _dispatch = dispatch ?? (action => Dispatcher.UIThread.Post(action));
        _name = record.Name;
        _description = record.Description;
        _sessionId = record.SessionId;
        _permissionMode = record.PermissionMode;
        _modelName = record.Model;
        _effortLevel = NormalizeEffortLevel(record.EffortLevel);
        _notes = record.Notes ?? string.Empty;
        _draftInput = record.DraftInput ?? string.Empty;
        _isViewed = record.IsViewed;
        _showCompletedSubagents = record.ShowCompletedSubagents;
        _isSubagentsExpanded = record.IsSubagentsExpanded;
        _restoreExpandedWhenSubagentsAppear = record.IsSubagentsExpanded;
        _restoredExpandedSubagentIds = record.ExpandedSubagentIds is { Count: > 0 }
            ? new HashSet<string>(record.ExpandedSubagentIds, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        _dismissedSubagentIds = record.DismissedSubagentIds is { Count: > 0 }
            ? new HashSet<string>(record.DismissedSubagentIds, StringComparer.Ordinal)
            : new HashSet<string>(StringComparer.Ordinal);
        _status = record.Status == AgentStatus.Working ? AgentStatus.Done : record.Status;
        RefreshGitBranch();
        Terminal = new BuiltInTerminalViewModel(record.WorkingDirectory, _dispatch);
        Terminal.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(BuiltInTerminalViewModel.IsRunning))
            {
                OnPropertyChanged(nameof(TerminalButtonLabel));
                OnPropertyChanged(nameof(IsTerminalActive));
                OnPropertyChanged(nameof(TerminalStatusBadge));
                OnPropertyChanged(nameof(HasTerminalStatusBadge));
            }
        };
        Items.CollectionChanged += OnItemsCollectionChanged;
        Subagents.CollectionChanged += (_, _) => RefreshVisibleSubagents();
        BackgroundTasks.CollectionChanged += (_, _) => RefreshVisibleBackgroundTasks();
    }

    public AgentRecord Record { get; }
    public BuiltInTerminalViewModel Terminal { get; }
    public string Id => Record.Id;
    public string WorkingDirectory => Record.WorkingDirectory;
    public string FolderShortName => GetFolderShortName(Record.WorkingDirectory);

    public ObservableCollection<ConversationItem> Items { get; } = [];
    public ObservableCollection<SubagentViewModel> Subagents { get; } = [];
    public ObservableCollection<SubagentViewModel> VisibleSubagents { get; } = [];
    public ObservableCollection<SubagentViewModel> FlatVisibleSubagents { get; } = [];
    public ObservableCollection<SubagentViewModel> ActiveFlatSubagents { get; } = [];
    public ObservableCollection<SubagentViewModel> CompletedFlatSubagents { get; } = [];
    public ObservableCollection<AgentViewModel> Forks { get; } = [];
    public ObservableCollection<BackgroundTaskViewModel> BackgroundTasks { get; } = [];
    public ObservableCollection<BackgroundTaskViewModel> VisibleBackgroundTasks { get; } = [];
    public ObservableCollection<UserMessageDotViewModel> UserMessageDots { get; } = [];
    public ObservableCollection<QueuedMessageItem> QueuedMessages { get; } = [];
    public ObservableCollection<RawJsonEntry> RawJsonEntries { get; } = [];
    public ObservableCollection<RawJsonRailItem> RawJsonRailItems { get; } = [];
    public ObservableCollection<BlockedPermissionRecord> BlockedPermissions { get; } = [];
    public bool HasRawJsonEntries => RawJsonEntries.Count > 0;
    public string RawJsonCountText => RawJsonEntries.Count.ToString();
    public string RawJsonButtonLabel => HasRawJsonEntries ? $"raw json ({RawJsonEntries.Count})" : "raw json";
    public bool HasBlockedPermissions => BlockedPermissions.Count > 0;
    public string BlockedPermissionsCountText => BlockedPermissions.Count.ToString();
    public string PermissionsButtonLabel => BlockedPermissions.Count > 0 ? $"permissions ({BlockedPermissions.Count})" : "permissions";
    public event Action<RawJsonEntry>? RawJsonEntryAdded;
    public event Action? BlockedPermissionsChanged;

    [ObservableProperty]
    private bool _showCompletedSubagents;

    [ObservableProperty]
    private bool _showCompletedTasks;

    partial void OnShowCompletedSubagentsChanged(bool value)
    {
        Record.ShowCompletedSubagents = value;
        NotifySubagentsSummaryChanged();
        if (!_isLoadingTranscript)
        {
            _onChanged(this);
        }
    }

    partial void OnIsSubagentsExpandedChanged(bool value)
    {
        if (_isAutoCollapsingSubagents)
        {
            return;
        }

        _restoreExpandedWhenSubagentsAppear = false;
        Record.IsSubagentsExpanded = value;
        if (!_isLoadingTranscript)
        {
            _onChanged(this);
        }
    }

    partial void OnShowCompletedTasksChanged(bool value) => NotifyTasksChanged();

    public bool HasQueuedMessages => QueuedMessages.Count > 0;
    public string QueuedHeaderText => QueuedMessages.Count == 1 ? "1 queued" : $"{QueuedMessages.Count} queued";
    public string QueuedSubheaderText
    {
        get
        {
            if (QueuedMessages.Any(q => q.IsEditing))
            {
                return Status != AgentStatus.Working
                    ? "turn finished \u00b7 save to send"
                    : "paused while editing \u00b7 enter to save \u00b7 esc to cancel";
            }

            return Status != AgentStatus.Working
                ? "ready \u00b7 click send now to send"
                : "sends when current turn finishes";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    [NotifyPropertyChangedFor(nameof(HasExpandedSubagents))]
    private bool _isSubagentsExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ForksExpandChevron))]
    [NotifyPropertyChangedFor(nameof(HasExpandedForks))]
    private bool _isForksExpanded = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFork))]
    [NotifyPropertyChangedFor(nameof(ForkedFromLabel))]
    private AgentViewModel? _parentAgent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGitBranch))]
    private string? _gitBranch;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PermissionModeLabel))]
    private string? _permissionMode;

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
    [NotifyPropertyChangedFor(nameof(EffortLevelLabel))]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private string? _effortLevel;

    [ObservableProperty]
    private bool _supportsEffort = true;

    public string EffortLevelLabel => FormatEffortLabel(EffortLevel);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ContextTooltip))]
    private double _totalCostUsd;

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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderName))]
    [NotifyPropertyChangedFor(nameof(HeaderNameTooltip))]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    private string? _description;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BedrockLabel))]
    private bool _isBedrock;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(BedrockLabel))]
    private string? _bedrockRegion;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNotes))]
    [NotifyPropertyChangedFor(nameof(NotesButtonLabel))]
    private string _notes = string.Empty;

    [ObservableProperty]
    private bool _isNotesOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TerminalButtonLabel))]
    [NotifyPropertyChangedFor(nameof(IsTerminalActive))]
    [NotifyPropertyChangedFor(nameof(TerminalStatusBadge))]
    [NotifyPropertyChangedFor(nameof(HasTerminalStatusBadge))]
    private bool _isTerminalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorkingStatusText))]
    private bool _isCompacting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(WorkingStatusText))]
    private string? _activeSlashCommand;

    public string WorkingStatusText => IsCompacting
        ? "compacting conversation..."
        : !string.IsNullOrWhiteSpace(ActiveSlashCommand)
            ? $"running {ActiveSlashCommand}..."
            : "working";

    public bool HasRunningLocalShell => _activeLocalShells.Count > 0;

    public ConversationScrollState ScrollState { get; } = new();

    private readonly List<string> _sentPromptHistory = [];
    private bool _promptHistorySeeded;

    public void RecordSentPrompt(string prompt)
    {
        var trimmed = prompt.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        EnsurePromptHistorySeeded();
        if (_sentPromptHistory.Count > 0 &&
            string.Equals(_sentPromptHistory[^1], trimmed, StringComparison.Ordinal))
        {
            return;
        }

        _sentPromptHistory.Add(trimmed);
    }

    public IReadOnlyList<string> GetPromptHistory()
    {
        if (!_promptHistorySeeded)
        {
            var collected = CollectPromptsFromItems();
            if (collected.Count > 0)
            {
                return collected;
            }
        }

        return _sentPromptHistory;
    }

    private void EnsurePromptHistorySeeded()
    {
        if (_promptHistorySeeded)
        {
            return;
        }

        _promptHistorySeeded = true;
        foreach (var entry in CollectPromptsFromItems())
        {
            if (_sentPromptHistory.Count == 0 ||
                !string.Equals(_sentPromptHistory[^1], entry, StringComparison.Ordinal))
            {
                _sentPromptHistory.Add(entry);
            }
        }
    }

    private List<string> CollectPromptsFromItems()
    {
        var result = new List<string>();
        foreach (var item in Items)
        {
            string? text = item switch
            {
                UserMessageItem { IsSystemNotice: false } user => user.Text?.Trim(),
                LocalShellCommandItem shell when !string.IsNullOrWhiteSpace(shell.Command) => "!" + shell.Command.Trim(),
                _ => null
            };
            if (!string.IsNullOrEmpty(text) &&
                (result.Count == 0 || !string.Equals(result[^1], text, StringComparison.Ordinal)))
            {
                result.Add(text);
            }
        }

        foreach (var queued in QueuedMessages)
        {
            var text = queued.Text?.Trim();
            if (!string.IsNullOrEmpty(text) &&
                (result.Count == 0 || !string.Equals(result[^1], text, StringComparison.Ordinal)))
            {
                result.Add(text);
            }
        }

        return result;
    }

    public string DraftInput
    {
        get => _draftInput;
        set
        {
            var next = value ?? string.Empty;
            if (_draftInput == next)
            {
                return;
            }

            _draftInput = next;
            Record.DraftInput = string.IsNullOrEmpty(next) ? null : next;
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteControlButtonLabel))]
    [NotifyPropertyChangedFor(nameof(RemoteControlTooltip))]
    [NotifyPropertyChangedFor(nameof(IsRemoteControlActive))]
    [NotifyPropertyChangedFor(nameof(RemoteControlStatusBadge))]
    [NotifyPropertyChangedFor(nameof(HasRemoteControlStatusBadge))]
    private bool _isRemoteControlConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RemoteControlButtonLabel))]
    [NotifyPropertyChangedFor(nameof(RemoteControlTooltip))]
    [NotifyPropertyChangedFor(nameof(IsRemoteControlActive))]
    [NotifyPropertyChangedFor(nameof(RemoteControlStatusBadge))]
    [NotifyPropertyChangedFor(nameof(HasRemoteControlStatusBadge))]
    private bool _isRemoteControlConnecting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasRemoteControlUrl))]
    [NotifyPropertyChangedFor(nameof(RemoteControlTooltip))]
    private string? _remoteControlUrl;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);
    public bool HasNotes => !string.IsNullOrWhiteSpace(Notes);
    public string NotesButtonLabel => HasNotes ? "notes \u25cf" : "notes";
    public string TerminalButtonLabel => Terminal.IsRunning ? "terminal \u25cf" : "terminal";
    public bool IsTerminalActive => Terminal.IsRunning || IsTerminalOpen;
    public string TerminalStatusBadge => Terminal.IsRunning ? "running" : IsTerminalOpen ? "open" : string.Empty;
    public bool HasTerminalStatusBadge => !string.IsNullOrEmpty(TerminalStatusBadge);
    public string RemoteControlStatusBadge => IsRemoteControlConnected ? "live" : IsRemoteControlConnecting ? "connecting" : string.Empty;
    public bool HasRemoteControlStatusBadge => !string.IsNullOrEmpty(RemoteControlStatusBadge);
    public string BedrockLabel => !string.IsNullOrWhiteSpace(BedrockRegion) ? $"bedrock \u00b7 {BedrockRegion}" : "bedrock";
    public bool HasRemoteControlUrl => !string.IsNullOrWhiteSpace(RemoteControlUrl);
    public bool IsRemoteControlActive => IsRemoteControlConnected || IsRemoteControlConnecting;
    public string RemoteControlButtonLabel => IsRemoteControlConnected
        ? "remote \u25cf"
        : IsRemoteControlConnecting ? "remote \u25d0" : "remote";
    public string RemoteControlTooltip =>
        IsRemoteControlConnected && HasRemoteControlUrl
            ? $"remote control connected\n{RemoteControlUrl}\nclick to open, copy, or disconnect"
            : IsRemoteControlConnected
                ? "remote control connected\nclick for options"
                : IsRemoteControlConnecting
                    ? "connecting remote control..."
                    : "turn on Claude Remote Control";
    public bool HasSessionId => !string.IsNullOrWhiteSpace(SessionId);
    public const int HeaderNameMaxLength = 32;

    public string HeaderName => FormatHeaderName(Name);
    public string? HeaderNameTooltip => IsHeaderNameTruncated(Name) ? Name : null;

    public static bool IsHeaderNameTruncated(string? name) =>
        !string.IsNullOrEmpty(name) && name.Length > HeaderNameMaxLength;

    public static string FormatHeaderName(string? name)
    {
        if (string.IsNullOrEmpty(name))
        {
            return string.Empty;
        }

        if (name.Length <= HeaderNameMaxLength)
        {
            return name;
        }

        return name[..(HeaderNameMaxLength - 3)].TrimEnd() + "...";
    }

    public bool IsFork => Record.IsFork || ParentAgent is not null || !string.IsNullOrWhiteSpace(Record.ParentAgentId);
    public bool HasForks => Forks.Count > 0;
    public bool HasExpandedForks => Forks.Count > 0 && IsForksExpanded;
    public string ForksExpandChevron => IsForksExpanded ? "\u25be" : "\u25b8";
    public string ForkCountText => Forks.Count > 0 ? Forks.Count.ToString() : string.Empty;
    public string ForkedFromLabel => ParentAgent is not null ? $"\u21b3 {ParentAgent.Name}" : string.Empty;
    public bool HasGitBranch => !string.IsNullOrWhiteSpace(GitBranch);
    public bool IsProcessRunning => _process is { IsRunning: true };
    public string PermissionModeLabel => FormatPermissionMode(PermissionMode);
    public bool HasSubagents => Subagents.Count > 0;
    public int ActiveSubagentsCount => Subagents.Count(s => !s.IsDone);
    public bool HasActiveSubagents => ActiveFlatSubagents.Count > 0;
    public string ActiveSubagentsCountText => ActiveFlatSubagents.Count.ToString();
    public int CompletedSubagentsCount => Subagents.Count(s => s.IsDone);
    public string CompletedSubagentsCountText => CompletedFlatSubagents.Count.ToString();
    public bool HasCompletedSubagents => CompletedSubagentsCount > 0;
    public bool HasVisibleSubagents => VisibleSubagents.Count > 0;
    public bool HasExpandedSubagents => VisibleSubagents.Count > 0 && IsSubagentsExpanded;
    public string ToggleCompletedSubagentsLabel => ShowCompletedSubagents
        ? "Hide finished subagents"
        : $"Show finished subagents ({CompletedSubagentsCount})";
    public bool HasBackgroundTasks => BackgroundTasks.Count > 0;
    public bool HasCompletedBackgroundTasks => BackgroundTasks.Any(t => !t.IsRunning);
    public bool HasVisibleBackgroundTasks => VisibleBackgroundTasks.Count > 0;
    public string ToggleCompletedTasksLabel => ShowCompletedTasks
        ? "hide done"
        : $"show done ({BackgroundTasks.Count(t => !t.IsRunning)})";
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UserMessageCounterText))]
    private int _totalUserMessages;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UserMessageCounterText))]
    private int _activeUserMessageNumber;

    public string UserMessageCounterText => TotalUserMessages > 0
        ? $"{Math.Clamp(ActiveUserMessageNumber, 1, TotalUserMessages)}/{TotalUserMessages}"
        : string.Empty;

    public bool HasUserMessageDots => UserMessageDots.Count > 0;
    public int RunningTasksCount => BackgroundTasks.Count(t => t.IsRunning);
    public bool HasRunningTasks => RunningTasksCount > 0;
    public string ShellCountText => BackgroundTasks.Count.ToString();
    public string TasksBadgeText
    {
        get
        {
            if (BackgroundTasks.Count == 0)
            {
                return string.Empty;
            }

            var source = HasRunningTasks
                ? BackgroundTasks.Where(t => t.IsRunning).ToList()
                : BackgroundTasks.ToList();

            var monitors = source.Count(t => t.KindLabel == "monitor");
            var shells = source.Count - monitors;
            var parts = new List<string>(2);
            if (shells > 0)
            {
                parts.Add(shells == 1 ? "1 shell" : $"{shells} shells");
            }

            if (monitors > 0)
            {
                parts.Add(monitors == 1 ? "1 monitor" : $"{monitors} monitors");
            }

            var joined = string.Join(" \u00b7 ", parts);
            return HasRunningTasks ? $"\u25d0 {joined}" : $"\u2713 {joined} done";
        }
    }
    public string ExpandChevron => IsSubagentsExpanded ? "\u25be" : "\u25b8";
    public string SubagentCountText => VisibleSubagents.Count > 0 ? VisibleSubagents.Count.ToString() : string.Empty;
    public string SubagentsHeaderText => VisibleSubagents.Count == 1 ? "1 subagent" : $"{VisibleSubagents.Count} subagents";
    public bool HasWorkingSubagent => Subagents.Any(s => s.IsWorking);
    public bool HasNeedsYouSubagent => Subagents.Any(s => s.IsNeedsYou);
    public bool HasHiddenCompletedSubagents => !ShowCompletedSubagents && CompletedSubagentsCount > 0;
    public string HiddenCompletedBadgeText => $"+{CompletedSubagentsCount} done";
    public bool HasSidebarSubagentChip => Subagents.Count > 0;
    public string SidebarSubagentChipText => HasNeedsYouSubagent
        ? Subagents.Count(s => s.IsNeedsYou).ToString()
        : HasWorkingSubagent
            ? ActiveSubagentsCount.ToString()
            : Subagents.Count.ToString();
    public string SidebarSubagentChipTooltip
    {
        get
        {
            if (Subagents.Count == 0)
            {
                return string.Empty;
            }

            var parts = new List<string>(3);
            var needsYou = Subagents.Count(s => s.IsNeedsYou);
            var working = Subagents.Count(s => s.IsWorking);
            var done = CompletedSubagentsCount;
            if (needsYou > 0)
            {
                parts.Add($"{needsYou} waiting");
            }

            if (working > 0)
            {
                parts.Add($"{working} working");
            }

            if (done > 0)
            {
                parts.Add($"{done} done");
            }

            var detail = parts.Count > 0 ? string.Join(" \u00b7 ", parts) : $"{Subagents.Count} subagents";
            return $"{detail} \u2014 click to open crew";
        }
    }
    public string SubagentsCrewSummary
    {
        get
        {
            if (Subagents.Count == 0)
            {
                return string.Empty;
            }

            var parts = new List<string>(3);
            var needsYou = Subagents.Count(s => s.IsNeedsYou);
            var working = Subagents.Count(s => s.IsWorking);
            var done = CompletedSubagentsCount;
            if (needsYou > 0)
            {
                parts.Add($"{needsYou} waiting");
            }

            if (working > 0)
            {
                parts.Add($"{working} working");
            }

            if (done > 0)
            {
                parts.Add($"{done} done");
            }

            return parts.Count > 0 ? string.Join(" \u00b7 ", parts) : $"{Subagents.Count} subagents";
        }
    }
    public string ShowDoneShortLabel => ShowCompletedSubagents ? "hide done" : $"show done ({CompletedSubagentsCount})";

    public const double ContextBarTrackWidth = 64.0;

    public int ContextRemainingTokens => Math.Max(0, ContextWindowTokens - ContextUsedTokens);
    public int ContextUsedPercent => ContextWindowTokens > 0
        ? (int)Math.Clamp(Math.Round(ContextUsedTokens * 100.0 / ContextWindowTokens), 0, 100)
        : 0;
    public int ContextRemainingPercent => Math.Max(0, 100 - ContextUsedPercent);
    public bool IsContextHigh => ContextUsedPercent >= 75;
    public double ContextBarWidth => ContextWindowTokens > 0
        ? Math.Clamp(ContextUsedTokens / (double)ContextWindowTokens, 0.0, 1.0) * ContextBarTrackWidth
        : 0.0;
    public string ContextShortText =>
        $"{FormatTokens(ContextUsedTokens)} / {FormatTokens(ContextWindowTokens)} \u00b7 {FormatTokens(ContextRemainingTokens)} left ({ContextRemainingPercent}%)";
    public string ShortModelLabel => FormatShortModel(ModelName);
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
        FormatTokens);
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

            if (!string.IsNullOrWhiteSpace(ModelName))
            {
                lines.Add($"model: {ModelName}");
            }

            lines.Add($"thinking: {NormalizeEffortLevel(EffortLevel) ?? "auto"}");

            if (TotalCostUsd > 0)
            {
                lines.Add($"cost: ${TotalCostUsd:0.0000}");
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

    public event Action? ConversationUpdated;
    public event Action<SubagentViewModel>? SubagentConversationUpdated;
    public event Action? CompactRequested;

    [RelayCommand]
    public void ToggleSubagentsExpanded()
    {
        if (Subagents.Count > 0)
        {
            IsSubagentsExpanded = !IsSubagentsExpanded;
        }
    }

    [RelayCommand]
    public void ToggleForksExpanded()
    {
        if (Forks.Count > 0)
        {
            IsForksExpanded = !IsForksExpanded;
        }
    }

    public void RefreshGitBranch()
    {
        GitBranch = GitBranchReader.ReadBranch(WorkingDirectory);
    }

    public void NotifyForksChanged()
    {
        OnPropertyChanged(nameof(HasForks));
        OnPropertyChanged(nameof(HasExpandedForks));
        OnPropertyChanged(nameof(ForkCountText));
    }

    [RelayCommand]
    public void ToggleNotes()
    {
        IsNotesOpen = !IsNotesOpen;
    }

    [RelayCommand]
    public void ToggleTerminal()
    {
        IsTerminalOpen = !IsTerminalOpen;
    }

    public void EnsureTerminalStarted(IReadOnlyDictionary<string, string>? globalEnvironment, int cols = 80, int rows = 24)
    {
        var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);
        Terminal.EnsureStarted(mergedEnv, cols, rows);
    }

    public void RestartTerminal(IReadOnlyDictionary<string, string>? globalEnvironment, int cols = 80, int rows = 24)
    {
        var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);
        Terminal.Restart(mergedEnv, cols, rows);
    }

    partial void OnNotesChanged(string value)
    {
        Record.Notes = string.IsNullOrWhiteSpace(value) ? null : value;
        _onChanged(this);
    }

    public void ApplyStartupInfo(
        IReadOnlyDictionary<string, string>? globalEnvironment,
        string? defaultPermissionMode,
        IReadOnlyList<ModelOptionInfo>? availableModels = null,
        string? claudeRootOverride = null,
        string? userProfileOverride = null,
        Func<string, string?>? getProcessEnv = null)
    {
        var settings = ClaudeSettingsReader.Read(WorkingDirectory, claudeRootOverride);
        IsBedrock = BedrockHelper.IsBedrockEnabled(Record.Environment, globalEnvironment, settings.Env, getProcessEnv);
        BedrockRegion = IsBedrock
            ? BedrockHelper.GetEffectiveAwsRegion(Record.Environment, globalEnvironment, settings.Env, getProcessEnv, userProfileOverride)
            : null;

        if (string.IsNullOrWhiteSpace(PermissionMode))
        {
            var effectiveMode = !string.IsNullOrWhiteSpace(Record.PermissionMode)
                ? Record.PermissionMode
                : (!string.IsNullOrWhiteSpace(defaultPermissionMode) ? defaultPermissionMode : settings.DefaultPermissionMode);
            if (!string.IsNullOrWhiteSpace(effectiveMode))
            {
                PermissionMode = effectiveMode;
            }
        }

        if (string.IsNullOrWhiteSpace(ModelName) || IsModelAlias(ModelName))
        {
            var candidate = !string.IsNullOrWhiteSpace(Record.Model)
                ? Record.Model
                : (BedrockHelper.GetEffectiveEnvValue("ANTHROPIC_MODEL", Record.Environment, globalEnvironment, settings.Env, getProcessEnv)
                   ?? settings.DefaultModel
                   ?? "default");

            var resolved = ResolveModelCandidate(candidate, availableModels);
            if (!string.IsNullOrWhiteSpace(resolved))
            {
                ModelName = resolved;
                if (!_hasExactContextWindow)
                {
                    ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(resolved);
                }
            }
        }

        if (string.IsNullOrWhiteSpace(EffortLevel))
        {
            EffortLevel = NormalizeEffortLevel(Record.EffortLevel)
                ?? NormalizeEffortLevel(BedrockHelper.GetEffectiveEnvValue("CLAUDE_CODE_EFFORT_LEVEL", Record.Environment, globalEnvironment, settings.Env, getProcessEnv))
                ?? NormalizeEffortLevel(settings.EffortLevel)
                ?? "auto";
        }

        if (availableModels is not null)
        {
            var matchedModel = availableModels.FirstOrDefault(m =>
                (!string.IsNullOrWhiteSpace(ModelName) &&
                 (string.Equals(m.ResolvedModel, ModelName.Trim(), StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(m.Value, ModelName.Trim(), StringComparison.OrdinalIgnoreCase))) ||
                (!string.IsNullOrWhiteSpace(Record.Model) &&
                 (string.Equals(m.ResolvedModel, Record.Model.Trim(), StringComparison.OrdinalIgnoreCase) ||
                  string.Equals(m.Value, Record.Model.Trim(), StringComparison.OrdinalIgnoreCase))));
            if (matchedModel is not null)
            {
                SupportsEffort = matchedModel.SupportsEffort;
            }
        }
    }

    public static string? NormalizeEffortLevel(string? level)
    {
        if (string.IsNullOrWhiteSpace(level))
        {
            return null;
        }

        return level.Trim().ToLowerInvariant() switch
        {
            "low" => "low",
            "medium" => "medium",
            "high" => "high",
            "xhigh" => "xhigh",
            "max" => "max",
            "auto" => "auto",
            _ => null
        };
    }

    public static string FormatEffortLabel(string? level)
    {
        return $"thinking: {NormalizeEffortLevel(level) ?? "auto"}";
    }

    internal static bool IsModelAlias(string model)
    {
        var m = model.Trim().ToLowerInvariant();
        return m is "default" or "opus" or "sonnet" or "haiku" or "fable";
    }

    private static string? ResolveModelCandidate(string candidate, IReadOnlyList<ModelOptionInfo>? availableModels)
    {
        if (string.IsNullOrWhiteSpace(candidate))
        {
            return null;
        }

        var trimmed = candidate.Trim();
        if (availableModels is not null)
        {
            foreach (var opt in availableModels)
            {
                if (string.Equals(opt.Value, trimmed, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(opt.ResolvedModel, trimmed, StringComparison.OrdinalIgnoreCase))
                {
                    return !string.IsNullOrWhiteSpace(opt.ResolvedModel) ? opt.ResolvedModel : opt.Value;
                }
            }
        }

        return string.Equals(trimmed, "default", StringComparison.OrdinalIgnoreCase) ? null : trimmed;
    }

    [RelayCommand]
    private void RequestCompact()
    {
        CompactRequested?.Invoke();
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSessionId))]
    private string? _sessionId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    [NotifyPropertyChangedFor(nameof(IsNeedsYou))]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(IsDone))]
    [NotifyPropertyChangedFor(nameof(IsDoneUnviewed))]
    [NotifyPropertyChangedFor(nameof(IsDoneViewed))]
    [NotifyPropertyChangedFor(nameof(QueuedSubheaderText))]
    private AgentStatus _status;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    [NotifyPropertyChangedFor(nameof(IsDoneUnviewed))]
    [NotifyPropertyChangedFor(nameof(IsDoneViewed))]
    private bool _isViewed = true;

    [ObservableProperty]
    private PermissionPromptItem? _pendingPermission;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingQuestion))]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    private AskUserQuestionPromptItem? _pendingQuestion;

    public bool HasPendingQuestion => PendingQuestion is { IsResolved: false };

    [ObservableProperty]
    private bool _isInExternalTerminal;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ErrorMessageSingleLine))]
    private string? _errorMessage;

    public string? ErrorMessageSingleLine => FormatSingleLineText(ErrorMessage);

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

    public static string? FormatSingleLineText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var parts = text.Split(['\r', '\n', '\t', ' '], StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 0 ? null : string.Join(' ', parts);
    }

    [ObservableProperty]
    private bool _isSelected;

    public string StatusSymbol => Status switch
    {
        AgentStatus.NeedsYou => HasPendingQuestion ? "?" : "\u25cf",
        AgentStatus.Working => "\u25d0",
        _ => IsViewed ? "\u25cb" : "\u2713"
    };

    public bool IsNeedsYou => Status == AgentStatus.NeedsYou;
    public bool IsWorking => Status == AgentStatus.Working;
    public bool IsDone => Status == AgentStatus.Done;
    public bool IsDoneUnviewed => Status == AgentStatus.Done && !IsViewed;
    public bool IsDoneViewed => Status == AgentStatus.Done && IsViewed;

    public void MarkViewed()
    {
        if (Status == AgentStatus.Done && !IsViewed)
        {
            IsViewed = true;
            Record.IsViewed = true;
            Record.LastViewedAtUtc = DateTimeOffset.UtcNow;
            _onChanged(this);
        }
    }

    public void LoadTranscriptFromDisk(string? projectsDirOverride = null)
    {
        if (string.IsNullOrWhiteSpace(SessionId))
        {
            return;
        }

        var path = PlatformPaths.FindTranscriptPath(WorkingDirectory, SessionId, projectsDirOverride);
        if (path is null)
        {
            return;
        }

        _isLoadingTranscript = true;
        try
        {
            LoadTranscriptFromPath(path);
            LoadHistoricalSubagentsFromDisk(path);
            RefreshGitBranch();
        }
        finally
        {
            _isLoadingTranscript = false;
        }
    }

    public void LoadTranscriptFromPath(string transcriptPath)
    {
        if (!File.Exists(transcriptPath))
        {
            return;
        }

        BackgroundTasks.Clear();
        _toolMetaById.Clear();
        _subagentPromptByToolUseId.Clear();
        _subagentParentByToolUseId.Clear();
        BlockedPermissions.Clear();
        OnPropertyChanged(nameof(HasBlockedPermissions));
        OnPropertyChanged(nameof(PermissionsButtonLabel));
        BlockedPermissionsChanged?.Invoke();
        RawJsonEntries.Clear();
        RawJsonRailItems.Clear();
        _todoTracker.Clear();
        IsTodoPanelDismissed = false;
        NotifyTodoStateChanged();
        Interlocked.Exchange(ref _rawJsonSequence, 0);
        _hasExactContextWindow = false;
        _knownModelContextWindows.Clear();
        ContextUsedTokens = 0;
        LastInputTokens = 0;
        LastCacheCreationTokens = 0;
        LastCacheReadTokens = 0;
        LastCacheActivityUtc = null;
        CacheTtl = PromptCacheHelper.DefaultTtl;
        TotalCostUsd = 0;
        ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(ModelName);
        var pendingLines = new Queue<string>(MaxRawJsonEntries + 1);
        var totalLines = 0;
        TranscriptLoader.LoadFromFile(transcriptPath, Items, _builder, ApplyMetadataEvent, line =>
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
        NotifyTasksChanged();
        ConversationUpdated?.Invoke();
    }

    private void ApplyMetadataEvent(ClaudeEvent ev)
    {
        switch (ev)
        {
            case SessionInitEvent initEv:
                if (!string.IsNullOrWhiteSpace(initEv.Model) && !IsSyntheticModel(initEv.Model))
                {
                    ModelName = initEv.Model;
                    if (TryResolveKnownContextWindow(initEv.Model, out var knownWindow))
                    {
                        _hasExactContextWindow = true;
                        ContextWindowTokens = knownWindow;
                    }
                    else if (!_hasExactContextWindow)
                    {
                        ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(initEv.Model);
                    }
                }

                if (!string.IsNullOrWhiteSpace(initEv.PermissionMode) &&
                    string.IsNullOrWhiteSpace(Record.PermissionMode))
                {
                    PermissionMode = initEv.PermissionMode;
                }
                break;

            case UsageUpdateEvent usageEv:
                if (!string.IsNullOrWhiteSpace(usageEv.ParentToolUseId))
                {
                    FindSubagent(usageEv.ParentToolUseId)?.ApplyUsageUpdate(usageEv);
                }
                else
                {
                    ApplyUsageUpdate(usageEv);
                }
                break;

            case CompactBoundaryEvent compactEv:
                if (!string.IsNullOrWhiteSpace(compactEv.ParentToolUseId))
                {
                    FindSubagent(compactEv.ParentToolUseId)?.ApplyCompactBoundary(compactEv);
                }
                else
                {
                    ApplyCompactBoundaryStats(compactEv);
                }
                break;

            case ToolUseEvent toolEv:
                _toolMetaById[toolEv.Entry.ToolUseId] = (toolEv.Entry.ToolName, toolEv.Entry.Target);
                if (toolEv.Entry.Category == ToolCategory.Subagent &&
                    !IsSubagentDismissed(toolEv.Entry.ToolUseId, null))
                {
                    if (!string.IsNullOrWhiteSpace(toolEv.Entry.SubagentPrompt))
                    {
                        _subagentPromptByToolUseId[toolEv.Entry.ToolUseId] = (toolEv.Entry.SubagentPrompt, toolEv.Timestamp);
                    }

                    if (!string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId))
                    {
                        _subagentParentByToolUseId[toolEv.Entry.ToolUseId] = toolEv.Entry.ParentToolUseId;
                    }
                }
                break;

            case TodoListReplacedEvent todoEv:
                if (!string.IsNullOrWhiteSpace(todoEv.ParentToolUseId))
                {
                    FindSubagent(todoEv.ParentToolUseId)?.ApplyTodoEvent(todoEv);
                }
                else
                {
                    _todoTracker.ApplyReplaced(todoEv.Todos);
                    IsTodoPanelDismissed = false;
                    NotifyTodoStateChanged();
                }
                break;

            case TaskItemCreatedEvent createTaskEv:
                if (!string.IsNullOrWhiteSpace(createTaskEv.ParentToolUseId))
                {
                    FindSubagent(createTaskEv.ParentToolUseId)?.ApplyTodoEvent(createTaskEv);
                }
                else
                {
                    _todoTracker.ApplyTaskCreated(createTaskEv.ToolUseId, createTaskEv.Subject, createTaskEv.ActiveForm);
                    IsTodoPanelDismissed = false;
                    NotifyTodoStateChanged();
                }
                break;

            case TaskItemUpdatedEvent updateTaskEv:
                if (!string.IsNullOrWhiteSpace(updateTaskEv.ParentToolUseId))
                {
                    FindSubagent(updateTaskEv.ParentToolUseId)?.ApplyTodoEvent(updateTaskEv);
                }
                else if (_todoTracker.ApplyTaskUpdated(updateTaskEv.TaskId, updateTaskEv.Status, updateTaskEv.Subject, updateTaskEv.ActiveForm))
                {
                    NotifyTodoStateChanged();
                }
                break;

            case ToolResultEvent resEv:
                if (!string.IsNullOrWhiteSpace(resEv.ParentToolUseId))
                {
                    FindSubagent(resEv.ParentToolUseId)?.ApplyTodoEvent(resEv);
                }
                else if (_todoTracker.ApplyTaskCreateResult(resEv.ToolUseId, resEv.Preview))
                {
                    NotifyTodoStateChanged();
                }

                if (resEv.IsError && ClaudePermissionsService.LooksLikePermissionError(resEv.Preview))
                {
                    var hasMeta = _toolMetaById.TryGetValue(resEv.ToolUseId, out var meta);
                    RecordBlockedPermission(
                        hasMeta ? meta.ToolName : "Tool",
                        hasMeta ? meta.Target : string.Empty,
                        resEv.Preview ?? string.Empty,
                        resEv.ToolUseId,
                        DateTimeOffset.UtcNow);
                }

                if (!string.IsNullOrWhiteSpace(resEv.BackgroundTaskId) || !string.IsNullOrWhiteSpace(resEv.BackgroundOutputFile))
                {
                    var task = GetOrCreateBackgroundTask(
                        resEv.BackgroundTaskId ?? resEv.ToolUseId,
                        resEv.ToolUseId,
                        "local_bash",
                        string.Empty,
                        null,
                        resEv.BackgroundOutputFile,
                        DateTimeOffset.UtcNow);
                    task.Status = "completed";
                }
                break;

            case PermissionDenialsEvent denialsEv:
                foreach (var denial in denialsEv.Denials)
                {
                    RecordBlockedPermission(
                        denial.ToolName,
                        denial.Target,
                        denial.Reason,
                        denial.ToolUseId,
                        denialsEv.Timestamp);
                }
                break;

            case SubagentUpdatedEvent updatedEv:
                var existing = FindBackgroundTask(updatedEv.TaskId) ?? FindBackgroundTask(updatedEv.ToolUseId);
                if (existing is not null)
                {
                    existing.Status = updatedEv.Status;
                    if (!string.IsNullOrWhiteSpace(updatedEv.Summary))
                    {
                        existing.Summary = updatedEv.Summary;
                    }

                    if (!string.IsNullOrWhiteSpace(updatedEv.OutputFile))
                    {
                        existing.OutputFile = updatedEv.OutputFile;
                    }
                }
                break;
        }
    }

    public async Task EnsureProcessStartedAsync(
        string claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null)
    {
        if (_process is { IsRunning: true })
        {
            return;
        }

        if (!Directory.Exists(WorkingDirectory))
        {
            throw new DirectoryNotFoundException($"Directory not found: {WorkingDirectory}");
        }

        _autoRemoteControlPreference = autoRemoteControl;
        _stoppingIntentional = false;
        var proc = new ClaudeAgentProcess(_getHostClient?.Invoke(), Id);
        proc.EventReceived += HandleClaudeEvent;
        proc.RawLineReceived += HandleRawJsonLine;
        proc.Exited += HandleProcessExited;
        _process = proc;

        var effectiveMode = !string.IsNullOrWhiteSpace(Record.PermissionMode)
            ? Record.PermissionMode
            : defaultPermissionMode;
        var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);

        await proc.StartAsync(claudePath, WorkingDirectory, SessionId, disableHooks, false, effectiveMode, mergedEnv, enableChrome, Record.Model, Record.EffortLevel);
        OnPropertyChanged(nameof(IsProcessRunning));
    }

    public async Task StartForkedProcessAsync(
        string claudePath,
        string sourceSessionId,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null)
    {
        if (_process is { IsRunning: true })
        {
            return;
        }

        if (!Directory.Exists(WorkingDirectory))
        {
            throw new DirectoryNotFoundException($"Directory not found: {WorkingDirectory}");
        }

        _autoRemoteControlPreference = autoRemoteControl;
        _stoppingIntentional = false;
        var proc = new ClaudeAgentProcess(_getHostClient?.Invoke(), Id);
        proc.EventReceived += HandleClaudeEvent;
        proc.RawLineReceived += HandleRawJsonLine;
        proc.Exited += HandleProcessExited;
        _process = proc;

        var effectiveMode = !string.IsNullOrWhiteSpace(Record.PermissionMode)
            ? Record.PermissionMode
            : defaultPermissionMode;
        var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);

        await proc.StartAsync(claudePath, WorkingDirectory, sourceSessionId, disableHooks, true, effectiveMode, mergedEnv, enableChrome, Record.Model, Record.EffortLevel);
        OnPropertyChanged(nameof(IsProcessRunning));
    }

    public async Task SetPermissionModeAsync(string mode)
    {
        var normalized = string.IsNullOrWhiteSpace(mode) ? null : mode.Trim();
        PermissionMode = normalized;
        Record.PermissionMode = normalized;
        SyncRecord();

        if (_process is { IsRunning: true } && normalized is not null)
        {
            try
            {
                await _process.SendSetPermissionModeAsync(normalized);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }
    }

    public async Task SetModelAsync(string modelValue, string? resolvedModel = null)
    {
        if (string.IsNullOrWhiteSpace(modelValue))
        {
            return;
        }

        var cleanValue = modelValue.Trim();
        var isDefault = string.Equals(cleanValue, "default", StringComparison.OrdinalIgnoreCase);
        Record.Model = isDefault ? null : cleanValue;
        ModelName = !string.IsNullOrWhiteSpace(resolvedModel)
            ? resolvedModel
            : (isDefault ? null : cleanValue);

        if (!string.IsNullOrWhiteSpace(ModelName))
        {
            _hasExactContextWindow = false;
            ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(ModelName);
        }

        SyncRecord();

        if (_process is { IsRunning: true })
        {
            _pendingExpectedResolvedModel = !isDefault && !string.IsNullOrWhiteSpace(resolvedModel)
                ? resolvedModel.Trim()
                : null;
            try
            {
                await _process.SendSetModelAsync(cleanValue);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }
        else
        {
            _pendingExpectedResolvedModel = null;
        }
    }

    public async Task SetEffortLevelAsync(string effortLevel)
    {
        var normalized = NormalizeEffortLevel(effortLevel);
        if (normalized is null)
        {
            return;
        }

        Record.EffortLevel = normalized;
        EffortLevel = normalized;
        SyncRecord();

        if (_process is { IsRunning: true })
        {
            if (Status == AgentStatus.Working)
            {
                _queuedSilentEffortLevel = normalized;
                return;
            }

            await SendSilentEffortSafeAsync(normalized);
        }
    }

    private async Task SendSilentEffortSafeAsync(string normalized)
    {
        if (_process is not { IsRunning: true })
        {
            return;
        }

        _pendingSilentEffortTurns++;
        try
        {
            await _process.SendSilentEffortAsync(normalized);
        }
        catch (Exception ex)
        {
            _pendingSilentEffortTurns = Math.Max(0, _pendingSilentEffortTurns - 1);
            ErrorMessage = ex.Message;
        }
    }

    public async Task RestartProcessAsync(
        string? claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null)
    {
        await StopProcessAsync();
        if (!string.IsNullOrWhiteSpace(claudePath) && !string.IsNullOrWhiteSpace(SessionId))
        {
            await EnsureProcessStartedAsync(claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl);
        }
    }

    public async Task SetRemoteControlAsync(
        bool enabled,
        string? claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool announceUrl = false)
    {
        if (enabled && IsBedrock)
        {
            ErrorMessage = "Remote Control is not available on Bedrock sessions";
            return;
        }

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(claudePath))
            {
                ErrorMessage = "claude CLI not found on PATH";
                return;
            }

            _announceNextRemoteUrl = announceUrl;
            ErrorMessage = null;

            if (IsRemoteControlConnected)
            {
                if (announceUrl && !string.IsNullOrWhiteSpace(RemoteControlUrl))
                {
                    _announceNextRemoteUrl = false;
                    Items.Add(new UserMessageItem
                    {
                        Text = $"remote control connected: {RemoteControlUrl}",
                        IsSystemNotice = true,
                        Timestamp = DateTimeOffset.UtcNow
                    });
                    ConversationUpdated?.Invoke();
                }

                return;
            }

            IsRemoteControlConnecting = true;
            try
            {
                await EnsureProcessStartedAsync(claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl: false);
                if (_process is { IsRunning: true })
                {
                    await _process.SendRemoteControlAsync(true);
                }
            }
            catch (Exception ex)
            {
                IsRemoteControlConnecting = false;
                _announceNextRemoteUrl = false;
                ErrorMessage = ex.Message;
            }

            return;
        }

        _announceNextRemoteUrl = false;
        if (_process is { IsRunning: true })
        {
            try
            {
                await _process.SendRemoteControlAsync(false);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }

        IsRemoteControlConnected = false;
        IsRemoteControlConnecting = false;
        RemoteControlUrl = null;
        if (announceUrl)
        {
            Items.Add(new UserMessageItem
            {
                Text = "remote control disconnected",
                IsSystemNotice = true,
                Timestamp = DateTimeOffset.UtcNow
            });
            ConversationUpdated?.Invoke();
        }
    }

    private bool IsSubagentDismissed(string? toolUseId, string? taskId)
    {
        return (!string.IsNullOrWhiteSpace(toolUseId) && _dismissedSubagentIds.Contains(toolUseId)) ||
               (!string.IsNullOrWhiteSpace(taskId) && _dismissedSubagentIds.Contains(taskId));
    }

    private void RecordDismissedSubagentKeys(SubagentViewModel subagent)
    {
        var changed = false;
        if (!string.IsNullOrWhiteSpace(subagent.ToolUseId) && _dismissedSubagentIds.Add(subagent.ToolUseId))
        {
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(subagent.TaskId) && _dismissedSubagentIds.Add(subagent.TaskId))
        {
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(subagent.TranscriptFilePath))
        {
            var fileName = Path.GetFileNameWithoutExtension(subagent.TranscriptFilePath);
            var derivedTaskId = fileName.StartsWith("agent-", StringComparison.Ordinal) ? fileName[6..] : fileName;
            if (!string.IsNullOrWhiteSpace(derivedTaskId) && _dismissedSubagentIds.Add(derivedTaskId))
            {
                changed = true;
            }
        }

        if (changed)
        {
            Record.DismissedSubagentIds = _dismissedSubagentIds.Count > 0
                ? _dismissedSubagentIds.OrderBy(x => x, StringComparer.Ordinal).ToList()
                : null;
        }

        if (!string.IsNullOrWhiteSpace(subagent.ToolUseId))
        {
            _restoredExpandedSubagentIds.Remove(subagent.ToolUseId);
        }

        if (!string.IsNullOrWhiteSpace(subagent.TaskId))
        {
            _restoredExpandedSubagentIds.Remove(subagent.TaskId);
        }

        if (Record.ExpandedSubagentIds is { Count: > 0 } expanded)
        {
            expanded.RemoveAll(id =>
                (!string.IsNullOrWhiteSpace(subagent.ToolUseId) && string.Equals(id, subagent.ToolUseId, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(subagent.TaskId) && string.Equals(id, subagent.TaskId, StringComparison.Ordinal)));
            Record.ExpandedSubagentIds = expanded.Count > 0 ? expanded : null;
        }
    }

    public void MergeDismissedSubagentIds(IEnumerable<string>? ids)
    {
        if (ids is null)
        {
            return;
        }

        var changed = false;
        foreach (var id in ids)
        {
            if (!string.IsNullOrWhiteSpace(id) && _dismissedSubagentIds.Add(id))
            {
                changed = true;
            }
        }

        if (changed)
        {
            Record.DismissedSubagentIds = _dismissedSubagentIds.OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
    }

    public void RemoveSubagent(SubagentViewModel subagent)
    {
        RecordDismissedSubagentKeys(subagent);

        foreach (var child in Subagents)
        {
            if (ReferenceEquals(child, subagent) || string.IsNullOrWhiteSpace(child.ParentSubagentId))
            {
                continue;
            }

            if ((!string.IsNullOrWhiteSpace(subagent.ToolUseId) &&
                 string.Equals(child.ParentSubagentId, subagent.ToolUseId, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(subagent.TaskId) &&
                 string.Equals(child.ParentSubagentId, subagent.TaskId, StringComparison.Ordinal)))
            {
                child.ParentSubagentId = subagent.ParentSubagentId;
            }
        }

        if (Subagents.Remove(subagent))
        {
            subagent.PropertyChanged -= OnSubagentPropertyChanged;
            if (Subagents.Count == 0)
            {
                IsSubagentsExpanded = false;
            }

            NotifySubagentsSummaryChanged();
            _onChanged(this);
        }
    }

    public bool RemoveBackgroundTask(BackgroundTaskViewModel task)
    {
        if (!BackgroundTasks.Remove(task))
        {
            return false;
        }

        NotifyTasksChanged();
        return true;
    }

    public int ClearCompletedBackgroundTasks()
    {
        var removed = 0;
        for (var i = BackgroundTasks.Count - 1; i >= 0; i--)
        {
            if (!BackgroundTasks[i].IsRunning)
            {
                BackgroundTasks.RemoveAt(i);
                removed++;
            }
        }

        if (removed > 0)
        {
            NotifyTasksChanged();
        }

        return removed;
    }

    public void CleanupChildrenOnDelete()
    {
        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        var outputPaths = BackgroundTasks
            .Select(t => t.OutputFile)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var path in outputPaths)
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (full.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                {
                    File.Delete(full);
                }
            }
            catch
            {
            }
        }

        BackgroundTasks.Clear();
        VisibleBackgroundTasks.Clear();
        Subagents.Clear();
        VisibleSubagents.Clear();
        FlatVisibleSubagents.Clear();
        ActiveFlatSubagents.Clear();
        CompletedFlatSubagents.Clear();
        ShowCompletedTasks = false;
        ShowCompletedSubagents = false;
        IsSubagentsExpanded = false;
        _restoreExpandedWhenSubagentsAppear = false;
        Record.ExpandedSubagentIds = null;
        NotifyTasksChanged();
        NotifySubagentsSummaryChanged();
    }

    public async Task SendMessageAsync(
        string text,
        string? claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null,
        bool sendImmediately = false,
        string? slashDescription = null)
    {
        var trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        _lastClaudePath = claudePath;
        _lastDisableHooks = disableHooks;
        _lastDefaultPermissionMode = defaultPermissionMode;
        _lastGlobalEnvironment = globalEnvironment;
        _lastEnableChrome = enableChrome;
        _lastAutoRemoteControl = autoRemoteControl;

        if (Status == AgentStatus.Working)
        {
            var queued = new QueuedMessageItem
            {
                Id = Guid.NewGuid().ToString("N")[..10],
                Text = trimmed,
                SlashDescription = slashDescription,
                SendNowCallback = SendQueuedNowAsync,
                RemoveCallback = RemoveQueuedMessage,
                BeginEditCallback = BeginEditQueuedMessage,
                SaveEditCallback = SaveQueuedMessageEditAsync,
                CancelEditCallback = CancelQueuedMessageEdit
            };

            if (sendImmediately)
            {
                QueuedMessages.Insert(0, queued);
                NotifyQueueChanged();
                _sendNextQueuedOnTurnEnd = true;
                await InterruptAsync(recoverIfNoProcess: false);
            }
            else
            {
                QueuedMessages.Add(queued);
                NotifyQueueChanged();
            }

            return;
        }

        await DispatchMessageDirectAsync(trimmed, claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl, slashDescription);
    }

    public async Task SendQueuedNowAsync(QueuedMessageItem item)
    {
        var idx = QueuedMessages.IndexOf(item);
        if (idx < 0)
        {
            return;
        }

        ApplyActiveQueuedEditIfValid(item);
        _deferredAutoDequeue = false;

        if (Status == AgentStatus.Working)
        {
            if (idx > 0)
            {
                QueuedMessages.Move(idx, 0);
            }

            _sendNextQueuedOnTurnEnd = true;
            await InterruptAsync(recoverIfNoProcess: false);
            return;
        }

        QueuedMessages.RemoveAt(idx);
        NotifyQueueChanged();
        await DispatchMessageDirectAsync(
            item.Text,
            _lastClaudePath,
            _lastDisableHooks,
            _lastDefaultPermissionMode,
            _lastGlobalEnvironment,
            _lastEnableChrome,
            _lastAutoRemoteControl,
            item.SlashDescription);
    }

    public void BeginEditQueuedMessage(QueuedMessageItem item)
    {
        if (!QueuedMessages.Contains(item))
        {
            return;
        }

        foreach (var existing in QueuedMessages)
        {
            if (!ReferenceEquals(existing, item) && existing.IsEditing)
            {
                existing.EditText = existing.Text;
                existing.IsEditing = false;
            }
        }

        item.EditText = item.Text;
        item.IsEditing = true;
        NotifyQueueChanged();
    }

    public async Task SaveQueuedMessageEditAsync(QueuedMessageItem item)
    {
        if (!QueuedMessages.Contains(item))
        {
            return;
        }

        var trimmed = (item.EditText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        if (!string.Equals(trimmed, item.Text, StringComparison.Ordinal))
        {
            item.Text = trimmed;
            item.SlashDescription = null;
        }

        item.IsEditing = false;
        NotifyQueueChanged();
        await TryFlushDeferredQueueAsync();
    }

    public void CancelQueuedMessageEdit(QueuedMessageItem item)
    {
        if (!QueuedMessages.Contains(item))
        {
            return;
        }

        item.EditText = item.Text;
        item.IsEditing = false;
        _deferredAutoDequeue = false;
        NotifyQueueChanged();
    }

    public bool CancelAnyActiveQueuedEdit()
    {
        var editing = QueuedMessages.FirstOrDefault(q => q.IsEditing);
        if (editing is null)
        {
            return false;
        }

        CancelQueuedMessageEdit(editing);
        return true;
    }

    public void RemoveQueuedMessage(QueuedMessageItem item)
    {
        if (QueuedMessages.Remove(item))
        {
            item.IsEditing = false;
            if (QueuedMessages.Count == 0)
            {
                _deferredAutoDequeue = false;
            }

            NotifyQueueChanged();
            if (_deferredAutoDequeue &&
                Status != AgentStatus.Working &&
                QueuedMessages.Count > 0 &&
                !QueuedMessages[0].IsEditing)
            {
                _ = TryFlushDeferredQueueAsync();
            }
        }
    }

    private static void ApplyActiveQueuedEditIfValid(QueuedMessageItem item)
    {
        if (!item.IsEditing)
        {
            return;
        }

        var trimmed = (item.EditText ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(trimmed) && !string.Equals(trimmed, item.Text, StringComparison.Ordinal))
        {
            item.Text = trimmed;
            item.SlashDescription = null;
        }

        item.IsEditing = false;
    }

    private async Task TryFlushDeferredQueueAsync()
    {
        if (!_deferredAutoDequeue || Status == AgentStatus.Working || QueuedMessages.Count == 0 || QueuedMessages[0].IsEditing)
        {
            return;
        }

        _deferredAutoDequeue = false;
        var next = QueuedMessages[0];
        QueuedMessages.RemoveAt(0);
        NotifyQueueChanged();
        await DispatchMessageDirectAsync(
            next.Text,
            _lastClaudePath,
            _lastDisableHooks,
            _lastDefaultPermissionMode,
            _lastGlobalEnvironment,
            _lastEnableChrome,
            _lastAutoRemoteControl,
            next.SlashDescription);
    }

    private void NotifyQueueChanged()
    {
        OnPropertyChanged(nameof(HasQueuedMessages));
        OnPropertyChanged(nameof(QueuedHeaderText));
        OnPropertyChanged(nameof(QueuedSubheaderText));
    }

    public static bool TryParseBangCommand(string text, out string command)
    {
        command = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!trimmed.StartsWith('!'))
        {
            return false;
        }

        var rest = trimmed[1..].Trim();
        if (string.IsNullOrEmpty(rest))
        {
            return false;
        }

        command = rest;
        return true;
    }

    public async Task RunLocalShellCommandAsync(string command, IReadOnlyDictionary<string, string>? globalEnvironment)
    {
        var item = new LocalShellCommandItem
        {
            Command = command,
            WorkingDirectory = WorkingDirectory,
            IsRunning = true,
            IsExpanded = true,
            Timestamp = DateTimeOffset.UtcNow
        };

        Items.Add(item);
        ConversationUpdated?.Invoke();

        var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);
        var handle = LocalShellRunner.StartStreaming(
            command,
            WorkingDirectory,
            mergedEnv,
            trackCwd: false,
            closeStdinImmediately: true,
            line => _dispatch(() =>
            {
                var next = string.IsNullOrEmpty(item.Output)
                    ? line
                    : string.Concat(item.Output, Environment.NewLine, line);
                if (next.Length > MaxLocalShellOutputChars)
                {
                    var sliceStart = next.Length - MaxLocalShellOutputChars;
                    var nl = next.IndexOf('\n', sliceStart);
                    next = nl >= 0 && nl + 1 < next.Length ? next[(nl + 1)..] : next[sliceStart..];
                }

                item.Output = next;
                ConversationUpdated?.Invoke();
            }));

        item.StopCallback = handle.Stop;
        _activeLocalShells.Add(handle);
        OnPropertyChanged(nameof(HasRunningLocalShell));

        ShellRunResult result;
        try
        {
            result = await handle.Completion;
        }
        finally
        {
            handle.Dispose();
        }

        _dispatch(() =>
        {
            _activeLocalShells.Remove(handle);
            OnPropertyChanged(nameof(HasRunningLocalShell));
            item.StopCallback = null;
            item.IsCancelled = result.WasCancelled;
            item.ExitCode = result.ExitCode;
            item.IsRunning = false;
            ConversationUpdated?.Invoke();
        });
    }

    public void StopRunningLocalShells()
    {
        if (_activeLocalShells.Count == 0)
        {
            return;
        }

        foreach (var handle in _activeLocalShells.ToList())
        {
            handle.Stop();
        }
    }

    public static bool TryParseSlashCommand(string text, out string commandName, out string arguments)
    {
        commandName = string.Empty;
        arguments = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!trimmed.StartsWith('/'))
        {
            return false;
        }

        var splitIdx = -1;
        for (var i = 1; i < trimmed.Length; i++)
        {
            if (char.IsWhiteSpace(trimmed[i]))
            {
                splitIdx = i;
                break;
            }
        }

        var token = splitIdx >= 0 ? trimmed[..splitIdx] : trimmed;
        if (token.Length < 2 || !char.IsLetter(token[1]))
        {
            return false;
        }

        for (var i = 1; i < token.Length; i++)
        {
            var c = token[i];
            if (!(char.IsLetterOrDigit(c) || c is '-' or '_' or ':' or '.'))
            {
                return false;
            }
        }

        commandName = token;
        arguments = splitIdx >= 0 ? trimmed[(splitIdx + 1)..].Trim() : string.Empty;
        return true;
    }

    public static bool IsClearSlashCommand(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        return string.Equals(trimmed, "/clear", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("/clear ", StringComparison.OrdinalIgnoreCase);
    }

    private void ResetConversationForClear(bool clearAllBackgroundTasks)
    {
        CancelInterruptAckGrace();
        StopRunningLocalShells();
        _activeSlashCommandItem = null;
        _activeSlashItemIndex = -1;
        ActiveSlashCommand = null;
        IsCompacting = false;
        ScrollState.Reset();
        Items.Clear();
        _builder.Reset();
        _toolMetaById.Clear();
        _subagentPromptByToolUseId.Clear();
        _subagentParentByToolUseId.Clear();
        BlockedPermissions.Clear();
        OnPropertyChanged(nameof(HasBlockedPermissions));
        OnPropertyChanged(nameof(PermissionsButtonLabel));
        BlockedPermissionsChanged?.Invoke();
        RawJsonEntries.Clear();
        RawJsonRailItems.Clear();
        _todoTracker.Clear();
        IsTodoPanelDismissed = false;
        NotifyTodoStateChanged();
        Interlocked.Exchange(ref _rawJsonSequence, 0);
        OnPropertyChanged(nameof(HasRawJsonEntries));
        OnPropertyChanged(nameof(RawJsonCountText));
        OnPropertyChanged(nameof(RawJsonButtonLabel));
        Subagents.Clear();
        VisibleSubagents.Clear();
        FlatVisibleSubagents.Clear();
        ActiveFlatSubagents.Clear();
        CompletedFlatSubagents.Clear();
        NotifySubagentsSummaryChanged();
        if (clearAllBackgroundTasks)
        {
            BackgroundTasks.Clear();
            VisibleBackgroundTasks.Clear();
            NotifyTasksChanged();
        }
        else
        {
            ClearCompletedBackgroundTasks();
        }

        CancelPendingAutoApprove();
        _pendingPermissions.Clear();
        PendingPermission = null;
        PendingQuestion = null;
        _hasExactContextWindow = false;
        _knownModelContextWindows.Clear();
        ContextUsedTokens = 0;
        LastInputTokens = 0;
        LastCacheCreationTokens = 0;
        LastCacheReadTokens = 0;
        LastCacheActivityUtc = null;
        CacheTtl = PromptCacheHelper.DefaultTtl;
        TotalCostUsd = 0;
        ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(ModelName);
        ErrorMessage = null;
        SessionId = null;
        ConversationUpdated?.Invoke();
    }

    private async Task DispatchMessageDirectAsync(
        string trimmed,
        string? claudePath,
        bool disableHooks,
        string? defaultPermissionMode,
        IReadOnlyDictionary<string, string>? globalEnvironment,
        bool enableChrome,
        bool? autoRemoteControl,
        string? slashDescription = null)
    {
        if (IsClearSlashCommand(trimmed))
        {
            CancelInterruptAckGrace();
            IsInExternalTerminal = false;
            var wasRunning = _process is { IsRunning: true };
            ResetConversationForClear(clearAllBackgroundTasks: !wasRunning);
            if (!wasRunning)
            {
                Status = AgentStatus.Done;
                IsViewed = IsSelected;
                SyncRecord();
                return;
            }

            Status = AgentStatus.Working;
            IsViewed = false;
            SyncRecord();
            try
            {
                await _process!.SendUserMessageAsync(trimmed);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(claudePath))
        {
            ErrorMessage = "claude CLI not found on PATH";
            Status = AgentStatus.NeedsYou;
            SyncRecord();
            return;
        }

        if (IsInExternalTerminal)
        {
            IsInExternalTerminal = false;
            LoadTranscriptFromDisk();
        }

        CancelInterruptAckGrace();
        ErrorMessage = null;
        if (TryParseSlashCommand(trimmed, out var slashCmd, out var slashArgs))
        {
            var isCompact = string.Equals(slashCmd, "/compact", StringComparison.OrdinalIgnoreCase);
            var slashItem = new SlashCommandItem
            {
                CommandName = slashCmd,
                Arguments = slashArgs,
                Description = slashDescription ?? string.Empty,
                IsRunning = true,
                StatusLabel = isCompact ? "compacting..." : "running...",
                Timestamp = DateTimeOffset.UtcNow
            };
            Items.Add(slashItem);
            _activeSlashCommandItem = slashItem;
            _activeSlashItemIndex = Items.Count - 1;
            ActiveSlashCommand = slashCmd;
            IsCompacting = isCompact;
        }
        else
        {
            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
            ActiveSlashCommand = null;
            _builder.CompletePendingTurn(Items);
            Items.Add(new UserMessageItem
            {
                Text = trimmed,
                Timestamp = DateTimeOffset.UtcNow
            });
        }

        ConversationUpdated?.Invoke();

        Status = AgentStatus.Working;
        IsViewed = false;
        SyncRecord();

        try
        {
            await EnsureProcessStartedAsync(claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl);
            if (_process is not null)
            {
                await _process.SendUserMessageAsync(trimmed);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Status = AgentStatus.NeedsYou;
            IsCompacting = false;
            ActiveSlashCommand = null;
            if (_activeSlashCommandItem is { IsRunning: true } activeSlash)
            {
                activeSlash.IsRunning = false;
                activeSlash.IsError = true;
                activeSlash.StatusLabel = "failed";
            }

            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
            SyncRecord();
        }
    }

    public void CancelPendingAutoApprove()
    {
        foreach (var pending in _pendingPermissions)
        {
            pending.CancelAutoApprove();
        }

        PendingPermission?.CancelAutoApprove();
    }

    private bool HasAnyUnresolvedPermission() => _pendingPermissions.Any(p => !p.IsResolved);

    private void SyncPendingPermissionSlot()
    {
        _pendingPermissions.RemoveAll(p => p.IsResolved);
        if (PendingPermission is null || PendingPermission.IsResolved || !_pendingPermissions.Contains(PendingPermission))
        {
            PendingPermission = _pendingPermissions.FirstOrDefault();
        }
    }

    private bool ShouldKeepPermissionOnTurnEnd(PermissionPromptItem prompt)
    {
        if (prompt.IsResolved || string.IsNullOrWhiteSpace(prompt.ParentToolUseId))
        {
            return false;
        }

        var sub = FindSubagent(prompt.ParentToolUseId);
        return sub is null || (sub.IsBackground && sub.Status != AgentStatus.Done);
    }

    private void CancelParentTurnAutoApproveAndPrune()
    {
        foreach (var prompt in _pendingPermissions.ToList())
        {
            if (!ShouldKeepPermissionOnTurnEnd(prompt))
            {
                prompt.CancelAutoApprove();
                _pendingPermissions.Remove(prompt);
            }
        }

        if (PendingPermission is not null && !ShouldKeepPermissionOnTurnEnd(PendingPermission))
        {
            PendingPermission.CancelAutoApprove();
            PendingPermission = null;
        }

        SyncPendingPermissionSlot();
    }

    private void ClearSubagentPendingPermissions(string? subagentKey)
    {
        if (string.IsNullOrWhiteSpace(subagentKey))
        {
            return;
        }

        foreach (var prompt in _pendingPermissions.ToList())
        {
            if (string.Equals(prompt.ParentToolUseId, subagentKey, StringComparison.Ordinal))
            {
                prompt.CancelAutoApprove();
                _pendingPermissions.Remove(prompt);
            }
        }

        SyncPendingPermissionSlot();
    }

    private bool SubagentHasUnresolvedPermission(SubagentViewModel sub)
    {
        return _pendingPermissions.Any(p =>
            !p.IsResolved &&
            !string.IsNullOrWhiteSpace(p.ParentToolUseId) &&
            (string.Equals(p.ParentToolUseId, sub.ToolUseId, StringComparison.Ordinal) ||
             (!string.IsNullOrWhiteSpace(sub.TaskId) && string.Equals(p.ParentToolUseId, sub.TaskId, StringComparison.Ordinal))));
    }

    public Task RespondPermissionAsync(PermissionPromptItem prompt, bool allow, bool always) =>
        RespondPermissionCoreAsync(prompt, allow, always, isAutoApproved: false);

    public async Task RespondPermissionCoreAsync(PermissionPromptItem prompt, bool allow, bool always, bool isAutoApproved)
    {
        prompt.CancelAutoApprove();
        if (prompt.IsResolved)
        {
            return;
        }

        prompt.IsResolved = true;
        prompt.ResolutionText = allow
            ? (always ? "always allowed" : (isAutoApproved ? "auto-allowed" : "allowed"))
            : "denied";

        if (!allow)
        {
            var deniedTarget = ClaudeProtocol.ExtractRawToolTarget(prompt.ToolName, prompt.RawInput);
            RecordBlockedPermission(prompt.ToolName, deniedTarget, "denied by user", prompt.ToolUseId, DateTimeOffset.UtcNow);
        }

        _pendingPermissions.Remove(prompt);
        SyncPendingPermissionSlot();

        if (!string.IsNullOrWhiteSpace(prompt.ParentToolUseId))
        {
            var sub = FindSubagent(prompt.ParentToolUseId);
            if (sub is not null &&
                sub.Status == AgentStatus.NeedsYou &&
                !sub.HasPendingQuestion &&
                !SubagentHasUnresolvedPermission(sub))
            {
                sub.Status = AgentStatus.Working;
                NotifySubagentsSummaryChanged();
            }
        }

        Status = HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false }
            ? AgentStatus.NeedsYou
            : AgentStatus.Working;
        IsViewed = false;
        SyncRecord();

        if (_process is not null && _process.IsRunning)
        {
            try
            {
                if (allow)
                {
                    await _process.SendPermissionAllowAsync(prompt, always);
                }
                else
                {
                    await _process.SendPermissionDenyAsync(prompt);
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        }
    }

    public async Task RespondQuestionSubmitAsync(AskUserQuestionPromptItem prompt, Dictionary<string, string> answers)
    {
        if (prompt.IsResolved)
        {
            return;
        }

        prompt.IsResolved = true;
        prompt.ResolutionSummary = prompt.BuildSummaryText(cancelled: false);

        if (ReferenceEquals(PendingQuestion, prompt))
        {
            PendingQuestion = null;
        }

        ClearSubagentPendingQuestion(prompt.ParentToolUseId);

        Status = AgentStatus.Working;
        IsViewed = false;
        SyncRecord();
        ConversationUpdated?.Invoke();

        if (_process is not null && _process.IsRunning)
        {
            try
            {
                await _process.SendAskUserQuestionResponseAsync(prompt, answers);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        }
    }

    public async Task RespondQuestionCancelAsync(AskUserQuestionPromptItem prompt)
    {
        if (prompt.IsResolved)
        {
            return;
        }

        prompt.IsResolved = true;
        prompt.ResolutionSummary = prompt.BuildSummaryText(cancelled: true);

        if (ReferenceEquals(PendingQuestion, prompt))
        {
            PendingQuestion = null;
        }

        ClearSubagentPendingQuestion(prompt.ParentToolUseId);

        Status = AgentStatus.Working;
        IsViewed = false;
        SyncRecord();
        ConversationUpdated?.Invoke();

        if (_process is not null && _process.IsRunning)
        {
            try
            {
                await _process.SendAskUserQuestionCancelAsync(prompt);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        }
    }

    private void StartAutoApprovePermission(PermissionPromptItem prompt, int delaySeconds)
    {
        if (delaySeconds <= 0)
        {
            _ = RespondPermissionCoreAsync(prompt, allow: true, always: false, isAutoApproved: true);
            return;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        prompt.AttachAutoApproveCancellation(cts);
        prompt.AutoApproveRemainingSeconds = delaySeconds;
        var tick = AutoApproveTickInterval;

        _ = Task.Run(async () =>
        {
            try
            {
                for (var remaining = delaySeconds; remaining > 0; remaining--)
                {
                    await Task.Delay(tick, token).ConfigureAwait(false);
                    if (remaining > 1)
                    {
                        var nextRemaining = remaining - 1;
                        _dispatch(() =>
                        {
                            if (!token.IsCancellationRequested && !prompt.IsResolved)
                            {
                                prompt.AutoApproveRemainingSeconds = nextRemaining;
                            }
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            _dispatch(() =>
            {
                if (!token.IsCancellationRequested && !prompt.IsResolved)
                {
                    _ = RespondPermissionCoreAsync(prompt, allow: true, always: false, isAutoApproved: true);
                }
            });
        });
    }

    private void ClearSubagentPendingQuestion(string? parentToolUseId)
    {
        if (string.IsNullOrWhiteSpace(parentToolUseId))
        {
            return;
        }

        var sub = FindSubagent(parentToolUseId);
        if (sub is not null)
        {
            sub.HasPendingQuestion = false;
            if (sub.Status == AgentStatus.NeedsYou)
            {
                sub.Status = AgentStatus.Working;
            }

            NotifySubagentsSummaryChanged();
        }
    }

    public async Task InterruptAsync(bool recoverIfNoProcess = true)
    {
        if (Status != AgentStatus.Working)
        {
            return;
        }

        if (_process is { IsRunning: true })
        {
            try
            {
                await _process.SendInterruptAsync();
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                FinishInterruptedIdleTurn();
            }
        }
        else if (_process is not null || recoverIfNoProcess)
        {
            FinishInterruptedIdleTurn();
        }
    }

    private void CancelInterruptAckGrace()
    {
        var cts = _interruptAckGraceCts;
        _interruptAckGraceCts = null;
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
    }

    private void ScheduleInterruptAckGrace()
    {
        CancelInterruptAckGrace();
        var cts = new CancellationTokenSource();
        _interruptAckGraceCts = cts;
        var delay = InterruptAckGraceDelay;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, cts.Token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            _dispatch(() =>
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(_interruptAckGraceCts, cts))
                {
                    return;
                }

                if (Status == AgentStatus.Working)
                {
                    FinishInterruptedIdleTurn();
                }
            });
        });
    }

    private void FinishInterruptedIdleTurn()
    {
        CancelInterruptAckGrace();
        _builder.FinalizeStreaming();
        foreach (var liveSub in Subagents)
        {
            liveSub.FinalizeStreaming();
        }

        IsCompacting = false;
        ActiveSlashCommand = null;
        if (_activeSlashCommandItem is { } activeSlashItem)
        {
            if (activeSlashItem.IsRunning)
            {
                activeSlashItem.IsRunning = false;
                activeSlashItem.IsError = false;
                activeSlashItem.StatusLabel = "done";
            }

            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
        }

        CancelParentTurnAutoApproveAndPrune();
        PendingQuestion = null;
        foreach (var sub in Subagents)
        {
            if (!sub.IsBackground && sub.Status != AgentStatus.Done)
            {
                sub.Status = AgentStatus.Done;
            }
        }

        NotifySubagentsSummaryChanged();
        ErrorMessage = null;
        Status = HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false }
            ? AgentStatus.NeedsYou
            : AgentStatus.Done;
        IsViewed = IsSelected;
        SyncRecord();
        ConversationUpdated?.Invoke();

        if (QueuedMessages.Count > 0 && _sendNextQueuedOnTurnEnd)
        {
            _sendNextQueuedOnTurnEnd = false;
            var next = QueuedMessages[0];
            ApplyActiveQueuedEditIfValid(next);
            _deferredAutoDequeue = false;
            QueuedMessages.RemoveAt(0);
            NotifyQueueChanged();
            _ = DispatchMessageDirectAsync(
                next.Text,
                _lastClaudePath,
                _lastDisableHooks,
                _lastDefaultPermissionMode,
                _lastGlobalEnvironment,
                _lastEnableChrome,
                _lastAutoRemoteControl,
                next.SlashDescription);
        }
        else
        {
            _sendNextQueuedOnTurnEnd = false;
        }
    }

    private static bool IsParentTurnActivity(ClaudeEvent ev) => ev switch
    {
        AssistantTextEvent { ParentToolUseId: null } => true,
        AssistantTextDeltaEvent { ParentToolUseId: null } => true,
        AssistantAttachmentEvent { ParentToolUseId: null } => true,
        ToolUseEvent { Entry.ParentToolUseId: null } => true,
        PermissionControlRequestEvent { Prompt.ParentToolUseId: null } => true,
        AskUserQuestionEvent { Prompt.ParentToolUseId: null } => true,
        CompactingStatusEvent { IsCompacting: true } => true,
        _ => false
    };

    public async Task StopTaskAsync(string taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return;
        }

        if (_process is { IsRunning: true })
        {
            try
            {
                await _process.SendStopTaskAsync(taskId);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }

        var task = FindBackgroundTask(taskId);
        if (task is not null && task.IsRunning)
        {
            task.Status = "stopped";
            NotifyTasksChanged();
        }

        var sub = FindSubagent(taskId);
        if (sub is not null && sub.IsWorking)
        {
            sub.Status = AgentStatus.Done;
            NotifySubagentsSummaryChanged();
        }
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

    public async Task StopProcessAsync()
    {
        StopRunningLocalShells();
        Terminal.StopRunning();
        IsCompacting = false;
        ActiveSlashCommand = null;
        if (_activeSlashCommandItem is { IsRunning: true } activeSlash)
        {
            activeSlash.IsRunning = false;
            activeSlash.StatusLabel = "stopped";
        }

        CancelInterruptAckGrace();
        CancelPendingAutoApprove();
        _activeSlashCommandItem = null;
        _activeSlashItemIndex = -1;

        var proc = _process;
        if (proc is null)
        {
            return;
        }

        _stoppingIntentional = true;
        _process = null;
        proc.EventReceived -= HandleClaudeEvent;
        proc.RawLineReceived -= HandleRawJsonLine;
        proc.Exited -= HandleProcessExited;
        await proc.StopAsync();
        await proc.DisposeAsync();
        MarkActiveChildrenStopped();
        ResetRemoteControlState();
        OnPropertyChanged(nameof(IsProcessRunning));
    }

    public void AttachToHostSession(AgentHostClient hostClient, HostAttachPayload payload)
    {
        CancelInterruptAckGrace();
        if (_process is not null)
        {
            _process.EventReceived -= HandleClaudeEvent;
            _process.RawLineReceived -= HandleRawJsonLine;
            _process.Exited -= HandleProcessExited;
            _process.Detach();
        }

        var wasViewed = IsViewed;
        var wasStatus = Status;
        var recordUpdatedAtUtc = Record.UpdatedAtUtc;
        var baselineReadUtc = Record.LastViewedAtUtc is { } viewedUtc && viewedUtc > recordUpdatedAtUtc
            ? viewedUtc
            : recordUpdatedAtUtc;
        var preReplaySnapshot = GetMeaningfulItemsSnapshot(Items);
        var lastLoadedTimestamp = Items.Count > 0 ? Items[^1].Timestamp : (DateTimeOffset?)null;

        _stoppingIntentional = false;
        var proc = new ClaudeAgentProcess(hostClient, Id);
        proc.EventReceived += HandleClaudeEvent;
        proc.RawLineReceived += HandleRawJsonLine;
        proc.Exited += HandleProcessExited;
        _process = proc;
        proc.Attach(payload, replayBufferedLines: false);

        var stdinStartIndex = 0;
        for (var i = 0; i < payload.BufferedStdinEvents.Count; i++)
        {
            var stdinEv = payload.BufferedStdinEvents[i];
            if (string.Equals(stdinEv.Kind, "user", StringComparison.Ordinal) &&
                IsClearSlashCommand(stdinEv.UserMessageText ?? string.Empty))
            {
                stdinStartIndex = i + 1;
            }
        }

        var bufferedUserCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var hasNewUserStdinAfterRecord = false;
        for (var i = stdinStartIndex; i < payload.BufferedStdinEvents.Count; i++)
        {
            var stdinEv = payload.BufferedStdinEvents[i];
            if (!string.Equals(stdinEv.Kind, "user", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(stdinEv.UserMessageText))
            {
                continue;
            }

            if (stdinEv.TimestampUtc > baselineReadUtc.AddSeconds(2))
            {
                hasNewUserStdinAfterRecord = true;
            }

            if (TryParseSlashCommand(stdinEv.UserMessageText, out _, out _))
            {
                continue;
            }

            var key = stdinEv.UserMessageText.Trim();
            bufferedUserCounts[key] = bufferedUserCounts.GetValueOrDefault(key) + 1;
        }

        var existingUserCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var existingUser in Items.OfType<UserMessageItem>().Where(u => !u.IsSystemNotice))
        {
            var key = existingUser.Text.Trim();
            existingUserCounts[key] = existingUserCounts.GetValueOrDefault(key) + 1;
        }

        var appendedPendingUserMessage = false;
        for (var i = stdinStartIndex; i < payload.BufferedStdinEvents.Count; i++)
        {
            var stdinEv = payload.BufferedStdinEvents[i];
            if (!string.Equals(stdinEv.Kind, "user", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(stdinEv.UserMessageText) ||
                TryParseSlashCommand(stdinEv.UserMessageText, out _, out _))
            {
                continue;
            }

            var key = stdinEv.UserMessageText.Trim();
            var needed = bufferedUserCounts.GetValueOrDefault(key);
            var have = existingUserCounts.GetValueOrDefault(key);
            if (have < needed && (lastLoadedTimestamp is null || stdinEv.TimestampUtc >= lastLoadedTimestamp.Value.AddSeconds(-2)))
            {
                Items.Add(new UserMessageItem
                {
                    Text = stdinEv.UserMessageText,
                    Timestamp = stdinEv.TimestampUtc
                });
                existingUserCounts[key] = have + 1;
                appendedPendingUserMessage = true;
            }
        }

        var resolvedIds = new HashSet<string>(
            payload.BufferedStdinEvents
                .Where(e => !string.IsNullOrWhiteSpace(e.ResolvedRequestId))
                .Select(e => e.ResolvedRequestId!),
            StringComparer.Ordinal);

        var lastActivityAfterTurnResult = false;
        var endedWithTurnResult = false;
        _isReplayingHostBuffer = true;
        try
        {
            foreach (var line in payload.BufferedLines)
            {
                RecordRawJsonLine(line);
                foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
                {
                    if (ev is AssistantTextDeltaEvent)
                    {
                        continue;
                    }

                    if (ev is PermissionControlRequestEvent permReqEv && resolvedIds.Contains(permReqEv.Prompt.RequestId))
                    {
                        continue;
                    }

                    if (ev is AskUserQuestionEvent questionReqEv && resolvedIds.Contains(questionReqEv.Prompt.RequestId))
                    {
                        continue;
                    }

                    ProcessClaudeEvent(ev);
                    if (ev is TurnResultEvent)
                    {
                        lastActivityAfterTurnResult = false;
                        endedWithTurnResult = true;
                    }
                    else if (IsParentTurnActivity(ev))
                    {
                        lastActivityAfterTurnResult = true;
                        endedWithTurnResult = false;
                    }
                }
            }
        }
        finally
        {
            _isReplayingHostBuffer = false;
        }

        foreach (var reqId in resolvedIds)
        {
            ResolvePromptByRequestId(reqId);
        }

        SyncPendingPermissionSlot();

        if (payload.IsRunning && HasAnyUnresolvedPermission())
        {
            var (autoEnabled, delaySeconds) = _getAutoApproveSettings?.Invoke() ?? (false, 0);
            if (autoEnabled)
            {
                var clampedDelay = Math.Clamp(delaySeconds, 0, 60);
                foreach (var pending in _pendingPermissions.Where(p => !p.IsResolved).ToList())
                {
                    StartAutoApprovePermission(pending, clampedDelay);
                }
            }
        }

        if (HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false })
        {
            Status = AgentStatus.NeedsYou;
        }
        else if (payload.IsRunning &&
                 (lastActivityAfterTurnResult ||
                  (!endedWithTurnResult &&
                   (appendedPendingUserMessage ||
                    (payload.BufferedStdinEvents.Count > 0 && Items.LastOrDefault() is UserMessageItem { IsSystemNotice: false })))))
        {
            Status = AgentStatus.Working;
        }
        else if (Status == AgentStatus.Working)
        {
            Status = AgentStatus.Done;
        }

        var postReplaySnapshot = GetMeaningfulItemsSnapshot(Items);
        var hasNewReplayItems = postReplaySnapshot.Count != preReplaySnapshot.Count ||
                                !ReferenceEquals(postReplaySnapshot.LastItem, preReplaySnapshot.LastItem) ||
                                postReplaySnapshot.LastAssistantLength != preReplaySnapshot.LastAssistantLength;

        if (Status != AgentStatus.Done)
        {
            IsViewed = false;
        }
        else if (wasViewed && wasStatus == AgentStatus.Done && !hasNewReplayItems && !hasNewUserStdinAfterRecord)
        {
            IsViewed = true;
        }
        else
        {
            IsViewed = IsSelected;
        }

        if (!string.IsNullOrWhiteSpace(payload.ClaudeSessionId) && SessionId != payload.ClaudeSessionId)
        {
            SessionId = payload.ClaudeSessionId;
        }

        var recordChanged = Record.Status != Status || Record.SessionId != SessionId || Record.IsViewed != IsViewed;
        Record.Status = Status;
        Record.SessionId = SessionId;
        Record.IsViewed = IsViewed;
        if (recordChanged)
        {
            Record.UpdatedAtUtc = DateTimeOffset.UtcNow;
            _onChanged(this);
        }

        OnPropertyChanged(nameof(IsProcessRunning));
        ConversationUpdated?.Invoke();
    }

    public void ApplyRemoteStdinEvent(HostBufferedStdinEvent ev)
    {
        if (string.Equals(ev.Kind, "user", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(ev.UserMessageText))
        {
            if (IsClearSlashCommand(ev.UserMessageText))
            {
                ResetConversationForClear(clearAllBackgroundTasks: false);
                Status = AgentStatus.Working;
                IsViewed = false;
                SyncRecord();
                ConversationUpdated?.Invoke();
                return;
            }

            if (TryParseSlashCommand(ev.UserMessageText, out var slashCmd, out var slashArgs))
            {
                var lastSlash = Items.LastOrDefault() as SlashCommandItem;
                if (lastSlash is null ||
                    !lastSlash.IsRunning ||
                    !string.Equals(lastSlash.CommandName, slashCmd, StringComparison.OrdinalIgnoreCase))
                {
                    var isCompact = string.Equals(slashCmd, "/compact", StringComparison.OrdinalIgnoreCase);
                    var slashItem = new SlashCommandItem
                    {
                        CommandName = slashCmd,
                        Arguments = slashArgs,
                        Description = string.Empty,
                        IsRunning = true,
                        StatusLabel = isCompact ? "compacting..." : "running...",
                        Timestamp = ev.TimestampUtc
                    };
                    Items.Add(slashItem);
                    _activeSlashCommandItem = slashItem;
                    _activeSlashItemIndex = Items.Count - 1;
                    ActiveSlashCommand = slashCmd;
                    IsCompacting = isCompact;
                }
            }
            else
            {
                var lastUser = Items.LastOrDefault() as UserMessageItem;
                if (lastUser is null || !string.Equals(lastUser.Text, ev.UserMessageText, StringComparison.Ordinal))
                {
                    Items.Add(new UserMessageItem
                    {
                        Text = ev.UserMessageText,
                        Timestamp = ev.TimestampUtc
                    });
                }
            }

            Status = AgentStatus.Working;
            IsViewed = false;
            SyncRecord();
            ConversationUpdated?.Invoke();
            return;
        }

        if (string.Equals(ev.Kind, "control_response", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(ev.ResolvedRequestId))
        {
            ResolvePromptByRequestId(ev.ResolvedRequestId);
        }
    }

    public void DetachProcess(bool resetWorkingStatus = false)
    {
        CancelInterruptAckGrace();
        CancelPendingAutoApprove();
        StopRunningLocalShells();
        Terminal.StopRunning();

        var proc = _process;
        if (proc is not null)
        {
            _stoppingIntentional = true;
            _process = null;
            proc.EventReceived -= HandleClaudeEvent;
            proc.RawLineReceived -= HandleRawJsonLine;
            proc.Exited -= HandleProcessExited;
            proc.Detach();
            _ = proc.DisposeAsync();
            OnPropertyChanged(nameof(IsProcessRunning));
        }

        if (resetWorkingStatus && Status == AgentStatus.Working)
        {
            FinishInterruptedIdleTurn();
        }
    }

    private void ResolvePromptByRequestId(string requestId)
    {
        foreach (var p in _pendingPermissions.ToList())
        {
            if (!p.IsResolved && string.Equals(p.RequestId, requestId, StringComparison.Ordinal))
            {
                p.CancelAutoApprove();
                p.IsResolved = true;
                p.ResolutionText = "resolved";
                _pendingPermissions.Remove(p);
            }
        }

        if (PendingPermission is { IsResolved: false } perm &&
            string.Equals(perm.RequestId, requestId, StringComparison.Ordinal))
        {
            perm.CancelAutoApprove();
            perm.IsResolved = true;
            perm.ResolutionText = "resolved";
            PendingPermission = null;
        }

        SyncPendingPermissionSlot();

        if (PendingQuestion is { IsResolved: false } question &&
            string.Equals(question.RequestId, requestId, StringComparison.Ordinal))
        {
            question.IsResolved = true;
            question.ResolutionSummary = "submitted";
            PendingQuestion = null;
            ClearSubagentPendingQuestion(question.ParentToolUseId);
        }

        foreach (var item in Items)
        {
            if (item is PermissionPromptItem p && !p.IsResolved && string.Equals(p.RequestId, requestId, StringComparison.Ordinal))
            {
                p.IsResolved = true;
                p.ResolutionText = "resolved";
            }
            else if (item is AskUserQuestionPromptItem q && !q.IsResolved && string.Equals(q.RequestId, requestId, StringComparison.Ordinal))
            {
                q.IsResolved = true;
                q.ResolutionSummary = "submitted";
            }
        }

        if (!HasAnyUnresolvedPermission() && PendingQuestion is not { IsResolved: false } && Status == AgentStatus.NeedsYou)
        {
            Status = AgentStatus.Working;
        }
    }

    public void UpdateDetails(string name, string? description, Dictionary<string, string>? environment = null)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? Name : name.Trim();
        var cleanDesc = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Name = cleanName;
        Description = cleanDesc;
        Record.Name = cleanName;
        Record.Description = cleanDesc;
        if (environment is not null)
        {
            Record.Environment = environment.Count == 0 ? null : new Dictionary<string, string>(environment, StringComparer.Ordinal);
        }

        SyncRecord();
    }

    public void SetAllToolGroupsExpanded(bool expanded)
    {
        foreach (var item in Items)
        {
            if (item is ToolActivityGroupItem group)
            {
                group.IsExpanded = expanded;
            }
            else if (item is SkillPromptItem skill)
            {
                skill.IsExpanded = expanded;
            }
            else if (item is CompactSummaryItem compact && compact.HasSummaryContent)
            {
                compact.IsExpanded = expanded;
            }
        }
    }

    public void ApplyStreamEventForTesting(ClaudeEvent ev)
    {
        ProcessClaudeEvent(ev);
    }

    public SlashCommandItem StartSlashCommandForTesting(string commandName, string arguments = "", string? description = null)
    {
        var isCompact = string.Equals(commandName, "/compact", StringComparison.OrdinalIgnoreCase);
        var item = new SlashCommandItem
        {
            CommandName = commandName,
            Arguments = arguments,
            Description = description ?? string.Empty,
            IsRunning = true,
            StatusLabel = isCompact ? "compacting..." : "running...",
            Timestamp = DateTimeOffset.UtcNow
        };
        Items.Add(item);
        _activeSlashCommandItem = item;
        _activeSlashItemIndex = Items.Count - 1;
        ActiveSlashCommand = commandName;
        IsCompacting = isCompact;
        Status = AgentStatus.Working;
        return item;
    }

    private void HandleClaudeEvent(ClaudeEvent ev)
    {
        _dispatch(() => ProcessClaudeEvent(ev));
    }

    private void ProcessClaudeEvent(ClaudeEvent ev)
    {
        var allowLiveReveal = !_isLoadingTranscript && !_isReplayingHostBuffer;
        _builder.EnableLiveReveal = allowLiveReveal;

        switch (ev)
        {
            case SessionInitEvent initEv:
                if (!string.IsNullOrWhiteSpace(initEv.Model) && !IsSyntheticModel(initEv.Model))
                {
                    ModelName = initEv.Model;
                    if (TryResolveKnownContextWindow(initEv.Model, out var knownWindow))
                    {
                        _hasExactContextWindow = true;
                        ContextWindowTokens = knownWindow;
                    }
                    else if (!_hasExactContextWindow)
                    {
                        ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(initEv.Model);
                    }
                }

                if (!string.IsNullOrWhiteSpace(initEv.PermissionMode) &&
                    string.IsNullOrWhiteSpace(Record.PermissionMode))
                {
                    PermissionMode = initEv.PermissionMode;
                }

                if (!string.IsNullOrWhiteSpace(initEv.SessionId) && SessionId != initEv.SessionId)
                {
                    if (!string.IsNullOrWhiteSpace(SessionId))
                    {
                        ResetConversationForClear(clearAllBackgroundTasks: false);
                    }

                    SessionId = initEv.SessionId;
                    SyncRecord();
                }
                break;

            case PermissionModeChangedEvent modeEv:
                PermissionMode = modeEv.Mode;
                break;

            case CompactingStatusEvent compactStatusEv:
                IsCompacting = compactStatusEv.IsCompacting;
                if (compactStatusEv.IsCompacting && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }
                break;

            case CompactBoundaryEvent compactEv:
                if (!string.IsNullOrWhiteSpace(compactEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(compactEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(compactEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }
                else
                {
                    IsCompacting = false;
                    ApplyCompactBoundaryStats(compactEv);
                    if (_activeSlashCommandItem is { IsRunning: true } activeSlash &&
                        string.Equals(activeSlash.CommandName, "/compact", StringComparison.OrdinalIgnoreCase))
                    {
                        activeSlash.IsRunning = false;
                        activeSlash.StatusLabel = "compacted";
                    }
                }

                _builder.Apply(Items, compactEv);
                ConversationUpdated?.Invoke();
                break;

            case CompactSummaryEvent summaryEv:
                if (!string.IsNullOrWhiteSpace(summaryEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(summaryEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(summaryEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, summaryEv);
                ConversationUpdated?.Invoke();
                break;

            case SlashCommandOutputEvent slashOutEv:
                if (!string.IsNullOrWhiteSpace(slashOutEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(slashOutEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(slashOutEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }
                else if (_activeSlashCommandItem is not null)
                {
                    var hasCompactAfter = _activeSlashItemIndex >= 0 &&
                        Items.Skip(_activeSlashItemIndex + 1).OfType<CompactSummaryItem>().Any();
                    if (!(hasCompactAfter && string.Equals(slashOutEv.Output.Trim(), "Compacted", StringComparison.OrdinalIgnoreCase)))
                    {
                        _activeSlashCommandItem.Output = string.IsNullOrWhiteSpace(_activeSlashCommandItem.Output)
                            ? slashOutEv.Output
                            : $"{_activeSlashCommandItem.Output}\n{slashOutEv.Output}";
                        if (slashOutEv.IsError)
                        {
                            _activeSlashCommandItem.IsError = true;
                        }
                    }
                }
                else
                {
                    _builder.Apply(Items, slashOutEv);
                }

                ConversationUpdated?.Invoke();
                break;

            case ModelChangedEvent modelEv:
                ModelName = modelEv.Model;
                _hasExactContextWindow = false;
                ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(modelEv.Model);
                if (!_isReplayingHostBuffer && !string.IsNullOrWhiteSpace(_pendingExpectedResolvedModel))
                {
                    var expected = _pendingExpectedResolvedModel;
                    _pendingExpectedResolvedModel = null;
                    if (!string.Equals(modelEv.Model?.Trim(), expected, StringComparison.OrdinalIgnoreCase) &&
                        Status != AgentStatus.Working &&
                        !string.IsNullOrWhiteSpace(SessionId) &&
                        _onModelSwitchNeedsRestart is not null)
                    {
                        _ = _onModelSwitchNeedsRestart(this);
                    }
                }
                break;

            case ModelChangeFailedEvent failedEv:
                if (!_isReplayingHostBuffer && !string.IsNullOrWhiteSpace(_pendingExpectedResolvedModel))
                {
                    _pendingExpectedResolvedModel = null;
                    if (Status != AgentStatus.Working &&
                        !string.IsNullOrWhiteSpace(SessionId) &&
                        _onModelSwitchNeedsRestart is not null)
                    {
                        _ = _onModelSwitchNeedsRestart(this);
                    }
                    else
                    {
                        ErrorMessage = failedEv.Error;
                    }
                }
                break;

            case EffortLevelChangedEvent effortEv:
                var normalizedEffort = NormalizeEffortLevel(effortEv.EffortLevel);
                if (normalizedEffort is not null)
                {
                    EffortLevel = normalizedEffort;
                    if (!_isReplayingHostBuffer)
                    {
                        Record.EffortLevel = normalizedEffort;
                        SyncRecord();
                    }
                }
                break;

            case AvailableModelsEvent modelsEv:
                if (!_isReplayingHostBuffer && modelsEv.Models.Count > 0)
                {
                    _onAvailableModels?.Invoke(modelsEv.Models);
                }
                break;

            case InitControlResponseEvent ctrlEv:
                if (ctrlEv.Commands.Count > 0)
                {
                    _onSlashCommands(ctrlEv.Commands);
                }
                break;

            case InterruptAcknowledgedEvent:
                if (!_isReplayingHostBuffer && Status == AgentStatus.Working)
                {
                    ScheduleInterruptAckGrace();
                }
                break;

            case RemoteControlCapabilitiesEvent capEv:
                var shouldAutoEnable = _autoRemoteControlPreference ?? capEv.AutoEnable;
                if (capEv.Available &&
                    shouldAutoEnable &&
                    !IsBedrock &&
                    !IsRemoteControlConnected &&
                    !IsRemoteControlConnecting &&
                    _process is { IsRunning: true })
                {
                    IsRemoteControlConnecting = true;
                    _ = SendAutoRemoteControlAsync(_process);
                }
                break;

            case RemoteControlStateEvent rcEv:
                if (!string.IsNullOrWhiteSpace(rcEv.ErrorMessage))
                {
                    IsRemoteControlConnecting = false;
                    IsRemoteControlConnected = false;
                    _announceNextRemoteUrl = false;
                    ErrorMessage = rcEv.ErrorMessage;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(rcEv.SessionUrl))
                    {
                        RemoteControlUrl = rcEv.SessionUrl;
                    }

                    if (rcEv.IsConnected == true)
                    {
                        IsRemoteControlConnecting = false;
                        IsRemoteControlConnected = true;
                        if (_announceNextRemoteUrl && !string.IsNullOrWhiteSpace(RemoteControlUrl))
                        {
                            _announceNextRemoteUrl = false;
                            Items.Add(new UserMessageItem
                            {
                                Text = $"remote control connected: {RemoteControlUrl}",
                                IsSystemNotice = true,
                                Timestamp = DateTimeOffset.UtcNow
                            });
                            ConversationUpdated?.Invoke();
                        }
                    }
                    else if (rcEv.IsConnected == false)
                    {
                        ResetRemoteControlState();
                    }
                    else if (rcEv.State is "connecting" or "reconnecting")
                    {
                        IsRemoteControlConnecting = true;
                    }
                }
                break;

            case SubagentStartedEvent startedEv:
                if (IsSubagentDismissed(startedEv.ToolUseId, startedEv.TaskId))
                {
                    break;
                }

                var startedSub = GetOrCreateSubagent(
                    startedEv.ToolUseId,
                    startedEv.TaskId,
                    startedEv.Description,
                    startedEv.SubagentType,
                    startedEv.SpawnDepth,
                    isLive: true,
                    parentSubagentId: startedEv.ParentToolUseId);
                startedSub.IsBackground = startedEv.IsBackground;
                startedSub.Status = AgentStatus.Working;
                startedSub.SetInitialPrompt(startedEv.Prompt, startedEv.Timestamp);
                NotifySubagentsSummaryChanged();
                break;

            case SubagentUpdatedEvent updatedEv:
                var updatedSub = FindSubagent(updatedEv.TaskId) ?? FindSubagent(updatedEv.ToolUseId);
                if (updatedSub is not null)
                {
                    if (!string.IsNullOrWhiteSpace(updatedEv.Summary))
                    {
                        updatedSub.Summary = updatedEv.Summary;
                    }

                    if (updatedEv.Status is "completed" or "failed" or "stopped" or "killed")
                    {
                        updatedSub.CompletePendingTurn(DateTimeOffset.UtcNow);
                        updatedSub.Status = AgentStatus.Done;
                        ClearSubagentPendingPermissions(updatedSub.ToolUseId);
                        if (!string.Equals(updatedSub.TaskId, updatedSub.ToolUseId, StringComparison.Ordinal))
                        {
                            ClearSubagentPendingPermissions(updatedSub.TaskId);
                        }
                    }

                    NotifySubagentsSummaryChanged();
                    break;
                }

                var updatedTask = FindBackgroundTask(updatedEv.TaskId) ?? FindBackgroundTask(updatedEv.ToolUseId);
                if (updatedTask is not null)
                {
                    updatedTask.Status = updatedEv.Status;
                    if (!string.IsNullOrWhiteSpace(updatedEv.Summary))
                    {
                        updatedTask.Summary = updatedEv.Summary;
                    }

                    if (!string.IsNullOrWhiteSpace(updatedEv.OutputFile))
                    {
                        updatedTask.OutputFile = updatedEv.OutputFile;
                    }

                    if (updatedTask.IsExpanded)
                    {
                        updatedTask.RefreshOutput();
                    }

                    NotifyTasksChanged();
                }
                break;

            case BackgroundTaskStartedEvent bgEv:
                var taskVm = GetOrCreateBackgroundTask(
                    bgEv.TaskId,
                    bgEv.ToolUseId,
                    bgEv.TaskType,
                    bgEv.Description,
                    bgEv.Command,
                    bgEv.OutputFile,
                    bgEv.StartedAtUtc);
                taskVm.Status = "running";
                NotifyTasksChanged();
                break;

            case BackgroundTasksChangedEvent changedEv:
                var activeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var snap in changedEv.Tasks)
                {
                    activeIds.Add(snap.TaskId);
                    var existingTask = GetOrCreateBackgroundTask(
                        snap.TaskId,
                        null,
                        snap.TaskType,
                        snap.Description,
                        null,
                        null,
                        snap.StartedAtUtc ?? DateTimeOffset.UtcNow);
                    existingTask.Status = "running";
                }

                foreach (var existing in BackgroundTasks)
                {
                    if (existing.IsRunning && !activeIds.Contains(existing.TaskId))
                    {
                        existing.Status = "completed";
                    }
                }

                NotifyTasksChanged();
                break;

            case UsageUpdateEvent usageEv:
                if (!string.IsNullOrWhiteSpace(usageEv.ParentToolUseId))
                {
                    FindSubagent(usageEv.ParentToolUseId)?.ApplyUsageUpdate(usageEv);
                }
                else
                {
                    ApplyUsageUpdate(usageEv);
                }
                break;

            case PermissionControlRequestEvent permEv:
                permEv.Prompt.RespondCallback = RespondPermissionAsync;
                _builder.Apply(Items, permEv);
                if (!string.IsNullOrWhiteSpace(permEv.Prompt.ParentToolUseId))
                {
                    var permSub = FindSubagent(permEv.Prompt.ParentToolUseId);
                    if (permSub is not null)
                    {
                        permSub.Status = AgentStatus.NeedsYou;
                        permSub.ApplyEvent(permEv);
                        NotifySubagentsSummaryChanged();
                        SubagentConversationUpdated?.Invoke(permSub);
                    }
                }

                _pendingPermissions.RemoveAll(p => string.Equals(p.RequestId, permEv.Prompt.RequestId, StringComparison.Ordinal));
                _pendingPermissions.Add(permEv.Prompt);
                PendingPermission = permEv.Prompt;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
                ConversationUpdated?.Invoke();
                if (!_isReplayingHostBuffer && !_isLoadingTranscript && !permEv.Prompt.IsResolved)
                {
                    var (autoEnabled, delaySeconds) = _getAutoApproveSettings?.Invoke() ?? (false, 0);
                    if (autoEnabled)
                    {
                        StartAutoApprovePermission(permEv.Prompt, Math.Clamp(delaySeconds, 0, 60));
                    }
                }
                break;

            case AskUserQuestionEvent questionEv:
                questionEv.Prompt.SubmitCallback = RespondQuestionSubmitAsync;
                questionEv.Prompt.CancelCallback = RespondQuestionCancelAsync;
                _builder.Apply(Items, questionEv);
                if (!string.IsNullOrWhiteSpace(questionEv.Prompt.ParentToolUseId))
                {
                    var qSub = FindSubagent(questionEv.Prompt.ParentToolUseId);
                    if (qSub is not null)
                    {
                        qSub.HasPendingQuestion = true;
                        qSub.Status = AgentStatus.NeedsYou;
                        qSub.ApplyEvent(questionEv);
                        NotifySubagentsSummaryChanged();
                        SubagentConversationUpdated?.Invoke(qSub);
                    }
                }

                PendingQuestion = questionEv.Prompt;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
                ConversationUpdated?.Invoke();
                break;

            case TurnResultEvent resEv:
                if (!_isReplayingHostBuffer && _pendingSilentEffortTurns > 0)
                {
                    _pendingSilentEffortTurns--;
                    break;
                }

                CancelInterruptAckGrace();
                _builder.Apply(Items, resEv);
                foreach (var liveSub in Subagents)
                {
                    if (!liveSub.IsBackground && liveSub.Status != AgentStatus.Done)
                    {
                        liveSub.CompletePendingTurn(resEv.Timestamp);
                    }
                    else
                    {
                        liveSub.FinalizeStreaming();
                    }
                }

                if (!string.IsNullOrWhiteSpace(resEv.SessionId) && SessionId != resEv.SessionId)
                {
                    SessionId = resEv.SessionId;
                }

                IsCompacting = false;
                ActiveSlashCommand = null;
                if (_activeSlashCommandItem is { } activeSlashItem)
                {
                    if (activeSlashItem.IsRunning)
                    {
                        activeSlashItem.IsRunning = false;
                        activeSlashItem.IsError = resEv.IsError;
                        activeSlashItem.StatusLabel = resEv.IsError
                            ? "failed"
                            : string.Equals(activeSlashItem.CommandName, "/compact", StringComparison.OrdinalIgnoreCase)
                                ? "compacted"
                                : "done";
                    }

                    var hasAssistantReplyAfter = _activeSlashItemIndex >= 0 &&
                        Items.Skip(_activeSlashItemIndex + 1).OfType<AssistantMessageItem>().Any();
                    if (!hasAssistantReplyAfter &&
                        string.IsNullOrWhiteSpace(activeSlashItem.Output) &&
                        !string.IsNullOrWhiteSpace(resEv.ResultText))
                    {
                        activeSlashItem.Output = resEv.ResultText.Trim();
                    }

                    _activeSlashCommandItem = null;
                    _activeSlashItemIndex = -1;
                }

                CancelParentTurnAutoApproveAndPrune();
                PendingQuestion = null;
                foreach (var sub in Subagents)
                {
                    if (!sub.IsBackground && sub.Status != AgentStatus.Done)
                    {
                        sub.Status = AgentStatus.Done;
                    }
                }
                NotifySubagentsSummaryChanged();

                if (resEv.IsError && resEv.TerminalReason != "aborted_streaming")
                {
                    ErrorMessage = string.IsNullOrWhiteSpace(resEv.ResultText)
                        ? "Turn ended with an error"
                        : resEv.ResultText;
                    Status = AgentStatus.NeedsYou;
                }
                else if (HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false })
                {
                    ErrorMessage = null;
                    Status = AgentStatus.NeedsYou;
                }
                else
                {
                    ErrorMessage = null;
                    Status = AgentStatus.Done;
                    if (!_isReplayingHostBuffer)
                    {
                        IsViewed = IsSelected;
                    }
                }

                if (!_isReplayingHostBuffer)
                {
                    SyncRecord();
                }

                ConversationUpdated?.Invoke();

                if (QueuedMessages.Count > 0)
                {
                    var forceSend = _sendNextQueuedOnTurnEnd;
                    _sendNextQueuedOnTurnEnd = false;
                    var shouldDequeue = forceSend || (!resEv.IsError && resEv.TerminalReason != "aborted_streaming");
                    if (shouldDequeue)
                    {
                        var next = QueuedMessages[0];
                        if (next.IsEditing && !forceSend)
                        {
                            _deferredAutoDequeue = true;
                            NotifyQueueChanged();
                        }
                        else
                        {
                            ApplyActiveQueuedEditIfValid(next);
                            _deferredAutoDequeue = false;
                            QueuedMessages.RemoveAt(0);
                            NotifyQueueChanged();
                            _ = DispatchMessageDirectAsync(
                                next.Text,
                                _lastClaudePath,
                                _lastDisableHooks,
                                _lastDefaultPermissionMode,
                                _lastGlobalEnvironment,
                                _lastEnableChrome,
                                _lastAutoRemoteControl,
                                next.SlashDescription);
                        }
                    }
                }
                else
                {
                    _sendNextQueuedOnTurnEnd = false;
                    _deferredAutoDequeue = false;
                    if (!_isReplayingHostBuffer &&
                        Status != AgentStatus.Working &&
                        !string.IsNullOrWhiteSpace(_queuedSilentEffortLevel) &&
                        _process is { IsRunning: true })
                    {
                        var queuedEffort = _queuedSilentEffortLevel;
                        _queuedSilentEffortLevel = null;
                        _ = SendSilentEffortSafeAsync(queuedEffort);
                    }
                }
                break;

            case PermissionDenialsEvent denialsEv:
                foreach (var denial in denialsEv.Denials)
                {
                    RecordBlockedPermission(
                        denial.ToolName,
                        denial.Target,
                        denial.Reason,
                        denial.ToolUseId,
                        denialsEv.Timestamp);
                }
                break;

            case ToolUseEvent toolEv:
                _toolMetaById[toolEv.Entry.ToolUseId] = (toolEv.Entry.ToolName, toolEv.Entry.Target);

                if (!_isReplayingHostBuffer && toolEv.Entry.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (toolEv.Entry.Category == ToolCategory.Subagent &&
                    !IsSubagentDismissed(toolEv.Entry.ToolUseId, null))
                {
                    var parentSub = !string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId)
                        ? FindSubagent(toolEv.Entry.ParentToolUseId)
                        : null;
                    var depth = parentSub is not null
                        ? parentSub.SpawnDepth + 1
                        : (!string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId) ? 2 : 1);
                    var toolSub = GetOrCreateSubagent(
                        toolEv.Entry.ToolUseId,
                        null,
                        toolEv.Entry.Target,
                        toolEv.Entry.SubagentType ?? toolEv.Entry.ToolName,
                        depth,
                        isLive: true,
                        parentSubagentId: toolEv.Entry.ParentToolUseId);
                    toolSub.SetInitialPrompt(toolEv.Entry.SubagentPrompt, toolEv.Timestamp);
                }

                if (!string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId))
                {
                    var targetSub = FindSubagent(toolEv.Entry.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(toolEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, toolEv);
                ConversationUpdated?.Invoke();
                break;

            case TodoListReplacedEvent todoEv:
                if (!string.IsNullOrWhiteSpace(todoEv.ParentToolUseId))
                {
                    var todoSub = FindSubagent(todoEv.ParentToolUseId);
                    todoSub?.ApplyTodoEvent(todoEv);
                }
                else
                {
                    _todoTracker.ApplyReplaced(todoEv.Todos);
                    IsTodoPanelDismissed = false;
                    NotifyTodoStateChanged();
                }
                break;

            case TaskItemCreatedEvent createTaskEv:
                if (!string.IsNullOrWhiteSpace(createTaskEv.ParentToolUseId))
                {
                    var createSub = FindSubagent(createTaskEv.ParentToolUseId);
                    createSub?.ApplyTodoEvent(createTaskEv);
                }
                else
                {
                    _todoTracker.ApplyTaskCreated(createTaskEv.ToolUseId, createTaskEv.Subject, createTaskEv.ActiveForm);
                    IsTodoPanelDismissed = false;
                    NotifyTodoStateChanged();
                }
                break;

            case TaskItemUpdatedEvent updateTaskEv:
                if (!string.IsNullOrWhiteSpace(updateTaskEv.ParentToolUseId))
                {
                    var updateSub = FindSubagent(updateTaskEv.ParentToolUseId);
                    updateSub?.ApplyTodoEvent(updateTaskEv);
                }
                else if (_todoTracker.ApplyTaskUpdated(updateTaskEv.TaskId, updateTaskEv.Status, updateTaskEv.Subject, updateTaskEv.ActiveForm))
                {
                    NotifyTodoStateChanged();
                }
                break;

            case ToolResultEvent toolResEv:
                if (!string.IsNullOrWhiteSpace(toolResEv.ParentToolUseId))
                {
                    FindSubagent(toolResEv.ParentToolUseId)?.ApplyTodoEvent(toolResEv);
                }
                else if (_todoTracker.ApplyTaskCreateResult(toolResEv.ToolUseId, toolResEv.Preview))
                {
                    NotifyTodoStateChanged();
                }

                if (toolResEv.IsError && ClaudePermissionsService.LooksLikePermissionError(toolResEv.Preview))
                {
                    var hasMeta = _toolMetaById.TryGetValue(toolResEv.ToolUseId, out var meta);
                    RecordBlockedPermission(
                        hasMeta ? meta.ToolName : "Tool",
                        hasMeta ? meta.Target : string.Empty,
                        toolResEv.Preview ?? string.Empty,
                        toolResEv.ToolUseId,
                        DateTimeOffset.UtcNow);
                }

                var finishedSub = FindSubagent(toolResEv.ToolUseId);
                if (finishedSub is not null && !finishedSub.IsBackground)
                {
                    finishedSub.Status = AgentStatus.Done;
                    NotifySubagentsSummaryChanged();
                }

                if (!string.IsNullOrWhiteSpace(toolResEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(toolResEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(toolResEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(toolResEv.BackgroundTaskId) ||
                        !string.IsNullOrWhiteSpace(toolResEv.BackgroundOutputFile))
                    {
                        GetOrCreateBackgroundTask(
                            toolResEv.BackgroundTaskId ?? toolResEv.ToolUseId,
                            toolResEv.ToolUseId,
                            "local_bash",
                            string.Empty,
                            null,
                            toolResEv.BackgroundOutputFile,
                            DateTimeOffset.UtcNow);
                        NotifyTasksChanged();
                    }
                }

                _builder.Apply(Items, toolResEv);
                ConversationUpdated?.Invoke();
                break;

            case UserTextEvent userEv:
                if (!string.IsNullOrWhiteSpace(userEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(userEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(userEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, userEv);
                ConversationUpdated?.Invoke();
                break;

            case SkillPromptEvent skillEv:
                if (!string.IsNullOrWhiteSpace(skillEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(skillEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(skillEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, skillEv);
                ConversationUpdated?.Invoke();
                break;

            case AssistantTextDeltaEvent deltaEv:
                if (!_isReplayingHostBuffer && deltaEv.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (!string.IsNullOrWhiteSpace(deltaEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(deltaEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(deltaEv, allowLiveReveal);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, deltaEv);
                ConversationUpdated?.Invoke();
                break;

            case AssistantTextEvent textEv:
                if (textEv.ParentToolUseId is null &&
                    _pendingSilentEffortTurns > 0 &&
                    ClaudeProtocol.TryParseEffortLevelFromOutput(textEv.Text, out var silentEffort))
                {
                    var normSilent = NormalizeEffortLevel(silentEffort);
                    if (normSilent is not null)
                    {
                        EffortLevel = normSilent;
                    }

                    break;
                }

                if (!_isReplayingHostBuffer && textEv.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (!string.IsNullOrWhiteSpace(textEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(textEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(textEv, allowLiveReveal);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, textEv);
                ConversationUpdated?.Invoke();
                break;

            case AssistantAttachmentEvent attEv:
                if (!_isReplayingHostBuffer && attEv.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (!string.IsNullOrWhiteSpace(attEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(attEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(attEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, attEv);
                ConversationUpdated?.Invoke();
                break;

            default:
                _builder.Apply(Items, ev);
                ConversationUpdated?.Invoke();
                break;
        }
    }

    public static string GetSubagentPersistenceKey(SubagentViewModel sub)
    {
        return !string.IsNullOrWhiteSpace(sub.ToolUseId) ? sub.ToolUseId : sub.TaskId;
    }

    public SubagentViewModel? FindSubagentByKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        return FindSubagent(key);
    }

    private SubagentViewModel? FindSubagent(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return Subagents.FirstOrDefault(s =>
            string.Equals(s.ToolUseId, id, StringComparison.Ordinal) ||
            string.Equals(s.TaskId, id, StringComparison.Ordinal));
    }

    private SubagentViewModel GetOrCreateSubagent(
        string toolUseId,
        string? taskId,
        string? description,
        string? subagentType,
        int spawnDepth,
        bool isLive,
        string? parentSubagentId = null)
    {
        var existing = (!string.IsNullOrWhiteSpace(toolUseId) ? FindSubagent(toolUseId) : null)
            ?? (!string.IsNullOrWhiteSpace(taskId) ? FindSubagent(taskId) : null);

        var parentSub = !string.IsNullOrWhiteSpace(parentSubagentId) ? FindSubagent(parentSubagentId) : null;
        var resolvedDepth = parentSub is not null ? Math.Max(spawnDepth, parentSub.SpawnDepth + 1) : spawnDepth;

        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(toolUseId) && string.IsNullOrWhiteSpace(existing.ToolUseId))
            {
                existing.ToolUseId = toolUseId;
            }

            if (!string.IsNullOrWhiteSpace(taskId) && string.IsNullOrWhiteSpace(existing.TaskId))
            {
                existing.TaskId = taskId;
            }

            if (!string.IsNullOrWhiteSpace(parentSubagentId) && string.IsNullOrWhiteSpace(existing.ParentSubagentId))
            {
                existing.ParentSubagentId = parentSubagentId;
            }

            if (!string.IsNullOrWhiteSpace(description) &&
                (string.IsNullOrWhiteSpace(existing.Name) || existing.Name == existing.SubagentType))
            {
                existing.Name = description;
            }

            if (!string.IsNullOrWhiteSpace(subagentType))
            {
                existing.SubagentType = subagentType;
            }

            if (resolvedDepth > existing.SpawnDepth)
            {
                existing.SpawnDepth = resolvedDepth;
            }

            if (ShouldRestoreChildrenExpanded(toolUseId, taskId) && !existing.IsChildrenExpanded)
            {
                _isSyncingSubagentPersistence = true;
                try
                {
                    existing.IsChildrenExpanded = true;
                }
                finally
                {
                    _isSyncingSubagentPersistence = false;
                }
            }

            return existing;
        }

        var created = new SubagentViewModel(
            this,
            toolUseId,
            taskId ?? string.Empty,
            string.IsNullOrWhiteSpace(description) ? (subagentType ?? "Agent") : description,
            subagentType ?? "Agent",
            resolvedDepth)
        {
            ParentSubagentId = string.IsNullOrWhiteSpace(parentSubagentId) ? null : parentSubagentId
        };

        if (isLive)
        {
            created.Status = AgentStatus.Working;
        }

        if (ShouldRestoreChildrenExpanded(toolUseId, taskId))
        {
            _isSyncingSubagentPersistence = true;
            try
            {
                created.IsChildrenExpanded = true;
            }
            finally
            {
                _isSyncingSubagentPersistence = false;
            }
        }

        created.PropertyChanged += OnSubagentPropertyChanged;
        Subagents.Add(created);
        NotifySubagentsSummaryChanged();
        return created;
    }

    private bool ShouldRestoreChildrenExpanded(string? toolUseId, string? taskId)
    {
        return (!string.IsNullOrWhiteSpace(toolUseId) && _restoredExpandedSubagentIds.Contains(toolUseId)) ||
               (!string.IsNullOrWhiteSpace(taskId) && _restoredExpandedSubagentIds.Contains(taskId));
    }

    private void OnSubagentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SubagentViewModel.IsChildrenExpanded) ||
            _isSyncingSubagentPersistence ||
            _isLoadingTranscript)
        {
            return;
        }

        var ids = Subagents
            .Where(s => s.IsChildrenExpanded)
            .Select(GetSubagentPersistenceKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Record.ExpandedSubagentIds = ids.Count > 0 ? ids : null;
        _onChanged(this);
    }

    private void RefreshVisibleSubagents()
    {
        var childrenByParent = new Dictionary<SubagentViewModel, List<SubagentViewModel>>();
        foreach (var sub in Subagents)
        {
            var candidateParent = !string.IsNullOrWhiteSpace(sub.ParentSubagentId)
                ? FindSubagent(sub.ParentSubagentId)
                : null;
            if (candidateParent is not null && !WouldCreateCycle(sub, candidateParent))
            {
                sub.ParentSubagent = candidateParent;
                if (!childrenByParent.TryGetValue(candidateParent, out var list))
                {
                    list = [];
                    childrenByParent[candidateParent] = list;
                }

                list.Add(sub);
            }
            else
            {
                sub.ParentSubagent = null;
            }
        }

        foreach (var sub in Subagents)
        {
            var desiredChildren = childrenByParent.TryGetValue(sub, out var list) ? list : [];
            SyncFilteredCollection(sub.ChildSubagents, desiredChildren);
        }

        foreach (var root in Subagents.Where(s => s.ParentSubagent is null))
        {
            root.RefreshVisibleChildren(ShowCompletedSubagents);
        }

        var desiredRoots = Subagents
            .Where(s => s.ParentSubagent is null && (ShowCompletedSubagents || !s.IsDone || s.HasVisibleChildSubagents))
            .ToList();
        SyncFilteredCollection(VisibleSubagents, desiredRoots);
        var desiredFlat = new List<SubagentViewModel>();
        AppendFlatSubagents(VisibleSubagents, desiredFlat);
        SyncFilteredCollection(FlatVisibleSubagents, desiredFlat);
        var allOrdered = new List<SubagentViewModel>();
        var seenAll = new HashSet<SubagentViewModel>();
        AppendAllFlatSubagents(Subagents.Where(s => s.ParentSubagent is null), allOrdered, seenAll);
        SyncFilteredCollection(ActiveFlatSubagents, allOrdered.Where(s => !s.IsDone).ToList());
        SyncFilteredCollection(CompletedFlatSubagents, allOrdered.Where(s => s.IsDone).ToList());
        if (VisibleSubagents.Count > 0 && _restoreExpandedWhenSubagentsAppear && !IsSubagentsExpanded)
        {
            _restoreExpandedWhenSubagentsAppear = false;
            _isAutoCollapsingSubagents = true;
            try
            {
                IsSubagentsExpanded = true;
            }
            finally
            {
                _isAutoCollapsingSubagents = false;
            }
        }
        else if (VisibleSubagents.Count == 0 && IsSubagentsExpanded)
        {
            if (_isLoadingTranscript)
            {
                _isAutoCollapsingSubagents = true;
                try
                {
                    IsSubagentsExpanded = false;
                }
                finally
                {
                    _isAutoCollapsingSubagents = false;
                }
            }
            else
            {
                IsSubagentsExpanded = false;
            }
        }
    }

    private static bool WouldCreateCycle(SubagentViewModel sub, SubagentViewModel candidateParent)
    {
        var current = candidateParent;
        var steps = 0;
        while (current is not null && steps++ < 16)
        {
            if (ReferenceEquals(current, sub))
            {
                return true;
            }

            current = current.ParentSubagent;
        }

        return false;
    }

    private void RefreshVisibleBackgroundTasks()
    {
        var desired = BackgroundTasks.Where(t => ShowCompletedTasks || t.IsRunning).ToList();
        SyncFilteredCollection(VisibleBackgroundTasks, desired);
    }

    private static void SyncFilteredCollection<T>(ObservableCollection<T> target, List<T> desired)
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

    private void NotifySubagentsSummaryChanged()
    {
        RefreshVisibleSubagents();
        OnPropertyChanged(nameof(HasSubagents));
        OnPropertyChanged(nameof(ActiveSubagentsCount));
        OnPropertyChanged(nameof(HasActiveSubagents));
        OnPropertyChanged(nameof(ActiveSubagentsCountText));
        OnPropertyChanged(nameof(CompletedSubagentsCount));
        OnPropertyChanged(nameof(CompletedSubagentsCountText));
        OnPropertyChanged(nameof(HasCompletedSubagents));
        OnPropertyChanged(nameof(HasVisibleSubagents));
        OnPropertyChanged(nameof(HasExpandedSubagents));
        OnPropertyChanged(nameof(ToggleCompletedSubagentsLabel));
        OnPropertyChanged(nameof(SubagentCountText));
        OnPropertyChanged(nameof(SubagentsHeaderText));
        OnPropertyChanged(nameof(HasWorkingSubagent));
        OnPropertyChanged(nameof(HasNeedsYouSubagent));
        OnPropertyChanged(nameof(HasHiddenCompletedSubagents));
        OnPropertyChanged(nameof(HiddenCompletedBadgeText));
        OnPropertyChanged(nameof(HasSidebarSubagentChip));
        OnPropertyChanged(nameof(SidebarSubagentChipText));
        OnPropertyChanged(nameof(SidebarSubagentChipTooltip));
        OnPropertyChanged(nameof(SubagentsCrewSummary));
        OnPropertyChanged(nameof(ShowDoneShortLabel));
    }

    private static void AppendFlatSubagents(IEnumerable<SubagentViewModel> nodes, List<SubagentViewModel> target)
    {
        foreach (var node in nodes)
        {
            target.Add(node);
            if (node.VisibleChildSubagents.Count > 0)
            {
                AppendFlatSubagents(node.VisibleChildSubagents, target);
            }
        }
    }

    private static void AppendAllFlatSubagents(
        IEnumerable<SubagentViewModel> nodes,
        List<SubagentViewModel> target,
        HashSet<SubagentViewModel> seen)
    {
        foreach (var node in nodes)
        {
            if (!seen.Add(node))
            {
                continue;
            }

            target.Add(node);
            if (node.ChildSubagents.Count > 0)
            {
                AppendAllFlatSubagents(node.ChildSubagents, target, seen);
            }
        }
    }

    private void LoadHistoricalSubagentsFromDisk(string parentTranscriptPath)
    {
        var parentDir = Path.GetDirectoryName(parentTranscriptPath);
        if (string.IsNullOrWhiteSpace(parentDir) || string.IsNullOrWhiteSpace(SessionId))
        {
            return;
        }

        var subDir = Path.Combine(parentDir, SessionId, "subagents");
        if (!Directory.Exists(subDir))
        {
            return;
        }

        List<string> jsonlFiles;
        try
        {
            jsonlFiles = Directory.EnumerateFiles(subDir, "agent-*.jsonl", SearchOption.TopDirectoryOnly)
                .OrderBy(f => File.GetLastWriteTimeUtc(f))
                .ToList();
        }
        catch
        {
            return;
        }

        foreach (var filePath in jsonlFiles)
        {
            var fileName = Path.GetFileNameWithoutExtension(filePath);
            var taskId = fileName.StartsWith("agent-", StringComparison.Ordinal) ? fileName[6..] : fileName;
            var metaPath = Path.Combine(subDir, $"{fileName}.meta.json");

            var subagentType = "Agent";
            var description = taskId;
            var toolUseId = taskId;
            var spawnDepth = 1;
            string? parentSubagentId = null;

            if (File.Exists(metaPath))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(metaPath));
                    var root = doc.RootElement;
                    if (root.TryGetProperty("agentType", out var at) && at.ValueKind == JsonValueKind.String)
                    {
                        subagentType = at.GetString() ?? subagentType;
                    }

                    if (root.TryGetProperty("description", out var desc) && desc.ValueKind == JsonValueKind.String)
                    {
                        description = desc.GetString() ?? description;
                    }

                    if (root.TryGetProperty("toolUseId", out var tuid) && tuid.ValueKind == JsonValueKind.String)
                    {
                        toolUseId = tuid.GetString() ?? toolUseId;
                    }

                    if (root.TryGetProperty("spawnDepth", out var sd) && sd.ValueKind == JsonValueKind.Number && sd.TryGetInt32(out var depth))
                    {
                        spawnDepth = depth;
                    }

                    parentSubagentId = ReadOptionalString(root, "parentToolUseId")
                        ?? ReadOptionalString(root, "parent_tool_use_id")
                        ?? ReadOptionalString(root, "parentTaskId")
                        ?? ReadOptionalString(root, "parentAgentId");
                }
                catch
                {
                }
            }

            if (string.IsNullOrWhiteSpace(parentSubagentId) &&
                _subagentParentByToolUseId.TryGetValue(toolUseId, out var mappedParent))
            {
                parentSubagentId = mappedParent;
            }

            if (IsSubagentDismissed(toolUseId, taskId))
            {
                continue;
            }

            var sub = GetOrCreateSubagent(toolUseId, taskId, description, subagentType, spawnDepth, isLive: false, parentSubagentId: parentSubagentId);
            sub.TranscriptFilePath = filePath;
            if (_subagentPromptByToolUseId.TryGetValue(toolUseId, out var savedPrompt))
            {
                sub.SetInitialPrompt(savedPrompt.Prompt, savedPrompt.Timestamp);
            }
            sub.Status = AgentStatus.Done;
        }

        NotifySubagentsSummaryChanged();
    }

    private static string? ReadOptionalString(JsonElement root, string propName)
    {
        return root.TryGetProperty(propName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private void HandleProcessExited(int exitCode, string? stderr)
    {
        _dispatch(() =>
        {
            if (_stoppingIntentional)
            {
                return;
            }

            _process = null;
            MarkActiveChildrenStopped();
            ResetRemoteControlState();
            OnPropertyChanged(nameof(IsProcessRunning));
            if (Status == AgentStatus.Working)
            {
                ErrorMessage = !string.IsNullOrWhiteSpace(stderr)
                    ? stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim()
                    : $"claude exited with code {exitCode}";
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        });
    }

    private void ResetRemoteControlState()
    {
        IsRemoteControlConnected = false;
        IsRemoteControlConnecting = false;
        RemoteControlUrl = null;
        _announceNextRemoteUrl = false;
    }

    private async Task SendAutoRemoteControlAsync(ClaudeAgentProcess proc)
    {
        try
        {
            await proc.SendRemoteControlAsync(true);
        }
        catch (Exception ex)
        {
            _dispatch(() =>
            {
                IsRemoteControlConnecting = false;
                ErrorMessage = ex.Message;
            });
        }
    }

    private BackgroundTaskViewModel? FindBackgroundTask(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return BackgroundTasks.FirstOrDefault(t =>
            string.Equals(t.TaskId, id, StringComparison.Ordinal) ||
            string.Equals(t.ToolUseId, id, StringComparison.Ordinal));
    }

    private BackgroundTaskViewModel GetOrCreateBackgroundTask(
        string taskId,
        string? toolUseId,
        string taskType,
        string description,
        string? command,
        string? outputFile,
        DateTimeOffset startedAtUtc)
    {
        var existing = (!string.IsNullOrWhiteSpace(taskId) ? FindBackgroundTask(taskId) : null)
            ?? (!string.IsNullOrWhiteSpace(toolUseId) ? FindBackgroundTask(toolUseId) : null);

        string? resolvedCommand = command;
        string effectiveType = taskType;
        if (!string.IsNullOrWhiteSpace(toolUseId) && _toolMetaById.TryGetValue(toolUseId, out var meta))
        {
            if (string.Equals(meta.ToolName, "Monitor", StringComparison.OrdinalIgnoreCase) &&
                !effectiveType.Contains("monitor", StringComparison.OrdinalIgnoreCase))
            {
                effectiveType = "monitor";
            }

            if (string.IsNullOrWhiteSpace(resolvedCommand) && !string.IsNullOrWhiteSpace(meta.Target))
            {
                resolvedCommand = meta.Target;
            }
        }

        var resolvedDescription = !string.IsNullOrWhiteSpace(description)
            ? description
            : !string.IsNullOrWhiteSpace(resolvedCommand)
                ? resolvedCommand
                : effectiveType.Contains("monitor", StringComparison.OrdinalIgnoreCase)
                    ? "monitor"
                    : "shell";

        if (existing is not null)
        {
            if (string.IsNullOrWhiteSpace(existing.SessionId) && !string.IsNullOrWhiteSpace(SessionId))
            {
                existing.SessionId = SessionId;
            }

            if (!string.IsNullOrWhiteSpace(toolUseId) && string.IsNullOrWhiteSpace(existing.ToolUseId))
            {
                existing.ToolUseId = toolUseId;
            }

            if (effectiveType.Contains("monitor", StringComparison.OrdinalIgnoreCase) &&
                !existing.TaskType.Contains("monitor", StringComparison.OrdinalIgnoreCase))
            {
                existing.TaskType = effectiveType;
            }

            if (!string.IsNullOrWhiteSpace(description))
            {
                existing.Description = description;
            }
            else if (string.IsNullOrWhiteSpace(existing.Description) || existing.Description == existing.TaskId)
            {
                existing.Description = resolvedDescription;
            }

            if (!string.IsNullOrWhiteSpace(resolvedCommand) && string.IsNullOrWhiteSpace(existing.Command))
            {
                existing.Command = resolvedCommand;
            }

            if (!string.IsNullOrWhiteSpace(outputFile) && string.IsNullOrWhiteSpace(existing.OutputFile))
            {
                existing.OutputFile = outputFile;
            }

            return existing;
        }

        var created = new BackgroundTaskViewModel(
            taskId,
            toolUseId,
            effectiveType,
            resolvedDescription,
            resolvedCommand,
            outputFile,
            startedAtUtc,
            StopTaskAsync)
        {
            SessionId = SessionId
        };

        BackgroundTasks.Insert(0, created);
        return created;
    }

    private void MarkActiveChildrenStopped()
    {
        var taskChanged = false;
        foreach (var task in BackgroundTasks)
        {
            if (task.IsRunning)
            {
                task.Status = "stopped";
                taskChanged = true;
            }
        }

        if (taskChanged)
        {
            NotifyTasksChanged();
        }

        var subChanged = false;
        foreach (var sub in Subagents)
        {
            if (sub.Status != AgentStatus.Done)
            {
                sub.Status = AgentStatus.Done;
                subChanged = true;
            }
        }

        if (subChanged)
        {
            NotifySubagentsSummaryChanged();
        }
    }

    private void NotifyTasksChanged()
    {
        RefreshVisibleBackgroundTasks();
        OnPropertyChanged(nameof(HasBackgroundTasks));
        OnPropertyChanged(nameof(HasCompletedBackgroundTasks));
        OnPropertyChanged(nameof(HasVisibleBackgroundTasks));
        OnPropertyChanged(nameof(ToggleCompletedTasksLabel));
        OnPropertyChanged(nameof(RunningTasksCount));
        OnPropertyChanged(nameof(HasRunningTasks));
        OnPropertyChanged(nameof(TasksBadgeText));
        OnPropertyChanged(nameof(ShellCountText));
    }

    public static bool IsSyntheticModel(string? model) =>
        string.Equals(model?.Trim(), "<synthetic>", StringComparison.OrdinalIgnoreCase);

    private void ApplyCompactBoundaryStats(CompactBoundaryEvent compactEv)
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

    private bool TryResolveKnownContextWindow(string? model, out int window)
    {
        window = 0;
        if (string.IsNullOrWhiteSpace(model) || _knownModelContextWindows.Count == 0)
        {
            return false;
        }

        if (_knownModelContextWindows.TryGetValue(model.Trim(), out window) && window > 0)
        {
            return true;
        }

        var targetShort = FormatShortModel(model);
        foreach (var kv in _knownModelContextWindows)
        {
            if (kv.Value > 0 && string.Equals(FormatShortModel(kv.Key), targetShort, StringComparison.OrdinalIgnoreCase))
            {
                window = kv.Value;
                return true;
            }
        }

        window = 0;
        return false;
    }

    private void ApplyUsageUpdate(UsageUpdateEvent u)
    {
        if (u.IsSidechain && string.IsNullOrWhiteSpace(u.ParentToolUseId))
        {
            return;
        }

        if (u.ModelContextWindows is not null)
        {
            foreach (var kv in u.ModelContextWindows)
            {
                if (!string.IsNullOrWhiteSpace(kv.Key) && !IsSyntheticModel(kv.Key) && kv.Value > 0)
                {
                    _knownModelContextWindows[kv.Key.Trim()] = kv.Value;
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(u.Model) && !IsSyntheticModel(u.Model))
        {
            ModelName = u.Model;
            if (u.ContextWindow is > 0 && (u.ModelContextWindows is null || u.ModelContextWindows.Count <= 1))
            {
                _knownModelContextWindows[u.Model.Trim()] = u.ContextWindow.Value;
            }

            if (TryResolveKnownContextWindow(u.Model, out var knownWindow))
            {
                _hasExactContextWindow = true;
                ContextWindowTokens = knownWindow;
            }
            else if (!_hasExactContextWindow && !u.ContextWindow.HasValue)
            {
                ContextWindowTokens = ClaudeProtocol.InferContextWindowFromModel(u.Model);
            }
        }

        if (TryResolveKnownContextWindow(ModelName, out var exactForActive))
        {
            _hasExactContextWindow = true;
            ContextWindowTokens = exactForActive;
        }
        else if (u.ContextWindow is > 0 &&
                 (u.ModelContextWindows is null || u.ModelContextWindows.Count <= 1 || string.IsNullOrWhiteSpace(ModelName)))
        {
            _hasExactContextWindow = true;
            ContextWindowTokens = u.ContextWindow.Value;
        }

        if (u.TotalCostUsd.HasValue)
        {
            TotalCostUsd = u.TotalCostUsd.Value;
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

    public static string FormatTokens(int tokens)
    {
        if (tokens >= 999_950)
        {
            return $"{tokens / 1_000_000.0:0.#}M";
        }

        if (tokens >= 1_000)
        {
            return $"{tokens / 1_000.0:0.#}k";
        }

        return tokens.ToString();
    }

    public static string FormatShortModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) ||
            string.Equals(model.Trim(), "default", StringComparison.OrdinalIgnoreCase) ||
            IsSyntheticModel(model))
        {
            return "model: default";
        }

        var shortName = model.Trim();
        var anthropicIdx = shortName.IndexOf("anthropic.", StringComparison.OrdinalIgnoreCase);
        if (anthropicIdx >= 0)
        {
            shortName = shortName[(anthropicIdx + 10)..];
        }

        var colonIdx = shortName.IndexOf(':');
        if (colonIdx > 0)
        {
            shortName = shortName[..colonIdx];
        }

        var bracketIdx = shortName.IndexOf('[');
        if (bracketIdx > 0)
        {
            shortName = shortName[..bracketIdx];
        }

        var vIdx = shortName.LastIndexOf("-v", StringComparison.OrdinalIgnoreCase);
        if (vIdx > 0 && shortName[(vIdx + 2)..].Length > 0 && shortName[(vIdx + 2)..].All(char.IsDigit))
        {
            shortName = shortName[..vIdx];
        }

        if (shortName.StartsWith("claude-", StringComparison.OrdinalIgnoreCase))
        {
            shortName = shortName[7..];
        }

        var parts = shortName.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 &&
            int.TryParse(parts[1], out _) &&
            int.TryParse(parts[2], out _) &&
            (parts.Length == 3 || parts[3].Length == 8))
        {
            return $"{parts[0]} {parts[1]}.{parts[2]}";
        }

        if (parts.Length >= 2 && int.TryParse(parts[1], out _) && parts.Length == 2)
        {
            return $"{parts[0]} {parts[1]}";
        }

        return shortName;
    }

    private static string FormatPermissionMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return "mode: default";
        }

        return mode.Trim().ToLowerInvariant() switch
        {
            "auto" => "mode: auto",
            "manual" or "default" => "mode: manual",
            "acceptedits" => "mode: accept edits",
            "plan" => "mode: plan",
            "dontask" => "mode: don't ask",
            _ => $"mode: {mode}"
        };
    }

    private void SyncRecord()
    {
        if (_isReplayingHostBuffer)
        {
            return;
        }

        Record.SessionId = SessionId;
        Record.Status = Status;
        Record.IsViewed = IsViewed;
        Record.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _onChanged(this);
    }

    private static string GetFolderShortName(string workingDirectory)
    {
        var trimmed = workingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmed))
        {
            return workingDirectory;
        }

        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private void HandleRawJsonLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || ClaudeProtocol.IsStreamEventLine(line))
        {
            return;
        }

        var seq = Interlocked.Increment(ref _rawJsonSequence);
        var entry = RawJsonEntry.Parse(line, seq);
        _dispatch(() => AppendRawJsonEntry(entry));
    }

    public void RecordRawJsonLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || ClaudeProtocol.IsStreamEventLine(line))
        {
            return;
        }

        var seq = Interlocked.Increment(ref _rawJsonSequence);
        var entry = RawJsonEntry.Parse(line, seq);
        AppendRawJsonEntry(entry);
    }

    private void AppendRawJsonEntry(RawJsonEntry entry)
    {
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

        if (!string.IsNullOrWhiteSpace(entry.ParentToolUseId))
        {
            FindSubagent(entry.ParentToolUseId)?.RecordRawJsonLine(entry.RawJson);
        }
    }

    public void RecordBlockedPermission(
        string toolName,
        string? target,
        string? reason,
        string? toolUseId,
        DateTimeOffset timestamp)
    {
        var cleanTool = string.IsNullOrWhiteSpace(toolName) ? "Unknown" : toolName.Trim();
        var cleanTarget = (target ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        var cleanReason = (reason ?? string.Empty).Replace('\r', ' ').Replace('\n', ' ').Trim();
        var (exactRule, broadRule) = ClaudePermissionsService.BuildSuggestedRules(cleanTool, cleanTarget);

        foreach (var existing in BlockedPermissions)
        {
            if (string.Equals(existing.ExactRule, exactRule, StringComparison.OrdinalIgnoreCase))
            {
                existing.Timestamp = timestamp;
                return;
            }
        }

        BlockedPermissions.Add(new BlockedPermissionRecord
        {
            Id = !string.IsNullOrWhiteSpace(toolUseId) ? toolUseId : Guid.NewGuid().ToString("N")[..10],
            ToolName = cleanTool,
            Target = cleanTarget,
            Reason = cleanReason,
            ExactRule = exactRule,
            BroadRule = broadRule,
            Timestamp = timestamp
        });

        OnPropertyChanged(nameof(HasBlockedPermissions));
        OnPropertyChanged(nameof(BlockedPermissionsCountText));
        OnPropertyChanged(nameof(PermissionsButtonLabel));
        BlockedPermissionsChanged?.Invoke();
    }

    private static (int Count, ConversationItem? LastItem, int LastAssistantLength) GetMeaningfulItemsSnapshot(
        ObservableCollection<ConversationItem> items)
    {
        var count = items.Count;
        if (count > 0 && items[count - 1] is ResponseTimestampItem)
        {
            count--;
        }

        if (count == 0)
        {
            return (0, null, 0);
        }

        var last = items[count - 1];
        var len = (last as AssistantMessageItem)?.Markdown.Length ?? 0;
        return (count, last, len);
    }
}
