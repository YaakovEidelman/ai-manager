using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    private readonly AgentStore _store;
    private readonly ClaudeSessionCatalog _catalog;
    private readonly AppConfig _config;
    private readonly List<AgentViewModel> _allAgents = [];
    private readonly List<string> _groupNames = [];
    private readonly Dictionary<string, AgentGroupViewModel> _groupVmsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _saveLock = new(1, 1);
    private List<SlashCommandInfo> _liveSlashCommands = [];
    private List<SlashCommandInfo> _userSkills = [];
    private List<SlashCommandInfo> _projectSkills = [];
    private List<SlashCommandInfo> _allSlashCommands = [];
    private List<ModelOptionInfo> _availableModels = [];
    private DateTime? _lastModelsRefreshClaudeWriteUtc;
    private DateTime? _lastLoadedModelsCacheWriteUtc;
    private bool _hasAuthoritativeLiveModels;
    private static readonly TimeSpan ProjectSkillsCacheTtl = TimeSpan.FromSeconds(60);
    private readonly Dictionary<string, (DateTimeOffset LoadedAt, List<SlashCommandInfo> Skills)> _projectSkillsCache = new(StringComparer.OrdinalIgnoreCase);
    private int _projectSkillsRequestVersion;
    private string? _lastProjectSkillDir;
    private string? _cachedMentionDir;
    private DateTimeOffset _cachedMentionAt;
    private List<FileMentionItem> _cachedMentionEntries = [];
    private int _mentionLoadVersion;
    private int _inputCaretIndex;
    private bool _hasExternalCaretSync;
    private MentionSpan? _activeMentionSpan;
    private string? _renamingGroupName;
    private AgentViewModel? _pendingGroupAssignAgent;
    private string? _claudePath;
    private Task _pendingSaveTask = Task.CompletedTask;
    private readonly object _saveQueueLock = new();
    private List<AgentRecord>? _queuedSaveSnapshot;
    private bool _isSaveWorkerRunning;
    private volatile bool _isDirtyForSave;
    private AgentHostClient? _hostClient;
    private AgentViewModel? _editingAgent;
    private bool _isSwappingDraft;
    private bool _isBatchSelecting;
    private bool _isRestoringPersistedState;
    private string? _pendingRestoreSubagentId;
    private string? _pendingRestoreAgentId;
    private readonly string? _userProfileOverride;
    private readonly IMicrophoneRecorder _mainMicRecorder;
    private readonly Func<IMicrophoneRecorder> _sideChatMicFactory;
    private readonly IVoiceTranscriptionService _voiceTranscriber;
    private readonly Dictionary<string, SideChatViewModel> _sideChatsByAgentId = new(StringComparer.Ordinal);
    private string? _detectedClaudeVoiceMode;

    internal bool IsBatchSelecting => _isBatchSelecting;

    public MainViewModel() : this(new AgentStore(), new ClaudeSessionCatalog())
    {
    }

    public MainViewModel(
        AgentStore store,
        ClaudeSessionCatalog? catalog = null,
        string? userProfileOverride = null,
        IMicrophoneRecorder? microphoneRecorder = null,
        IVoiceTranscriptionService? voiceTranscriber = null,
        Func<IMicrophoneRecorder>? sideChatMicFactory = null)
    {
        _store = store;
        _userProfileOverride = userProfileOverride;
        _catalog = catalog ?? new ClaudeSessionCatalog();
        _config = _store.LoadConfig();
        _mainMicRecorder = microphoneRecorder ?? new PlatformMicrophoneRecorder();
        _sideChatMicFactory = sideChatMicFactory ?? (() => new PlatformMicrophoneRecorder());
        _voiceTranscriber = voiceTranscriber ?? new WhisperVoiceService();
        Voice = new VoiceDictationController(_mainMicRecorder, _voiceTranscriber);
        _detectedClaudeVoiceMode = ClaudeSettingsReader.Read(null, _userProfileOverride is not null ? Path.Combine(_userProfileOverride, ".claude") : null).VoiceMode;
        _isSidebarOpen = _config.IsSidebarOpen ?? true;
        DetectedDesktopScale = OperatingSystem.IsLinux() ? DisplayScaleService.DetectLinuxDesktopScale() : 1.0;
        _configuredUiScale = _config.UiScale is > 0 ? DisplayScaleService.ClampScale(_config.UiScale.Value) : null;
        Keybinds = new KeybindRegistry(_config.Keybindings);
        SessionsManager = new SessionsManagerViewModel(
            _catalog,
            StopAndRemoveAgentBySessionIdAsync,
            ApplySessionMetadataToActiveAgent,
            OpenSessionFromManagerAsync);
        _claudePath = ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        _liveSlashCommands = _store.LoadCachedSlashCommands();
        _userSkills = SkillDiscoveryService.DiscoverUserSkills();
        var cachedModels = _store.LoadCachedModels();
        _lastLoadedModelsCacheWriteUtc = _store.GetModelsCacheLastWriteUtc();
        _availableModels = cachedModels.Count > 0 ? cachedModels : CreateDefaultModels();
        _newAgentFolder = !string.IsNullOrWhiteSpace(_config.LastFolder)
            ? _config.LastFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        LoadPersistedAgents();
        RefreshAllAgentsStartupInfo();
        RefreshProjectSkills(SelectedAgent?.WorkingDirectory);
        RebuildSlashCommands();
    }

    public KeybindRegistry Keybinds { get; private set; }
    public SessionsManagerViewModel SessionsManager { get; }
    public VoiceDictationController Voice { get; }
    public double DetectedDesktopScale { get; }

    public ObservableCollection<AgentViewModel> NeedsYouAgents { get; } = [];
    public ObservableCollection<AgentViewModel> WorkingAgents { get; } = [];
    public ObservableCollection<AgentViewModel> DoneAgents { get; } = [];
    public ObservableCollection<AgentViewModel> UngroupedAgents { get; } = [];
    public ObservableCollection<AgentGroupViewModel> CustomGroups { get; } = [];
    public ObservableCollection<SlashCommandInfo> FilteredSlashCommands { get; } = [];
    public ObservableCollection<FileMentionItem> FilteredFileMentions { get; } = [];
    public ObservableCollection<CommandPaletteItem> FilteredPaletteItems { get; } = [];
    public ObservableCollection<ForkFamilyNode> ActiveForkFamily { get; } = [];
    public IReadOnlyList<ModelOptionInfo> AvailableModels => _availableModels;

    [ObservableProperty]
    private bool _isThreadDeckOpen;

    partial void OnIsThreadDeckOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsThreadDeckVisible));
        OnPropertyChanged(nameof(IsRightSidebarVisible));
        OnPropertyChanged(nameof(IsRightSidebarShowingSideChat));
        OnPropertyChanged(nameof(IsRightSidebarShowingSubagents));
        OnPropertyChanged(nameof(RightSidebarWidth));
        OnPropertyChanged(nameof(ThreadDeckToggleLabel));
        OnPropertyChanged(nameof(ThreadDeckChevron));
    }

    [ObservableProperty]
    private bool _isSideChatOpen;

    partial void OnIsSideChatOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(IsRightSidebarVisible));
        OnPropertyChanged(nameof(IsRightSidebarShowingSideChat));
        OnPropertyChanged(nameof(IsRightSidebarShowingSubagents));
        OnPropertyChanged(nameof(RightSidebarWidth));
        OnPropertyChanged(nameof(IsSelectedSideChatWorking));
    }

    [ObservableProperty]
    private SideChatViewModel? _activeSideChat;

    partial void OnActiveSideChatChanged(SideChatViewModel? value)
    {
        OnPropertyChanged(nameof(IsRightSidebarVisible));
        OnPropertyChanged(nameof(IsRightSidebarShowingSideChat));
        OnPropertyChanged(nameof(IsRightSidebarShowingSubagents));
        OnPropertyChanged(nameof(RightSidebarWidth));
        OnPropertyChanged(nameof(IsSelectedSideChatWorking));
    }

    public bool HasActiveForkFamily => false;
    public string ActiveForkFamilyLabel => string.Empty;
    public bool HasOtherNeedsYouFork => false;
    public bool HasOtherWorkingFork => false;
    public bool IsThreadRibbonVisible => SelectedAgent is { HasSubagents: true };
    public bool IsThreadDeckVisible => IsThreadRibbonVisible && IsThreadDeckOpen;
    public bool IsRightSidebarShowingSideChat => IsSideChatOpen && ActiveSideChat is not null;
    public bool IsRightSidebarShowingSubagents => !IsRightSidebarShowingSideChat && IsThreadDeckVisible;
    public bool IsRightSidebarVisible => IsRightSidebarShowingSideChat || IsThreadDeckVisible;
    public double RightSidebarWidth => IsRightSidebarShowingSideChat ? 388.0 : 264.0;
    public string ThreadDeckToggleLabel => IsThreadDeckVisible ? "hide crew" : "crew";
    public string ThreadDeckChevron => IsThreadDeckVisible ? "\u25b4" : "\u25be";
    public string SubagentsPanelButtonText => SelectedAgent is { HasSubagents: true } a
        ? $"subagents ({a.Subagents.Count})"
        : "subagents";
    public string SubagentsPanelButtonLabel => "Subagents";
    public string SubagentsPanelCountBadge => SelectedAgent is { HasSubagents: true } a
        ? a.Subagents.Count.ToString()
        : string.Empty;
    public bool HasSubagentsPanelCountBadge => !string.IsNullOrEmpty(SubagentsPanelCountBadge);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveSelection))]
    [NotifyPropertyChangedFor(nameof(IsViewingParentAgent))]
    [NotifyPropertyChangedFor(nameof(IsViewingSubagent))]
    [NotifyPropertyChangedFor(nameof(HasActiveUserMessages))]
    private AgentViewModel? _selectedAgent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasActiveSelection))]
    [NotifyPropertyChangedFor(nameof(IsViewingParentAgent))]
    [NotifyPropertyChangedFor(nameof(IsViewingSubagent))]
    [NotifyPropertyChangedFor(nameof(HasActiveUserMessages))]
    private SubagentViewModel? _selectedSubagent;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInputText))]
    private string _inputText = string.Empty;

    public bool HasInputText => !string.IsNullOrWhiteSpace(InputText);

    public bool IsShellInputMode => InputText.TrimStart().StartsWith('!');

    public bool IsSlashInputMode
    {
        get
        {
            if (IsShellInputMode)
            {
                return false;
            }

            var trimmed = InputText.TrimStart();
            return trimmed == "/" || AgentViewModel.TryParseSlashCommand(trimmed, out _, out _);
        }
    }

    private IReadOnlyList<string> _promptHistorySnapshot = [];
    private int _promptHistoryCursor = -1;
    private bool _isApplyingHistoryRecall;

    [ObservableProperty]
    private bool _isPromptHistoryBrowsing;

    public bool IsPromptHistoryMode => IsPromptHistoryBrowsing && !IsShellInputMode && !IsSlashInputMode;

    public int PromptHistoryPosition =>
        IsPromptHistoryBrowsing && _promptHistoryCursor >= 0 && _promptHistoryCursor < _promptHistorySnapshot.Count
            ? _promptHistorySnapshot.Count - _promptHistoryCursor
            : 0;

    public int PromptHistoryTotal => IsPromptHistoryBrowsing ? _promptHistorySnapshot.Count : 0;

    public bool IsSpecialInputMode => IsShellInputMode || IsSlashInputMode || IsPromptHistoryBrowsing;

    public string InputModeBadgeText
    {
        get
        {
            if (IsShellInputMode)
            {
                return "! shell";
            }

            if (IsSlashInputMode)
            {
                var match = FindActiveSlashCommand();
                if (match is not null)
                {
                    return string.IsNullOrWhiteSpace(match.Source)
                        ? $"/{match.Name}"
                        : $"/{match.Name} \u00b7 {match.Source}";
                }

                if (AgentViewModel.TryParseSlashCommand(InputText, out var rawCmd, out _))
                {
                    return $"{rawCmd} \u00b7 command";
                }

                return "/ command";
            }

            if (IsPromptHistoryMode)
            {
                return $"history {PromptHistoryPosition}/{PromptHistoryTotal}";
            }

            return string.Empty;
        }
    }

    public string InputModeHintText
    {
        get
        {
            if (IsShellInputMode)
            {
                var folder = SelectedAgent?.FolderShortName;
                return string.IsNullOrWhiteSpace(folder)
                    ? "runs locally in your shell \u00b7 does not send to claude"
                    : $"runs locally in {folder} \u00b7 does not send to claude";
            }

            if (IsSlashInputMode)
            {
                var match = FindActiveSlashCommand();
                if (match is not null)
                {
                    var desc = match.Description;
                    var hint = match.ArgumentHint;
                    if (!string.IsNullOrWhiteSpace(desc) && !string.IsNullOrWhiteSpace(hint))
                    {
                        return $"{desc} ({hint})";
                    }

                    if (!string.IsNullOrWhiteSpace(desc))
                    {
                        return desc;
                    }

                    if (!string.IsNullOrWhiteSpace(hint))
                    {
                        return $"args: {hint}";
                    }

                    return "runs slash command";
                }

                return InputText.Trim() == "/"
                    ? "pick a command or skill \u00b7 tab to autocomplete"
                    : "sends slash command to claude";
            }

            if (IsPromptHistoryMode)
            {
                return PromptHistoryPosition == 1
                    ? "last prompt \u00b7 type to edit"
                    : "previous prompt \u00b7 type to edit";
            }

            return string.Empty;
        }
    }

    public string InputModeActionHint
    {
        get
        {
            if (IsPromptHistoryBrowsing)
            {
                var navHint = PromptHistoryTotal <= 1
                    ? "\u2193 or esc to clear"
                    : "\u2191 older \u00b7 \u2193 newer \u00b7 esc clear";
                if (IsPromptHistoryMode)
                {
                    return navHint;
                }

                return $"history {PromptHistoryPosition}/{PromptHistoryTotal} \u00b7 {navHint}";
            }

            return IsShellInputMode
                ? "enter to run"
                : IsSlashInputMode
                    ? (IsSlashPopupOpen ? "tab to fill \u00b7 enter to pick" : "enter to run")
                    : string.Empty;
        }
    }

    [ObservableProperty]
    private bool _isSlashPopupOpen;

    partial void OnIsSlashPopupOpenChanged(bool value)
    {
        OnPropertyChanged(nameof(InputModeActionHint));
    }

    [ObservableProperty]
    private int _selectedSlashIndex;

    [ObservableProperty]
    private bool _isMentionPopupOpen;

    [ObservableProperty]
    private int _selectedMentionIndex;

    [ObservableProperty]
    private bool _isNewAgentOpen;

    [ObservableProperty]
    private string _newAgentFolder;

    [ObservableProperty]
    private string _newAgentName = string.Empty;

    [ObservableProperty]
    private string _newAgentDescription = string.Empty;

    [ObservableProperty]
    private string? _newAgentError;

    public const string NoGroupOption = "(no group)";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(NewAgentBedrockEnvText))]
    [NotifyPropertyChangedFor(nameof(NewAgentUseBedrock))]
    [NotifyPropertyChangedFor(nameof(IsNewAgentStandard))]
    private string _newAgentEnvText = string.Empty;

    [ObservableProperty]
    private string _newAgentSelectedGroup = NoGroupOption;

    public ObservableCollection<string> NewAgentGroupOptions { get; } = [];

    public string NewAgentBedrockEnvText
    {
        get => NewAgentEnvText;
        set => NewAgentEnvText = value;
    }

    public bool NewAgentUseBedrock =>
        BedrockHelper.IsBedrockEnabled(EnvVarParser.Parse(NewAgentEnvText), null, null, _ => null);

    public bool IsNewAgentStandard => !NewAgentUseBedrock;

    [ObservableProperty]
    private bool _isGroupModalOpen;

    [ObservableProperty]
    private string _groupModalTitle = "new group";

    [ObservableProperty]
    private string _groupModalName = string.Empty;

    [ObservableProperty]
    private string? _groupModalError;

    [ObservableProperty]
    private bool _isDraggingGroupedAgent;

    [ObservableProperty]
    private bool _isUngroupedDropTarget;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(UngroupedExpandChevron))]
    private bool _isUngroupedExpanded = true;

    [ObservableProperty]
    private bool _isEditAgentOpen;

    [ObservableProperty]
    private string _editAgentName = string.Empty;

    [ObservableProperty]
    private string _editAgentDescription = string.Empty;

    [ObservableProperty]
    private string _editAgentEnvText = string.Empty;

    [ObservableProperty]
    private bool _editAgentIsRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsShortcutsModalOpen))]
    private bool _isSettingsOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsGeneralSection))]
    [NotifyPropertyChangedFor(nameof(IsSettingsAppearanceSection))]
    [NotifyPropertyChangedFor(nameof(IsSettingsEnvironmentSection))]
    [NotifyPropertyChangedFor(nameof(IsSettingsShortcutsSection))]
    [NotifyPropertyChangedFor(nameof(IsShortcutsModalOpen))]
    [NotifyPropertyChangedFor(nameof(SettingsSectionTitle))]
    [NotifyPropertyChangedFor(nameof(SettingsSectionSubtitle))]
    private string _activeSettingsSection = "general";

    public bool IsSettingsGeneralSection => ActiveSettingsSection == "general";
    public bool IsSettingsAppearanceSection => ActiveSettingsSection == "appearance";
    public bool IsSettingsEnvironmentSection => ActiveSettingsSection == "environment";
    public bool IsSettingsShortcutsSection => ActiveSettingsSection == "shortcuts";
    public bool IsShortcutsModalOpen => IsSettingsOpen && IsSettingsShortcutsSection;

    partial void OnIsSettingsOpenChanged(bool value)
    {
        if (!value)
        {
            CancelShortcutCapture();
        }
    }

    public string SettingsSectionTitle => ActiveSettingsSection switch
    {
        "appearance" => "Appearance",
        "environment" => "Environment & Host",
        "shortcuts" => "Keyboard Shortcuts",
        _ => "General"
    };

    public string SettingsSectionSubtitle => ActiveSettingsSection switch
    {
        "appearance" => "Display scaling and window legibility across monitors",
        "environment" => "Default variables, AWS Bedrock credentials, and background server",
        "shortcuts" => "Click any shortcut to reassign, backspace to clear, or esc to cancel",
        _ => "Default session permissions, browser tools, and remote control"
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDefaultModeClaude))]
    [NotifyPropertyChangedFor(nameof(IsDefaultModeAuto))]
    [NotifyPropertyChangedFor(nameof(IsDefaultModeManual))]
    [NotifyPropertyChangedFor(nameof(IsDefaultModeAcceptEdits))]
    [NotifyPropertyChangedFor(nameof(IsDefaultModePlan))]
    private string _settingsPermissionMode = string.Empty;

    [ObservableProperty]
    private string _settingsGlobalEnvText = string.Empty;

    [ObservableProperty]
    private string _settingsBedrockEnvText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsChromeOff))]
    private bool _settingsEnableChrome = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsAutoApproveOff))]
    private bool _settingsAutoApprovePermissions;

    [ObservableProperty]
    private string _settingsAutoApproveDelayText = "5";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsVoiceModeHold))]
    [NotifyPropertyChangedFor(nameof(IsSettingsVoiceModeToggle))]
    private string _settingsVoiceMode = "hold";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsWhisperTinyEn))]
    [NotifyPropertyChangedFor(nameof(IsSettingsWhisperBaseEn))]
    [NotifyPropertyChangedFor(nameof(IsSettingsWhisperSmallEn))]
    [NotifyPropertyChangedFor(nameof(IsSettingsWhisperBase))]
    [NotifyPropertyChangedFor(nameof(SettingsVoiceModelStatus))]
    private string _settingsWhisperModel = WhisperVoiceService.DefaultModelId;

    [ObservableProperty]
    private bool _isRefreshingModels;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsRcDefault))]
    [NotifyPropertyChangedFor(nameof(IsSettingsRcOn))]
    [NotifyPropertyChangedFor(nameof(IsSettingsRcOff))]
    private string _settingsAutoRemoteControl = string.Empty;

    [ObservableProperty]
    private double? _configuredUiScale;

    [ObservableProperty]
    private string _effectiveUiScaleLabel = "100%";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsScaleAuto))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale90))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale100))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale110))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale125))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale140))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale150))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale175))]
    [NotifyPropertyChangedFor(nameof(IsSettingsScale200))]
    private string _settingsUiScale = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostStatusText))]
    [NotifyPropertyChangedFor(nameof(CanStopHost))]
    [NotifyPropertyChangedFor(nameof(HostModalStatusLabel))]
    [NotifyPropertyChangedFor(nameof(StopHostActionLabel))]
    private bool _isHostConnected;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostPidText))]
    private int? _hostPid;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HostStatusText))]
    [NotifyPropertyChangedFor(nameof(HostSessionsSummaryText))]
    private int _hostActiveSessionCount;

    [ObservableProperty]
    private bool _isHostModalOpen;

    [ObservableProperty]
    private bool _isHostModalRefreshing;

    public ObservableCollection<HostSessionDisplayItem> HostSessions { get; } = [];

    [ObservableProperty]
    private bool _isSessionsManagerOpen;

    [ObservableProperty]
    private bool _isShellsModalOpen;

    [ObservableProperty]
    private AgentViewModel? _shellsModalAgent;

    [ObservableProperty]
    private BackgroundTaskViewModel? _selectedShellTask;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PromptModalTitle))]
    private bool _isPromptModalOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PromptModalTitle))]
    private AgentViewModel? _promptModalAgent;

    [ObservableProperty]
    private PromptSourceItem? _selectedPromptSource;

    [ObservableProperty]
    private string _promptModalSummary = string.Empty;

    public ObservableCollection<PromptSourceItem> PromptSources { get; } = [];
    public string PromptModalTitle => PromptModalAgent is not null
        ? $"agent prompt & memory · {PromptModalAgent.HeaderName}"
        : "agent prompt & memory";

    public const string DefaultClaudeArtifactsUrl = "https://claude.ai/artifacts";
    public Func<string, bool> ExternalUrlLauncher { get; set; } = url => LinkLauncher.Open(url);

    [ObservableProperty]
    private bool _isRawJsonModalOpen;

    [ObservableProperty]
    private string _rawJsonModalTitle = "raw json";

    [ObservableProperty]
    private string _rawJsonModalSummary = string.Empty;

    [ObservableProperty]
    private string _rawJsonSearchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRawJsonFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsRawJsonFilterAssistant))]
    [NotifyPropertyChangedFor(nameof(IsRawJsonFilterResult))]
    [NotifyPropertyChangedFor(nameof(IsRawJsonFilterSystem))]
    [NotifyPropertyChangedFor(nameof(IsRawJsonFilterUser))]
    [NotifyPropertyChangedFor(nameof(IsRawJsonFilterControl))]
    private string _rawJsonCategoryFilter = "all";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedRawJson))]
    [NotifyPropertyChangedFor(nameof(SelectedRawJsonCopyText))]
    private RawJsonEntry? _selectedRawJsonEntry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RawJsonFormatToggleLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedRawJsonCopyText))]
    private bool _isRawJsonPretty = true;

    [ObservableProperty]
    private string _selectedRawJsonDisplayText = string.Empty;

    [ObservableProperty]
    private bool _isSelectedRawJsonLoading;

    [ObservableProperty]
    private bool _isSelectedRawJsonTruncated;

    [ObservableProperty]
    private bool _showFullRawJson;

    [ObservableProperty]
    private string _selectedRawJsonTruncatedHint = string.Empty;

    private int _rawJsonFormatVersion;
    private bool _suppressRawJsonFilterRefresh;
    private AgentViewModel? _rawJsonSourceAgent;
    private SubagentViewModel? _rawJsonSourceSubagent;

    public ObservableCollection<RawJsonEntry> FilteredRawJsonEntries { get; } = [];
    public bool HasSelectedRawJson => SelectedRawJsonEntry is not null;
    public string SelectedRawJsonCopyText => SelectedRawJsonEntry is null
        ? string.Empty
        : IsRawJsonPretty ? SelectedRawJsonEntry.PrettyJson : SelectedRawJsonEntry.RawJson;
    public string RawJsonFormatToggleLabel => IsRawJsonPretty ? "pretty" : "raw";
    public bool IsRawJsonFilterAll => string.Equals(RawJsonCategoryFilter, "all", StringComparison.Ordinal);
    public bool IsRawJsonFilterAssistant => string.Equals(RawJsonCategoryFilter, "assistant", StringComparison.Ordinal);
    public bool IsRawJsonFilterResult => string.Equals(RawJsonCategoryFilter, "result", StringComparison.Ordinal);
    public bool IsRawJsonFilterSystem => string.Equals(RawJsonCategoryFilter, "system", StringComparison.Ordinal);
    public bool IsRawJsonFilterUser => string.Equals(RawJsonCategoryFilter, "user", StringComparison.Ordinal);
    public bool IsRawJsonFilterControl => string.Equals(RawJsonCategoryFilter, "control", StringComparison.Ordinal);

    partial void OnRawJsonSearchTextChanged(string value)
    {
        if (!_suppressRawJsonFilterRefresh)
        {
            RefreshRawJsonFilter();
        }
    }

    partial void OnRawJsonCategoryFilterChanged(string value)
    {
        if (!_suppressRawJsonFilterRefresh)
        {
            RefreshRawJsonFilter();
        }
    }

    partial void OnSelectedRawJsonEntryChanged(RawJsonEntry? oldValue, RawJsonEntry? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }

        ShowFullRawJson = false;
        UpdateSelectedRawJsonDisplay();
    }

    partial void OnIsRawJsonPrettyChanged(bool value)
    {
        UpdateSelectedRawJsonDisplay();
    }

    [ObservableProperty]
    private bool _isSidebarOpen = true;

    [ObservableProperty]
    private string _shortcutsSearchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCapturingShortcut))]
    private ShortcutItem? _capturingShortcutItem;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasShortcutsStatusMessage))]
    private string _shortcutsStatusMessage = string.Empty;

    public ObservableCollection<ShortcutGroup> ShortcutGroups { get; } = [];
    public string ShortcutsConfigPath => PlatformPaths.GetConfigFilePath();
    public bool IsCapturingShortcut => CapturingShortcutItem is not null;
    public bool HasShortcutsStatusMessage => !string.IsNullOrWhiteSpace(ShortcutsStatusMessage);
    public bool HasAnyCustomShortcuts => _config.Keybindings is { Count: > 0 };

    [ObservableProperty]
    private bool _isPermissionsModalOpen;

    [ObservableProperty]
    private string _permissionsModalTitle = "permissions";

    [ObservableProperty]
    private string _permissionsModalSummary = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPermScopeProjectLocal))]
    [NotifyPropertyChangedFor(nameof(IsPermScopeProjectShared))]
    [NotifyPropertyChangedFor(nameof(IsPermScopeGlobal))]
    [NotifyPropertyChangedFor(nameof(PermissionsTargetFilePath))]
    private PermissionScopeTarget _permissionsTargetScope = PermissionScopeTarget.ProjectLocal;

    [ObservableProperty]
    private string _permissionsCustomRuleText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPermissionsStatusMessage))]
    private string _permissionsStatusMessage = string.Empty;

    [ObservableProperty]
    private bool _permissionsNeedsRestartHint;

    private AgentViewModel? _permissionsModalAgent;

    public ObservableCollection<PermissionConflictItem> PermissionConflicts { get; } = [];
    public ObservableCollection<BlockedPermissionItemViewModel> DashboardBlockedPermissions { get; } = [];
    public ObservableCollection<PermissionRuleEntry> ActivePermissionRules { get; } = [];
    public bool HasPermissionsStatusMessage => !string.IsNullOrWhiteSpace(PermissionsStatusMessage);
    public bool IsPermScopeProjectLocal => PermissionsTargetScope == PermissionScopeTarget.ProjectLocal;
    public bool IsPermScopeProjectShared => PermissionsTargetScope == PermissionScopeTarget.ProjectShared;
    public bool IsPermScopeGlobal => PermissionsTargetScope == PermissionScopeTarget.Global;
    public bool HasPermissionConflicts => PermissionConflicts.Count > 0;
    public bool HasDashboardBlockedPermissions => DashboardBlockedPermissions.Count > 0;
    public bool HasActivePermissionRules => ActivePermissionRules.Count > 0;
    public bool CanUseProjectPermissionScope => !string.IsNullOrWhiteSpace((_permissionsModalAgent ?? SelectedAgent)?.WorkingDirectory);
    public string PermissionsTargetFilePath => ClaudePermissionsService.GetSettingsFilePath(
        PermissionsTargetScope,
        (_permissionsModalAgent ?? SelectedAgent)?.WorkingDirectory,
        _userProfileOverride);

    partial void OnShortcutsSearchTextChanged(string value)
    {
        RefreshShortcutsCatalog();
    }

    [ObservableProperty]
    private bool _isDeleteAgentConfirmOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingDeleteAgentName))]
    private AgentViewModel? _pendingDeleteAgent;

    [ObservableProperty]
    private bool _isDeleteGroupConfirmOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(DeleteGroupConfirmTitle))]
    [NotifyPropertyChangedFor(nameof(DeleteGroupConfirmBody))]
    private string _pendingDeleteGroupName = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PendingDeleteGroupHasChats))]
    [NotifyPropertyChangedFor(nameof(DeleteGroupConfirmBody))]
    [NotifyPropertyChangedFor(nameof(DeleteGroupOnlyLabel))]
    [NotifyPropertyChangedFor(nameof(DeleteGroupAllChatsLabel))]
    private int _pendingDeleteGroupChatCount;

    [ObservableProperty]
    private bool _isSearchModalOpen;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSearchScopeOpen))]
    [NotifyPropertyChangedFor(nameof(IsSearchScopeCurrent))]
    [NotifyPropertyChangedFor(nameof(IsSearchScopeHistory))]
    private string _searchScope = "open";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SearchEmptyStateText))]
    private bool _isSearchingHistory;

    [ObservableProperty]
    private string _searchStatusSummary = "Type to search across chats";

    [ObservableProperty]
    private ChatSearchResultItem? _selectedSearchResult;

    public ObservableCollection<ChatSearchResultItem> SearchResults { get; } = [];
    private CancellationTokenSource? _searchCts;

    partial void OnSearchQueryChanged(string value)
    {
        OnPropertyChanged(nameof(SearchEmptyStateText));
        if (IsSearchModalOpen)
        {
            _ = ExecuteSearchAsync();
        }
    }

    partial void OnSearchScopeChanged(string value)
    {
        if (IsSearchModalOpen)
        {
            _ = ExecuteSearchAsync();
        }
    }

    [ObservableProperty]
    private bool _isPaletteOpen;

    [ObservableProperty]
    private string _paletteQuery = string.Empty;

    [ObservableProperty]
    private int _selectedPaletteIndex;

    public bool HasNeedsYou => NeedsYouAgents.Count > 0;
    public bool HasWorking => WorkingAgents.Count > 0;
    public bool HasDone => DoneAgents.Count > 0;
    public bool HasAnyUngroupedAgents => HasNeedsYou || HasWorking || HasDone;
    public string UngroupedExpandChevron => IsUngroupedExpanded ? "\u25be" : "\u25b8";
    public string UngroupedCountText => UngroupedAgents.Count.ToString();
    public bool IsUngroupedEmpty => UngroupedAgents.Count == 0;
    public bool HasCustomGroups => CustomGroups.Count > 0;
    public bool HasAnyAgents => _allAgents.Count > 0;
    public bool HasActiveSelection => SelectedAgent is not null || SelectedSubagent is not null;
    public bool HasAnyOverlayModalOpen =>
        IsPaletteOpen || IsNewAgentOpen || IsEditAgentOpen || IsSettingsOpen ||
        IsDeleteAgentConfirmOpen || IsDeleteGroupConfirmOpen || IsGroupModalOpen ||
        IsShellsModalOpen || IsPromptModalOpen || IsRawJsonModalOpen ||
        IsPermissionsModalOpen || IsSessionsManagerOpen || IsSearchModalOpen ||
        IsHostModalOpen;
    public bool IsEmptyWorkspaceVisible => !HasActiveSelection;
    public bool IsChatWorkspaceVisible => HasActiveSelection;
    public bool IsViewingSubagent => SelectedSubagent is not null;
    public bool IsViewingParentAgent => SelectedAgent is not null && SelectedSubagent is null;
    public string PendingDeleteAgentName => PendingDeleteAgent?.Name ?? string.Empty;
    public bool PendingDeleteGroupHasChats => PendingDeleteGroupChatCount > 0;
    public string DeleteGroupConfirmTitle => $"Delete group \"{PendingDeleteGroupName}\"?";
    public string DeleteGroupConfirmBody => PendingDeleteGroupHasChats
        ? $"{PendingDeleteGroupChatCount} {(PendingDeleteGroupChatCount == 1 ? "chat is" : "chats are")} inside this group. Delete only the group to move {(PendingDeleteGroupChatCount == 1 ? "it" : "them")} to Ungrouped, or delete the group and all {(PendingDeleteGroupChatCount == 1 ? "chat" : "chats")} inside it permanently."
        : "This group has no chats. Delete it?";
    public string DeleteGroupOnlyLabel => PendingDeleteGroupHasChats ? "Delete group only" : "Delete group";
    public string DeleteGroupAllChatsLabel => PendingDeleteGroupChatCount == 1
        ? "Delete group & 1 chat"
        : $"Delete group & all {PendingDeleteGroupChatCount} chats";
    public bool HasSearchResults => SearchResults.Count > 0;
    public bool IsSearchScopeOpen => SearchScope == "open";
    public bool IsSearchScopeCurrent => SearchScope == "current";
    public bool IsSearchScopeHistory => SearchScope == "history";
    public string SearchEmptyStateText => IsSearchingHistory
        ? "Searching history..."
        : string.IsNullOrWhiteSpace(SearchQuery)
            ? "Type words to search messages, tool output, notes, or chat titles"
            : "No matches found";
    public bool IsDefaultModeClaude => string.IsNullOrWhiteSpace(SettingsPermissionMode);
    public bool IsDefaultModeAuto => string.Equals(SettingsPermissionMode, "auto", StringComparison.OrdinalIgnoreCase);
    public bool IsDefaultModeManual => string.Equals(SettingsPermissionMode, "manual", StringComparison.OrdinalIgnoreCase);
    public bool IsDefaultModeAcceptEdits => string.Equals(SettingsPermissionMode, "acceptEdits", StringComparison.OrdinalIgnoreCase);
    public bool IsDefaultModePlan => string.Equals(SettingsPermissionMode, "plan", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsChromeOff => !SettingsEnableChrome;
    public bool IsSettingsAutoApproveOff => !SettingsAutoApprovePermissions;
    public bool AutoApprovePermissions => _config.AutoApprovePermissions ?? false;
    public int AutoApprovePermissionDelaySeconds => Math.Clamp(_config.AutoApprovePermissionDelaySeconds ?? 5, 0, 60);
    public string EffectiveVoiceMode => !string.IsNullOrWhiteSpace(_config.VoiceMode)
        ? _config.VoiceMode.Trim().ToLowerInvariant()
        : !string.IsNullOrWhiteSpace(_detectedClaudeVoiceMode)
            ? _detectedClaudeVoiceMode!
            : "hold";
    public bool IsVoiceHoldMode => string.Equals(EffectiveVoiceMode, "hold", StringComparison.OrdinalIgnoreCase);
    public string EffectiveWhisperModel => WhisperVoiceService.ResolveModel(_config.WhisperModel).Id;
    public bool IsSettingsVoiceModeHold => string.Equals(SettingsVoiceMode, "hold", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsVoiceModeToggle => string.Equals(SettingsVoiceMode, "toggle", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsWhisperTinyEn => string.Equals(SettingsWhisperModel, "tiny.en", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsWhisperBaseEn => string.Equals(SettingsWhisperModel, "base.en", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsWhisperSmallEn => string.Equals(SettingsWhisperModel, "small.en", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsWhisperBase => string.Equals(SettingsWhisperModel, "base", StringComparison.OrdinalIgnoreCase);
    public string SettingsVoiceModelStatus
    {
        get
        {
            var opt = WhisperVoiceService.ResolveModel(SettingsWhisperModel);
            return _voiceTranscriber.IsModelDownloaded(opt.Id)
                ? $"{opt.Label} is downloaded and ready for offline dictation."
                : $"{opt.Label} ({opt.SizeLabel}) will download automatically the first time you dictate.";
        }
    }
    public string VoiceButtonTooltip
    {
        get
        {
            var shortcut = Keybinds.GetDisplayShortcut(AppAction.VoiceDictation);
            var modeVerb = IsVoiceHoldMode ? "hold" : "press";
            return string.IsNullOrWhiteSpace(shortcut)
                ? "click to dictate"
                : $"{modeVerb} {shortcut} or click to dictate";
        }
    }
    public bool IsSelectedSideChatWorking => SelectedAgent is not null &&
                                             _sideChatsByAgentId.TryGetValue(SelectedAgent.Id, out var sc) &&
                                             sc.IsWorking;
    public bool IsSettingsRcDefault => string.IsNullOrWhiteSpace(SettingsAutoRemoteControl);
    public bool IsSettingsRcOn => string.Equals(SettingsAutoRemoteControl, "true", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsRcOff => string.Equals(SettingsAutoRemoteControl, "false", StringComparison.OrdinalIgnoreCase);
    public bool IsSettingsScaleAuto => string.IsNullOrWhiteSpace(SettingsUiScale);
    public bool IsSettingsScale90 => IsScaleSelected(0.9);
    public bool IsSettingsScale100 => IsScaleSelected(1.0);
    public bool IsSettingsScale110 => IsScaleSelected(1.1);
    public bool IsSettingsScale125 => IsScaleSelected(1.25);
    public bool IsSettingsScale140 => IsScaleSelected(1.4);
    public bool IsSettingsScale150 => IsScaleSelected(1.5);
    public bool IsSettingsScale175 => IsScaleSelected(1.75);
    public bool IsSettingsScale200 => IsScaleSelected(2.0);
    public bool CanStopHost => IsHostConnected;
    public string HostStatusText => IsHostConnected
        ? (HostActiveSessionCount > 0 ? $"host on \u00b7 {HostActiveSessionCount} live" : "host on")
        : "local mode";
    public bool HasHostSessions => HostSessions.Count > 0;
    public string HostModalStatusLabel => IsHostConnected ? "Connected" : "Offline (local mode)";
    public string HostPidText => HostPid.HasValue ? HostPid.Value.ToString() : "\u2014";
    public string HostSocketPathText => HostPaths.GetDefaultSocketPath();
    public string HostSessionsSummaryText => HostSessions.Count == 0
        ? "No tracked sessions"
        : $"{HostActiveSessionCount} live \u00b7 {HostSessions.Count} total";
    public string StopHostActionLabel => IsHostConnected
        ? "Stop background host & quit"
        : "Stop all sessions & quit";
    private bool DisableHooks => _config.DisableHooks ?? true;
    private bool EnableChrome => _config.EnableChrome ?? true;

    public string EmptyHintNewAgent => FormatHint(AppAction.NewAgent, "new agent");
    public string EmptyHintSessions => FormatHint(AppAction.OpenSessionsManager, "all sessions");
    public string EmptyHintCommands => FormatHint(AppAction.CommandPalette, "commands");
    public string SidebarSessionsShortcut => Keybinds.GetDisplayShortcut(AppAction.OpenSessionsManager);
    public string SidebarSettingsShortcut => Keybinds.GetDisplayShortcut(AppAction.OpenSettings);
    public bool HasActiveUserMessages => IsViewingSubagent
        ? SelectedSubagent?.HasUserMessageDots ?? false
        : SelectedAgent?.HasUserMessageDots ?? false;
    public string PreviousMessageTooltip => FormatTooltipWithShortcut("previous message", AppAction.PreviousUserMessage);
    public string NextMessageTooltip => FormatTooltipWithShortcut("next message / bottom", AppAction.NextUserMessage);
    public string ComposerQueueHint
    {
        get
        {
            var sendKey = Keybinds.GetDisplayShortcut(AppAction.SendMessage);
            var sendNowKey = Keybinds.GetDisplayShortcut(AppAction.SendMessageNow);
            var sendPart = string.IsNullOrWhiteSpace(sendKey) ? "unassigned to queue" : $"{sendKey.ToLowerInvariant()} to queue";
            var nowPart = string.IsNullOrWhiteSpace(sendNowKey) ? "unassigned to send now" : $"{sendNowKey.ToLowerInvariant()} to send now";
            return $"{sendPart} \u00b7 {nowPart}";
        }
    }

    private string FormatTooltipWithShortcut(string label, AppAction action)
    {
        var shortcut = Keybinds.GetDisplayShortcut(action);
        return string.IsNullOrWhiteSpace(shortcut) ? label : $"{label} ({shortcut})";
    }

    public event Action? FocusPermissionRequested;
    public event Action? FocusInputRequested;
    public event Action<bool>? ScrollToBottomRequested;
    public event Action<ConversationItem, bool>? ScrollToConversationItemRequested;
    public event Action? OpenModelSwitcherRequested;
    public event Action? OpenEffortSwitcherRequested;
    public event Action? FocusGroupModalRequested;
    public event Action? FocusNotesRequested;
    public event Action? FocusTerminalRequested;
    public event Action? RequestAppExit;
    public event Action<AgentViewModel>? AgentRemoved;
    public event Action? FocusSideChatInputRequested;
    public event Action? VoiceDictationStarted;
    public event Action<string>? LiveVoiceTranscriptUpdated;
    public event Action? VoiceDictationCancelled;
    public event Action<string>? InsertVoiceTranscriptRequested;

    partial void OnInputTextChanged(string value)
    {
        if (_isApplyingHistoryRecall)
        {
            _inputCaretIndex = value.Length;
            _activeMentionSpan = null;
            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
            NotifyInputModeChanged();
            return;
        }

        if (!_isSwappingDraft && IsPromptHistoryBrowsing)
        {
            ExitPromptHistoryBrowsing(persistDraft: false);
        }

        if (!_isSwappingDraft)
        {
            if (SelectedSubagent is not null)
            {
                SelectedSubagent.DraftInput = value;
            }
            else if (SelectedAgent is not null)
            {
                SelectedAgent.DraftInput = value;
            }
        }

        if (string.IsNullOrEmpty(value))
        {
            _inputCaretIndex = 0;
            _activeMentionSpan = null;
            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
            NotifyInputModeChanged();
            return;
        }

        if (!_hasExternalCaretSync)
        {
            _inputCaretIndex = value.Length;
        }
        else
        {
            _inputCaretIndex = Math.Clamp(_inputCaretIndex, 0, value.Length);
        }

        UpdateSlashPopup(value);
        NotifyInputModeChanged();
        if (IsSlashPopupOpen)
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
            return;
        }

        UpdateMentionPopup(value, _inputCaretIndex);
    }

    public void UpdateInputContext(string text, int caretIndex)
    {
        _hasExternalCaretSync = true;
        _inputCaretIndex = Math.Clamp(caretIndex, 0, text.Length);
        if (IsSlashPopupOpen)
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
            return;
        }

        UpdateMentionPopup(text, _inputCaretIndex);
    }

    partial void OnPaletteQueryChanged(string value)
    {
        RebuildPaletteItems();
    }

    partial void OnSelectedAgentChanged(AgentViewModel? oldValue, AgentViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
            oldValue.ConversationUpdated -= HandleActiveConversationUpdated;
            oldValue.CompactRequested -= HandleCompactRequested;
            oldValue.PropertyChanged -= OnSelectedConversationPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = SelectedSubagent is null;
            newValue.ConversationUpdated += HandleActiveConversationUpdated;
            newValue.CompactRequested += HandleCompactRequested;
            newValue.PropertyChanged += OnSelectedConversationPropertyChanged;
            if (!_isBatchSelecting && SelectedSubagent is null)
            {
                newValue.MarkViewed();
            }
        }

        if (_isBatchSelecting)
        {
            return;
        }

        SelectedAgent?.NotifyCacheClockChanged();
        if (!_isRestoringPersistedState)
        {
            _pendingRestoreSubagentId = null;
            _pendingRestoreAgentId = null;
            PersistSelectedChatToConfig();
        }

        RefreshProjectSkills(newValue?.WorkingDirectory);
        RefreshActiveForkFamily();
        if (IsSideChatOpen)
        {
            if (newValue is not null)
            {
                ActiveSideChat = GetOrCreateSideChat(newValue);
                IsThreadDeckOpen = false;
            }
            else
            {
                ActiveSideChat = null;
                IsSideChatOpen = false;
            }
        }
        else
        {
            IsThreadDeckOpen = IsThreadRibbonVisible && newValue is { IsSubagentsExpanded: true };
        }

        OnPropertyChanged(nameof(IsSelectedSideChatWorking));
        LoadActiveDraft();
    }

    partial void OnSelectedSubagentChanged(SubagentViewModel? oldValue, SubagentViewModel? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
            oldValue.ConversationUpdated -= HandleActiveSubagentConversationUpdated;
            oldValue.PropertyChanged -= OnSelectedConversationPropertyChanged;
        }

        if (newValue is not null)
        {
            newValue.EnsureTranscriptLoaded();
            newValue.IsSelected = true;
            newValue.ConversationUpdated += HandleActiveSubagentConversationUpdated;
            newValue.PropertyChanged += OnSelectedConversationPropertyChanged;
            if (SelectedAgent is not null)
            {
                SelectedAgent.IsSelected = false;
            }
        }
        else if (SelectedAgent is not null && !_isBatchSelecting)
        {
            SelectedAgent.IsSelected = true;
            SelectedAgent.MarkViewed();
        }

        if (!_isBatchSelecting)
        {
            SelectedSubagent?.NotifyCacheClockChanged();
            if (!_isRestoringPersistedState)
            {
                _pendingRestoreSubagentId = null;
                _pendingRestoreAgentId = null;
                PersistSelectedChatToConfig();
            }

            LoadActiveDraft();
        }
    }

    public void RefreshActiveCacheClock()
    {
        SelectedAgent?.NotifyCacheClockChanged();
        SelectedSubagent?.NotifyCacheClockChanged();
    }

    private void PersistSelectedChatToConfig()
    {
        if (_isRestoringPersistedState || _isBatchSelecting)
        {
            return;
        }

        var agentId = SelectedAgent?.Id;
        var subId = SelectedSubagent is { } sub ? AgentViewModel.GetSubagentPersistenceKey(sub) : null;
        if (string.Equals(_config.LastSelectedAgentId, agentId, StringComparison.Ordinal) &&
            string.Equals(_config.LastSelectedSubagentId, subId, StringComparison.Ordinal))
        {
            return;
        }

        _config.LastSelectedAgentId = agentId;
        _config.LastSelectedSubagentId = subId;
        _store.SaveConfig(_config);
    }

    private static void ExpandSubagentAncestors(SubagentViewModel subagent)
    {
        var current = subagent.ParentSubagent;
        while (current is not null)
        {
            current.IsChildrenExpanded = true;
            current = current.ParentSubagent;
        }
    }

    private void LoadActiveDraft()
    {
        ExitPromptHistoryBrowsing(persistDraft: false);
        var nextText = SelectedSubagent?.DraftInput ?? SelectedAgent?.DraftInput ?? string.Empty;
        _isSwappingDraft = true;
        try
        {
            InputText = nextText;
            _inputCaretIndex = nextText.Length;
            _activeMentionSpan = null;
            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
        }
        finally
        {
            _isSwappingDraft = false;
        }

        NotifyInputModeChanged();
    }

    private SlashCommandInfo? FindActiveSlashCommand()
    {
        if (!AgentViewModel.TryParseSlashCommand(InputText, out var cmdToken, out _))
        {
            return null;
        }

        var name = cmdToken[1..];
        return _allSlashCommands.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    public bool RecallPreviousPrompt()
    {
        var targetAgent = SelectedSubagent?.Parent ?? SelectedAgent;
        if (targetAgent is null)
        {
            return false;
        }

        if (!IsPromptHistoryBrowsing)
        {
            if (!string.IsNullOrEmpty(InputText))
            {
                return false;
            }

            var history = targetAgent.GetPromptHistory();
            if (history.Count == 0)
            {
                return false;
            }

            _promptHistorySnapshot = history.ToList();
            _promptHistoryCursor = _promptHistorySnapshot.Count - 1;
            IsPromptHistoryBrowsing = true;
            ApplyRecalledPrompt(_promptHistorySnapshot[_promptHistoryCursor]);
            return true;
        }

        if (_promptHistoryCursor > 0)
        {
            _promptHistoryCursor--;
            ApplyRecalledPrompt(_promptHistorySnapshot[_promptHistoryCursor]);
        }
        else
        {
            NotifyInputModeChanged();
        }

        return true;
    }

    public bool RecallNextPrompt()
    {
        if (!IsPromptHistoryBrowsing)
        {
            return false;
        }

        if (_promptHistoryCursor < _promptHistorySnapshot.Count - 1)
        {
            _promptHistoryCursor++;
            ApplyRecalledPrompt(_promptHistorySnapshot[_promptHistoryCursor]);
            return true;
        }

        return CancelPromptHistoryBrowsing();
    }

    public bool CancelPromptHistoryBrowsing()
    {
        if (!IsPromptHistoryBrowsing)
        {
            return false;
        }

        _promptHistorySnapshot = [];
        _promptHistoryCursor = -1;
        IsPromptHistoryBrowsing = false;
        ApplyRecalledPrompt(string.Empty);
        return true;
    }

    public void ExitPromptHistoryBrowsing(bool persistDraft = true)
    {
        if (!IsPromptHistoryBrowsing)
        {
            return;
        }

        _promptHistorySnapshot = [];
        _promptHistoryCursor = -1;
        IsPromptHistoryBrowsing = false;
        if (persistDraft)
        {
            if (SelectedSubagent is not null)
            {
                SelectedSubagent.DraftInput = InputText;
            }
            else if (SelectedAgent is not null)
            {
                SelectedAgent.DraftInput = InputText;
            }
        }

        NotifyInputModeChanged();
    }

    private void ApplyRecalledPrompt(string text)
    {
        _isApplyingHistoryRecall = true;
        try
        {
            InputText = text;
            _inputCaretIndex = text.Length;
            _activeMentionSpan = null;
            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
        }
        finally
        {
            _isApplyingHistoryRecall = false;
        }

        NotifyInputModeChanged();
    }

    private void NotifyInputModeChanged()
    {
        OnPropertyChanged(nameof(IsShellInputMode));
        OnPropertyChanged(nameof(IsSlashInputMode));
        OnPropertyChanged(nameof(IsPromptHistoryBrowsing));
        OnPropertyChanged(nameof(IsPromptHistoryMode));
        OnPropertyChanged(nameof(PromptHistoryPosition));
        OnPropertyChanged(nameof(PromptHistoryTotal));
        OnPropertyChanged(nameof(IsSpecialInputMode));
        OnPropertyChanged(nameof(InputModeBadgeText));
        OnPropertyChanged(nameof(InputModeHintText));
        OnPropertyChanged(nameof(InputModeActionHint));
    }

    public void SelectAgent(AgentViewModel agent)
    {
        if (ReferenceEquals(SelectedAgent, agent) && SelectedSubagent is null)
        {
            return;
        }

        if (SelectedSubagent is not null)
        {
            if (!ReferenceEquals(SelectedAgent, agent))
            {
                _isBatchSelecting = true;
                try
                {
                    SelectedSubagent = null;
                }
                finally
                {
                    _isBatchSelecting = false;
                }
            }
            else
            {
                SelectedSubagent = null;
            }
        }

        SelectedAgent = agent;
    }

    public void SelectSubagent(SubagentViewModel subagent)
    {
        if (ReferenceEquals(SelectedSubagent, subagent) && ReferenceEquals(SelectedAgent, subagent.Parent))
        {
            return;
        }

        subagent.EnsureTranscriptLoaded();
        if (!ReferenceEquals(SelectedAgent, subagent.Parent))
        {
            _isBatchSelecting = true;
            try
            {
                SelectedAgent = subagent.Parent;
            }
            finally
            {
                _isBatchSelecting = false;
            }

            RefreshProjectSkills(subagent.Parent.WorkingDirectory);
        }

        SelectedSubagent = subagent;
    }

    [RelayCommand]
    public void ReturnToParentAgent()
    {
        if (SelectedSubagent is null)
        {
            return;
        }

        if (SelectedSubagent.ParentSubagent is { } parentSub)
        {
            SelectSubagent(parentSub);
            return;
        }

        var parent = SelectedSubagent.Parent;
        SelectedSubagent = null;
        SelectedAgent = parent;
    }

    public void ToggleSelectedSubagentsExpanded()
    {
        if (SelectedSubagent is { HasVisibleChildSubagents: true } sub)
        {
            sub.ToggleChildrenExpanded();
            return;
        }

        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        target?.ToggleSubagentsExpanded();
    }

    public void ToggleSelectedTasksDrawer()
    {
        if (IsShellsModalOpen)
        {
            CloseShellsModal();
        }
        else
        {
            OpenShellsModal();
        }
    }

    public void OpenShellsModal(AgentViewModel? agent = null, BackgroundTaskViewModel? task = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null || target.BackgroundTasks.Count == 0)
        {
            return;
        }

        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        if (!target.HasRunningTasks && target.HasCompletedBackgroundTasks && !target.ShowCompletedTasks)
        {
            target.ShowCompletedTasks = true;
        }

        ShellsModalAgent = target;

        var pick = task
            ?? target.VisibleBackgroundTasks.FirstOrDefault(t => t.IsRunning)
            ?? target.VisibleBackgroundTasks.FirstOrDefault()
            ?? target.BackgroundTasks[0];
        SelectShellTask(pick);
        IsShellsModalOpen = true;
    }

    public void SelectShellTask(BackgroundTaskViewModel task)
    {
        if (ShellsModalAgent is not null)
        {
            foreach (var item in ShellsModalAgent.BackgroundTasks)
            {
                item.IsSelected = ReferenceEquals(item, task);
            }
        }
        else
        {
            task.IsSelected = true;
        }

        SelectedShellTask = task;
        task.RefreshOutput();
    }

    public void SelectAdjacentShellTask(int delta)
    {
        if (ShellsModalAgent is null || ShellsModalAgent.VisibleBackgroundTasks.Count <= 1)
        {
            return;
        }

        var list = ShellsModalAgent.VisibleBackgroundTasks;
        var currentIdx = SelectedShellTask is not null ? list.IndexOf(SelectedShellTask) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + list.Count) % list.Count;
        SelectShellTask(list[nextIdx]);
    }

    [RelayCommand]
    public void CloseShellsModal()
    {
        IsShellsModalOpen = false;
    }

    [RelayCommand]
    public void RefreshSelectedShellOutput()
    {
        SelectedShellTask?.RefreshOutput();
    }

    public void OpenPromptInspector(AgentViewModel? agent = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = false;
        PromptModalAgent = target;
        RefreshPromptInspector();
        IsPromptModalOpen = true;
    }

    [RelayCommand]
    public void RefreshPromptInspector()
    {
        var target = PromptModalAgent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        var prevKey = SelectedPromptSource is not null
            ? (SelectedPromptSource.Title, SelectedPromptSource.DisplayPath)
            : default((string, string)?);

        var mergedEnv = EnvVarParser.Merge(_config.Environment, target.Record.Environment);
        var collected = PromptInspectorService.CollectSources(
            target.WorkingDirectory,
            target.SessionId,
            target.ModelName,
            target.PermissionMode,
            target.IsBedrock,
            target.BedrockRegion,
            mergedEnv,
            target.Notes);

        PromptSources.Clear();
        foreach (var item in collected)
        {
            PromptSources.Add(item);
        }

        var totalTokens = PromptSources.Sum(s => s.EstimatedTokens);
        var tokStr = totalTokens >= 1000 ? $"{totalTokens / 1000.0:0.0}k" : totalTokens.ToString();
        PromptModalSummary = $"{PromptSources.Count} sources in load order · ~{tokStr} tokens";

        PromptSourceItem? match = null;
        if (prevKey is not null)
        {
            match = PromptSources.FirstOrDefault(s =>
                string.Equals(s.Title, prevKey.Value.Item1, StringComparison.Ordinal) &&
                string.Equals(s.DisplayPath, prevKey.Value.Item2, StringComparison.Ordinal));
        }

        var nextSelection = match ?? PromptSources.FirstOrDefault();
        if (nextSelection is not null)
        {
            SelectPromptSource(nextSelection);
        }
        else
        {
            SelectedPromptSource = null;
        }
    }

    public void SelectPromptSource(PromptSourceItem source)
    {
        foreach (var item in PromptSources)
        {
            item.IsSelected = ReferenceEquals(item, source);
        }

        SelectedPromptSource = source;
    }

    public void SelectAdjacentPromptSource(int delta)
    {
        if (PromptSources.Count <= 1)
        {
            return;
        }

        var currentIdx = SelectedPromptSource is not null ? PromptSources.IndexOf(SelectedPromptSource) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + PromptSources.Count) % PromptSources.Count;
        SelectPromptSource(PromptSources[nextIdx]);
    }

    [RelayCommand]
    public void ClosePromptModal()
    {
        IsPromptModalOpen = false;
    }

    [RelayCommand]
    public void OpenArtifactsInBrowser()
    {
        ExternalUrlLauncher(DefaultClaudeArtifactsUrl);
    }

    public void OpenRawJsonInspector(RawJsonEntry? initialEntry = null)
    {
        var sub = IsViewingSubagent ? SelectedSubagent : null;
        var agent = sub is null ? SelectedAgent : null;
        if (sub is null && agent is null)
        {
            return;
        }

        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        ClosePermissionsModal();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = false;
        IsHostModalOpen = false;

        AttachRawJsonSource(agent, sub);
        RawJsonModalTitle = sub is not null
            ? $"raw json · {sub.HeaderName}"
            : $"raw json · {agent!.HeaderName}";
        _suppressRawJsonFilterRefresh = true;
        try
        {
            RawJsonSearchText = string.Empty;
            RawJsonCategoryFilter = "all";
        }
        finally
        {
            _suppressRawJsonFilterRefresh = false;
        }

        RefreshRawJsonFilter(initialEntry ?? GetCurrentRawJsonSource().LastOrDefault());
        IsRawJsonModalOpen = true;
    }

    [RelayCommand]
    public void ToggleSidebar()
    {
        IsSidebarOpen = !IsSidebarOpen;
        _config.IsSidebarOpen = IsSidebarOpen;
        _store.SaveConfig(_config);
    }

    [RelayCommand]
    public void OpenShortcutsModal()
    {
        ShortcutsStatusMessage = string.Empty;
        if (!string.IsNullOrEmpty(ShortcutsSearchText))
        {
            ShortcutsSearchText = string.Empty;
        }

        OpenSettingsAt("shortcuts");
    }

    [RelayCommand]
    public void CloseShortcutsModal()
    {
        CloseSettings();
    }

    public void OpenPermissionsDashboard(AgentViewModel? agent = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        DetachRawJsonSource();
        CancelShortcutCapture();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = false;
        IsHostModalOpen = false;

        AttachPermissionsAgent(target);
        PermissionsTargetScope = CanUseProjectPermissionScope
            ? PermissionScopeTarget.ProjectLocal
            : PermissionScopeTarget.Global;
        PermissionsCustomRuleText = string.Empty;
        PermissionsStatusMessage = string.Empty;
        PermissionsNeedsRestartHint = false;
        PermissionsModalTitle = target is not null
            ? $"permissions · {target.HeaderName}"
            : "permissions · global";
        RefreshPermissionsDashboard();
        IsPermissionsModalOpen = true;
    }

    [RelayCommand]
    public void ClosePermissionsModal()
    {
        IsPermissionsModalOpen = false;
        DetachPermissionsAgent();
    }

    [RelayCommand]
    public void RefreshPermissionsDashboard()
    {
        var target = _permissionsModalAgent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        var projectDir = target?.WorkingDirectory;
        var rules = ClaudePermissionsService.LoadAllRules(projectDir, _userProfileOverride);
        var conflicts = ClaudePermissionsService.DetectConflicts(rules);

        PermissionConflicts.Clear();
        foreach (var conflict in conflicts)
        {
            PermissionConflicts.Add(conflict);
        }

        ActivePermissionRules.Clear();
        foreach (var rule in rules
            .OrderByDescending(r => r.HasConflict)
            .ThenBy(r => r.Kind == PermissionRuleKind.Deny ? 0 : r.Kind == PermissionRuleKind.Ask ? 1 : 2)
            .ThenBy(r => r.Scope)
            .ThenBy(r => r.Rule, StringComparer.OrdinalIgnoreCase))
        {
            ActivePermissionRules.Add(rule);
        }

        DashboardBlockedPermissions.Clear();
        if (target is not null)
        {
            foreach (var blocked in target.BlockedPermissions.OrderByDescending(b => b.Timestamp))
            {
                var deny = rules.FirstOrDefault(r =>
                    r.Kind == PermissionRuleKind.Deny &&
                    ClaudePermissionsService.RuleCovers(r.Rule, blocked.ExactRule));
                var allow = rules.FirstOrDefault(r =>
                    r.Kind == PermissionRuleKind.Allow &&
                    ClaudePermissionsService.RuleCovers(r.Rule, blocked.ExactRule));

                DashboardBlockedPermissions.Add(new BlockedPermissionItemViewModel
                {
                    Record = blocked,
                    ConflictingDenyRule = deny,
                    IsAlreadyAllowed = allow is not null && deny is null
                });
            }
        }

        PermissionsModalSummary = $"{ActivePermissionRules.Count} rules · {PermissionConflicts.Count} conflicts · {DashboardBlockedPermissions.Count} blocked";
        OnPropertyChanged(nameof(HasPermissionConflicts));
        OnPropertyChanged(nameof(HasDashboardBlockedPermissions));
        OnPropertyChanged(nameof(HasActivePermissionRules));
        OnPropertyChanged(nameof(CanUseProjectPermissionScope));
        OnPropertyChanged(nameof(PermissionsTargetFilePath));
    }

    [RelayCommand]
    public void SetPermissionsTargetScope(string scope)
    {
        PermissionsTargetScope = scope?.Trim().ToLowerInvariant() switch
        {
            "project_shared" => CanUseProjectPermissionScope ? PermissionScopeTarget.ProjectShared : PermissionScopeTarget.Global,
            "global" => PermissionScopeTarget.Global,
            _ => CanUseProjectPermissionScope ? PermissionScopeTarget.ProjectLocal : PermissionScopeTarget.Global
        };
    }

    public void AddPermissionRuleToSelectedScope(string rule, PermissionRuleKind kind)
    {
        var clean = rule?.Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return;
        }

        var path = PermissionsTargetFilePath;
        var added = ClaudePermissionsService.AddRule(path, kind, clean);
        var kindText = kind == PermissionRuleKind.Allow ? "allow" : kind == PermissionRuleKind.Ask ? "ask" : "deny";
        PermissionsStatusMessage = added
            ? $"added {kindText} rule: {clean}"
            : $"rule already exists: {clean}";

        if (added && (_permissionsModalAgent ?? SelectedAgent) is { IsProcessRunning: true })
        {
            PermissionsNeedsRestartHint = true;
        }

        RefreshPermissionsDashboard();
    }

    [RelayCommand]
    public void AddCustomAllowRule()
    {
        if (string.IsNullOrWhiteSpace(PermissionsCustomRuleText))
        {
            return;
        }

        var rule = PermissionsCustomRuleText;
        PermissionsCustomRuleText = string.Empty;
        AddPermissionRuleToSelectedScope(rule, PermissionRuleKind.Allow);
    }

    [RelayCommand]
    public void AddCustomDenyRule()
    {
        if (string.IsNullOrWhiteSpace(PermissionsCustomRuleText))
        {
            return;
        }

        var rule = PermissionsCustomRuleText;
        PermissionsCustomRuleText = string.Empty;
        AddPermissionRuleToSelectedScope(rule, PermissionRuleKind.Deny);
    }

    public void RemovePermissionRule(PermissionRuleEntry entry)
    {
        if (ClaudePermissionsService.RemoveRule(entry.FilePath, entry.Kind, entry.Rule))
        {
            PermissionsStatusMessage = $"removed {entry.KindLabel} rule: {entry.Rule}";
            if ((_permissionsModalAgent ?? SelectedAgent) is { IsProcessRunning: true })
            {
                PermissionsNeedsRestartHint = true;
            }
        }

        RefreshPermissionsDashboard();
    }

    public void ReplaceConflictWithAllow(PermissionConflictItem conflict)
    {
        ClaudePermissionsService.ReplaceDenyWithAllow(conflict.DenyRule, conflict.AllowRule.Rule, PermissionsTargetFilePath);
        PermissionsStatusMessage = $"replaced deny rule {conflict.DenyRule.Rule} with allow {conflict.AllowRule.Rule}";
        if ((_permissionsModalAgent ?? SelectedAgent) is { IsProcessRunning: true })
        {
            PermissionsNeedsRestartHint = true;
        }

        RefreshPermissionsDashboard();
    }

    public void ReplaceBlockedDenyWithAllow(BlockedPermissionItemViewModel item, bool useBroad = false)
    {
        var allowRule = useBroad && item.HasBroadRule ? item.BroadRule! : item.ExactRule;
        if (item.ConflictingDenyRule is not null)
        {
            ClaudePermissionsService.ReplaceDenyWithAllow(item.ConflictingDenyRule, allowRule, PermissionsTargetFilePath);
            PermissionsStatusMessage = $"replaced deny rule {item.ConflictingDenyRule.Rule} with allow {allowRule}";
        }
        else
        {
            ClaudePermissionsService.AddRule(PermissionsTargetFilePath, PermissionRuleKind.Allow, allowRule);
            PermissionsStatusMessage = $"added allow rule: {allowRule}";
        }

        if ((_permissionsModalAgent ?? SelectedAgent) is { IsProcessRunning: true })
        {
            PermissionsNeedsRestartHint = true;
        }

        RefreshPermissionsDashboard();
    }

    [RelayCommand]
    public async Task ApplyPermissionsToRunningAgentAsync()
    {
        var target = _permissionsModalAgent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        try
        {
            await target.RestartProcessAsync(
                _claudePath,
                DisableHooks,
                _config.PermissionMode,
                _config.Environment,
                EnableChrome,
                _config.AutoRemoteControl);
            PermissionsNeedsRestartHint = false;
            PermissionsStatusMessage = $"restarted {target.Name} with updated permissions";
        }
        catch (Exception ex)
        {
            PermissionsStatusMessage = ex.Message;
        }
    }

    private void AttachPermissionsAgent(AgentViewModel? agent)
    {
        DetachPermissionsAgent();
        _permissionsModalAgent = agent;
        if (_permissionsModalAgent is not null)
        {
            _permissionsModalAgent.BlockedPermissionsChanged += OnInspectedBlockedPermissionsChanged;
        }
    }

    private void DetachPermissionsAgent()
    {
        if (_permissionsModalAgent is not null)
        {
            _permissionsModalAgent.BlockedPermissionsChanged -= OnInspectedBlockedPermissionsChanged;
            _permissionsModalAgent = null;
        }
    }

    private void OnInspectedBlockedPermissionsChanged()
    {
        if (IsPermissionsModalOpen)
        {
            RefreshPermissionsDashboard();
        }
    }

    public void BeginShortcutCapture(ShortcutItem item)
    {
        if (!item.HasConfigKey)
        {
            return;
        }

        CancelShortcutCapture();
        item.IsCapturing = true;
        CapturingShortcutItem = item;
        ShortcutsStatusMessage = $"press new key combo for {item.ActionName} · backspace to clear · esc to cancel";
    }

    public void CancelShortcutCapture()
    {
        if (CapturingShortcutItem is not null)
        {
            CapturingShortcutItem.IsCapturing = false;
            CapturingShortcutItem = null;
        }
    }

    public bool AssignCapturedShortcut(Key key, KeyModifiers modifiers)
    {
        if (CapturingShortcutItem is not { ConfigKey: { } configKey } item)
        {
            return false;
        }

        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System or Key.DeadCharProcessed)
        {
            return true;
        }

        var normalizedMods = KeyChord.NormalizeModifiers(modifiers);
        if (key == Key.Escape && normalizedMods == KeyModifiers.None)
        {
            CancelShortcutCapture();
            ShortcutsStatusMessage = string.Empty;
            return true;
        }

        if ((key == Key.Back || key == Key.Delete) && normalizedMods == KeyModifiers.None)
        {
            ClearShortcut(item);
            return true;
        }

        var chord = new KeyChord(KeybindRegistry.NormalizeKey(key), normalizedMods);
        AssignShortcut(configKey, chord.FormatDisplay());
        return true;
    }

    public void AssignShortcut(string configKey, string spec)
    {
        var def = KeybindRegistry.Definitions.FirstOrDefault(d =>
            string.Equals(d.ConfigKey, configKey, StringComparison.OrdinalIgnoreCase));
        if (def is null)
        {
            return;
        }

        CancelShortcutCapture();
        _config.Keybindings ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var trimmed = spec?.Trim() ?? string.Empty;
        string statusMessage;

        if (!string.IsNullOrWhiteSpace(trimmed) &&
            !string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase) &&
            KeyChord.TryParse(trimmed, out var newChord))
        {
            var normalizedDisplay = newChord.FormatDisplay();
            string? conflictKey = null;
            if (Keybinds.TryFindActionForChord(newChord, def.Scope, out var conflictAction) &&
                conflictAction != def.Action)
            {
                var conflictDef = KeybindRegistry.Definitions.FirstOrDefault(d => d.Action == conflictAction);
                if (conflictDef is not null)
                {
                    if (string.IsNullOrWhiteSpace(conflictDef.DefaultSpec))
                    {
                        _config.Keybindings.Remove(conflictDef.ConfigKey);
                    }
                    else
                    {
                        _config.Keybindings[conflictDef.ConfigKey] = "none";
                    }

                    conflictKey = conflictDef.ConfigKey;
                }
            }

            if (string.Equals(normalizedDisplay, Keybinds.GetDefaultDisplayShortcut(def.Action), StringComparison.OrdinalIgnoreCase))
            {
                _config.Keybindings.Remove(def.ConfigKey);
            }
            else
            {
                _config.Keybindings[def.ConfigKey] = normalizedDisplay;
            }

            statusMessage = conflictKey is not null
                ? $"assigned {normalizedDisplay} to {def.ConfigKey} (cleared {conflictKey})"
                : $"assigned {normalizedDisplay} to {def.ConfigKey}";
        }
        else
        {
            if (string.IsNullOrWhiteSpace(def.DefaultSpec))
            {
                _config.Keybindings.Remove(def.ConfigKey);
            }
            else
            {
                _config.Keybindings[def.ConfigKey] = "none";
            }

            statusMessage = $"cleared shortcut for {def.ConfigKey}";
        }

        if (_config.Keybindings.Count == 0)
        {
            _config.Keybindings = null;
        }

        ApplyKeybindsUpdated(statusMessage);
    }

    public void ClearShortcut(ShortcutItem item)
    {
        if (!item.HasConfigKey)
        {
            return;
        }

        AssignShortcut(item.ConfigKey!, string.Empty);
    }

    public void ResetShortcut(ShortcutItem item)
    {
        if (!item.HasConfigKey)
        {
            return;
        }

        CancelShortcutCapture();
        if (_config.Keybindings is not null)
        {
            _config.Keybindings.Remove(item.ConfigKey!);
            if (_config.Keybindings.Count == 0)
            {
                _config.Keybindings = null;
            }
        }

        ApplyKeybindsUpdated($"reset {item.ActionName} to default");
    }

    [RelayCommand]
    public void ResetAllShortcuts()
    {
        CancelShortcutCapture();
        _config.Keybindings = null;
        ApplyKeybindsUpdated("reset all shortcuts to defaults");
    }

    private void ApplyKeybindsUpdated(string statusMessage)
    {
        _store.SaveConfig(_config);
        Keybinds = new KeybindRegistry(_config.Keybindings);
        ShortcutsStatusMessage = statusMessage;
        OnPropertyChanged(nameof(HasAnyCustomShortcuts));
        OnPropertyChanged(nameof(EmptyHintNewAgent));
        OnPropertyChanged(nameof(EmptyHintSessions));
        OnPropertyChanged(nameof(EmptyHintCommands));
        OnPropertyChanged(nameof(SidebarSessionsShortcut));
        OnPropertyChanged(nameof(SidebarSettingsShortcut));
        OnPropertyChanged(nameof(PreviousMessageTooltip));
        OnPropertyChanged(nameof(NextMessageTooltip));
        OnPropertyChanged(nameof(ComposerQueueHint));
        OnPropertyChanged(nameof(VoiceButtonTooltip));
        var voiceShortcut = Keybinds.GetDisplayShortcut(AppAction.VoiceDictation);
        foreach (var sideChat in _sideChatsByAgentId.Values)
        {
            sideChat.RefreshVoiceTooltip(voiceShortcut);
        }
        RefreshShortcutsCatalog();
    }

    private void RefreshShortcutsCatalog()
    {
        CancelShortcutCapture();
        ShortcutGroups.Clear();
        foreach (var group in ShortcutsCatalogService.BuildGroups(Keybinds, ShortcutsSearchText))
        {
            ShortcutGroups.Add(group);
        }
    }

    [RelayCommand]
    public void CloseRawJsonModal()
    {
        IsRawJsonModalOpen = false;
        _rawJsonFormatVersion++;
        DetachRawJsonSource();
        FilteredRawJsonEntries.Clear();
        SelectedRawJsonEntry = null;
    }

    [RelayCommand]
    private void SetRawJsonCategoryFilter(string category)
    {
        RawJsonCategoryFilter = string.IsNullOrWhiteSpace(category) ? "all" : category.Trim().ToLowerInvariant();
    }

    [RelayCommand]
    private void ToggleRawJsonFormat()
    {
        IsRawJsonPretty = !IsRawJsonPretty;
    }

    [RelayCommand]
    private void ShowFullRawJsonPayload()
    {
        ShowFullRawJson = true;
        UpdateSelectedRawJsonDisplay();
    }

    public void SelectRawJsonEntry(RawJsonEntry entry)
    {
        SelectedRawJsonEntry = entry;
    }

    public void SelectAdjacentRawJsonEntry(int delta)
    {
        if (FilteredRawJsonEntries.Count <= 1)
        {
            return;
        }

        var currentIdx = SelectedRawJsonEntry is not null ? FilteredRawJsonEntries.IndexOf(SelectedRawJsonEntry) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + FilteredRawJsonEntries.Count) % FilteredRawJsonEntries.Count;
        SelectedRawJsonEntry = FilteredRawJsonEntries[nextIdx];
    }

    private void UpdateSelectedRawJsonDisplay()
    {
        var version = ++_rawJsonFormatVersion;
        var entry = SelectedRawJsonEntry;
        if (entry is null)
        {
            SelectedRawJsonDisplayText = string.Empty;
            IsSelectedRawJsonLoading = false;
            IsSelectedRawJsonTruncated = false;
            SelectedRawJsonTruncatedHint = string.Empty;
            return;
        }

        var pretty = IsRawJsonPretty;
        var showFull = ShowFullRawJson;
        if (!pretty || !entry.IsLargePayload || entry.IsPrettyCached)
        {
            var full = pretty ? entry.PrettyJson : entry.RawJson;
            ApplySelectedRawJsonText(entry, full, showFull);
            IsSelectedRawJsonLoading = false;
            return;
        }

        IsSelectedRawJsonLoading = true;
        IsSelectedRawJsonTruncated = false;
        SelectedRawJsonTruncatedHint = string.Empty;
        SelectedRawJsonDisplayText = $"formatting {entry.SizeLabel} json...";
        _ = FormatSelectedRawJsonAsync(entry, version);
    }

    private async Task FormatSelectedRawJsonAsync(RawJsonEntry entry, int version)
    {
        var formatted = await Task.Run(() => entry.PrettyJson);
        if (version != _rawJsonFormatVersion || !ReferenceEquals(SelectedRawJsonEntry, entry))
        {
            return;
        }

        ApplySelectedRawJsonText(entry, formatted, ShowFullRawJson);
        IsSelectedRawJsonLoading = false;
    }

    private void ApplySelectedRawJsonText(RawJsonEntry entry, string fullText, bool showFull)
    {
        if (showFull)
        {
            SelectedRawJsonDisplayText = fullText;
            IsSelectedRawJsonTruncated = false;
            SelectedRawJsonTruncatedHint = string.Empty;
            return;
        }

        var (displayText, isTruncated) = RawJsonEntry.SliceForDisplay(fullText);
        SelectedRawJsonDisplayText = displayText;
        IsSelectedRawJsonTruncated = isTruncated;
        SelectedRawJsonTruncatedHint = isTruncated
            ? $"showing first {RawJsonEntry.DefaultDisplayCharLimit / 1024} KB of {entry.SizeLabel} · copy copies full json"
            : string.Empty;
    }

    private void AttachRawJsonSource(AgentViewModel? agent, SubagentViewModel? sub)
    {
        DetachRawJsonSource();
        _rawJsonSourceAgent = agent;
        _rawJsonSourceSubagent = sub;
        if (_rawJsonSourceAgent is not null)
        {
            _rawJsonSourceAgent.RawJsonEntryAdded += OnInspectedRawJsonEntryAdded;
        }

        if (_rawJsonSourceSubagent is not null)
        {
            _rawJsonSourceSubagent.RawJsonEntryAdded += OnInspectedRawJsonEntryAdded;
        }
    }

    private void DetachRawJsonSource()
    {
        if (_rawJsonSourceAgent is not null)
        {
            _rawJsonSourceAgent.RawJsonEntryAdded -= OnInspectedRawJsonEntryAdded;
            _rawJsonSourceAgent = null;
        }

        if (_rawJsonSourceSubagent is not null)
        {
            _rawJsonSourceSubagent.RawJsonEntryAdded -= OnInspectedRawJsonEntryAdded;
            _rawJsonSourceSubagent = null;
        }
    }

    private void OnInspectedRawJsonEntryAdded(RawJsonEntry entry)
    {
        if (!IsRawJsonModalOpen)
        {
            return;
        }

        var category = RawJsonCategoryFilter;
        var query = RawJsonSearchText.Trim();
        if (MatchesRawJsonFilter(entry, category, query))
        {
            entry.IsSelected = false;
            FilteredRawJsonEntries.Add(entry);
            while (FilteredRawJsonEntries.Count > 500)
            {
                FilteredRawJsonEntries.RemoveAt(0);
            }
        }

        UpdateRawJsonSummary(GetCurrentRawJsonSource());

        if (SelectedRawJsonEntry is null && FilteredRawJsonEntries.Count > 0)
        {
            SelectedRawJsonEntry = FilteredRawJsonEntries[^1];
        }
    }

    private IReadOnlyList<RawJsonEntry> GetCurrentRawJsonSource()
    {
        if (_rawJsonSourceSubagent is not null)
        {
            return _rawJsonSourceSubagent.RawJsonEntries;
        }

        if (_rawJsonSourceAgent is not null)
        {
            return _rawJsonSourceAgent.RawJsonEntries;
        }

        return [];
    }

    private void RefreshRawJsonFilter(RawJsonEntry? preferredSelection = null)
    {
        var source = GetCurrentRawJsonSource();
        var category = RawJsonCategoryFilter;
        var query = RawJsonSearchText.Trim();
        var currentSelected = preferredSelection ?? SelectedRawJsonEntry;

        FilteredRawJsonEntries.Clear();
        foreach (var entry in source)
        {
            if (!MatchesRawJsonFilter(entry, category, query))
            {
                continue;
            }

            entry.IsSelected = false;
            FilteredRawJsonEntries.Add(entry);
        }

        UpdateRawJsonSummary(source);

        var nextSelection = currentSelected is not null && FilteredRawJsonEntries.Contains(currentSelected)
            ? currentSelected
            : FilteredRawJsonEntries.LastOrDefault();

        if (!ReferenceEquals(SelectedRawJsonEntry, nextSelection))
        {
            SelectedRawJsonEntry = nextSelection;
        }
        else if (nextSelection is not null)
        {
            nextSelection.IsSelected = true;
            UpdateSelectedRawJsonDisplay();
        }
        else
        {
            UpdateSelectedRawJsonDisplay();
        }
    }

    private static bool MatchesRawJsonFilter(RawJsonEntry entry, string category, string query)
    {
        if (!string.Equals(category, "all", StringComparison.Ordinal) &&
            !string.Equals(entry.FilterCategory, category, StringComparison.Ordinal))
        {
            return false;
        }

        return entry.MatchesSearch(query);
    }

    private void UpdateRawJsonSummary(IReadOnlyList<RawJsonEntry> source)
    {
        var llmCount = 0;
        for (var i = 0; i < source.Count; i++)
        {
            if (source[i].IsLlmOutput)
            {
                llmCount++;
            }
        }

        RawJsonModalSummary = FilteredRawJsonEntries.Count == source.Count
            ? $"{source.Count} raw events ({llmCount} llm)"
            : $"{FilteredRawJsonEntries.Count} of {source.Count} events";
    }

    public void DismissBackgroundTask(BackgroundTaskViewModel task)
    {
        AgentViewModel? owner = null;
        if (ShellsModalAgent is not null && ShellsModalAgent.BackgroundTasks.Contains(task))
        {
            owner = ShellsModalAgent;
        }
        else
        {
            foreach (var agent in _allAgents)
            {
                if (agent.BackgroundTasks.Contains(task))
                {
                    owner = agent;
                    break;
                }
            }
        }

        if (owner is null || !owner.RemoveBackgroundTask(task))
        {
            return;
        }

        SyncShellsModalSelectionAfterRemoval(owner, task);
    }

    [RelayCommand]
    public void ClearCompletedShellTasks(AgentViewModel? agent = null)
    {
        var target = agent ?? ShellsModalAgent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        if (target.ClearCompletedBackgroundTasks() > 0)
        {
            SyncShellsModalSelectionAfterRemoval(target, null);
        }
    }

    private void SyncShellsModalSelectionAfterRemoval(AgentViewModel owner, BackgroundTaskViewModel? removedTask)
    {
        if (!IsShellsModalOpen || !ReferenceEquals(ShellsModalAgent, owner))
        {
            return;
        }

        var visible = owner.VisibleBackgroundTasks;
        if (visible.Count == 0)
        {
            SelectedShellTask = null;
            CloseShellsModal();
            return;
        }

        var needsReselect = removedTask is not null
            ? ReferenceEquals(SelectedShellTask, removedTask)
            : SelectedShellTask is null || !visible.Contains(SelectedShellTask);

        if (needsReselect)
        {
            var next = visible.FirstOrDefault(t => t.IsRunning) ?? visible[0];
            SelectShellTask(next);
        }
    }

    [RelayCommand]
    public void ToggleShellsModalCompleted()
    {
        if (ShellsModalAgent is null)
        {
            return;
        }

        ShellsModalAgent.ShowCompletedTasks = !ShellsModalAgent.ShowCompletedTasks;
        SyncShellsModalSelectionAfterRemoval(ShellsModalAgent, null);
    }

    public void ToggleThreadDeck()
    {
        if (!IsThreadRibbonVisible)
        {
            IsThreadDeckOpen = false;
            return;
        }

        var next = !IsThreadDeckOpen;
        IsThreadDeckOpen = next;
        if (SelectedAgent is { HasVisibleSubagents: true } a && a.IsSubagentsExpanded != next)
        {
            a.IsSubagentsExpanded = next;
        }
    }

    public void OpenAgentCrewDeck(AgentViewModel agent)
    {
        SelectAgent(agent);
        if (!agent.HasVisibleSubagents && agent.HasCompletedSubagents)
        {
            agent.ShowCompletedSubagents = true;
        }

        if (agent.HasVisibleSubagents)
        {
            agent.IsSubagentsExpanded = true;
        }

        RefreshActiveForkFamily();
        IsSideChatOpen = false;
        IsThreadDeckOpen = IsThreadRibbonVisible;
    }

    public void DismissAllCompletedSubagentsForSelected()
    {
        if (SelectedAgent is not { } agent)
        {
            return;
        }

        var done = agent.Subagents.Where(s => s.IsDone).ToList();
        foreach (var sub in done)
        {
            DismissSubagent(sub);
        }
    }

    private void RefreshActiveForkFamily()
    {
        ActiveForkFamily.Clear();
        NotifyThreadRibbonChanged();
    }

    private void NotifyThreadRibbonChanged()
    {
        OnPropertyChanged(nameof(HasActiveForkFamily));
        OnPropertyChanged(nameof(ActiveForkFamilyLabel));
        OnPropertyChanged(nameof(HasOtherNeedsYouFork));
        OnPropertyChanged(nameof(HasOtherWorkingFork));
        OnPropertyChanged(nameof(IsThreadRibbonVisible));
        OnPropertyChanged(nameof(IsThreadDeckVisible));
        OnPropertyChanged(nameof(IsRightSidebarVisible));
        OnPropertyChanged(nameof(IsRightSidebarShowingSideChat));
        OnPropertyChanged(nameof(IsRightSidebarShowingSubagents));
        OnPropertyChanged(nameof(RightSidebarWidth));
        OnPropertyChanged(nameof(ThreadDeckToggleLabel));
        OnPropertyChanged(nameof(ThreadDeckChevron));
        OnPropertyChanged(nameof(SubagentsPanelButtonText));
        OnPropertyChanged(nameof(SubagentsPanelButtonLabel));
        OnPropertyChanged(nameof(SubagentsPanelCountBadge));
        OnPropertyChanged(nameof(HasSubagentsPanelCountBadge));
        if (!IsThreadRibbonVisible && IsThreadDeckOpen)
        {
            IsThreadDeckOpen = false;
        }
    }

    public void ToggleAgentCompletedSubagents(AgentViewModel agent)
    {
        agent.ShowCompletedSubagents = !agent.ShowCompletedSubagents;
        if (agent.ShowCompletedSubagents && agent.HasVisibleSubagents)
        {
            agent.IsSubagentsExpanded = true;
        }
    }

    private void HandleCompactRequested()
    {
        _ = CompactSelectedAsync();
    }

    public async Task CompactSelectedAsync()
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        await target.SendMessageAsync(
            "/compact",
            _claudePath,
            DisableHooks,
            _config.PermissionMode,
            _config.Environment,
            EnableChrome,
            _config.AutoRemoteControl,
            slashDescription: "Summarize conversation to free context");
    }

    public async Task SetSelectedPermissionModeAsync(string mode)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        await target.SetPermissionModeAsync(mode);
    }

    public Task CycleSelectedPermissionModeAsync()
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return Task.CompletedTask;
        }

        var current = (target.PermissionMode ?? _config.PermissionMode ?? "auto").Trim().ToLowerInvariant();
        var next = current switch
        {
            "auto" => "manual",
            "manual" or "default" => "acceptEdits",
            "acceptedits" => "plan",
            _ => "auto"
        };

        return target.SetPermissionModeAsync(next);
    }

    public async Task SetSelectedModelAsync(ModelOptionInfo option)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        target.SupportsEffort = option.SupportsEffort;
        await target.SetModelAsync(option.Value, option.ResolvedModel);
    }

    public async Task SetSelectedEffortLevelAsync(string effortLevel)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        await target.SetEffortLevelAsync(effortLevel);
    }

    public IReadOnlyList<string> GetSupportedEffortLevelsFor(AgentViewModel? agent)
    {
        if (agent is not null)
        {
            var candidates = new[] { agent.ModelName, agent.Record.Model };
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                var match = _availableModels.FirstOrDefault(m =>
                    string.Equals(m.ResolvedModel, candidate.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Value, candidate.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match?.SupportedEffortLevels is { Count: > 0 })
                {
                    return match.SupportedEffortLevels;
                }
            }
        }

        return ["low", "medium", "high", "xhigh", "max"];
    }

    public async Task SetSelectedRemoteControlAsync(bool enabled, bool announceUrl = false)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        await target.SetRemoteControlAsync(
            enabled,
            _claudePath,
            DisableHooks,
            _config.PermissionMode,
            _config.Environment,
            EnableChrome,
            announceUrl);
    }

    public Task ToggleSelectedRemoteControlAsync(bool announceUrl = false)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return Task.CompletedTask;
        }

        return SetSelectedRemoteControlAsync(!target.IsRemoteControlActive, announceUrl);
    }

    public void JumpToForkParent()
    {
        if (SelectedAgent?.ParentAgent is { } parent)
        {
            SelectAgent(parent);
        }
    }

    public void ToggleSelectedTerminal()
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        target.ToggleTerminal();
        if (target.IsTerminalOpen)
        {
            FocusTerminalRequested?.Invoke();
        }
    }

    public IReadOnlyDictionary<string, string>? GetMergedEnvironmentFor(AgentViewModel? agent)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return _config.Environment;
        }

        return EnvVarParser.Merge(_config.Environment, target.Record.Environment);
    }

    public void RestartSelectedTerminal(int cols, int rows)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        target.RestartTerminal(_config.Environment, cols, rows);
        FocusTerminalRequested?.Invoke();
    }

    public bool EditQueuedMessage(QueuedMessageItem item)
    {
        var agent = SelectedAgent;
        if (agent is null || !agent.QueuedMessages.Contains(item))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(InputText))
        {
            var text = item.Text;
            agent.CancelAnyActiveQueuedEdit();
            agent.RemoveQueuedMessage(item);
            InputText = text;
            FocusInputRequested?.Invoke();
            return true;
        }

        agent.BeginEditQueuedMessage(item);
        return false;
    }

    [RelayCommand]
    public Task SendInputAsync() => SendInputInternalAsync(false);

    [RelayCommand]
    public Task SendInputNowAsync() => SendInputInternalAsync(true);

    private async Task SendInputInternalAsync(bool sendImmediately)
    {
        var targetAgent = SelectedSubagent?.Parent ?? SelectedAgent;
        if (targetAgent is null)
        {
            return;
        }

        var text = InputText.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (TryParseBtwSlashCommand(text, out var btwQuestion))
        {
            InputText = string.Empty;
            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
            OpenSideChat(targetAgent, string.IsNullOrWhiteSpace(btwQuestion) ? null : btwQuestion);
            return;
        }

        ExitPromptHistoryBrowsing(persistDraft: false);
        targetAgent.RecordSentPrompt(text);

        if (text.StartsWith('!'))
        {
            var switchedFromSubagent = SelectedSubagent is not null;
            if (SelectedSubagent is not null)
            {
                SelectedSubagent.DraftInput = string.Empty;
                SelectedSubagent = null;
                SelectedAgent = targetAgent;
            }

            if (!switchedFromSubagent)
            {
                InputText = string.Empty;
            }

            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
            if (AgentViewModel.TryParseBangCommand(text, out var bangCommand))
            {
                _ = targetAgent.RunLocalShellCommandAsync(bangCommand, _config.Environment);
                targetAgent.ScrollState.PinToBottom();
                if (ReferenceEquals(SelectedAgent, targetAgent) && SelectedSubagent is null)
                {
                    ScrollToBottomRequested?.Invoke(true);
                }
            }

            return;
        }

        if (SelectedSubagent is null &&
            (string.Equals(text, "/fork", StringComparison.OrdinalIgnoreCase) ||
             text.StartsWith("/fork ", StringComparison.OrdinalIgnoreCase)))
        {
            InputText = string.Empty;
            IsSlashPopupOpen = false;
            var forkName = text.Length > 5 ? text[5..].Trim() : null;
            await ForkAgentAsync(targetAgent, forkName);
            return;
        }

        if (SelectedSubagent is null && TryParseRemoteControlSlashCommand(text, targetAgent, out var rcEnabled))
        {
            InputText = string.Empty;
            IsSlashPopupOpen = false;
            _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
            targetAgent.ScrollState.PinToBottom();
            await targetAgent.SetRemoteControlAsync(
                rcEnabled,
                _claudePath,
                DisableHooks,
                _config.PermissionMode,
                _config.Environment,
                EnableChrome,
                announceUrl: true);
            if (ReferenceEquals(SelectedAgent, targetAgent) && SelectedSubagent is null)
            {
                ScrollToBottomRequested?.Invoke(true);
            }
            return;
        }

        var outgoing = SelectedSubagent is not null
            ? $"[Regarding subagent \"{SelectedSubagent.Name}\" ({SelectedSubagent.SubagentType})]: {text}"
            : text;

        var sentFromSubagent = SelectedSubagent is not null;
        if (SelectedSubagent is not null)
        {
            SelectedSubagent.DraftInput = string.Empty;
            SelectedSubagent = null;
            SelectedAgent = targetAgent;
        }

        if (!sentFromSubagent)
        {
            InputText = string.Empty;
        }

        IsSlashPopupOpen = false;
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        string? slashDescription = null;
        if (!sentFromSubagent && AgentViewModel.TryParseSlashCommand(outgoing, out var cmdToken, out _))
        {
            var cmdName = cmdToken[1..];
            slashDescription = _allSlashCommands
                .FirstOrDefault(c => string.Equals(c.Name, cmdName, StringComparison.OrdinalIgnoreCase))
                ?.Description;
        }

        targetAgent.ScrollState.PinToBottom();
        await targetAgent.SendMessageAsync(outgoing, _claudePath, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl, sendImmediately, slashDescription);
        if (ReferenceEquals(SelectedAgent, targetAgent) && SelectedSubagent is null)
        {
            ScrollToBottomRequested?.Invoke(true);
        }
    }

    public async Task ForkAgentAsync(AgentViewModel source, string? customName = null)
    {
        if (string.IsNullOrWhiteSpace(source.SessionId))
        {
            source.ErrorMessage = "send a message before forking";
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        if (string.IsNullOrWhiteSpace(_claudePath))
        {
            source.ErrorMessage = "claude CLI not found on PATH";
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var name = string.IsNullOrWhiteSpace(customName)
            ? source.Name
            : customName.Trim();

        var record = new AgentRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = name,
            Description = source.Description,
            WorkingDirectory = source.WorkingDirectory,
            SessionId = null,
            ParentAgentId = null,
            IsFork = true,
            GroupName = source.Record.GroupName,
            PermissionMode = source.Record.PermissionMode,
            Model = source.Record.Model,
            EffortLevel = source.Record.EffortLevel,
            Environment = source.Record.Environment is { Count: > 0 }
                ? new Dictionary<string, string>(source.Record.Environment, StringComparer.Ordinal)
                : null,
            Status = AgentStatus.Done,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        var forked = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
        forked.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        var transcriptPath = PlatformPaths.FindTranscriptPath(source.WorkingDirectory, source.SessionId);
        if (transcriptPath is not null)
        {
            forked.LoadTranscriptFromPath(transcriptPath);
        }

        _allAgents.Add(forked);
        source.IsForksExpanded = true;
        RefreshGroups();
        SelectAgent(forked);
        SaveAgents();

        try
        {
            await forked.StartForkedProcessAsync(_claudePath, source.SessionId, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl);
        }
        catch (Exception ex)
        {
            forked.ErrorMessage = ex.Message;
            forked.Status = AgentStatus.NeedsYou;
            RefreshGroups();
        }

        FocusInputRequested?.Invoke();
    }

    [RelayCommand]
    public void OpenNewAgent()
    {
        OpenNewAgentForGroup(null);
    }

    public void OpenNewAgentForGroup(string? groupName)
    {
        IsPaletteOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        NewAgentError = null;
        NewAgentName = string.Empty;
        NewAgentDescription = string.Empty;
        NewAgentEnvText = string.Empty;

        NewAgentGroupOptions.Clear();
        NewAgentGroupOptions.Add(NoGroupOption);
        string? matchedGroup = null;
        foreach (var existing in _groupNames)
        {
            NewAgentGroupOptions.Add(existing);
            if (!string.IsNullOrWhiteSpace(groupName) &&
                string.Equals(existing, groupName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                matchedGroup = existing;
            }
        }

        if (!string.IsNullOrWhiteSpace(groupName) && matchedGroup is null)
        {
            var trimmedGroup = groupName.Trim();
            NewAgentGroupOptions.Add(trimmedGroup);
            matchedGroup = trimmedGroup;
        }

        NewAgentSelectedGroup = matchedGroup ?? NoGroupOption;

        if (string.IsNullOrWhiteSpace(NewAgentFolder))
        {
            NewAgentFolder = !string.IsNullOrWhiteSpace(_config.LastFolder)
                ? _config.LastFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        IsNewAgentOpen = true;
    }

    [RelayCommand]
    public void AddNewAgentBedrockEnv()
    {
        NewAgentEnvText = MergeBedrockDefaultsIntoEnvText(NewAgentEnvText);
    }

    [RelayCommand]
    public void AddEditAgentBedrockEnv()
    {
        EditAgentEnvText = MergeBedrockDefaultsIntoEnvText(EditAgentEnvText);
    }

    [RelayCommand]
    public void SetNewAgentBedrock(string value)
    {
        var useBedrock = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        if (useBedrock)
        {
            AddNewAgentBedrockEnv();
            return;
        }

        var parsed = EnvVarParser.Parse(NewAgentEnvText);
        var keysToRemove = parsed.Keys
            .Where(k => string.Equals(k, "CLAUDE_CODE_USE_BEDROCK", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var k in keysToRemove)
        {
            parsed.Remove(k);
        }

        NewAgentEnvText = EnvVarParser.Format(parsed);
    }

    private string MergeBedrockDefaultsIntoEnvText(string currentEnvText)
    {
        var parsed = EnvVarParser.Parse(currentEnvText);
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in parsed)
        {
            if (!string.Equals(kv.Key, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
            {
                merged[kv.Key] = kv.Value;
            }
        }

        var bedrockDefaults = BedrockHelper.BuildBedrockEnvironment(_config.BedrockEnvironment);
        merged["CLAUDE_CODE_USE_BEDROCK"] = "1";

        var hasCustomRegion = merged.ContainsKey("AWS_REGION") || merged.ContainsKey("AWS_DEFAULT_REGION");
        foreach (var kv in bedrockDefaults)
        {
            if (string.Equals(kv.Key, "CLAUDE_CODE_USE_BEDROCK", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(kv.Key, "AWS_REGION", StringComparison.OrdinalIgnoreCase) && hasCustomRegion)
            {
                continue;
            }

            if (!merged.ContainsKey(kv.Key))
            {
                merged[kv.Key] = kv.Value;
            }
        }

        return EnvVarParser.Format(merged);
    }

    [RelayCommand]
    public void CloseNewAgent()
    {
        IsNewAgentOpen = false;
        NewAgentError = null;
    }

    [RelayCommand]
    public Task CreateAgentAsync()
    {
        var folder = PlatformPaths.ExpandHome(NewAgentFolder);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            NewAgentError = "Folder does not exist.";
            return Task.CompletedTask;
        }

        var name = NewAgentName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "agent";
            }
        }

        var description = string.IsNullOrWhiteSpace(NewAgentDescription) ? null : NewAgentDescription.Trim();
        var parsedEnv = EnvVarParser.Parse(NewAgentEnvText);
        Dictionary<string, string>? agentEnv = parsedEnv.Count > 0 ? parsedEnv : null;

        string? groupName = null;
        if (!string.IsNullOrWhiteSpace(NewAgentSelectedGroup) &&
            !string.Equals(NewAgentSelectedGroup, NoGroupOption, StringComparison.Ordinal))
        {
            groupName = EnsureGroupExists(NewAgentSelectedGroup.Trim(), saveConfig: false);
        }

        var record = new AgentRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = name,
            Description = description,
            WorkingDirectory = folder,
            Environment = agentEnv,
            GroupName = groupName,
            Status = AgentStatus.Done,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
        vm.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        _allAgents.Add(vm);

        _config.LastFolder = folder;
        _store.SaveConfig(_config);

        RefreshGroups();
        if (groupName is not null && _groupVmsByName.TryGetValue(groupName, out var groupVm))
        {
            groupVm.IsExpanded = true;
        }
        else if (groupName is null)
        {
            IsUngroupedExpanded = true;
        }
        SelectedAgent = vm;
        SaveAgents();
        IsNewAgentOpen = false;
        IsSessionsManagerOpen = false;
        NewAgentError = null;

        FocusInputRequested?.Invoke();
        return Task.CompletedTask;
    }

    [RelayCommand]
    public void OpenEditAgent()
    {
        if (SelectedAgent is not null)
        {
            OpenEditAgentFor(SelectedAgent);
        }
    }

    public void OpenEditAgentFor(AgentViewModel agent)
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        _editingAgent = agent;
        EditAgentName = agent.Name;
        EditAgentDescription = agent.Description ?? string.Empty;
        EditAgentEnvText = EnvVarParser.Format(agent.Record.Environment);
        EditAgentIsRunning = agent.IsProcessRunning;
        IsEditAgentOpen = true;
    }

    [RelayCommand]
    public void CloseEditAgent()
    {
        IsEditAgentOpen = false;
        _editingAgent = null;
    }

    [RelayCommand]
    public void SaveEditAgent()
    {
        var agent = _editingAgent ?? SelectedAgent;
        _editingAgent = null;
        if (agent is null)
        {
            IsEditAgentOpen = false;
            return;
        }

        var parsedEnv = EnvVarParser.Parse(EditAgentEnvText);
        agent.UpdateDetails(EditAgentName, EditAgentDescription, parsedEnv);
        agent.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        if (!string.IsNullOrWhiteSpace(agent.SessionId))
        {
            _catalog.SaveSessionMetadata(agent.SessionId, agent.Name, agent.Description);
        }

        IsEditAgentOpen = false;
    }

    [RelayCommand]
    public async Task SaveAndRestartEditAgentAsync()
    {
        var agent = _editingAgent ?? SelectedAgent;
        SaveEditAgent();
        if (agent is null)
        {
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        try
        {
            await agent.RestartProcessAsync(_claudePath, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl);
        }
        catch (Exception ex)
        {
            agent.ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void OpenSettings() => OpenSettingsAt("general");

    public void OpenSettingsAt(string section)
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsSessionsManagerOpen = false;
        IsGroupModalOpen = false;
        CancelShortcutCapture();
        SettingsPermissionMode = _config.PermissionMode ?? string.Empty;
        SettingsGlobalEnvText = EnvVarParser.Format(_config.Environment);
        SettingsBedrockEnvText = EnvVarParser.Format(_config.BedrockEnvironment);
        SettingsEnableChrome = EnableChrome;
        SettingsAutoApprovePermissions = AutoApprovePermissions;
        SettingsAutoApproveDelayText = AutoApprovePermissionDelaySeconds.ToString(CultureInfo.InvariantCulture);
        SettingsVoiceMode = EffectiveVoiceMode;
        SettingsWhisperModel = EffectiveWhisperModel;
        OnPropertyChanged(nameof(SettingsVoiceModelStatus));
        SettingsAutoRemoteControl = _config.AutoRemoteControl switch
        {
            true => "true",
            false => "false",
            _ => string.Empty
        };
        SettingsUiScale = FormatScaleSetting(ConfiguredUiScale);
        var normalizedSection = section?.Trim().ToLowerInvariant() switch
        {
            "appearance" => "appearance",
            "environment" => "environment",
            "shortcuts" => "shortcuts",
            _ => "general"
        };
        ActiveSettingsSection = normalizedSection;
        if (normalizedSection == "shortcuts")
        {
            RefreshShortcutsCatalog();
        }

        IsSettingsOpen = true;
    }

    [RelayCommand]
    public void SelectSettingsSection(string section)
    {
        CancelShortcutCapture();
        var normalized = section?.Trim().ToLowerInvariant() switch
        {
            "appearance" => "appearance",
            "environment" => "environment",
            "shortcuts" => "shortcuts",
            _ => "general"
        };
        ActiveSettingsSection = normalized;
        if (normalized == "shortcuts")
        {
            ShortcutsStatusMessage = string.Empty;
            RefreshShortcutsCatalog();
        }
    }

    [RelayCommand]
    public void CloseSettings()
    {
        CancelShortcutCapture();
        IsSettingsOpen = false;
    }

    [RelayCommand]
    public void SetSettingsPermissionMode(string mode)
    {
        SettingsPermissionMode = string.IsNullOrWhiteSpace(mode) ? string.Empty : mode.Trim();
    }

    [RelayCommand]
    public void SetSettingsEnableChrome(string value)
    {
        SettingsEnableChrome = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void SetSettingsAutoApprovePermissions(string value)
    {
        SettingsAutoApprovePermissions = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void StepSettingsAutoApproveDelay(string delta)
    {
        var current = int.TryParse(SettingsAutoApproveDelayText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 5;
        var step = int.TryParse(delta?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDelta)
            ? parsedDelta
            : 0;
        SettingsAutoApproveDelayText = Math.Clamp(current + step, 0, 60).ToString(CultureInfo.InvariantCulture);
    }

    private (bool Enabled, int DelaySeconds) GetAutoApproveSettings() =>
        (AutoApprovePermissions, AutoApprovePermissionDelaySeconds);

    [RelayCommand]
    public void SetSettingsVoiceMode(string value)
    {
        SettingsVoiceMode = string.Equals(value?.Trim(), "toggle", StringComparison.OrdinalIgnoreCase)
            ? "toggle"
            : "hold";
    }

    [RelayCommand]
    public void SetSettingsWhisperModel(string value)
    {
        SettingsWhisperModel = WhisperVoiceService.ResolveModel(value).Id;
    }

    public SideChatViewModel GetOrCreateSideChat(AgentViewModel agent)
    {
        if (_sideChatsByAgentId.TryGetValue(agent.Id, out var existing))
        {
            existing.RefreshVoiceTooltip(Keybinds.GetDisplayShortcut(AppAction.VoiceDictation));
            return existing;
        }

        var sideChat = new SideChatViewModel(
            agent,
            _sideChatMicFactory(),
            _voiceTranscriber,
            () => _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath),
            () => GetMergedEnvironmentFor(agent),
            () => DisableHooks,
            () => EffectiveWhisperModel,
            () => IsVoiceHoldMode);
        sideChat.RefreshVoiceTooltip(Keybinds.GetDisplayShortcut(AppAction.VoiceDictation));
        sideChat.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SideChatViewModel.IsWorking))
            {
                OnPropertyChanged(nameof(IsSelectedSideChatWorking));
            }
        };
        _sideChatsByAgentId[agent.Id] = sideChat;
        OnPropertyChanged(nameof(IsSelectedSideChatWorking));
        return sideChat;
    }

    public SideChatViewModel? OpenSideChat(AgentViewModel? agent = null, string? initialQuestion = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return null;
        }

        var sideChat = GetOrCreateSideChat(target);
        IsThreadDeckOpen = false;
        ActiveSideChat = sideChat;
        IsSideChatOpen = true;
        FocusSideChatInputRequested?.Invoke();

        if (!string.IsNullOrWhiteSpace(initialQuestion))
        {
            _ = sideChat.SendMessageAsync(initialQuestion);
        }

        return sideChat;
    }

    [RelayCommand]
    public void ToggleSideChat()
    {
        if (IsRightSidebarShowingSideChat)
        {
            CloseSideChat();
        }
        else
        {
            _ = OpenSideChat(null, null);
        }
    }

    [RelayCommand]
    public void CloseSideChat()
    {
        IsSideChatOpen = false;
    }

    [RelayCommand]
    public void OpenSideChatForSelected()
    {
        _ = OpenSideChat(null, null);
    }

    [RelayCommand]
    public Task ToggleVoiceDictationAsync()
    {
        var context = SelectedAgent?.Name;
        if (!Voice.IsActive)
        {
            VoiceDictationStarted?.Invoke();
        }

        return Voice.ToggleAsync(
            EffectiveWhisperModel,
            context,
            t => LiveVoiceTranscriptUpdated?.Invoke(t),
            t => InsertVoiceTranscriptRequested?.Invoke(t),
            () => VoiceDictationCancelled?.Invoke());
    }

    [RelayCommand]
    public Task CancelVoiceDictationAsync() => Voice.CancelAsync(() => VoiceDictationCancelled?.Invoke());

    public void DisposeSideChatForAgent(string agentId)
    {
        if (ActiveSideChat is not null && string.Equals(ActiveSideChat.ParentAgentId, agentId, StringComparison.Ordinal))
        {
            ActiveSideChat = null;
            IsSideChatOpen = false;
        }

        if (_sideChatsByAgentId.Remove(agentId, out var sideChat))
        {
            _ = sideChat.DisposeAsync();
            OnPropertyChanged(nameof(IsSelectedSideChatWorking));
        }
    }

    public async Task DisposeAllSideChatsAsync()
    {
        ActiveSideChat = null;
        IsSideChatOpen = false;
        var list = _sideChatsByAgentId.Values.ToList();
        _sideChatsByAgentId.Clear();
        foreach (var sc in list)
        {
            await sc.DisposeAsync().ConfigureAwait(false);
        }

        await Voice.DisposeAsync().ConfigureAwait(false);
        _voiceTranscriber.Dispose();
    }

    [RelayCommand]
    public void SetSettingsAutoRemoteControl(string value)
    {
        SettingsAutoRemoteControl = value?.Trim() ?? string.Empty;
    }

    [RelayCommand]
    public void SetSettingsUiScale(string value)
    {
        SettingsUiScale = value?.Trim() ?? string.Empty;
    }

    public void UpdateEffectiveUiScale(double layoutMultiplier, double renderScaling)
    {
        var totalPct = (int)Math.Round(layoutMultiplier * Math.Max(0.5, renderScaling) * 100.0);
        EffectiveUiScaleLabel = ConfiguredUiScale.HasValue
            ? $"{(int)Math.Round(ConfiguredUiScale.Value * 100)}%"
            : $"auto ({totalPct}%)";
    }

    [RelayCommand]
    public void SaveSettings()
    {
        _config.PermissionMode = string.IsNullOrWhiteSpace(SettingsPermissionMode)
            ? null
            : SettingsPermissionMode.Trim();
        _config.EnableChrome = SettingsEnableChrome;
        _config.AutoApprovePermissions = SettingsAutoApprovePermissions;
        var parsedAutoDelay = int.TryParse(SettingsAutoApproveDelayText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var delayVal)
            ? delayVal
            : 5;
        var clampedAutoDelay = Math.Clamp(parsedAutoDelay, 0, 60);
        _config.AutoApprovePermissionDelaySeconds = clampedAutoDelay;
        SettingsAutoApproveDelayText = clampedAutoDelay.ToString(CultureInfo.InvariantCulture);
        _config.VoiceMode = string.Equals(SettingsVoiceMode, "toggle", StringComparison.OrdinalIgnoreCase)
            ? "toggle"
            : "hold";
        _config.WhisperModel = WhisperVoiceService.ResolveModel(SettingsWhisperModel).Id;
        OnPropertyChanged(nameof(AutoApprovePermissions));
        OnPropertyChanged(nameof(AutoApprovePermissionDelaySeconds));
        OnPropertyChanged(nameof(EffectiveVoiceMode));
        OnPropertyChanged(nameof(IsVoiceHoldMode));
        OnPropertyChanged(nameof(EffectiveWhisperModel));
        OnPropertyChanged(nameof(VoiceButtonTooltip));
        var updatedVoiceKey = Keybinds.GetDisplayShortcut(AppAction.VoiceDictation);
        foreach (var sc in _sideChatsByAgentId.Values)
        {
            sc.RefreshVoiceTooltip(updatedVoiceKey);
        }
        if (!AutoApprovePermissions)
        {
            foreach (var agent in _allAgents)
            {
                agent.CancelPendingAutoApprove();
            }
        }
        _config.AutoRemoteControl = SettingsAutoRemoteControl switch
        {
            "true" => true,
            "false" => false,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(SettingsUiScale))
        {
            _config.UiScale = null;
        }
        else if (double.TryParse(SettingsUiScale, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale) &&
                 parsedScale > 0)
        {
            _config.UiScale = DisplayScaleService.ClampScale(parsedScale);
        }
        else
        {
            _config.UiScale = null;
        }

        ConfiguredUiScale = _config.UiScale;
        var parsedEnv = EnvVarParser.Parse(SettingsGlobalEnvText);
        _config.Environment = parsedEnv.Count == 0 ? null : parsedEnv;
        var parsedBedrock = EnvVarParser.Parse(SettingsBedrockEnvText);
        _config.BedrockEnvironment = parsedBedrock.Count == 0 ? null : parsedBedrock;
        _store.SaveConfig(_config);
        RefreshAllAgentsStartupInfo();
        RebuildSlashCommands();
        CancelShortcutCapture();
        IsSettingsOpen = false;
    }

    private bool IsScaleSelected(double target)
    {
        return double.TryParse(SettingsUiScale, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
               Math.Abs(val - target) < 0.005;
    }

    private static string FormatScaleSetting(double? scale)
    {
        if (scale is not > 0)
        {
            return string.Empty;
        }

        var clamped = DisplayScaleService.ClampScale(scale.Value);
        if (Math.Abs(clamped - 1.0) < 0.005)
        {
            return "1.0";
        }

        if (Math.Abs(clamped - 2.0) < 0.005)
        {
            return "2.0";
        }

        return clamped.ToString("0.##", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    public async Task OpenSessionsManagerAsync()
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = true;
        await SessionsManager.LoadAsync(GetOpenSessionIds());
    }

    [RelayCommand]
    public void CloseSessionsManager()
    {
        IsSessionsManagerOpen = false;
    }

    private async Task OpenSessionFromManagerAsync(SessionItemViewModel item)
    {
        if (item.IsArchived)
        {
            var restored = _catalog.UnarchiveSession(item.Session);
            item.UpdateSession(restored);
        }

        var vm = OpenDiscoveredSessionIntoWorkspace(item.Session, item.DisplayTitle, item.Description);
        SessionsManager.RefreshOpenBadges(GetOpenSessionIds());
        IsSessionsManagerOpen = false;
        FocusInputRequested?.Invoke();
        await Task.CompletedTask;
    }

    private AgentViewModel OpenDiscoveredSessionIntoWorkspace(
        DiscoveredSession session,
        string? displayTitleOverride = null,
        string? descriptionOverride = null)
    {
        var existing = _allAgents.FirstOrDefault(a =>
            string.Equals(a.SessionId, session.SessionId, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(displayTitleOverride) || descriptionOverride is not null)
            {
                existing.UpdateDetails(displayTitleOverride ?? existing.Name, descriptionOverride);
            }

            SelectAgent(existing);
            return existing;
        }

        var folder = session.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        var fallbackTitle = !string.IsNullOrWhiteSpace(session.UserName)
            ? session.UserName
            : !string.IsNullOrWhiteSpace(session.CustomTitle)
                ? session.CustomTitle
                : !string.IsNullOrWhiteSpace(session.FirstPrompt)
                    ? session.FirstPrompt
                    : session.SessionId;

        var record = new AgentRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = string.IsNullOrWhiteSpace(displayTitleOverride) ? fallbackTitle : displayTitleOverride,
            Description = descriptionOverride ?? session.UserDescription,
            WorkingDirectory = folder,
            SessionId = session.SessionId,
            Status = AgentStatus.Done,
            CreatedAtUtc = session.CreatedAtUtc,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
        vm.LoadTranscriptFromDisk();
        vm.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        _allAgents.Add(vm);

        RefreshGroups();
        SelectAgent(vm);
        SaveAgents();
        return vm;
    }

    private async Task StopAndRemoveAgentBySessionIdAsync(string sessionId)
    {
        var matches = _allAgents
            .Where(a => string.Equals(a.SessionId, sessionId, StringComparison.Ordinal))
            .ToList();

        if (matches.Count == 0)
        {
            return;
        }

        foreach (var agent in matches)
        {
            DisposeSideChatForAgent(agent.Id);
            await agent.StopProcessAsync();
            _allAgents.Remove(agent);
            AgentRemoved?.Invoke(agent);
        }

        RefreshGroups();
        SaveAgents();
        if (SelectedAgent is not null && matches.Contains(SelectedAgent))
        {
            SelectedAgent = GetFlatAgents().FirstOrDefault();
        }
    }

    private void ApplySessionMetadataToActiveAgent(string sessionId, string? name, string? description)
    {
        foreach (var agent in _allAgents)
        {
            if (string.Equals(agent.SessionId, sessionId, StringComparison.Ordinal))
            {
                var nextName = string.IsNullOrWhiteSpace(name) ? agent.Name : name;
                agent.UpdateDetails(nextName, description);
            }
        }
    }

    private HashSet<string> GetOpenSessionIds()
    {
        return _allAgents
            .Select(a => a.SessionId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    [RelayCommand]
    public void OpenPalette()
    {
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        PaletteQuery = string.Empty;
        RebuildPaletteItems();
        IsPaletteOpen = true;
    }

    [RelayCommand]
    public void ClosePalette()
    {
        IsPaletteOpen = false;
    }

    [RelayCommand]
    public void OpenSearchModal()
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = false;

        IsSearchModalOpen = true;
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            _ = ExecuteSearchAsync();
        }
        else
        {
            SearchResults.Clear();
            SelectedSearchResult = null;
            SearchStatusSummary = "Type to search across chats";
            OnPropertyChanged(nameof(HasSearchResults));
            OnPropertyChanged(nameof(SearchEmptyStateText));
        }
    }

    [RelayCommand]
    public void CloseSearchModal()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        IsSearchingHistory = false;
        IsSearchModalOpen = false;
    }

    [RelayCommand]
    public void SetSearchScope(string? scope)
    {
        var normalized = scope switch
        {
            "current" => "current",
            "history" => "history",
            _ => "open"
        };
        SearchScope = normalized;
    }

    public async Task ExecuteSearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        var query = SearchQuery.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            IsSearchingHistory = false;
            SearchResults.Clear();
            SelectedSearchResult = null;
            SearchStatusSummary = "Type to search across chats";
            OnPropertyChanged(nameof(HasSearchResults));
            OnPropertyChanged(nameof(SearchEmptyStateText));
            return;
        }

        var prevId = SelectedSearchResult?.Id;
        var restrictAgent = SearchScope == "current" ? SelectedAgent : null;
        var openMatches = ChatSearchService.SearchOpenAgents(_allAgents, query, restrictAgent);
        ReplaceSearchResults(openMatches, prevId);

        if (SearchScope != "history")
        {
            IsSearchingHistory = false;
            SearchStatusSummary = FormatSearchSummary(openMatches.Count, includeHistory: false);
            return;
        }

        if (query.Length < 2)
        {
            IsSearchingHistory = false;
            SearchStatusSummary = $"{FormatSearchSummary(openMatches.Count, includeHistory: false)} · type 2+ chars for history";
            return;
        }

        IsSearchingHistory = true;
        SearchStatusSummary = $"{FormatSearchSummary(openMatches.Count, includeHistory: false)} · scanning history...";

        try
        {
            await Task.Delay(120, ct);
            var openSessionIds = GetOpenSessionIds();
            var sessions = await _catalog.ScanAllSessionsAsync(ct);
            var remaining = Math.Max(0, ChatSearchService.MaxResults - openMatches.Count);
            var historyMatches = remaining > 0
                ? await ChatSearchService.SearchHistorySessionsAsync(sessions, openSessionIds, query, remaining, ct)
                : new List<ChatSearchResultItem>();

            if (ct.IsCancellationRequested)
            {
                return;
            }

            var combined = new List<ChatSearchResultItem>(openMatches.Count + historyMatches.Count);
            combined.AddRange(openMatches);
            combined.AddRange(historyMatches);
            ReplaceSearchResults(combined, SelectedSearchResult?.Id ?? prevId);
            SearchStatusSummary = FormatSearchSummary(combined.Count, includeHistory: true);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsSearchingHistory = false;
                OnPropertyChanged(nameof(SearchEmptyStateText));
            }
        }
    }

    private void ReplaceSearchResults(IReadOnlyList<ChatSearchResultItem> items, string? preferredId)
    {
        SearchResults.Clear();
        foreach (var item in items)
        {
            SearchResults.Add(item);
        }

        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(SearchEmptyStateText));

        var match = !string.IsNullOrEmpty(preferredId)
            ? SearchResults.FirstOrDefault(r => string.Equals(r.Id, preferredId, StringComparison.Ordinal))
            : null;
        var next = match ?? SearchResults.FirstOrDefault();
        if (next is not null)
        {
            SelectSearchResult(next);
        }
        else
        {
            SelectedSearchResult = null;
        }
    }

    private static string FormatSearchSummary(int count, bool includeHistory)
    {
        var label = count == 1 ? "1 match" : $"{count} matches";
        if (count >= ChatSearchService.MaxResults)
        {
            label = $"{ChatSearchService.MaxResults}+ matches";
        }

        return includeHistory ? $"{label} (open & history)" : label;
    }

    public void SelectSearchResult(ChatSearchResultItem item)
    {
        foreach (var existing in SearchResults)
        {
            existing.IsSelected = ReferenceEquals(existing, item);
        }

        SelectedSearchResult = item;
    }

    public void SelectAdjacentSearchResult(int delta)
    {
        if (SearchResults.Count <= 1)
        {
            return;
        }

        var currentIdx = SelectedSearchResult is not null ? SearchResults.IndexOf(SelectedSearchResult) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + SearchResults.Count) % SearchResults.Count;
        SelectSearchResult(SearchResults[nextIdx]);
    }

    [RelayCommand]
    public async Task JumpToSelectedSearchResultAsync()
    {
        var item = SelectedSearchResult;
        if (item is null)
        {
            return;
        }

        CloseSearchModal();

        if (item.Subagent is not null)
        {
            SelectSubagent(item.Subagent);
            if (item.TargetItem is not null)
            {
                ScrollToConversationItemRequested?.Invoke(item.TargetItem, true);
            }

            return;
        }

        if (item.Agent is not null)
        {
            SelectAgent(item.Agent);
            if (item.TargetItem is not null)
            {
                ScrollToConversationItemRequested?.Invoke(item.TargetItem, false);
            }

            return;
        }

        if (item.HistorySession is not null)
        {
            if (item.HistorySession.IsArchived)
            {
                var restored = _catalog.UnarchiveSession(item.HistorySession);
                OpenDiscoveredSessionIntoWorkspace(restored);
            }
            else
            {
                OpenDiscoveredSessionIntoWorkspace(item.HistorySession);
            }

            FocusInputRequested?.Invoke();
        }

        await Task.CompletedTask;
    }

    public void ExecuteSelectedPaletteItem()
    {
        if (FilteredPaletteItems.Count == 0)
        {
            return;
        }

        var idx = Math.Clamp(SelectedPaletteIndex, 0, FilteredPaletteItems.Count - 1);
        var item = FilteredPaletteItems[idx];
        IsPaletteOpen = false;
        item.Execute();
    }

    [RelayCommand]
    public void JumpToNextNeedsYou()
    {
        var needsYou = _allAgents
            .Where(a => a.Status == AgentStatus.NeedsYou)
            .OrderByDescending(a => a.Record.UpdatedAtUtc)
            .ToList();
        if (needsYou.Count == 0)
        {
            return;
        }

        IsSessionsManagerOpen = false;

        var currentIdx = SelectedAgent is not null ? needsYou.IndexOf(SelectedAgent) : -1;
        var nextIdx = currentIdx >= 0 ? (currentIdx + 1) % needsYou.Count : 0;
        var target = needsYou[nextIdx];
        for (var p = target.ParentAgent; p is not null; p = p.ParentAgent)
        {
            p.IsForksExpanded = true;
        }

        var root = FindRootAgent(target);
        if (!string.IsNullOrWhiteSpace(root.Record.GroupName) &&
            _groupVmsByName.TryGetValue(root.Record.GroupName, out var groupVm))
        {
            groupVm.IsExpanded = true;
        }

        SelectAgent(target);

        if (SelectedAgent?.PendingPermission is { IsResolved: false })
        {
            FocusPermissionRequested?.Invoke();
        }
        else
        {
            FocusInputRequested?.Invoke();
        }
    }

    public void SelectAdjacentAgent(int delta)
    {
        var nodes = GetVisibleSidebarNodes();
        if (nodes.Count == 0)
        {
            return;
        }

        var current = (object?)SelectedSubagent ?? SelectedAgent;
        if (current is null)
        {
            SelectNode(nodes[0]);
            return;
        }

        var idx = nodes.IndexOf(current);
        if (idx < 0)
        {
            SelectNode(nodes[0]);
            return;
        }

        var nextIdx = Math.Clamp(idx + delta, 0, nodes.Count - 1);
        if (nextIdx == idx)
        {
            return;
        }

        SelectNode(nodes[nextIdx]);
    }

    private void SelectNode(object node)
    {
        if (node is SubagentViewModel sub)
        {
            SelectSubagent(sub);
        }
        else if (node is AgentViewModel agent)
        {
            SelectAgent(agent);
        }
    }

    private List<object> GetVisibleSidebarNodes()
    {
        var nodes = new List<object>();
        if (IsUngroupedExpanded)
        {
            foreach (var root in NeedsYouAgents)
            {
                AppendVisibleNodes(root, nodes);
            }

            foreach (var root in WorkingAgents)
            {
                AppendVisibleNodes(root, nodes);
            }

            foreach (var root in DoneAgents)
            {
                AppendVisibleNodes(root, nodes);
            }
        }

        foreach (var group in CustomGroups)
        {
            if (!group.IsExpanded)
            {
                continue;
            }

            foreach (var root in group.Agents)
            {
                AppendVisibleNodes(root, nodes);
            }
        }

        return nodes;
    }

    private static void AppendVisibleNodes(AgentViewModel agent, List<object> nodes)
    {
        nodes.Add(agent);
        if (agent.IsSubagentsExpanded)
        {
            AppendVisibleSubagents(agent.VisibleSubagents, nodes);
        }

        if (agent.IsForksExpanded)
        {
            foreach (var fork in agent.Forks)
            {
                AppendVisibleNodes(fork, nodes);
            }
        }
    }

    private static void AppendVisibleSubagents(IEnumerable<SubagentViewModel> subagents, List<object> nodes)
    {
        foreach (var sub in subagents)
        {
            nodes.Add(sub);
            if (sub.IsChildrenExpanded)
            {
                AppendVisibleSubagents(sub.VisibleChildSubagents, nodes);
            }
        }
    }

    public void AcceptSelectedSlashCommand()
    {
        if (!IsSlashPopupOpen || FilteredSlashCommands.Count == 0)
        {
            return;
        }

        var idx = Math.Clamp(SelectedSlashIndex, 0, FilteredSlashCommands.Count - 1);
        var cmd = FilteredSlashCommands[idx];
        InputText = $"/{cmd.Name} ";
        IsSlashPopupOpen = false;
    }

    public void MoveSlashSelection(int delta)
    {
        if (FilteredSlashCommands.Count == 0)
        {
            return;
        }

        SelectedSlashIndex = (SelectedSlashIndex + delta + FilteredSlashCommands.Count) % FilteredSlashCommands.Count;
    }

    public void MoveMentionSelection(int delta)
    {
        if (FilteredFileMentions.Count == 0)
        {
            return;
        }

        SelectedMentionIndex = (SelectedMentionIndex + delta + FilteredFileMentions.Count) % FilteredFileMentions.Count;
    }

    public int AcceptSelectedMention()
    {
        if (!IsMentionPopupOpen || FilteredFileMentions.Count == 0 || _activeMentionSpan is null)
        {
            return _inputCaretIndex;
        }

        var idx = Math.Clamp(SelectedMentionIndex, 0, FilteredFileMentions.Count - 1);
        var item = FilteredFileMentions[idx];
        var (newText, newCaret) = FileMentionService.ApplyMention(InputText, _activeMentionSpan, item);

        _hasExternalCaretSync = true;
        _inputCaretIndex = newCaret;
        InputText = newText;

        if (item.IsDirectory)
        {
            UpdateMentionPopup(newText, newCaret);
        }
        else
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
        }

        return newCaret;
    }

    public void MovePaletteSelection(int delta)
    {
        if (FilteredPaletteItems.Count == 0)
        {
            return;
        }

        SelectedPaletteIndex = (SelectedPaletteIndex + delta + FilteredPaletteItems.Count) % FilteredPaletteItems.Count;
    }

    [RelayCommand]
    public Task OpenInTerminalAsync()
    {
        return SelectedAgent is not null
            ? OpenAgentInTerminalAsync(SelectedAgent)
            : Task.CompletedTask;
    }

    public async Task OpenAgentInTerminalAsync(AgentViewModel agent)
    {
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        if (string.IsNullOrWhiteSpace(_claudePath))
        {
            agent.ErrorMessage = "claude CLI not found on PATH";
            agent.Status = AgentStatus.NeedsYou;
            RefreshGroups();
            return;
        }

        if (agent.IsInExternalTerminal)
        {
            await ReloadAndResumeAgentAsync(agent);
            return;
        }

        await agent.StopProcessAsync();

        var spec = TerminalLauncher.BuildLaunchSpec(
            agent.WorkingDirectory,
            agent.SessionId,
            _claudePath,
            _config.Terminal,
            enableChrome: EnableChrome);

        if (spec is null)
        {
            agent.ErrorMessage = "No supported terminal emulator found";
            agent.Status = AgentStatus.NeedsYou;
            RefreshGroups();
            return;
        }

        agent.IsInExternalTerminal = true;
        agent.ErrorMessage = null;

        try
        {
            var launchedAt = DateTimeOffset.UtcNow;
            var mergedEnv = EnvVarParser.Merge(_config.Environment, agent.Record.Environment);
            var proc = TerminalLauncher.Start(spec, mergedEnv);
            if (proc is null)
            {
                agent.IsInExternalTerminal = false;
                agent.ErrorMessage = "Failed to start terminal";
                return;
            }

            await proc.WaitForExitAsync();
            var elapsed = DateTimeOffset.UtcNow - launchedAt;
            proc.Dispose();

            if (OperatingSystem.IsWindows() && elapsed < TimeSpan.FromMilliseconds(1500))
            {
                return;
            }

            await ReloadAndResumeAgentAsync(agent);
        }
        catch (Exception ex)
        {
            agent.IsInExternalTerminal = false;
            agent.ErrorMessage = ex.Message;
        }
    }

    public async Task ReloadAndResumeAgentAsync(AgentViewModel agent)
    {
        agent.IsInExternalTerminal = false;
        agent.LoadTranscriptFromDisk();
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        if (!string.IsNullOrWhiteSpace(_claudePath) && !string.IsNullOrWhiteSpace(agent.SessionId))
        {
            try
            {
                await agent.EnsureProcessStartedAsync(_claudePath, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl);
            }
            catch (Exception ex)
            {
                agent.ErrorMessage = ex.Message;
            }
        }
    }

    public async Task InterruptSelectedAsync()
    {
        if (SelectedAgent is not null)
        {
            await SelectedAgent.InterruptAsync();
        }
    }

    public async Task<bool> HandlePermissionShortcutAsync(bool allow, bool always)
    {
        var prompt = SelectedAgent?.PendingPermission;
        if (SelectedAgent is null || prompt is null || prompt.IsResolved)
        {
            return false;
        }

        await SelectedAgent.RespondPermissionAsync(prompt, allow, always);
        FocusInputRequested?.Invoke();
        return true;
    }

    public Task DeleteSelectedAgentAsync()
    {
        return SelectedAgent is not null
            ? CloseAgentAsync(SelectedAgent)
            : Task.CompletedTask;
    }

    public Task CloseAgentAsync(AgentViewModel agent)
    {
        return RemoveAgentFromWorkspaceAsync(agent);
    }

    public async Task ArchiveAgentAsync(AgentViewModel agent)
    {
        await RemoveAgentFromWorkspaceAsync(agent);
        if (!string.IsNullOrWhiteSpace(agent.SessionId))
        {
            _catalog.ArchiveSessionById(agent.SessionId, agent.WorkingDirectory);
        }
    }

    public void RequestDeleteAgent(AgentViewModel agent)
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsGroupModalOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        PendingDeleteAgent = agent;
        IsDeleteAgentConfirmOpen = true;
    }

    public void RequestDeleteGroup(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return;
        }

        CloseOtherModalsForGroup();
        IsGroupModalOpen = false;
        PendingDeleteGroupName = groupName;
        PendingDeleteGroupChatCount = _allAgents.Count(a =>
            !string.IsNullOrWhiteSpace(a.Record.GroupName) &&
            string.Equals(a.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase));
        IsDeleteGroupConfirmOpen = true;
    }

    [RelayCommand]
    public void ConfirmDeleteGroupOnly()
    {
        var groupName = PendingDeleteGroupName;
        PendingDeleteGroupName = string.Empty;
        PendingDeleteGroupChatCount = 0;
        IsDeleteGroupConfirmOpen = false;
        if (!string.IsNullOrWhiteSpace(groupName))
        {
            DeleteGroup(groupName);
        }
    }

    [RelayCommand]
    public async Task ConfirmDeleteGroupAndChatsAsync()
    {
        var groupName = PendingDeleteGroupName;
        PendingDeleteGroupName = string.Empty;
        PendingDeleteGroupChatCount = 0;
        IsDeleteGroupConfirmOpen = false;
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return;
        }

        var members = _allAgents
            .Where(a => !string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                        string.Equals(a.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var agent in members)
        {
            await PermanentlyDeleteAgentAsync(agent);
        }

        DeleteGroup(groupName);
    }

    [RelayCommand]
    public void CancelDeleteGroup()
    {
        PendingDeleteGroupName = string.Empty;
        PendingDeleteGroupChatCount = 0;
        IsDeleteGroupConfirmOpen = false;
    }

    [RelayCommand]
    public void OpenNewGroupModal()
    {
        CloseOtherModalsForGroup();
        _renamingGroupName = null;
        _pendingGroupAssignAgent = null;
        GroupModalTitle = "new group";
        GroupModalName = string.Empty;
        GroupModalError = null;
        IsGroupModalOpen = true;
        FocusGroupModalRequested?.Invoke();
    }

    public void OpenNewGroupModalForAgent(AgentViewModel agent)
    {
        CloseOtherModalsForGroup();
        _renamingGroupName = null;
        _pendingGroupAssignAgent = agent;
        GroupModalTitle = $"new group for {agent.Name}";
        GroupModalName = string.Empty;
        GroupModalError = null;
        IsGroupModalOpen = true;
        FocusGroupModalRequested?.Invoke();
    }

    public void OpenRenameGroupModal(AgentGroupViewModel group)
    {
        CloseOtherModalsForGroup();
        _renamingGroupName = group.Name;
        _pendingGroupAssignAgent = null;
        GroupModalTitle = "rename group";
        GroupModalName = group.Name;
        GroupModalError = null;
        IsGroupModalOpen = true;
        FocusGroupModalRequested?.Invoke();
    }

    [RelayCommand]
    public void CloseGroupModal()
    {
        IsGroupModalOpen = false;
        GroupModalError = null;
        _renamingGroupName = null;
        _pendingGroupAssignAgent = null;
    }

    [RelayCommand]
    public void SubmitGroupModal()
    {
        var trimmed = GroupModalName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            GroupModalError = "Enter a group name.";
            return;
        }

        if (_renamingGroupName is not null)
        {
            if (!RenameGroup(_renamingGroupName, trimmed))
            {
                GroupModalError = "A group with that name already exists.";
                return;
            }
        }
        else
        {
            CreateGroup(trimmed, _pendingGroupAssignAgent);
        }

        CloseGroupModal();
    }

    public bool CreateGroup(string name, AgentViewModel? assignAgent = null)
    {
        var trimmed = name.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        var canonical = EnsureGroupExists(trimmed, saveConfig: true);
        if (assignAgent is not null)
        {
            var root = FindRootAgent(assignAgent);
            root.Record.GroupName = canonical;
            if (_groupVmsByName.TryGetValue(canonical, out var groupVm))
            {
                groupVm.IsExpanded = true;
            }

            SaveAgents();
        }

        RefreshGroups();
        return true;
    }

    public bool RenameGroup(string oldName, string newName)
    {
        var trimmedNew = newName.Trim();
        if (string.IsNullOrWhiteSpace(trimmedNew))
        {
            return false;
        }

        var oldIdx = _groupNames.FindIndex(g => string.Equals(g, oldName, StringComparison.OrdinalIgnoreCase));
        if (oldIdx < 0)
        {
            return false;
        }

        var conflictIdx = _groupNames.FindIndex(g => string.Equals(g, trimmedNew, StringComparison.OrdinalIgnoreCase));
        if (conflictIdx >= 0 && conflictIdx != oldIdx)
        {
            return false;
        }

        var actualOld = _groupNames[oldIdx];
        _groupNames[oldIdx] = trimmedNew;
        if (_groupVmsByName.Remove(actualOld, out var vm))
        {
            vm.Name = trimmedNew;
            _groupVmsByName[trimmedNew] = vm;
        }

        foreach (var agent in _allAgents)
        {
            if (!string.IsNullOrWhiteSpace(agent.Record.GroupName) &&
                string.Equals(agent.Record.GroupName, actualOld, StringComparison.OrdinalIgnoreCase))
            {
                agent.Record.GroupName = trimmedNew;
            }
        }

        PersistGroupsConfig();
        SaveAgents();
        RefreshGroups();
        return true;
    }

    public void DeleteGroup(string groupName)
    {
        var idx = _groupNames.FindIndex(g => string.Equals(g, groupName, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _groupNames.RemoveAt(idx);
        }

        _groupVmsByName.Remove(groupName);
        var changedAgents = false;
        foreach (var agent in _allAgents)
        {
            if (!string.IsNullOrWhiteSpace(agent.Record.GroupName) &&
                string.Equals(agent.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase))
            {
                agent.Record.GroupName = null;
                changedAgents = true;
            }
        }

        PersistGroupsConfig();
        if (changedAgents)
        {
            SaveAgents();
        }

        RefreshGroups();
    }

    public void MoveAgentToGroup(AgentViewModel agent, string? groupName)
    {
        var root = FindRootAgent(agent);
        if (string.IsNullOrWhiteSpace(groupName))
        {
            root.Record.GroupName = null;
        }
        else
        {
            var canonical = EnsureGroupExists(groupName.Trim(), saveConfig: true);
            root.Record.GroupName = canonical;
            if (_groupVmsByName.TryGetValue(canonical, out var groupVm))
            {
                groupVm.IsExpanded = true;
            }
        }

        RefreshGroups();
        SaveAgents();
    }

    public string? GetAgentGroupName(AgentViewModel agent)
    {
        return FindRootAgent(agent).Record.GroupName;
    }

    public bool CanDropAgentOnGroup(AgentViewModel? agent, AgentGroupViewModel? targetGroup)
    {
        if (agent is null || targetGroup is null)
        {
            return false;
        }

        var currentGroup = GetAgentGroupName(agent);
        return !string.Equals(currentGroup, targetGroup.Name, StringComparison.OrdinalIgnoreCase);
    }

    public bool CanDropAgentToUngrouped(AgentViewModel? agent)
    {
        return agent is not null && !string.IsNullOrWhiteSpace(GetAgentGroupName(agent));
    }

    public bool DropAgentOnGroup(AgentViewModel? agent, AgentGroupViewModel? targetGroup)
    {
        if (!CanDropAgentOnGroup(agent, targetGroup))
        {
            return false;
        }

        MoveAgentToGroup(agent!, targetGroup!.Name);
        return true;
    }

    [RelayCommand]
    public void ToggleUngroupedExpanded()
    {
        IsUngroupedExpanded = !IsUngroupedExpanded;
    }

    public bool DropAgentToUngrouped(AgentViewModel? agent)
    {
        if (!CanDropAgentToUngrouped(agent))
        {
            return false;
        }

        MoveAgentToGroup(agent!, null);
        IsUngroupedExpanded = true;
        return true;
    }

    public void SetSidebarDropTarget(AgentGroupViewModel? group, bool ungrouped)
    {
        foreach (var candidate in CustomGroups)
        {
            candidate.IsDropTarget = ReferenceEquals(candidate, group);
        }

        IsUngroupedDropTarget = ungrouped;
    }

    public void ClearSidebarDragState()
    {
        IsDraggingGroupedAgent = false;
        IsUngroupedDropTarget = false;
        foreach (var group in CustomGroups)
        {
            group.IsDropTarget = false;
        }
    }

    [RelayCommand]
    public async Task OpenHostModalAsync()
    {
        CloseOtherModalsForGroup();
        IsGroupModalOpen = false;
        IsHostModalOpen = true;
        await RefreshHostModalAsync();
    }

    [RelayCommand]
    public async Task RefreshHostModalAsync()
    {
        IsHostModalRefreshing = true;
        try
        {
            var items = new List<HostSessionDisplayItem>();
            var now = DateTimeOffset.UtcNow;

            if (_hostClient is { IsConnected: true } client)
            {
                try
                {
                    var sessions = await client.ListSessionsAsync();
                    HostActiveSessionCount = sessions.Count(s => s.IsRunning);
                    foreach (var s in sessions
                        .OrderByDescending(x => x.IsRunning)
                        .ThenByDescending(x => x.LastActivityUtc))
                    {
                        var agent = _allAgents.FirstOrDefault(a =>
                            string.Equals(a.Id, s.AgentId, StringComparison.Ordinal));
                        var folderFallback = string.IsNullOrWhiteSpace(s.WorkingDirectory)
                            ? s.AgentId
                            : Path.GetFileName(s.WorkingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        var displayName = !string.IsNullOrWhiteSpace(agent?.Name)
                            ? agent.Name
                            : (!string.IsNullOrWhiteSpace(folderFallback) ? folderFallback : s.AgentId);

                        items.Add(new HostSessionDisplayItem
                        {
                            AgentId = s.AgentId,
                            AgentName = displayName,
                            WorkingDirectory = s.WorkingDirectory,
                            ClaudeSessionId = s.ClaudeSessionId,
                            IsRunning = s.IsRunning,
                            StatusText = s.IsRunning
                                ? "running"
                                : (s.ExitCode.HasValue ? $"exited ({s.ExitCode.Value})" : "stopped"),
                            BufferedLinesText = $"{s.BufferedLineCount:N0} lines",
                            LastActivityText = FormatRelativeTime(s.LastActivityUtc, now)
                        });
                    }
                }
                catch
                {
                }
            }
            else
            {
                var runningLocal = _allAgents.Where(a => a.IsProcessRunning).ToList();
                foreach (var a in runningLocal)
                {
                    items.Add(new HostSessionDisplayItem
                    {
                        AgentId = a.Id,
                        AgentName = a.Name,
                        WorkingDirectory = a.WorkingDirectory,
                        ClaudeSessionId = a.SessionId,
                        IsRunning = true,
                        StatusText = "running (local)",
                        BufferedLinesText = "in-process",
                        LastActivityText = FormatRelativeTime(a.Record.UpdatedAtUtc, now)
                    });
                }
            }

            HostSessions.Clear();
            foreach (var item in items)
            {
                HostSessions.Add(item);
            }

            OnPropertyChanged(nameof(HasHostSessions));
            OnPropertyChanged(nameof(HostSessionsSummaryText));
        }
        finally
        {
            IsHostModalRefreshing = false;
        }
    }

    [RelayCommand]
    public void CloseHostModal()
    {
        IsHostModalOpen = false;
    }

    private static string FormatRelativeTime(DateTimeOffset utc, DateTimeOffset nowUtc)
    {
        var elapsed = nowUtc - utc;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "just now";
        }

        return $"{PromptCacheHelper.FormatDuration(elapsed)} ago";
    }

    private void CloseOtherModalsForGroup()
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsSessionsManagerOpen = false;
        IsHostModalOpen = false;
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsPaletteOpen) or nameof(IsNewAgentOpen) or nameof(IsEditAgentOpen) or
            nameof(IsSettingsOpen) or nameof(IsDeleteAgentConfirmOpen) or nameof(IsDeleteGroupConfirmOpen) or
            nameof(IsGroupModalOpen) or nameof(IsShellsModalOpen) or nameof(IsPromptModalOpen) or
            nameof(IsRawJsonModalOpen) or nameof(IsPermissionsModalOpen) or nameof(IsSessionsManagerOpen) or
            nameof(IsSearchModalOpen) or nameof(IsHostModalOpen))
        {
            OnPropertyChanged(nameof(HasAnyOverlayModalOpen));
        }
        else if (e.PropertyName == nameof(HasActiveSelection))
        {
            OnPropertyChanged(nameof(IsEmptyWorkspaceVisible));
            OnPropertyChanged(nameof(IsChatWorkspaceVisible));
        }
    }

    private string EnsureGroupExists(string name, bool saveConfig)
    {
        foreach (var existing in _groupNames)
        {
            if (string.Equals(existing, name, StringComparison.OrdinalIgnoreCase))
            {
                return existing;
            }
        }

        _groupNames.Add(name);
        if (!_groupVmsByName.ContainsKey(name))
        {
            _groupVmsByName[name] = new AgentGroupViewModel(name);
        }

        if (saveConfig)
        {
            PersistGroupsConfig();
        }

        return name;
    }

    private void PersistGroupsConfig()
    {
        _config.Groups = _groupNames.Count == 0 ? null : _groupNames.ToList();
        _store.SaveConfig(_config);
    }

    private static AgentViewModel FindRootAgent(AgentViewModel agent)
    {
        var current = agent;
        var steps = 0;
        while (current.ParentAgent is not null && steps++ < 32)
        {
            current = current.ParentAgent;
        }

        return current;
    }

    [RelayCommand]
    public async Task ConfirmDeleteAgentAsync()
    {
        var agent = PendingDeleteAgent;
        PendingDeleteAgent = null;
        IsDeleteAgentConfirmOpen = false;
        if (agent is null)
        {
            return;
        }

        await PermanentlyDeleteAgentAsync(agent);
    }

    private async Task PermanentlyDeleteAgentAsync(AgentViewModel agent)
    {
        await RemoveAgentFromWorkspaceAsync(agent);
        agent.CleanupChildrenOnDelete();
        if (!string.IsNullOrWhiteSpace(agent.SessionId))
        {
            _catalog.DeleteSessionById(agent.SessionId, agent.WorkingDirectory);
        }
    }

    [RelayCommand]
    public void CancelDeleteAgent()
    {
        PendingDeleteAgent = null;
        IsDeleteAgentConfirmOpen = false;
    }

    public void DismissSubagent(SubagentViewModel subagent)
    {
        if (ReferenceEquals(SelectedSubagent, subagent))
        {
            SelectedSubagent = null;
        }

        subagent.Parent.RemoveSubagent(subagent);
    }

    private async Task RemoveAgentFromWorkspaceAsync(AgentViewModel agent)
    {
        if (ReferenceEquals(ShellsModalAgent, agent))
        {
            IsShellsModalOpen = false;
            ShellsModalAgent = null;
            SelectedShellTask = null;
        }

        if (ReferenceEquals(PromptModalAgent, agent))
        {
            IsPromptModalOpen = false;
            PromptModalAgent = null;
            SelectedPromptSource = null;
            PromptSources.Clear();
        }

        if (ReferenceEquals(_rawJsonSourceAgent, agent) ||
            (_rawJsonSourceSubagent is not null && ReferenceEquals(_rawJsonSourceSubagent.Parent, agent)))
        {
            CloseRawJsonModal();
            FilteredRawJsonEntries.Clear();
            SelectedRawJsonEntry = null;
        }

        if (ReferenceEquals(_permissionsModalAgent, agent))
        {
            ClosePermissionsModal();
            ActivePermissionRules.Clear();
            PermissionConflicts.Clear();
            DashboardBlockedPermissions.Clear();
        }

        if (ReferenceEquals(_editingAgent, agent))
        {
            IsEditAgentOpen = false;
            _editingAgent = null;
        }

        if (SelectedSubagent is not null && ReferenceEquals(SelectedSubagent.Parent, agent))
        {
            SelectedSubagent = null;
        }

        DisposeSideChatForAgent(agent.Id);
        await agent.StopProcessAsync();
        foreach (var child in _allAgents.Where(a => string.Equals(a.Record.ParentAgentId, agent.Id, StringComparison.Ordinal)))
        {
            child.Record.IsFork = true;
            child.Record.ParentAgentId = agent.Record.ParentAgentId;
        }

        _allAgents.Remove(agent);
        AgentRemoved?.Invoke(agent);
        RefreshGroups();
        SaveAgents();

        if (ReferenceEquals(SelectedAgent, agent))
        {
            var flat = GetFlatAgents();
            SelectedAgent = flat.FirstOrDefault();
        }
    }

    public async Task InitializeHostAsync(string? socketPathOverride = null, bool autoStartHost = true)
    {
        var client = new AgentHostClient();
        var connected = await client.ConnectOrStartAsync(socketPathOverride, autoStartHost);
        if (!connected)
        {
            await client.DisposeAsync();
            IsHostConnected = false;
            return;
        }

        _hostClient = client;
        client.AgentsChanged += sourceClientId =>
        {
            if (!string.Equals(sourceClientId, client.ClientId, StringComparison.Ordinal))
            {
                DispatchToUi(() => _ = SyncAgentsFromHostAsync());
            }
        };
        client.SessionStarted += (agentId, sourceClientId) =>
        {
            DispatchToUi(() => _ = HandleHostSessionStartedAsync(agentId, sourceClientId));
        };
        client.SessionExited += (_, _, _) =>
        {
            DispatchToUi(() => _ = RefreshHostSessionCountAsync());
        };
        client.StdinEventReceived += (agentId, sourceClientId, stdinEv) =>
        {
            if (!string.Equals(sourceClientId, client.ClientId, StringComparison.Ordinal))
            {
                DispatchToUi(() =>
                {
                    var match = _allAgents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal));
                    match?.ApplyRemoteStdinEvent(stdinEv);
                });
            }
        };
        client.HostShuttingDown += () => DispatchToUi(HandleHostDisconnected);
        client.Disconnected += () => DispatchToUi(HandleHostDisconnected);

        IsHostConnected = true;
        HostPid = client.HostPid;

        try
        {
            var sessions = await client.ListSessionsAsync();
            if (sessions.Any(s => s.IsRunning && _allAgents.All(a => !string.Equals(a.Id, s.AgentId, StringComparison.Ordinal))))
            {
                SyncAgentsFromDiskCore();
            }

            foreach (var session in sessions)
            {
                if (!session.IsRunning)
                {
                    continue;
                }

                var agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, session.AgentId, StringComparison.Ordinal));
                if (agent is not null && !agent.IsProcessRunning)
                {
                    var payload = await client.AttachSessionAsync(session.AgentId);
                    if (payload is not null)
                    {
                        agent.AttachToHostSession(client, payload);
                        TryRestorePendingSubagent(agent);
                    }
                }
            }

            HostActiveSessionCount = sessions.Count(s => s.IsRunning);
            RefreshGroups();
        }
        catch
        {
        }
    }

    public async Task DisconnectWindowAsync()
    {
        PersistSelectedChatToConfig();
        var client = _hostClient;
        if (client is { IsConnected: true })
        {
            if (_isDirtyForSave)
            {
                await FlushSaveAsync();
            }

            foreach (var agent in _allAgents)
            {
                agent.DetachProcess();
            }

            _hostClient = null;
            IsHostConnected = false;
            HostPid = null;
            HostActiveSessionCount = 0;
            await client.DisposeAsync();
            return;
        }

        await ShutdownAllAsync();
    }

    [RelayCommand]
    public async Task ShutdownHostAndQuitAsync()
    {
        PersistSelectedChatToConfig();
        if (_isDirtyForSave)
        {
            await FlushSaveAsync();
        }

        var client = _hostClient;
        _hostClient = null;

        if (client is { IsConnected: true })
        {
            foreach (var agent in _allAgents)
            {
                agent.DetachProcess();
            }

            await client.ShutdownHostAsync();
            await client.DisposeAsync();
        }
        else
        {
            var tasks = _allAgents.Select(a => a.StopProcessAsync()).ToList();
            await Task.WhenAll(tasks);
        }

        IsHostConnected = false;
        HostPid = null;
        HostActiveSessionCount = 0;
        RequestAppExit?.Invoke();
    }

    public async Task ShutdownAllAsync()
    {
        PersistSelectedChatToConfig();
        SaveAgents();
        await FlushSaveAsync();
        var tasks = _allAgents.Select(a => a.StopProcessAsync()).ToList();
        await Task.WhenAll(tasks);
    }

    private async Task SyncAgentsFromHostAsync()
    {
        SyncAgentsFromDiskCore();
        var client = _hostClient;
        if (client is not { IsConnected: true })
        {
            return;
        }

        try
        {
            var sessions = await client.ListSessionsAsync();
            foreach (var session in sessions)
            {
                if (!session.IsRunning)
                {
                    continue;
                }

                var agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, session.AgentId, StringComparison.Ordinal));
                if (agent is not null && !agent.IsProcessRunning)
                {
                    var payload = await client.AttachSessionAsync(session.AgentId);
                    if (payload is not null)
                    {
                        agent.AttachToHostSession(client, payload);
                        TryRestorePendingSubagent(agent);
                    }
                }
            }

            HostActiveSessionCount = sessions.Count(s => s.IsRunning);
            RefreshGroups();
        }
        catch
        {
        }
    }

    private async Task HandleHostSessionStartedAsync(string agentId, string? sourceClientId)
    {
        var client = _hostClient;
        if (client is not { IsConnected: true })
        {
            return;
        }

        await RefreshHostSessionCountAsync();
        if (string.Equals(sourceClientId, client.ClientId, StringComparison.Ordinal))
        {
            return;
        }

        var agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal));
        if (agent is null)
        {
            SyncAgentsFromDiskCore();
            agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal));
        }

        if (agent is not null && !agent.IsProcessRunning)
        {
            try
            {
                var payload = await client.AttachSessionAsync(agentId);
                if (payload is not null)
                {
                    agent.AttachToHostSession(client, payload);
                    RefreshGroups();
                }
            }
            catch
            {
            }
        }
    }

    private async Task RefreshHostSessionCountAsync()
    {
        var client = _hostClient;
        if (client is not { IsConnected: true })
        {
            HostActiveSessionCount = 0;
            return;
        }

        try
        {
            var sessions = await client.ListSessionsAsync();
            HostActiveSessionCount = sessions.Count(s => s.IsRunning);
        }
        catch
        {
        }
    }

    private void HandleHostDisconnected()
    {
        IsHostConnected = false;
        HostPid = null;
        HostActiveSessionCount = 0;
        _hostClient = null;
        foreach (var agent in _allAgents)
        {
            if (agent.IsProcessRunning || agent.Status == AgentStatus.Working)
            {
                agent.DetachProcess(resetWorkingStatus: true);
            }
        }
    }

    private void SyncAgentsFromDiskCore()
    {
        var latestConfig = _store.LoadConfig();
        if (latestConfig.Groups is not null)
        {
            foreach (var group in latestConfig.Groups)
            {
                if (!string.IsNullOrWhiteSpace(group))
                {
                    EnsureGroupExists(group.Trim(), saveConfig: false);
                }
            }
        }

        var records = _store.LoadAgents();
        var byId = _allAgents.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var desiredIds = new HashSet<string>(records.Select(r => r.Id), StringComparer.Ordinal);

        for (var i = _allAgents.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(_allAgents[i].Id))
            {
                var removed = _allAgents[i];
                DisposeSideChatForAgent(removed.Id);
                removed.DetachProcess();
                _allAgents.RemoveAt(i);
                AgentRemoved?.Invoke(removed);
            }
        }

        foreach (var record in records)
        {
            if (!string.IsNullOrWhiteSpace(record.GroupName))
            {
                record.GroupName = EnsureGroupExists(record.GroupName.Trim(), saveConfig: false);
            }

            if (byId.TryGetValue(record.Id, out var existing))
            {
                existing.Record.GroupName = record.GroupName;
                existing.Name = record.Name;
                existing.Description = record.Description;
                existing.Record.Name = record.Name;
                existing.Record.Description = record.Description;
                if (record.IsFork)
                {
                    existing.Record.IsFork = true;
                }

                if (!string.IsNullOrWhiteSpace(record.EffortLevel) && string.IsNullOrWhiteSpace(existing.EffortLevel))
                {
                    existing.EffortLevel = record.EffortLevel;
                }

                if (record.LastViewedAtUtc is { } diskViewedUtc &&
                    (existing.Record.LastViewedAtUtc is null || diskViewedUtc > existing.Record.LastViewedAtUtc.Value))
                {
                    existing.Record.LastViewedAtUtc = diskViewedUtc;
                }

                existing.MergeDismissedSubagentIds(record.DismissedSubagentIds);
                if (!string.IsNullOrWhiteSpace(record.SessionId) && string.IsNullOrWhiteSpace(existing.SessionId))
                {
                    existing.SessionId = record.SessionId;
                }
            }
            else
            {
                var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
                vm.LoadTranscriptFromDisk();
                vm.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
                _allAgents.Add(vm);
            }
        }

        RefreshGroups();
        if (SelectedAgent is not null && !_allAgents.Contains(SelectedAgent))
        {
            SelectedAgent = GetFlatAgents().FirstOrDefault();
        }
    }

    private void LoadPersistedAgents()
    {
        if (_config.Groups is not null)
        {
            foreach (var group in _config.Groups)
            {
                if (!string.IsNullOrWhiteSpace(group))
                {
                    EnsureGroupExists(group.Trim(), saveConfig: false);
                }
            }
        }

        var records = _store.LoadAgents();
        foreach (var record in records)
        {
            if (!string.IsNullOrWhiteSpace(record.GroupName))
            {
                record.GroupName = EnsureGroupExists(record.GroupName.Trim(), saveConfig: false);
            }

            var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
            var projectsOverride = !string.IsNullOrWhiteSpace(_userProfileOverride)
                ? Path.Combine(_userProfileOverride, ".claude", "projects")
                : null;
            vm.LoadTranscriptFromDisk(projectsOverride);
            _allAgents.Add(vm);
        }

        RefreshGroups();
        RestoreSelectedChatFromConfig();
    }

    private void RestoreSelectedChatFromConfig()
    {
        var flat = GetFlatAgents();
        AgentViewModel? initialAgent = null;
        if (!string.IsNullOrWhiteSpace(_config.LastSelectedAgentId))
        {
            initialAgent = _allAgents.FirstOrDefault(a =>
                string.Equals(a.Id, _config.LastSelectedAgentId, StringComparison.Ordinal));
        }

        initialAgent ??= flat.FirstOrDefault();

        _isRestoringPersistedState = true;
        try
        {
            SelectedAgent = initialAgent;
            if (initialAgent is not null && !string.IsNullOrWhiteSpace(_config.LastSelectedSubagentId))
            {
                var restoredSub = initialAgent.FindSubagentByKey(_config.LastSelectedSubagentId);
                if (restoredSub is not null)
                {
                    if (initialAgent.HasVisibleSubagents)
                    {
                        initialAgent.IsSubagentsExpanded = true;
                    }

                    ExpandSubagentAncestors(restoredSub);
                    SelectedSubagent = restoredSub;
                }
                else
                {
                    _pendingRestoreAgentId = initialAgent.Id;
                    _pendingRestoreSubagentId = _config.LastSelectedSubagentId;
                }
            }
        }
        finally
        {
            _isRestoringPersistedState = false;
        }
    }

    private void TryRestorePendingSubagent(AgentViewModel agent)
    {
        if (_pendingRestoreSubagentId is null ||
            !string.Equals(_pendingRestoreAgentId, agent.Id, StringComparison.Ordinal) ||
            !ReferenceEquals(SelectedAgent, agent) ||
            SelectedSubagent is not null)
        {
            return;
        }

        var lateSub = agent.FindSubagentByKey(_pendingRestoreSubagentId);
        if (lateSub is null)
        {
            return;
        }

        _isRestoringPersistedState = true;
        try
        {
            if (agent.HasVisibleSubagents)
            {
                agent.IsSubagentsExpanded = true;
            }

            ExpandSubagentAncestors(lateSub);
            SelectedSubagent = lateSub;
        }
        finally
        {
            _isRestoringPersistedState = false;
        }

        _pendingRestoreSubagentId = null;
        _pendingRestoreAgentId = null;
    }

    private void OnAgentChanged(AgentViewModel _)
    {
        RefreshGroups();
        SaveAgents();
    }

    private void SaveAgents()
    {
        var snapshot = CreateAgentRecordSnapshot();
        _isDirtyForSave = true;

        lock (_saveQueueLock)
        {
            _queuedSaveSnapshot = snapshot;
            if (!_isSaveWorkerRunning)
            {
                _isSaveWorkerRunning = true;
                _pendingSaveTask = Task.Run(DrainSaveQueueAsync);
            }
        }
    }

    private List<AgentRecord> CreateAgentRecordSnapshot()
    {
        return _allAgents
            .Select(a => new AgentRecord
            {
                Id = a.Record.Id,
                Name = a.Record.Name,
                Description = a.Record.Description,
                WorkingDirectory = a.Record.WorkingDirectory,
                SessionId = a.Record.SessionId,
                Status = a.Record.Status,
                ParentAgentId = a.Record.ParentAgentId,
                ParentToolUseId = a.Record.ParentToolUseId,
                WorktreePath = a.Record.WorktreePath,
                PermissionMode = a.Record.PermissionMode,
                Model = a.Record.Model,
                EffortLevel = a.Record.EffortLevel,
                GroupName = a.Record.GroupName,
                Notes = a.Record.Notes,
                DraftInput = a.Record.DraftInput,
                Environment = a.Record.Environment is { Count: > 0 }
                    ? new Dictionary<string, string>(a.Record.Environment, StringComparer.Ordinal)
                    : null,
                IsViewed = a.Record.IsViewed,
                IsFork = a.Record.IsFork,
                IsSubagentsExpanded = a.Record.IsSubagentsExpanded,
                ShowCompletedSubagents = a.Record.ShowCompletedSubagents,
                ExpandedSubagentIds = a.Record.ExpandedSubagentIds is { Count: > 0 }
                    ? new List<string>(a.Record.ExpandedSubagentIds)
                    : null,
                DismissedSubagentIds = a.Record.DismissedSubagentIds is { Count: > 0 }
                    ? new List<string>(a.Record.DismissedSubagentIds)
                    : null,
                CreatedAtUtc = a.Record.CreatedAtUtc,
                UpdatedAtUtc = a.Record.UpdatedAtUtc,
                LastViewedAtUtc = a.Record.LastViewedAtUtc
            })
            .ToList();
    }

    private async Task DrainSaveQueueAsync()
    {
        while (true)
        {
            List<AgentRecord>? batch;
            lock (_saveQueueLock)
            {
                batch = _queuedSaveSnapshot;
                _queuedSaveSnapshot = null;
                if (batch is null)
                {
                    _isSaveWorkerRunning = false;
                    return;
                }
            }

            await _saveLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _store.SaveAgents(batch);
            }
            finally
            {
                _saveLock.Release();
            }

            bool queueEmptyNow;
            lock (_saveQueueLock)
            {
                queueEmptyNow = _queuedSaveSnapshot is null;
            }

            if (queueEmptyNow)
            {
                _isDirtyForSave = false;
                var client = _hostClient;
                if (client is { IsConnected: true })
                {
                    _ = client.NotifyAgentsChangedAsync();
                }
            }
        }
    }

    private async Task FlushSaveAsync()
    {
        try
        {
            await _pendingSaveTask.ConfigureAwait(false);
        }
        catch
        {
        }

        await _saveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _store.SaveAgents(CreateAgentRecordSnapshot());
            _isDirtyForSave = false;
        }
        finally
        {
            _saveLock.Release();
        }
    }

    private void RefreshGroups()
    {
        foreach (var agent in _allAgents)
        {
            agent.ParentAgent = null;
            if (agent.Forks.Count > 0)
            {
                agent.Forks.Clear();
            }

            agent.NotifyForksChanged();
        }

        SyncCollection(
            NeedsYouAgents,
            _allAgents.Where(a => a.ParentAgent is null &&
                                  string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                                  a.Status == AgentStatus.NeedsYou)
                .OrderByDescending(a => a.Record.UpdatedAtUtc).ToList());
        SyncCollection(
            WorkingAgents,
            _allAgents.Where(a => a.ParentAgent is null &&
                                  string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                                  a.Status == AgentStatus.Working)
                .OrderByDescending(a => a.Record.UpdatedAtUtc).ToList());
        SyncCollection(
            DoneAgents,
            _allAgents.Where(a => a.ParentAgent is null &&
                                  string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                                  a.Status == AgentStatus.Done)
                .OrderByDescending(a => a.Record.UpdatedAtUtc).ToList());

        var desiredUngrouped = new List<AgentViewModel>(NeedsYouAgents.Count + WorkingAgents.Count + DoneAgents.Count);
        desiredUngrouped.AddRange(NeedsYouAgents);
        desiredUngrouped.AddRange(WorkingAgents);
        desiredUngrouped.AddRange(DoneAgents);
        SyncCollection(UngroupedAgents, desiredUngrouped);
        if (NeedsYouAgents.Count > 0)
        {
            IsUngroupedExpanded = true;
        }

        var desiredGroups = new List<AgentGroupViewModel>(_groupNames.Count);
        foreach (var groupName in _groupNames)
        {
            if (!_groupVmsByName.TryGetValue(groupName, out var groupVm))
            {
                groupVm = new AgentGroupViewModel(groupName);
                _groupVmsByName[groupName] = groupVm;
            }

            var members = _allAgents
                .Where(a => a.ParentAgent is null &&
                            !string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                            string.Equals(a.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.Status switch
                {
                    AgentStatus.NeedsYou => 0,
                    AgentStatus.Working => 1,
                    _ => 2
                })
                .ThenByDescending(a => a.Record.UpdatedAtUtc)
                .ToList();

            SyncCollection(groupVm.Agents, members);
            if (members.Any(m => m.Status == AgentStatus.NeedsYou))
            {
                groupVm.IsExpanded = true;
            }

            groupVm.NotifySummaryChanged();
            desiredGroups.Add(groupVm);
        }

        SyncGroupCollection(CustomGroups, desiredGroups);

        OnPropertyChanged(nameof(HasNeedsYou));
        OnPropertyChanged(nameof(HasWorking));
        OnPropertyChanged(nameof(HasDone));
        OnPropertyChanged(nameof(HasAnyUngroupedAgents));
        OnPropertyChanged(nameof(UngroupedCountText));
        OnPropertyChanged(nameof(IsUngroupedEmpty));
        OnPropertyChanged(nameof(HasCustomGroups));
        OnPropertyChanged(nameof(HasAnyAgents));
        RefreshActiveForkFamily();
    }

    private List<AgentViewModel> GetRootAgentsOrdered()
    {
        var roots = new List<AgentViewModel>(NeedsYouAgents.Count + WorkingAgents.Count + DoneAgents.Count);
        roots.AddRange(NeedsYouAgents);
        roots.AddRange(WorkingAgents);
        roots.AddRange(DoneAgents);
        foreach (var group in CustomGroups)
        {
            roots.AddRange(group.Agents);
        }

        return roots;
    }

    private static void SyncGroupCollection(ObservableCollection<AgentGroupViewModel> target, List<AgentGroupViewModel> desired)
    {
        if (target.Count == desired.Count && target.SequenceEqual(desired))
        {
            return;
        }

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
            var currentIndex = target.IndexOf(item);
            if (currentIndex < 0)
            {
                target.Insert(i, item);
            }
            else if (currentIndex != i)
            {
                target.Move(currentIndex, i);
            }
        }
    }

    private List<AgentViewModel> GetFlatAgents()
    {
        var flat = new List<AgentViewModel>(_allAgents.Count);
        foreach (var root in GetRootAgentsOrdered())
        {
            AppendFlatAgents(root, flat);
        }

        return flat;
    }

    private static void AppendFlatAgents(AgentViewModel agent, List<AgentViewModel> flat)
    {
        flat.Add(agent);
        foreach (var fork in agent.Forks)
        {
            AppendFlatAgents(fork, flat);
        }
    }

    private void HandleActiveConversationUpdated()
    {
        if (SelectedSubagent is null)
        {
            ScrollToBottomRequested?.Invoke(false);
        }
    }

    private void HandleActiveSubagentConversationUpdated(SubagentViewModel sub)
    {
        if (ReferenceEquals(SelectedSubagent, sub))
        {
            ScrollToBottomRequested?.Invoke(false);
        }
    }

    private void OnSelectedConversationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentViewModel.HasUserMessageDots))
        {
            OnPropertyChanged(nameof(HasActiveUserMessages));
        }
        else if (e.PropertyName is nameof(AgentViewModel.HasSubagents) or nameof(AgentViewModel.HasVisibleSubagents))
        {
            NotifyThreadRibbonChanged();
        }
        else if (e.PropertyName == nameof(AgentViewModel.IsSubagentsExpanded))
        {
            if (SelectedAgent is { } a && !IsSideChatOpen)
            {
                IsThreadDeckOpen = a.IsSubagentsExpanded && IsThreadRibbonVisible;
            }

            NotifyThreadRibbonChanged();
        }
    }

    private void MergeSlashCommands(List<SlashCommandInfo> commands)
    {
        var byName = new Dictionary<string, SlashCommandInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in _liveSlashCommands)
        {
            UpsertSlashCommand(byName, cmd);
        }

        foreach (var cmd in commands)
        {
            UpsertSlashCommand(byName, cmd);
        }

        _liveSlashCommands = byName.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var snapshot = _liveSlashCommands.ToList();
        _ = Task.Run(() =>
        {
            try
            {
                _store.SaveCachedSlashCommands(snapshot);
            }
            catch
            {
            }
        });

        RebuildSlashCommands();
    }

    private void RefreshProjectSkills(string? workingDirectory)
    {
        if (string.Equals(_lastProjectSkillDir, workingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastProjectSkillDir = workingDirectory;
        var version = ++_projectSkillsRequestVersion;

        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            if (_projectSkills.Count > 0)
            {
                _projectSkills = [];
                RebuildSlashCommands();
            }

            return;
        }

        if (_projectSkillsCache.TryGetValue(workingDirectory, out var cached))
        {
            if (!_projectSkills.SequenceEqual(cached.Skills))
            {
                _projectSkills = cached.Skills;
                RebuildSlashCommands();
            }

            if (DateTimeOffset.UtcNow - cached.LoadedAt < ProjectSkillsCacheTtl)
            {
                return;
            }
        }

        if (Avalonia.Application.Current is null)
        {
            var discovered = SkillDiscoveryService.DiscoverProjectSkills(workingDirectory);
            _projectSkillsCache[workingDirectory] = (DateTimeOffset.UtcNow, discovered);
            if (!_projectSkills.SequenceEqual(discovered))
            {
                _projectSkills = discovered;
                RebuildSlashCommands();
            }

            return;
        }

        if (!_projectSkillsCache.ContainsKey(workingDirectory) && _projectSkills.Count > 0)
        {
            _projectSkills = [];
            RebuildSlashCommands();
        }

        var dirSnapshot = workingDirectory;
        _ = Task.Run(() =>
        {
            var discovered = SkillDiscoveryService.DiscoverProjectSkills(dirSnapshot);
            DispatchToUi(() =>
            {
                _projectSkillsCache[dirSnapshot] = (DateTimeOffset.UtcNow, discovered);
                if (version != _projectSkillsRequestVersion ||
                    !string.Equals(_lastProjectSkillDir, dirSnapshot, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (!_projectSkills.SequenceEqual(discovered))
                {
                    _projectSkills = discovered;
                    RebuildSlashCommands();
                }
            });
        });
    }

    private void RebuildSlashCommands()
    {
        var merged = new Dictionary<string, SlashCommandInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in CreateDefaultSlashCommands())
        {
            UpsertSlashCommand(merged, cmd);
        }

        if (EnableChrome)
        {
            UpsertSlashCommand(merged, new SlashCommandInfo("claude-in-chrome", "Use Claude in Chrome browser tools", string.Empty, "claude"));
        }

        foreach (var cmd in _userSkills)
        {
            UpsertSlashCommand(merged, cmd);
        }

        foreach (var cmd in _projectSkills)
        {
            UpsertSlashCommand(merged, cmd);
        }

        foreach (var cmd in _liveSlashCommands)
        {
            UpsertSlashCommand(merged, cmd);
        }

        _allSlashCommands = merged.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        NotifyInputModeChanged();
        if (IsSlashPopupOpen)
        {
            UpdateSlashPopup(InputText);
        }
    }

    private static void UpsertSlashCommand(Dictionary<string, SlashCommandInfo> target, SlashCommandInfo incoming)
    {
        var cleanName = incoming.Name.Trim().TrimStart('/');
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return;
        }

        if (!target.TryGetValue(cleanName, out var existing))
        {
            target[cleanName] = new SlashCommandInfo(cleanName, incoming.Description, incoming.ArgumentHint, incoming.Source);
            return;
        }

        var desc = !string.IsNullOrWhiteSpace(incoming.Description) ? incoming.Description : existing.Description;
        var hint = !string.IsNullOrWhiteSpace(incoming.ArgumentHint) ? incoming.ArgumentHint : existing.ArgumentHint;
        var source = existing.Source is "app" or "skill"
            ? existing.Source
            : (incoming.Source is "app" or "skill"
                ? incoming.Source
                : (!string.IsNullOrWhiteSpace(incoming.Source) ? incoming.Source : existing.Source));
        target[cleanName] = new SlashCommandInfo(existing.Name, desc, hint, source);
    }

    private void UpdateSlashPopup(string text)
    {
        if (!text.StartsWith('/') || text.Contains(' ') || text.Contains('\n') || text.Contains('\r'))
        {
            IsSlashPopupOpen = false;
            return;
        }

        var query = text[1..];
        List<SlashCommandInfo> matches;
        if (string.IsNullOrEmpty(query))
        {
            matches = _allSlashCommands.Take(100).ToList();
        }
        else
        {
            matches = _allSlashCommands
                .Select(c =>
                {
                    if (c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    {
                        return (Cmd: c, Rank: 0);
                    }

                    if (c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        return (Cmd: c, Rank: 1);
                    }

                    if (c.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        return (Cmd: c, Rank: 2);
                    }

                    return (Cmd: c, Rank: -1);
                })
                .Where(x => x.Rank >= 0)
                .OrderBy(x => x.Rank)
                .ThenBy(x => x.Cmd.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Cmd)
                .Take(100)
                .ToList();
        }

        FilteredSlashCommands.Clear();
        foreach (var match in matches)
        {
            FilteredSlashCommands.Add(match);
        }

        SelectedSlashIndex = 0;
        IsSlashPopupOpen = FilteredSlashCommands.Count > 0;
    }

    private void UpdateMentionPopup(string text, int caretIndex)
    {
        var targetAgent = SelectedSubagent?.Parent ?? SelectedAgent;
        if (IsSlashPopupOpen || targetAgent is null)
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
            return;
        }

        if (!FileMentionService.TryFindActiveMention(text, caretIndex, out var span))
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
            return;
        }

        _activeMentionSpan = span;
        var dir = targetAgent.WorkingDirectory;
        var cacheValid = string.Equals(_cachedMentionDir, dir, StringComparison.OrdinalIgnoreCase) &&
                         (DateTimeOffset.UtcNow - _cachedMentionAt) < TimeSpan.FromSeconds(15);

        if (cacheValid)
        {
            PopulateFilteredMentions(_cachedMentionEntries, span.Query);
            return;
        }

        var version = ++_mentionLoadVersion;
        _ = Task.Run(() =>
        {
            var entries = FileMentionService.ListWorkspaceEntries(dir);
            DispatchToUi(() =>
            {
                if (version != _mentionLoadVersion)
                {
                    return;
                }

                _cachedMentionDir = dir;
                _cachedMentionAt = DateTimeOffset.UtcNow;
                _cachedMentionEntries = entries;

                var latestAgent = SelectedSubagent?.Parent ?? SelectedAgent;
                if (latestAgent is null ||
                    !string.Equals(latestAgent.WorkingDirectory, dir, StringComparison.OrdinalIgnoreCase) ||
                    IsSlashPopupOpen)
                {
                    return;
                }

                if (FileMentionService.TryFindActiveMention(InputText, _inputCaretIndex, out var latestSpan))
                {
                    _activeMentionSpan = latestSpan;
                    PopulateFilteredMentions(entries, latestSpan.Query);
                }
            });
        });
    }

    private void PopulateFilteredMentions(IReadOnlyList<FileMentionItem> entries, string query)
    {
        var matches = FileMentionService.FilterEntries(entries, query, 60);
        FilteredFileMentions.Clear();
        foreach (var match in matches)
        {
            FilteredFileMentions.Add(match);
        }

        SelectedMentionIndex = 0;
        IsMentionPopupOpen = FilteredFileMentions.Count > 0;
    }

    public bool SyncModelsCacheFromDiskAndCheckIfStale(string? claudePathOverride = null)
    {
        var diskCacheWrite = _store.GetModelsCacheLastWriteUtc();
        if (diskCacheWrite.HasValue &&
            (!_lastLoadedModelsCacheWriteUtc.HasValue || diskCacheWrite.Value > _lastLoadedModelsCacheWriteUtc.Value))
        {
            var diskModels = _store.LoadCachedModels();
            if (diskModels.Count > 0)
            {
                _availableModels = diskModels;
                _lastLoadedModelsCacheWriteUtc = diskCacheWrite;
                OnPropertyChanged(nameof(AvailableModels));
                RefreshAllAgentsStartupInfo();
            }
        }

        var claudePath = claudePathOverride ?? (_claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath));
        var claudeWrite = TryGetFileLastWriteUtc(claudePath);
        return _lastModelsRefreshClaudeWriteUtc is null ||
               (claudeWrite.HasValue && claudeWrite.Value > _lastModelsRefreshClaudeWriteUtc.Value);
    }

    public async Task RefreshAvailableModelsAsync(CancellationToken cancellationToken = default)
    {
        if (IsRefreshingModels)
        {
            return;
        }

        IsRefreshingModels = true;
        try
        {
            _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
            var claudeWriteUtc = TryGetFileLastWriteUtc(_claudePath);
            var models = await ClaudeModelDiscoveryService.FetchModelsAsync(
                _claudePath,
                _config.Environment,
                cancellationToken).ConfigureAwait(false);
            if (models.Count > 0)
            {
                DispatchToUi(() => MergeAvailableModels(models, fromAuthoritativeDiscovery: true, claudeWriteUtc: claudeWriteUtc));
            }
        }
        finally
        {
            DispatchToUi(() => IsRefreshingModels = false);
        }
    }

    private void MergeAvailableModels(List<ModelOptionInfo> models)
    {
        MergeAvailableModels(models, fromAuthoritativeDiscovery: false);
    }

    public void MergeAvailableModels(List<ModelOptionInfo> models, bool fromAuthoritativeDiscovery, DateTime? claudeWriteUtc = null)
    {
        if (models.Count == 0)
        {
            return;
        }

        if (!fromAuthoritativeDiscovery && _hasAuthoritativeLiveModels)
        {
            var existingResolved = new HashSet<string>(
                _availableModels.Select(m => m.ResolvedModel).Where(s => !string.IsNullOrWhiteSpace(s)),
                StringComparer.OrdinalIgnoreCase);
            var hasNewerModel = models.Any(m =>
                !string.IsNullOrWhiteSpace(m.ResolvedModel) && !existingResolved.Contains(m.ResolvedModel));
            if (!hasNewerModel)
            {
                return;
            }
        }

        _availableModels = models;
        if (fromAuthoritativeDiscovery)
        {
            _hasAuthoritativeLiveModels = true;
            _lastModelsRefreshClaudeWriteUtc = claudeWriteUtc ?? TryGetFileLastWriteUtc(_claudePath);
        }

        OnPropertyChanged(nameof(AvailableModels));
        RefreshAllAgentsStartupInfo();
        var snapshot = models.ToList();
        _ = Task.Run(() =>
        {
            try
            {
                _store.SaveCachedModels(snapshot);
                _lastLoadedModelsCacheWriteUtc = _store.GetModelsCacheLastWriteUtc();
            }
            catch
            {
            }
        });
    }

    private Task RestartAgentForUpdatedCliAsync(AgentViewModel agent)
    {
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        return agent.RestartProcessAsync(
            _claudePath,
            DisableHooks,
            _config.PermissionMode,
            _config.Environment,
            EnableChrome,
            _config.AutoRemoteControl);
    }

    private static DateTime? TryGetFileLastWriteUtc(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private void RefreshAllAgentsStartupInfo()
    {
        foreach (var agent in _allAgents)
        {
            agent.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        }
    }

    private static void DispatchToUi(Action action)
    {
        if (Avalonia.Application.Current is not null)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(action);
        }
        else
        {
            action();
        }
    }

    private static List<ModelOptionInfo> CreateDefaultModels()
    {
        List<string> levels = ["low", "medium", "high", "xhigh", "max"];
        return
        [
            new("default", "claude-opus-5-5", "Default (recommended)", "Opus 5.5 · For complex work and everyday tasks", SupportedEffortLevels: levels),
            new("opus", "claude-opus-5-6", "Opus 5.6", "For complex work and everyday tasks", SupportedEffortLevels: levels),
            new("claude-opus-5-5", "claude-opus-5-5", "Opus 5.5", "For complex work and everyday tasks", SupportedEffortLevels: levels),
            new("fable", "claude-fable-5-2", "Fable 5.2", "For your toughest challenges", SupportedEffortLevels: levels),
            new("sonnet", "claude-sonnet-5-6", "Sonnet 5.6", "Most efficient for simpler tasks", SupportedEffortLevels: levels),
            new("claude-sonnet-5-5", "claude-sonnet-5-5", "Sonnet 5.5", "Most efficient for simpler tasks", SupportedEffortLevels: levels),
            new("haiku", "claude-haiku-5-5", "Haiku 5.5", "Fastest for quick answers", SupportedEffortLevels: levels)
        ];
    }

    private void RebuildPaletteItems()
    {
        var all = new List<CommandPaletteItem>
        {
            new("New Agent", Keybinds.GetDisplayShortcut(AppAction.NewAgent), "create spawn start", OpenNewAgent),
            new("New Group", Keybinds.GetDisplayShortcut(AppAction.NewGroup), "group folder organize chats create", OpenNewGroupModal),
            new("Manage All Sessions", Keybinds.GetDisplayShortcut(AppAction.OpenSessionsManager), "sessions list archive delete rename browse", () => _ = OpenSessionsManagerAsync()),
            new("Search Chats & Text", Keybinds.GetDisplayShortcut(AppAction.OpenSearch), "search find grep messages history text notes", OpenSearchModal),
            new("Edit Agent Name & Description", Keybinds.GetDisplayShortcut(AppAction.EditAgentDetails), "rename description details", OpenEditAgent),
            new("Jump to Next Needs You", Keybinds.GetDisplayShortcut(AppAction.JumpNextNeedsYou), "next attention permission", JumpToNextNeedsYou),
            new("Previous Agent", Keybinds.GetDisplayShortcut(AppAction.PreviousAgent), "navigate up", () => SelectAdjacentAgent(-1)),
            new("Next Agent", Keybinds.GetDisplayShortcut(AppAction.NextAgent), "navigate down", () => SelectAdjacentAgent(1)),
            new("Open Agent in Terminal", Keybinds.GetDisplayShortcut(AppAction.OpenInTerminal), "escape hatch resume cli", () => _ = OpenInTerminalAsync()),
            new("Interrupt Running Agent", Keybinds.GetDisplayShortcut(AppAction.InterruptOrCancel), "stop cancel abort", () => _ = InterruptSelectedAsync()),
            new("Allow Permission (Once)", Keybinds.GetDisplayShortcut(AppAction.AllowPermission), "approve yes", () => _ = HandlePermissionShortcutAsync(true, false)),
            new("Always Allow Permission", Keybinds.GetDisplayShortcut(AppAction.AlwaysAllowPermission), "approve always session", () => _ = HandlePermissionShortcutAsync(true, true)),
            new("Deny Permission", Keybinds.GetDisplayShortcut(AppAction.DenyPermission), "reject no", () => _ = HandlePermissionShortcutAsync(false, false)),
            new("Focus Message Input", Keybinds.GetDisplayShortcut(AppAction.FocusInput), "input type message", () => FocusInputRequested?.Invoke()),
            new("Expand All Tool Groups", Keybinds.GetDisplayShortcut(AppAction.ExpandAllTools), "tools unfold open", () => SelectedAgent?.SetAllToolGroupsExpanded(true)),
            new("Collapse All Tool Groups", Keybinds.GetDisplayShortcut(AppAction.CollapseAllTools), "tools fold close", () => SelectedAgent?.SetAllToolGroupsExpanded(false)),
            new("Toggle Subagents Tree", Keybinds.GetDisplayShortcut(AppAction.ToggleSubagents), "subagent children expand collapse", ToggleSelectedSubagentsExpanded),
            new("Toggle Shells & Monitors", Keybinds.GetDisplayShortcut(AppAction.ToggleTasks), "background shell bash powershell monitor tasks", ToggleSelectedTasksDrawer),
            new("Settings & Environment Variables", Keybinds.GetDisplayShortcut(AppAction.OpenSettings), "settings env environment auto mode permission", OpenSettings),
            new("Cycle Permission Mode", Keybinds.GetDisplayShortcut(AppAction.CyclePermissionMode), "permission mode auto manual accept edits plan", () => _ = CycleSelectedPermissionModeAsync()),
            new("Switch Model", Keybinds.GetDisplayShortcut(AppAction.SwitchModel), "model opus sonnet haiku fable switch", () => OpenModelSwitcherRequested?.Invoke()),
            new("Switch Thinking Effort Level", string.Empty, "thinking effort low medium high xhigh max auto reasoning", () => OpenEffortSwitcherRequested?.Invoke()),
            new("Refresh Models from Claude CLI", string.Empty, "model refresh reload discover latest opus", () => _ = RefreshAvailableModelsAsync()),
            new("Toggle Remote Control", Keybinds.GetDisplayShortcut(AppAction.ToggleRemoteControl), "remote control mobile browser phone bridge", () => _ = ToggleSelectedRemoteControlAsync(announceUrl: true)),
            new("Toggle Session Notes", Keybinds.GetDisplayShortcut(AppAction.ToggleNotes), "notes memo scratchpad write", () =>
            {
                if (SelectedAgent is not null)
                {
                    SelectedAgent.ToggleNotes();
                    if (SelectedAgent.IsNotesOpen)
                    {
                        FocusNotesRequested?.Invoke();
                    }
                }
            }),
            new("Toggle Left Sidebar", Keybinds.GetDisplayShortcut(AppAction.ToggleSidebar), "sidebar panel hide show collapse expand left", ToggleSidebar),
            new("Keyboard Shortcuts", Keybinds.GetDisplayShortcut(AppAction.OpenShortcuts), "shortcuts keybindings keys hotkeys help reference", OpenShortcutsModal),
            new("Permissions Dashboard", Keybinds.GetDisplayShortcut(AppAction.OpenPermissions), "permissions allow deny conflict blocked rules settings", () => OpenPermissionsDashboard()),
            new("Inspect Agent Prompt & Memory", Keybinds.GetDisplayShortcut(AppAction.OpenPromptInspector), "prompt claude.md rules memory system instructions", () => OpenPromptInspector()),
            new("Open Artifacts in Browser \u2197", Keybinds.GetDisplayShortcut(AppAction.OpenArtifacts), "artifacts claude.ai browser", OpenArtifactsInBrowser),
            new("Inspect Raw JSON Responses", Keybinds.GetDisplayShortcut(AppAction.OpenRawJson), "raw json stream response payload debug inspector", () => OpenRawJsonInspector()),
            new("Toggle Built-in Terminal", Keybinds.GetDisplayShortcut(AppAction.ToggleTerminal), "terminal shell bash console drawer", ToggleSelectedTerminal),
            new("Compact Conversation Context", Keybinds.GetDisplayShortcut(AppAction.CompactConversation), "compact context tokens free", () => _ = CompactSelectedAsync()),
            new("Fork Selected Agent", Keybinds.GetDisplayShortcut(AppAction.ForkAgent), "fork branch duplicate split", () => { if (SelectedAgent is not null) _ = ForkAgentAsync(SelectedAgent); }),
            new("Open Side Chat (/btw)", Keybinds.GetDisplayShortcut(AppAction.OpenSideChat), "side chat btw aside quick question window", () => OpenSideChat()),
            new("Voice Dictation (Microphone)", Keybinds.GetDisplayShortcut(AppAction.VoiceDictation), "voice mic microphone dictate speak talk audio", () => _ = ToggleVoiceDictationAsync()),
            new("Remove Selected Agent", Keybinds.GetDisplayShortcut(AppAction.RemoveAgent), "delete close remove", () => _ = DeleteSelectedAgentAsync()),
            new("Background Host Status", string.Empty, "host daemon socket pid live sessions background", () => _ = OpenHostModalAsync()),
            new("Stop Background Host & Quit", Keybinds.GetDisplayShortcut(AppAction.ShutdownHostAndQuit), "stop kill shutdown host daemon quit exit all", () => _ = ShutdownHostAndQuitAsync())
        };

        foreach (var agent in GetFlatAgents())
        {
            var captured = agent;
            all.Add(new CommandPaletteItem(
                $"Switch to {captured.Name}",
                captured.StatusSymbol,
                $"{captured.Name} {captured.FolderShortName} {captured.WorkingDirectory}",
                () =>
                {
                    IsSessionsManagerOpen = false;
                    SelectedAgent = captured;
                }));
        }

        var q = PaletteQuery.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? all
            : all.Where(i =>
                i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        FilteredPaletteItems.Clear();
        foreach (var item in filtered)
        {
            FilteredPaletteItems.Add(item);
        }

        SelectedPaletteIndex = 0;
    }

    private static void SyncCollection(ObservableCollection<AgentViewModel> target, List<AgentViewModel> desired)
    {
        if (target.Count == desired.Count && target.SequenceEqual(desired))
        {
            return;
        }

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
            var currentIndex = target.IndexOf(item);
            if (currentIndex < 0)
            {
                target.Insert(i, item);
            }
            else if (currentIndex != i)
            {
                target.Move(currentIndex, i);
            }
        }
    }

    private string FormatHint(AppAction action, string label)
    {
        var shortcut = Keybinds.GetDisplayShortcut(action).ToLowerInvariant();
        return string.IsNullOrEmpty(shortcut) ? label : $"{shortcut}   {label}";
    }

    private static bool TryParseRemoteControlSlashCommand(string text, AgentViewModel agent, out bool enabled)
    {
        enabled = true;
        string? arg;
        if (string.Equals(text, "/remote-control", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("/remote-control ", StringComparison.OrdinalIgnoreCase))
        {
            arg = text.Length > 15 ? text[15..].Trim() : string.Empty;
        }
        else if (string.Equals(text, "/rc", StringComparison.OrdinalIgnoreCase) ||
                 text.StartsWith("/rc ", StringComparison.OrdinalIgnoreCase))
        {
            arg = text.Length > 3 ? text[3..].Trim() : string.Empty;
        }
        else
        {
            return false;
        }

        if (string.Equals(arg, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "stop", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "disable", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "disconnect", StringComparison.OrdinalIgnoreCase))
        {
            enabled = false;
            return true;
        }

        if (string.Equals(arg, "on", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "start", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "enable", StringComparison.OrdinalIgnoreCase))
        {
            enabled = true;
            return true;
        }

        enabled = !agent.IsRemoteControlActive || !string.IsNullOrWhiteSpace(agent.RemoteControlUrl);
        return true;
    }

    public static bool TryParseBtwSlashCommand(string text, out string question)
    {
        question = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (string.Equals(trimmed, "/btw", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.StartsWith("/btw ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("/btw\t", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("/btw\n", StringComparison.OrdinalIgnoreCase))
        {
            question = trimmed[4..].Trim();
            return true;
        }

        return false;
    }

    private static List<SlashCommandInfo> CreateDefaultSlashCommands() =>
    [
        new("btw", "Ask a quick side question without affecting this chat", "<question>", "app"),
        new("clear", "Start a new session with empty context", "[name]", "app"),
        new("compact", "Summarize conversation to free context", "[instructions]", "claude"),
        new("context", "Show current context usage", string.Empty, "claude"),
        new("cost", "Show session cost and usage", string.Empty, "claude"),
        new("effort", "Set model effort level", "<low|medium|high|max>", "claude"),
        new("fork", "Fork conversation into a new agent", "[name]", "app"),
        new("init", "Initialize CLAUDE.md for this codebase", string.Empty, "claude"),
        new("model", "Switch Claude model", "<model>", "claude"),
        new("remote-control", "Connect or disconnect Claude Remote Control", "[on|off]", "app"),
        new("rename", "Rename current session", "[name]", "claude"),
        new("review", "Review current diff or PR", string.Empty, "claude"),
        new("simplify", "Review changed code for simplification", string.Empty, "claude")
    ];
}
