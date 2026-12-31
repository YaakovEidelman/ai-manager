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
    private readonly INotificationService _notificationService;
    private Func<IntPtr>? _windowHandleProvider;
    private Func<bool>? _isWindowActiveProvider;
    private readonly Dictionary<string, SideChatViewModel> _sideChatsByAgentId = new(StringComparer.Ordinal);
    private string? _detectedClaudeVoiceMode;

    internal bool IsBatchSelecting => _isBatchSelecting;
    public bool IsWindowActive { get; set; } = true;

    public MainViewModel() : this(new AgentStore(), new ClaudeSessionCatalog())
    {
    }

    public MainViewModel(
        AgentStore store,
        ClaudeSessionCatalog? catalog = null,
        string? userProfileOverride = null,
        IMicrophoneRecorder? microphoneRecorder = null,
        IVoiceTranscriptionService? voiceTranscriber = null,
        Func<IMicrophoneRecorder>? sideChatMicFactory = null,
        INotificationService? notificationService = null)
    {
        _store = store;
        _userProfileOverride = userProfileOverride;
        _catalog = catalog ?? new ClaudeSessionCatalog();
        _config = _store.LoadConfig();
        _mainMicRecorder = microphoneRecorder ?? new PlatformMicrophoneRecorder();
        _sideChatMicFactory = sideChatMicFactory ?? (() => new PlatformMicrophoneRecorder());
        _voiceTranscriber = voiceTranscriber ?? new WhisperVoiceService();
        _notificationService = notificationService ?? new DesktopNotificationService(() => _windowHandleProvider?.Invoke() ?? IntPtr.Zero);
        Voice = new VoiceDictationController(_mainMicRecorder, _voiceTranscriber);
        var isHeadless = Avalonia.Application.Current is null;
        if (isHeadless)
        {
            _detectedClaudeVoiceMode = ClaudeSettingsReader.Read(null, _userProfileOverride is not null ? Path.Combine(_userProfileOverride, ".claude") : null).VoiceMode;
        }
        _isSidebarOpen = _config.IsSidebarOpen ?? true;
        DetectedDesktopScale = OperatingSystem.IsLinux() ? DisplayScaleService.DetectLinuxDesktopScale() : 1.0;
        _configuredUiScale = _config.UiScale is > 0 ? DisplayScaleService.ClampScale(_config.UiScale.Value) : null;
        Keybinds = new KeybindRegistry(_config.Keybindings);
        SessionsManager = new SessionsManagerViewModel(
            _catalog,
            StopAndRemoveAgentBySessionIdAsync,
            ApplySessionMetadataToActiveAgent,
            OpenSessionFromManagerAsync);
        GitDiff = new GitDiffViewModel(copyToClipboard: text => CopyToClipboardRequested?.Invoke(text));
        GitDiff.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(GitDiffViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(HasAnyOverlayModalOpen));
            }
        };
        RawJsonInspector = new RawJsonInspectorViewModel();
        RawJsonInspector.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(RawJsonInspectorViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsRawJsonModalOpen));
                OnPropertyChanged(nameof(HasAnyOverlayModalOpen));
            }
        };
        PromptInspector = new PromptInspectorViewModel(
            getGlobalEnvironment: () => _config.Environment,
            getFallbackAgent: () => SelectedSubagent?.Parent ?? SelectedAgent);
        PromptInspector.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PromptInspectorViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsPromptModalOpen));
                OnPropertyChanged(nameof(HasAnyOverlayModalOpen));
            }
        };
        PermissionsDashboard = new PermissionsDashboardViewModel(
            userProfileOverride: _userProfileOverride,
            getFallbackAgent: () => SelectedSubagent?.Parent ?? SelectedAgent,
            restartAgentAsync: RestartAgentWithCurrentSettingsAsync);
        PermissionsDashboard.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(PermissionsDashboardViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsPermissionsModalOpen));
                OnPropertyChanged(nameof(HasAnyOverlayModalOpen));
            }
        };
        ChatSearch = new ChatSearchViewModel(
            _catalog,
            getOpenAgents: () => _allAgents,
            getSelectedAgent: () => SelectedAgent,
            getOpenSessionIds: GetOpenSessionIds,
            onJump: HandleSearchJump);
        ChatSearch.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ChatSearchViewModel.IsOpen))
            {
                OnPropertyChanged(nameof(IsSearchModalOpen));
                OnPropertyChanged(nameof(HasAnyOverlayModalOpen));
            }
        };
        var cachedModels = _store.LoadCachedModels();
        _lastLoadedModelsCacheWriteUtc = _store.GetModelsCacheLastWriteUtc();
        _availableModels = cachedModels.Count > 0 ? cachedModels : CreateDefaultModels();
        _liveSlashCommands = _store.LoadCachedSlashCommands();
        _newAgentFolder = !string.IsNullOrWhiteSpace(_config.LastFolder)
            ? _config.LastFolder
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (isHeadless)
        {
            _claudePath = ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
            _userSkills = SkillDiscoveryService.DiscoverUserSkills();
        }

        LoadPersistedAgents();
        if (isHeadless)
        {
            RefreshAllAgentsStartupInfo();
            RefreshProjectSkills(SelectedAgent?.WorkingDirectory);
        }

        RebuildSlashCommands();
    }

    public async Task InitializeBackgroundStartupAsync()
    {
        if (SelectedAgent is { HasLoadedTranscript: false } selected)
        {
            await selected.EnsureTranscriptLoadedAsync();
        }

        var profileOverride = _userProfileOverride;
        var configuredClaudePath = _config.ClaudePath;
        var uniqueDirs = _allAgents
            .Select(a => a.WorkingDirectory)
            .Where(d => !string.IsNullOrWhiteSpace(d))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var scanResult = await Task.Run(() =>
        {
            var claudePath = ClaudeLocator.FindClaudeExecutable(configuredClaudePath);
            var claudeRootOverride = profileOverride is not null ? Path.Combine(profileOverride, ".claude") : null;
            var voiceMode = ClaudeSettingsReader.Read(null, claudeRootOverride).VoiceMode;
            var userSkills = SkillDiscoveryService.DiscoverUserSkills();
            var settingsByDir = new Dictionary<string, ClaudeUserSettings>(StringComparer.OrdinalIgnoreCase);
            foreach (var dir in uniqueDirs)
            {
                settingsByDir[dir] = ClaudeSettingsReader.Read(dir, claudeRootOverride);
            }

            return (claudePath, voiceMode, userSkills, settingsByDir);
        }).ConfigureAwait(false);

        DispatchToUi(() =>
        {
            _claudePath = scanResult.claudePath;
            _detectedClaudeVoiceMode = scanResult.voiceMode;
            _userSkills = scanResult.userSkills;
            RefreshAllAgentsStartupInfo(scanResult.settingsByDir);
            RefreshProjectSkills(SelectedAgent?.WorkingDirectory);
            RebuildSlashCommands();
        });

        await Task.Delay(500).ConfigureAwait(false);

        while (true)
        {
            AgentViewModel? next = null;
            await DispatchToUiAsync(() =>
            {
                if (SelectedAgent is { HasLoadedTranscript: false } currentSelected)
                {
                    next = currentSelected;
                }
                else
                {
                    next = _allAgents.FirstOrDefault(a => !a.HasLoadedTranscript);
                }
            }).ConfigureAwait(false);

            if (next is null)
            {
                break;
            }

            await next.EnsureTranscriptLoadedAsync().ConfigureAwait(false);
            await Task.Delay(25).ConfigureAwait(false);
        }
    }

    public KeybindRegistry Keybinds { get; private set; }
    public SessionsManagerViewModel SessionsManager { get; }
    public GitDiffViewModel GitDiff { get; }
    public RawJsonInspectorViewModel RawJsonInspector { get; }
    public PromptInspectorViewModel PromptInspector { get; }
    public PermissionsDashboardViewModel PermissionsDashboard { get; }
    public ChatSearchViewModel ChatSearch { get; }
    public VoiceDictationController Voice { get; }
    public event Action<string>? CopyToClipboardRequested;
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
        OnPropertyChanged(nameof(ActiveRightSidebarSubagents));
        OnPropertyChanged(nameof(CompletedRightSidebarSubagents));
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
        OnPropertyChanged(nameof(ActiveRightSidebarSubagents));
        OnPropertyChanged(nameof(CompletedRightSidebarSubagents));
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
        OnPropertyChanged(nameof(ActiveRightSidebarSubagents));
        OnPropertyChanged(nameof(CompletedRightSidebarSubagents));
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
    public ObservableCollection<SubagentViewModel>? ActiveRightSidebarSubagents =>
        IsRightSidebarShowingSubagents ? SelectedAgent?.ActiveFlatSubagents : null;
    public ObservableCollection<SubagentViewModel>? CompletedRightSidebarSubagents =>
        IsRightSidebarShowingSubagents ? SelectedAgent?.CompletedFlatSubagents : null;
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
    [NotifyPropertyChangedFor(nameof(IsSettingsNotifyOnDoneOff))]
    private bool _settingsNotifyOnAgentDone = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsNotifyOnNeedsYouOff))]
    private bool _settingsNotifyOnAgentNeedsYou = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsNotifySoundOff))]
    private bool _settingsNotifySoundEnabled = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsSettingsNotifyOnlyUnfocusedOff))]
    private bool _settingsNotifyOnlyWhenUnfocused = true;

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

    public bool IsPromptModalOpen
    {
        get => PromptInspector.IsOpen;
        private set
        {
            if (!value)
            {
                PromptInspector.Close();
            }
        }
    }
    public AgentViewModel? PromptModalAgent => PromptInspector.TargetAgent;
    public PromptSourceItem? SelectedPromptSource => PromptInspector.SelectedSource;
    public string PromptModalSummary => PromptInspector.Summary;
    public ObservableCollection<PromptSourceItem> PromptSources => PromptInspector.Sources;
    public string PromptModalTitle => PromptInspector.Title;

    public const string DefaultClaudeArtifactsUrl = "https://claude.ai/artifacts";
    public Func<string, bool> ExternalUrlLauncher { get; set; } = url => LinkLauncher.Open(url);

    public bool IsRawJsonModalOpen
    {
        get => RawJsonInspector.IsOpen;
        private set
        {
            if (!value)
            {
                RawJsonInspector.Close();
            }
        }
    }
    public string RawJsonModalTitle => RawJsonInspector.Title;
    public string RawJsonModalSummary => RawJsonInspector.Summary;
    public string RawJsonSearchText
    {
        get => RawJsonInspector.SearchText;
        set => RawJsonInspector.SearchText = value;
    }
    public string RawJsonCategoryFilter
    {
        get => RawJsonInspector.CategoryFilter;
        set => RawJsonInspector.CategoryFilter = value;
    }
    public RawJsonEntry? SelectedRawJsonEntry => RawJsonInspector.SelectedEntry;
    public bool IsRawJsonPretty => RawJsonInspector.IsPretty;
    public string SelectedRawJsonDisplayText => RawJsonInspector.SelectedDisplayText;
    public bool IsSelectedRawJsonLoading => RawJsonInspector.IsSelectedLoading;
    public bool IsSelectedRawJsonTruncated => RawJsonInspector.IsSelectedTruncated;
    public bool ShowFullRawJson => RawJsonInspector.ShowFullPayload;
    public string SelectedRawJsonTruncatedHint => RawJsonInspector.SelectedTruncatedHint;
    public ObservableCollection<RawJsonEntry> FilteredRawJsonEntries => RawJsonInspector.FilteredEntries;
    public bool HasSelectedRawJson => RawJsonInspector.HasSelectedEntry;
    public string SelectedRawJsonCopyText => RawJsonInspector.SelectedCopyText;
    public string RawJsonFormatToggleLabel => RawJsonInspector.FormatToggleLabel;
    public bool IsRawJsonFilterAll => RawJsonInspector.IsFilterAll;
    public bool IsRawJsonFilterAssistant => RawJsonInspector.IsFilterAssistant;
    public bool IsRawJsonFilterResult => RawJsonInspector.IsFilterResult;
    public bool IsRawJsonFilterSystem => RawJsonInspector.IsFilterSystem;
    public bool IsRawJsonFilterUser => RawJsonInspector.IsFilterUser;
    public bool IsRawJsonFilterControl => RawJsonInspector.IsFilterControl;
    public IRelayCommand ToggleRawJsonFormatCommand => RawJsonInspector.ToggleFormatCommand;
    public IRelayCommand<string> SetRawJsonCategoryFilterCommand => RawJsonInspector.SetCategoryFilterCommand;
    public IRelayCommand ShowFullRawJsonPayloadCommand => RawJsonInspector.ShowFullCommand;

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

    public bool IsPermissionsModalOpen
    {
        get => PermissionsDashboard.IsOpen;
        private set
        {
            if (!value)
            {
                PermissionsDashboard.Close();
            }
        }
    }
    public string PermissionsModalTitle => PermissionsDashboard.Title;
    public string PermissionsModalSummary => PermissionsDashboard.Summary;
    public PermissionScopeTarget PermissionsTargetScope
    {
        get => PermissionsDashboard.TargetScope;
        set => PermissionsDashboard.TargetScope = value;
    }
    public string PermissionsCustomRuleText
    {
        get => PermissionsDashboard.CustomRuleText;
        set => PermissionsDashboard.CustomRuleText = value;
    }
    public string PermissionsStatusMessage => PermissionsDashboard.StatusMessage;
    public bool PermissionsNeedsRestartHint => PermissionsDashboard.NeedsRestartHint;
    public ObservableCollection<PermissionConflictItem> PermissionConflicts => PermissionsDashboard.Conflicts;
    public ObservableCollection<BlockedPermissionItemViewModel> DashboardBlockedPermissions => PermissionsDashboard.BlockedItems;
    public ObservableCollection<PermissionRuleEntry> ActivePermissionRules => PermissionsDashboard.ActiveRules;
    public bool HasPermissionsStatusMessage => PermissionsDashboard.HasStatusMessage;
    public bool IsPermScopeProjectLocal => PermissionsDashboard.IsScopeProjectLocal;
    public bool IsPermScopeProjectShared => PermissionsDashboard.IsScopeProjectShared;
    public bool IsPermScopeGlobal => PermissionsDashboard.IsScopeGlobal;
    public bool HasPermissionConflicts => PermissionsDashboard.HasConflicts;
    public bool HasDashboardBlockedPermissions => PermissionsDashboard.HasBlockedItems;
    public bool HasActivePermissionRules => PermissionsDashboard.HasActiveRules;
    public bool CanUseProjectPermissionScope => PermissionsDashboard.CanUseProjectScope;
    public string PermissionsTargetFilePath => PermissionsDashboard.TargetFilePath;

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

    public bool IsSearchModalOpen
    {
        get => ChatSearch.IsOpen;
        private set
        {
            if (!value)
            {
                ChatSearch.Close();
            }
        }
    }
    public string SearchQuery
    {
        get => ChatSearch.Query;
        set => ChatSearch.Query = value;
    }
    public string SearchScope
    {
        get => ChatSearch.Scope;
        set => ChatSearch.Scope = value;
    }
    public bool IsSearchingHistory => ChatSearch.IsSearchingHistory;
    public string SearchStatusSummary => ChatSearch.StatusSummary;
    public ChatSearchResultItem? SelectedSearchResult => ChatSearch.SelectedResult;
    public ObservableCollection<ChatSearchResultItem> SearchResults => ChatSearch.Results;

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
        IsHostModalOpen || GitDiff.IsOpen;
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
    public bool IsSettingsNotifyOnDoneOff => !SettingsNotifyOnAgentDone;
    public bool IsSettingsNotifyOnNeedsYouOff => !SettingsNotifyOnAgentNeedsYou;
    public bool IsSettingsNotifySoundOff => !SettingsNotifySoundEnabled;
    public bool IsSettingsNotifyOnlyUnfocusedOff => !SettingsNotifyOnlyWhenUnfocused;
    public NotificationPreferences CurrentNotificationPreferences => new(
        _config.NotifyOnAgentDone ?? true,
        _config.NotifyOnAgentNeedsYou ?? true,
        _config.NotifySoundEnabled ?? true,
        _config.NotifyOnlyWhenUnfocused ?? true);

    public void SetWindowHandleProvider(Func<IntPtr>? provider)
    {
        _windowHandleProvider = provider;
    }

    public void SetWindowActiveProvider(Func<bool>? provider)
    {
        _isWindowActiveProvider = provider;
    }

    private void RegisterAgent(AgentViewModel agent)
    {
        agent.NotificationRequested += OnAgentNotificationRequested;
        _allAgents.Add(agent);
    }

    private void UnregisterAgent(AgentViewModel agent)
    {
        agent.NotificationRequested -= OnAgentNotificationRequested;
        _allAgents.Remove(agent);
    }

    private void OnAgentNotificationRequested(AgentViewModel agent, AgentNotificationKind kind, string? detail)
    {
        var isWindowActive = _isWindowActiveProvider?.Invoke() ?? IsWindowActive;
        _notificationService.NotifyAgent(
            agent.Id,
            agent.Name,
            kind,
            detail,
            isWindowActive,
            ReferenceEquals(SelectedAgent, agent),
            CurrentNotificationPreferences);
    }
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
        if (IsSlashPopupOpen || IsPromptHistoryBrowsing)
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
        if (IsSlashPopupOpen || IsPromptHistoryBrowsing)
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
            if (!newValue.HasLoadedTranscript)
            {
                _ = newValue.EnsureTranscriptLoadedAsync();
            }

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
        OnPropertyChanged(nameof(ActiveRightSidebarSubagents));
        OnPropertyChanged(nameof(CompletedRightSidebarSubagents));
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

    private readonly object _configSaveLock = new();
    private CancellationTokenSource? _configSaveDebounceCts;

    private void PersistSelectedChatToConfig(bool immediate = false)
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

        if (immediate || Avalonia.Application.Current is null)
        {
            CancelDebouncedConfigSave();
            lock (_configSaveLock)
            {
                _store.SaveConfig(_config);
            }

            return;
        }

        var cts = new CancellationTokenSource();
        var prev = Interlocked.Exchange(ref _configSaveDebounceCts, cts);
        if (prev is not null)
        {
            try
            {
                prev.Cancel();
            }
            catch
            {
            }

            prev.Dispose();
        }

        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(300, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                lock (_configSaveLock)
                {
                    _store.SaveConfig(_config);
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void CancelDebouncedConfigSave()
    {
        var prev = Interlocked.Exchange(ref _configSaveDebounceCts, null);
        if (prev is not null)
        {
            try
            {
                prev.Cancel();
            }
            catch
            {
            }

            prev.Dispose();
        }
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

}
