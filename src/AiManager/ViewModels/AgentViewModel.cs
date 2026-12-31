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
    private ConversationBuilder _builder = new();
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
    private bool _parentWasWorkingBeforePrompt;
    private readonly Dictionary<string, (string ToolName, string Target)> _toolMetaById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (string Prompt, DateTimeOffset Timestamp)> _subagentPromptByToolUseId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _subagentParentByToolUseId = new(StringComparer.Ordinal);
    private readonly List<RunningShellHandle> _activeLocalShells = [];
    private readonly PermissionQueueController _permissions = new();
    private readonly RawJsonBuffer _rawJson = new();
    private readonly UsageAndCacheTracker _usageTracker = new();
    private const int MaxLocalShellOutputChars = 64 * 1024;
    private readonly SemaphoreSlim _processStartLock = new(1, 1);
    private ClaudeAgentProcess? _process;
    private bool _stoppingIntentional;
    private bool? _autoRemoteControlPreference;
    private bool _announceNextRemoteUrl;
    private bool _sendNextQueuedOnTurnEnd;
    private bool _deferredAutoDequeue;
    private bool _isReplayingHostBuffer;
    private bool _suppressHistoricalParentItems;
    private HashSet<string>? _replayTerminalSubagentIds;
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
    private bool _suppressItemsChanged;
    private bool _suppressSubagentRefresh;
    private bool _suppressMetadataNotifications;
    private bool _hasLoadedTranscript = true;
    private Task? _transcriptLoadTask;
    private readonly object _transcriptLoadLock = new();
    private string? _deferredProjectsDirOverride;
    private bool _isSyncingSubagentPersistence;
    private CancellationTokenSource? _interruptAckGraceCts;

    public bool HasLoadedTranscript => _hasLoadedTranscript;

    public TimeSpan InterruptAckGraceDelay { get; set; } = TimeSpan.FromMilliseconds(500);
    public TimeSpan AutoApproveTickInterval { get; set; } = TimeSpan.FromSeconds(1);
    public Func<DateTimeOffset> UtcNowProvider { get; set; } = static () => DateTimeOffset.UtcNow;
    public DateTimeOffset? LastCacheActivityUtc => _usageTracker.LastCacheActivityUtc;
    public TimeSpan CacheTtl => _usageTracker.CacheTtl;
    public event Action<AgentViewModel, AgentNotificationKind, string?>? NotificationRequested;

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
        if (Avalonia.Application.Current is null)
        {
            RefreshGitBranch();
        }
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
        Subagents.CollectionChanged += (_, _) =>
        {
            if (!_suppressSubagentRefresh)
            {
                RefreshVisibleSubagents();
            }
        };
        BackgroundTasks.CollectionChanged += (_, _) => RefreshVisibleBackgroundTasks();
    }

    public AgentRecord Record { get; }
    public BuiltInTerminalViewModel Terminal { get; }
    public string Id => Record.Id;
    public string WorkingDirectory => Record.WorkingDirectory;
    public string FolderShortName => GetFolderShortName(Record.WorkingDirectory);

    public BulkObservableCollection<ConversationItem> Items { get; } = [];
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
    public ObservableCollection<RawJsonEntry> RawJsonEntries => _rawJson.Entries;
    public ObservableCollection<RawJsonRailItem> RawJsonRailItems => _rawJson.RailItems;
    public ObservableCollection<BlockedPermissionRecord> BlockedPermissions => _permissions.Blocked;
    public bool HasRawJsonEntries => _rawJson.HasEntries;
    public string RawJsonCountText => _rawJson.CountText;
    public string RawJsonButtonLabel => _rawJson.ButtonLabel;
    public bool HasBlockedPermissions => BlockedPermissions.Count > 0;
    public string BlockedPermissionsCountText => BlockedPermissions.Count.ToString();
    public string PermissionsButtonLabel => BlockedPermissions.Count > 0 ? $"permissions ({BlockedPermissions.Count})" : "permissions";
    public event Action<RawJsonEntry>? RawJsonEntryAdded
    {
        add => _rawJson.EntryAdded += value;
        remove => _rawJson.EntryAdded -= value;
    }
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
    public string CopySessionIdTooltip => HasSessionId ? $"copy session id ({SessionId})" : string.Empty;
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
        Func<string, string?>? getProcessEnv = null,
        ClaudeUserSettings? preloadedSettings = null)
    {
        var settings = preloadedSettings ?? ClaudeSettingsReader.Read(WorkingDirectory, claudeRootOverride);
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
                ContextWindowTokens = _usageTracker.ApplyModelContextWindow(resolved, FormatShortModel);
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
    [NotifyPropertyChangedFor(nameof(CopySessionIdTooltip))]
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

}
