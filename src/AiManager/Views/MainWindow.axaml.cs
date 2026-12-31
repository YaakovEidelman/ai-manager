using System.ComponentModel;
using AiManager.Controls;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AiManager.Views;

public sealed partial class MainWindow : Window
{
    private MainViewModel? _subscribedViewModel;
    private AgentViewModel? _subscribedTerminalAgent;
    private DispatcherTimer? _shellsRefreshTimer;
    private DispatcherTimer? _cacheClockTimer;
    private DispatcherTimer? _coldSwitchTimer;
    private ConversationViewSlot? _smoothScrollTargetSlot;
    private bool _smoothScrollActive;
    private bool _smoothScrollFramePending;
    private TimeSpan? _lastSmoothScrollFrame;
    private double? _pendingSmoothScrollOffsetY;
    private int _smoothScrollIdleFrames;
    private CancellationTokenSource? _copySessionIdCts;
    private ConversationViewSlot? _keyboardScrollTargetSlot;
    private bool _keyboardScrollActive;
    private bool _keyboardScrollFramePending;
    private TimeSpan? _lastKeyboardScrollFrame;
    private double _keyboardScrollTargetY;
    private int _keyboardScrollDirection;
    private const double SidebarSlideDurationSeconds = 0.20;
    private double _sidebarVisualProgress = 1.0;
    private double _sidebarAnimStartProgress = 1.0;
    private double _sidebarAnimTargetProgress = 1.0;
    private double _sidebarAnimDuration;
    private double _sidebarAnimElapsed;
    private bool _sidebarAnimActive;
    private bool _sidebarFramePending;
    private TimeSpan? _lastSidebarFrameTimestamp;
    private double _rightPanelVisualProgress;
    private double _rightPanelAnimStartProgress;
    private double _rightPanelAnimTargetProgress;
    private double _rightPanelAnimDuration;
    private double _rightPanelAnimElapsed;
    private bool _rightPanelAnimActive;
    private bool _rightPanelFramePending;
    private TimeSpan? _lastRightPanelFrameTimestamp;
    private Action? _pendingColdSwitchAction;
    private bool _scrollQueued;
    private bool _forceScroll;
    private bool _isJumpingToDot;
    private int _jumpVersion;
    private bool _initialScrollDone;
    private bool _isSwitchingSlot;
    private int _programmaticScrollDepth;
    private bool _activeDotUpdateQueued;
    private double _savedTerminalWidth = 480;
    private double _activeLayoutScale = 1.0;
    private AgentViewModel? _dragCandidateAgent;
    private Border? _dragCandidateRow;
    private Point _dragStartPoint;
    private bool _isDraggingAgent;
    private AgentGroupViewModel? _hoveredDropGroup;
    private bool _hoveredUngrouped;
    private const int MaxCachedAgentSlots = 24;
    private const int MaxCachedSubagentSlots = 10;
    private const long RapidSwitchThresholdMs = 150;
    private readonly Dictionary<AgentViewModel, ConversationViewSlot> _agentSlots = [];
    private readonly Dictionary<SubagentViewModel, ConversationViewSlot> _subagentSlots = [];
    private ConversationViewSlot? _activeAgentSlot;
    private ConversationViewSlot? _activeSubagentSlot;
    private long _slotTickCounter;
    private long _lastSwitchTickMs;
    private int _agentSwitchVersion;
    private int _subagentSwitchVersion;
    private MenuFlyout? _activeModelFlyout;
    private SideChatViewModel? _subscribedSideChat;
    private bool _mainVoiceHoldKeyDown;
    private SideChatViewModel? _voiceHoldSideChat;
    private LiveDictationAnchor? _mainVoiceAnchor;
    private LiveDictationAnchor? _sideChatVoiceAnchor;
    private AiManager.Views.Modals.SettingsModalView? _settingsModal;
    private AiManager.Views.Modals.ShellsModalView? _shellsModal;
    private AiManager.Views.Modals.PromptInspectorModalView? _promptInspectorModal;
    private AiManager.Views.Modals.RawJsonModalView? _rawJsonModal;
    private AiManager.Views.Modals.PermissionsModalView? _permissionsModal;
    private AiManager.Views.Modals.SearchModalView? _searchModal;
    private AiManager.Views.Modals.HostModalView? _hostModal;
    private AiManager.Views.Modals.ConfirmModalsView? _confirmModals;
    private AiManager.Views.Modals.GitDiffModalView? _gitDiffModal;
    private AiManager.Views.Modals.SessionsManagerModalView? _sessionsManagerModal;
    private AiManager.Views.Modals.NewAgentModalView? _newAgentModal;
    private AiManager.Views.Modals.EditAgentModalView? _editAgentModal;
    private AiManager.Views.Modals.CommandPaletteModalView? _commandPaletteModal;

    private AiManager.Views.Modals.SettingsModalView EnsureSettingsModal()
    {
        if (_settingsModal is null)
        {
            _settingsModal = new AiManager.Views.Modals.SettingsModalView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_settingsModal);
        }

        return _settingsModal;
    }

    private AiManager.Views.Modals.ShellsModalView EnsureShellsModal()
    {
        if (_shellsModal is null)
        {
            _shellsModal = new AiManager.Views.Modals.ShellsModalView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_shellsModal);
        }

        return _shellsModal;
    }

    private AiManager.Views.Modals.PromptInspectorModalView EnsurePromptInspectorModal()
    {
        if (_promptInspectorModal is null)
        {
            _promptInspectorModal = new AiManager.Views.Modals.PromptInspectorModalView { DataContext = ViewModel?.PromptInspector };
            ModalOverlayHost.Children.Add(_promptInspectorModal);
        }

        return _promptInspectorModal;
    }

    private AiManager.Views.Modals.RawJsonModalView EnsureRawJsonModal()
    {
        if (_rawJsonModal is null)
        {
            _rawJsonModal = new AiManager.Views.Modals.RawJsonModalView { DataContext = ViewModel?.RawJsonInspector };
            ModalOverlayHost.Children.Add(_rawJsonModal);
        }

        return _rawJsonModal;
    }

    private AiManager.Views.Modals.PermissionsModalView EnsurePermissionsModal()
    {
        if (_permissionsModal is null)
        {
            _permissionsModal = new AiManager.Views.Modals.PermissionsModalView { DataContext = ViewModel?.PermissionsDashboard };
            ModalOverlayHost.Children.Add(_permissionsModal);
        }

        return _permissionsModal;
    }

    private AiManager.Views.Modals.SearchModalView EnsureSearchModal()
    {
        if (_searchModal is null)
        {
            _searchModal = new AiManager.Views.Modals.SearchModalView { DataContext = ViewModel?.ChatSearch };
            ModalOverlayHost.Children.Add(_searchModal);
        }

        return _searchModal;
    }

    private AiManager.Views.Modals.HostModalView EnsureHostModal()
    {
        if (_hostModal is null)
        {
            _hostModal = new AiManager.Views.Modals.HostModalView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_hostModal);
        }

        return _hostModal;
    }

    private AiManager.Views.Modals.ConfirmModalsView EnsureConfirmModals()
    {
        if (_confirmModals is null)
        {
            _confirmModals = new AiManager.Views.Modals.ConfirmModalsView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_confirmModals);
        }

        return _confirmModals;
    }

    private AiManager.Views.Modals.GitDiffModalView EnsureGitDiffModal()
    {
        if (_gitDiffModal is null)
        {
            _gitDiffModal = new AiManager.Views.Modals.GitDiffModalView { DataContext = ViewModel?.GitDiff };
            ModalOverlayHost.Children.Add(_gitDiffModal);
        }

        return _gitDiffModal;
    }

    private AiManager.Views.Modals.SessionsManagerModalView EnsureSessionsManagerModal()
    {
        if (_sessionsManagerModal is null)
        {
            _sessionsManagerModal = new AiManager.Views.Modals.SessionsManagerModalView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_sessionsManagerModal);
        }

        return _sessionsManagerModal;
    }

    private AiManager.Views.Modals.NewAgentModalView EnsureNewAgentModal()
    {
        if (_newAgentModal is null)
        {
            _newAgentModal = new AiManager.Views.Modals.NewAgentModalView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_newAgentModal);
        }

        return _newAgentModal;
    }

    private AiManager.Views.Modals.EditAgentModalView EnsureEditAgentModal()
    {
        if (_editAgentModal is null)
        {
            _editAgentModal = new AiManager.Views.Modals.EditAgentModalView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_editAgentModal);
        }

        return _editAgentModal;
    }

    private AiManager.Views.Modals.CommandPaletteModalView EnsureCommandPaletteModal()
    {
        if (_commandPaletteModal is null)
        {
            _commandPaletteModal = new AiManager.Views.Modals.CommandPaletteModalView { DataContext = ViewModel };
            ModalOverlayHost.Children.Add(_commandPaletteModal);
        }

        return _commandPaletteModal;
    }

    private void SyncMaterializedModalContexts(MainViewModel? vm)
    {
        if (_settingsModal is not null) _settingsModal.DataContext = vm;
        if (_shellsModal is not null) _shellsModal.DataContext = vm;
        if (_promptInspectorModal is not null) _promptInspectorModal.DataContext = vm?.PromptInspector;
        if (_rawJsonModal is not null) _rawJsonModal.DataContext = vm?.RawJsonInspector;
        if (_permissionsModal is not null) _permissionsModal.DataContext = vm?.PermissionsDashboard;
        if (_searchModal is not null) _searchModal.DataContext = vm?.ChatSearch;
        if (_hostModal is not null) _hostModal.DataContext = vm;
        if (_confirmModals is not null) _confirmModals.DataContext = vm;
        if (_gitDiffModal is not null) _gitDiffModal.DataContext = vm?.GitDiff;
        if (_sessionsManagerModal is not null) _sessionsManagerModal.DataContext = vm;
        if (_newAgentModal is not null) _newAgentModal.DataContext = vm;
        if (_editAgentModal is not null) _editAgentModal.DataContext = vm;
        if (_commandPaletteModal is not null) _commandPaletteModal.DataContext = vm;
    }

    private void OnGitDiffPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(GitDiffViewModel.IsOpen) && ViewModel?.GitDiff.IsOpen == true)
        {
            EnsureGitDiffModal();
        }
    }

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel);
        PointerCaptureLost += OnWindowPointerCaptureLost;
        Activated += (_, _) =>
        {
            if (ViewModel is not null)
            {
                ViewModel.IsWindowActive = true;
            }
        };
        Deactivated += (_, _) =>
        {
            if (ViewModel is not null)
            {
                ViewModel.IsWindowActive = false;
            }

            CancelSidebarAgentDrag();
            FinishMainVoiceHoldIfActive();
        };
        MessageInput.PropertyChanged += MessageInput_PropertyChanged;
        MessageInput.AddHandler(PointerPressedEvent, (_, _) => ViewModel?.ExitPromptHistoryBrowsing(), RoutingStrategies.Tunnel);
        SideTerminalControl.EnvProvider = () => ViewModel?.GetMergedEnvironmentFor(ViewModel.SelectedAgent);
        DataContextChanged += OnDataContextChanged;
        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
        ScalingChanged += (_, _) => ApplyUiScale();
        StartCacheClockTimer();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void UnsubscribeViewModel()
    {
        if (_subscribedViewModel is null)
        {
            return;
        }

        _subscribedViewModel.FocusPermissionRequested -= OnFocusPermissionRequested;
        _subscribedViewModel.FocusInputRequested -= OnFocusInputRequested;
        _subscribedViewModel.ScrollToBottomRequested -= OnScrollToBottomRequested;
        _subscribedViewModel.ScrollToConversationItemRequested -= OnScrollToConversationItemRequested;
        _subscribedViewModel.OpenModelSwitcherRequested -= OnOpenModelSwitcherRequested;
        _subscribedViewModel.OpenEffortSwitcherRequested -= OnOpenEffortSwitcherRequested;
        _subscribedViewModel.FocusGroupModalRequested -= OnFocusGroupModalRequested;
        _subscribedViewModel.FocusNotesRequested -= OnFocusNotesRequested;
        _subscribedViewModel.FocusTerminalRequested -= OnFocusTerminalRequested;
        _subscribedViewModel.AgentRemoved -= OnAgentRemoved;
        _subscribedViewModel.FocusSideChatInputRequested -= OnFocusSideChatInputRequested;
        _subscribedViewModel.VoiceDictationStarted -= OnMainVoiceDictationStarted;
        _subscribedViewModel.LiveVoiceTranscriptUpdated -= OnMainLiveVoiceTranscriptUpdated;
        _subscribedViewModel.VoiceDictationCancelled -= OnMainVoiceDictationCancelled;
        _subscribedViewModel.InsertVoiceTranscriptRequested -= OnInsertVoiceTranscriptRequested;
        _subscribedViewModel.CopyToClipboardRequested -= OnCopyToClipboardRequested;
        _subscribedViewModel.GitDiff.PropertyChanged -= OnGitDiffPropertyChanged;
        _subscribedViewModel.SetWindowActiveProvider(null);
        _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
        HookActiveSideChat(null);
        _subscribedViewModel = null;
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        UnsubscribeViewModel();

        ClearAllConversationSlots();
        StopSmoothScroll();
        StopKeyboardScroll();
        StopSidebarAnimation();
        StopRightPanelAnimation();
        HookSelectedAgentTerminal(null);
        StopShellsTimer();

        if (ViewModel is null)
        {
            return;
        }

        _subscribedViewModel = ViewModel;
        _subscribedViewModel.SetWindowHandleProvider(() => TryGetPlatformHandle()?.Handle ?? IntPtr.Zero);
        _subscribedViewModel.SetWindowActiveProvider(() => IsActive);
        if (IsLoaded)
        {
            _subscribedViewModel.IsWindowActive = IsActive;
        }
        _subscribedViewModel.FocusPermissionRequested += OnFocusPermissionRequested;
        _subscribedViewModel.FocusInputRequested += OnFocusInputRequested;
        _subscribedViewModel.ScrollToBottomRequested += OnScrollToBottomRequested;
        _subscribedViewModel.ScrollToConversationItemRequested += OnScrollToConversationItemRequested;
        _subscribedViewModel.OpenModelSwitcherRequested += OnOpenModelSwitcherRequested;
        _subscribedViewModel.OpenEffortSwitcherRequested += OnOpenEffortSwitcherRequested;
        _subscribedViewModel.FocusGroupModalRequested += OnFocusGroupModalRequested;
        _subscribedViewModel.FocusNotesRequested += OnFocusNotesRequested;
        _subscribedViewModel.FocusTerminalRequested += OnFocusTerminalRequested;
        _subscribedViewModel.AgentRemoved += OnAgentRemoved;
        _subscribedViewModel.FocusSideChatInputRequested += OnFocusSideChatInputRequested;
        _subscribedViewModel.VoiceDictationStarted += OnMainVoiceDictationStarted;
        _subscribedViewModel.LiveVoiceTranscriptUpdated += OnMainLiveVoiceTranscriptUpdated;
        _subscribedViewModel.VoiceDictationCancelled += OnMainVoiceDictationCancelled;
        _subscribedViewModel.InsertVoiceTranscriptRequested += OnInsertVoiceTranscriptRequested;
        _subscribedViewModel.CopyToClipboardRequested += OnCopyToClipboardRequested;
        _subscribedViewModel.GitDiff.PropertyChanged += OnGitDiffPropertyChanged;
        _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
        SyncMaterializedModalContexts(_subscribedViewModel);
        HookSelectedAgentTerminal(_subscribedViewModel.SelectedAgent);
        HookActiveSideChat(_subscribedViewModel.ActiveSideChat);
        SyncSidebarInstant(_subscribedViewModel.IsSidebarOpen);
        SyncRightPanelInstant(_subscribedViewModel.IsRightSidebarVisible);
        ApplyUiScale();
        _initialScrollDone = false;
        if (IsLoaded)
        {
            ScheduleInitialScrollToBottom();
        }
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.IsWindowActive = IsActive;
        }

        SyncSidebarInstant(ViewModel?.IsSidebarOpen ?? true);
        SyncRightPanelInstant(ViewModel?.IsRightSidebarVisible ?? false);
        ApplyUiScale();
        ScheduleInitialScrollToBottom();
        StartCacheClockTimer();
    }

    private void ApplyUiScale()
    {
        var screenWidth = Screens.ScreenFromWindow(this)?.Bounds.Width
            ?? Screens.Primary?.Bounds.Width
            ?? 0;
        var nextScale = DisplayScaleService.ComputeLayoutMultiplier(
            ViewModel?.ConfiguredUiScale,
            ViewModel?.DetectedDesktopScale ?? 1.0,
            RenderScaling,
            OperatingSystem.IsLinux(),
            screenWidth);
        ViewModel?.UpdateEffectiveUiScale(nextScale, RenderScaling);
        _activeLayoutScale = nextScale;
        RootScaleHost.LayoutTransform = Math.Abs(nextScale - 1.0) < 0.005
            ? null
            : new ScaleTransform(nextScale, nextScale);
    }

    private void ScheduleInitialScrollToBottom()
    {
        if (_initialScrollDone || ViewModel?.SelectedAgent is null)
        {
            return;
        }

        _initialScrollDone = true;
        if (ViewModel.IsViewingSubagent && ViewModel.SelectedSubagent is { } sub)
        {
            ActivateSubagentSlot(sub, allowRapidDebounce: false);
        }
        else
        {
            ActivateAgentSlot(ViewModel.SelectedAgent, allowRapidDebounce: false);
        }
    }

    private void MessageInput_PropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if ((e.Property == TextBox.CaretIndexProperty || e.Property == TextBox.TextProperty) &&
            ViewModel is not null)
        {
            ViewModel.UpdateInputContext(MessageInput.Text ?? string.Empty, MessageInput.CaretIndex);
        }
    }

    private void OnOpenModelSwitcherRequested()
    {
        Dispatcher.UIThread.Post(() => ShowModelSwitcherFlyout(), DispatcherPriority.Background);
    }

    private void OnOpenEffortSwitcherRequested()
    {
        Dispatcher.UIThread.Post(ShowEffortSwitcherFlyout, DispatcherPriority.Background);
    }

    private void OnFocusGroupModalRequested()
    {
        Dispatcher.UIThread.Post(() => EnsureConfirmModals().FocusGroupNameInput(), DispatcherPriority.Background);
    }

    private void OnFocusNotesRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SessionNotesInput.Focus();
            SessionNotesInput.CaretIndex = (SessionNotesInput.Text ?? string.Empty).Length;
        }, DispatcherPriority.Background);
    }

    private void OnFocusTerminalRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SideTerminalControl.Focus();
        }, DispatcherPriority.Background);
    }

    private void HookSelectedAgentTerminal(AgentViewModel? agent)
    {
        if (ReferenceEquals(_subscribedTerminalAgent, agent))
        {
            return;
        }

        if (_subscribedTerminalAgent is not null)
        {
            _subscribedTerminalAgent.PropertyChanged -= OnSubscribedTerminalAgentPropertyChanged;
        }

        _subscribedTerminalAgent = agent;
        if (_subscribedTerminalAgent is not null)
        {
            _subscribedTerminalAgent.PropertyChanged += OnSubscribedTerminalAgentPropertyChanged;
        }

        SyncTerminalPaneColumnWidth();
    }

    private void OnSubscribedTerminalAgentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentViewModel.IsTerminalOpen))
        {
            Dispatcher.UIThread.Post(SyncTerminalPaneColumnWidth, DispatcherPriority.Send);
        }
    }

    private void SyncTerminalPaneColumnWidth()
    {
        if (WorkspaceSplitGrid.ColumnDefinitions.Count < 3)
        {
            return;
        }

        var terminalCol = WorkspaceSplitGrid.ColumnDefinitions[2];
        var isOpen = ViewModel?.SelectedAgent is { IsTerminalOpen: true };
        if (!isOpen && terminalCol.MinWidth == 0 && terminalCol.Width.IsAbsolute && terminalCol.Width.Value == 0)
        {
            return;
        }

        if (isOpen)
        {
            terminalCol.MinWidth = 280;
            var width = _savedTerminalWidth >= 280 ? _savedTerminalWidth : 480;
            terminalCol.Width = new GridLength(width, GridUnitType.Pixel);
        }
        else
        {
            if (terminalCol.ActualWidth >= 240)
            {
                _savedTerminalWidth = terminalCol.ActualWidth;
            }

            terminalCol.MinWidth = 0;
            terminalCol.Width = new GridLength(0, GridUnitType.Pixel);
        }
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        CancelPendingColdSwitch();
        StopSmoothScroll();
        StopKeyboardScroll();
        StopSidebarAnimation();
        StopRightPanelAnimation();
        ClearAllConversationSlots();
        HookSelectedAgentTerminal(null);
        StopShellsTimer();
        StopCacheClockTimer();
        ResetCopySessionIdFeedback();
        _mainVoiceHoldKeyDown = false;
        _voiceHoldSideChat = null;
        var vm = _subscribedViewModel;
        UnsubscribeViewModel();

        if (vm is not null)
        {
            _ = vm.DisposeAllSideChatsAsync();
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.SelectedAgent))
        {
            ResetCopySessionIdFeedback();
            StopSmoothScroll();
            StopKeyboardScroll();
            CaptureSlotScrollState(_activeAgentSlot);
            _activeAgentSlot?.Selection.ClearSelection();
            _activeSubagentSlot?.Selection.ClearSelection();
            HookSelectedAgentTerminal(ViewModel.SelectedAgent);
            if (!ViewModel.IsBatchSelecting && !ViewModel.IsViewingSubagent)
            {
                ActivateAgentSlot(ViewModel.SelectedAgent, allowRapidDebounce: true);
            }
            else if (ViewModel.SelectedAgent is null)
            {
                ActivateAgentSlot(null, allowRapidDebounce: false);
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.SelectedSubagent))
        {
            StopSmoothScroll();
            StopKeyboardScroll();
            CaptureSlotScrollState(_activeSubagentSlot);
            _activeSubagentSlot?.Selection.ClearSelection();
            if (ViewModel.SelectedSubagent is { } sub)
            {
                CaptureSlotScrollState(_activeAgentSlot);
                _activeAgentSlot?.Selection.ClearSelection();
                ActivateSubagentSlot(sub, allowRapidDebounce: true);
            }
            else
            {
                ActivateSubagentSlot(null, allowRapidDebounce: false);
                if (!ViewModel.IsBatchSelecting)
                {
                    ActivateAgentSlot(ViewModel.SelectedAgent, allowRapidDebounce: true);
                }
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsSidebarOpen))
        {
            AnimateSidebarTo(ViewModel.IsSidebarOpen);
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsRightSidebarVisible))
        {
            AnimateRightPanelTo(ViewModel.IsRightSidebarVisible);
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.ActiveSideChat))
        {
            HookActiveSideChat(ViewModel.ActiveSideChat);
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.ConfiguredUiScale))
        {
            ApplyUiScale();
            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsSettingsOpen))
        {
            if (ViewModel.IsSettingsOpen)
            {
                EnsureSettingsModal();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsPromptModalOpen))
        {
            if (ViewModel.IsPromptModalOpen)
            {
                EnsurePromptInspectorModal();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsPermissionsModalOpen))
        {
            if (ViewModel.IsPermissionsModalOpen)
            {
                EnsurePermissionsModal();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsHostModalOpen))
        {
            if (ViewModel.IsHostModalOpen)
            {
                EnsureHostModal();
            }

            return;
        }

        if (e.PropertyName is nameof(MainViewModel.IsDeleteAgentConfirmOpen) or nameof(MainViewModel.IsDeleteGroupConfirmOpen) or nameof(MainViewModel.IsGroupModalOpen))
        {
            if (ViewModel.IsDeleteAgentConfirmOpen || ViewModel.IsDeleteGroupConfirmOpen || ViewModel.IsGroupModalOpen)
            {
                EnsureConfirmModals();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsSearchModalOpen))
        {
            if (ViewModel.IsSearchModalOpen)
            {
                EnsureSearchModal();
                Dispatcher.UIThread.Post(() => EnsureSearchModal().FocusSearchInput(), DispatcherPriority.Background);
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsRawJsonModalOpen))
        {
            if (ViewModel.IsRawJsonModalOpen)
            {
                EnsureRawJsonModal();
                if (ViewModel.SelectedRawJsonEntry is { } selectedEntry)
                {
                    Dispatcher.UIThread.Post(() => EnsureRawJsonModal().ScrollEntryIntoView(selectedEntry), DispatcherPriority.Render);
                }
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsSessionsManagerOpen))
        {
            if (ViewModel.IsSessionsManagerOpen)
            {
                EnsureSessionsManagerModal();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsNewAgentOpen))
        {
            if (ViewModel.IsNewAgentOpen)
            {
                EnsureNewAgentModal();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsEditAgentOpen))
        {
            if (ViewModel.IsEditAgentOpen)
            {
                EnsureEditAgentModal();
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsPaletteOpen))
        {
            if (ViewModel.IsPaletteOpen)
            {
                EnsureCommandPaletteModal();
            }

            return;
        }

        if (e.PropertyName != nameof(MainViewModel.IsShellsModalOpen))
        {
            return;
        }

        if (ViewModel.IsShellsModalOpen)
        {
            EnsureShellsModal();
            StartShellsTimer();
        }
        else
        {
            StopShellsTimer();
        }
    }

    private void ApplySidebarVisualState(double progress, bool isOpenTarget, bool isAnimating)
    {
        var clamped = Math.Clamp(progress, 0.0, 1.0);
        _sidebarVisualProgress = clamped;
        var showHost = isAnimating || isOpenTarget || clamped > 0.001;
        SidebarSlideHost.IsVisible = showHost;
        SidebarSlideHost.IsHitTestVisible = isOpenTarget && showHost;
        SidebarSlideHost.RevealProgress = clamped;
        SidebarContent.Opacity = SidebarSlidePanel.ComputeSlideOpacity(clamped);
        UpdateWorkspaceStageMargin();
    }

    private void UpdateWorkspaceStageMargin()
    {
        WorkspaceStage.Margin = new Thickness(
            SidebarSlidePanel.ComputeWorkspaceLeftMargin(_sidebarVisualProgress),
            8,
            SidebarSlidePanel.ComputeWorkspaceLeftMargin(_rightPanelVisualProgress),
            10);
    }

    private void ApplyRightPanelVisualState(double progress, bool isOpenTarget, bool isAnimating)
    {
        var clamped = Math.Clamp(progress, 0.0, 1.0);
        _rightPanelVisualProgress = clamped;
        var showHost = isAnimating || isOpenTarget || clamped > 0.001;
        SubagentsSlideHost.IsVisible = showHost;
        SubagentsSlideHost.IsHitTestVisible = isOpenTarget && showHost;
        SubagentsSlideHost.RevealProgress = clamped;
        SubagentsPanelContent.Opacity = SidebarSlidePanel.ComputeSlideOpacity(clamped);
        UpdateWorkspaceStageMargin();
    }

    private void SyncRightPanelInstant(bool isOpen)
    {
        StopRightPanelAnimation();
        ApplyRightPanelVisualState(isOpen ? 1.0 : 0.0, isOpen, isAnimating: false);
    }

    private void StopRightPanelAnimation()
    {
        _rightPanelAnimActive = false;
        _lastRightPanelFrameTimestamp = null;
    }

    private void AnimateRightPanelTo(bool isOpen)
    {
        var target = isOpen ? 1.0 : 0.0;
        if (Math.Abs(target - _rightPanelVisualProgress) <= 0.001)
        {
            SyncRightPanelInstant(isOpen);
            return;
        }

        _rightPanelAnimStartProgress = _rightPanelVisualProgress;
        _rightPanelAnimTargetProgress = target;
        _rightPanelAnimDuration = Math.Max(0.05, SidebarSlideDurationSeconds * Math.Abs(target - _rightPanelVisualProgress));
        _rightPanelAnimElapsed = 0.0;
        _lastRightPanelFrameTimestamp = null;
        _rightPanelAnimActive = true;
        ApplyRightPanelVisualState(_rightPanelVisualProgress, isOpen, isAnimating: true);

        if (!_rightPanelFramePending)
        {
            _rightPanelFramePending = true;
            RequestAnimationFrame(OnRightPanelSlideFrame);
        }
    }

    private void OnRightPanelSlideFrame(TimeSpan timestamp)
    {
        _rightPanelFramePending = false;
        if (!_rightPanelAnimActive)
        {
            return;
        }

        var dt = _lastRightPanelFrameTimestamp is { } prev
            ? Math.Clamp((timestamp - prev).TotalSeconds, 0.004, 0.05)
            : 1.0 / 60.0;
        _lastRightPanelFrameTimestamp = timestamp;
        _rightPanelAnimElapsed += dt;

        var t = _rightPanelAnimDuration > 0.0
            ? Math.Clamp(_rightPanelAnimElapsed / _rightPanelAnimDuration, 0.0, 1.0)
            : 1.0;
        var eased = SidebarSlidePanel.EaseOutCubic(t);
        var current = _rightPanelAnimStartProgress + ((_rightPanelAnimTargetProgress - _rightPanelAnimStartProgress) * eased);

        if (t >= 1.0)
        {
            SyncRightPanelInstant(_rightPanelAnimTargetProgress > 0.5);
            return;
        }

        ApplyRightPanelVisualState(current, _rightPanelAnimTargetProgress > 0.5, isAnimating: true);
        _rightPanelFramePending = true;
        RequestAnimationFrame(OnRightPanelSlideFrame);
    }

    private void SyncSidebarInstant(bool isOpen)
    {
        StopSidebarAnimation();
        ApplySidebarVisualState(isOpen ? 1.0 : 0.0, isOpen, isAnimating: false);
    }

    private void StopSidebarAnimation()
    {
        _sidebarAnimActive = false;
        _lastSidebarFrameTimestamp = null;
    }

    private void AnimateSidebarTo(bool isOpen)
    {
        if (!isOpen)
        {
            CancelSidebarAgentDrag();
        }

        var target = isOpen ? 1.0 : 0.0;
        if (Math.Abs(target - _sidebarVisualProgress) <= 0.001)
        {
            SyncSidebarInstant(isOpen);
            return;
        }

        _sidebarAnimStartProgress = _sidebarVisualProgress;
        _sidebarAnimTargetProgress = target;
        _sidebarAnimDuration = Math.Max(0.05, SidebarSlideDurationSeconds * Math.Abs(target - _sidebarVisualProgress));
        _sidebarAnimElapsed = 0.0;
        _lastSidebarFrameTimestamp = null;
        _sidebarAnimActive = true;
        ApplySidebarVisualState(_sidebarVisualProgress, isOpen, isAnimating: true);

        if (!_sidebarFramePending)
        {
            _sidebarFramePending = true;
            RequestAnimationFrame(OnSidebarSlideFrame);
        }
    }

    private void OnSidebarSlideFrame(TimeSpan timestamp)
    {
        _sidebarFramePending = false;
        if (!_sidebarAnimActive)
        {
            return;
        }

        var dt = _lastSidebarFrameTimestamp is { } prev
            ? Math.Clamp((timestamp - prev).TotalSeconds, 0.004, 0.05)
            : 1.0 / 60.0;
        _lastSidebarFrameTimestamp = timestamp;
        _sidebarAnimElapsed += dt;

        var t = _sidebarAnimDuration > 0.0
            ? Math.Clamp(_sidebarAnimElapsed / _sidebarAnimDuration, 0.0, 1.0)
            : 1.0;
        var eased = SidebarSlidePanel.EaseOutCubic(t);
        var current = _sidebarAnimStartProgress + ((_sidebarAnimTargetProgress - _sidebarAnimStartProgress) * eased);

        if (t >= 1.0)
        {
            SyncSidebarInstant(_sidebarAnimTargetProgress > 0.5);
            return;
        }

        ApplySidebarVisualState(current, _sidebarAnimTargetProgress > 0.5, isAnimating: true);
        _sidebarFramePending = true;
        RequestAnimationFrame(OnSidebarSlideFrame);
    }

    private void StartShellsTimer()
    {
        if (_shellsRefreshTimer is null)
        {
            _shellsRefreshTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(1)
            };
            _shellsRefreshTimer.Tick += OnShellsTimerTick;
        }

        if (!_shellsRefreshTimer.IsEnabled)
        {
            _shellsRefreshTimer.Start();
        }
    }

    private void StopShellsTimer()
    {
        if (_shellsRefreshTimer is { IsEnabled: true })
        {
            _shellsRefreshTimer.Stop();
        }
    }

    private void StartCacheClockTimer()
    {
        if (_cacheClockTimer is null)
        {
            _cacheClockTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(15)
            };
            _cacheClockTimer.Tick += (_, _) => ViewModel?.RefreshActiveCacheClock();
        }

        if (!_cacheClockTimer.IsEnabled)
        {
            _cacheClockTimer.Start();
        }
    }

    private void StopCacheClockTimer()
    {
        if (_cacheClockTimer is { IsEnabled: true })
        {
            _cacheClockTimer.Stop();
        }
    }

    private void OnShellsTimerTick(object? sender, EventArgs e)
    {
        if (ViewModel is { IsShellsModalOpen: true, SelectedShellTask.IsRunning: true })
        {
            var modal = EnsureShellsModal();
            var wasNearBottom = modal.IsOutputNearBottom();
            ViewModel.RefreshSelectedShellOutput();
            if (wasNearBottom)
            {
                Dispatcher.UIThread.Post(() => _shellsModal?.ScrollOutputToEnd(), DispatcherPriority.Render);
            }
        }
    }

    private void OnFocusPermissionRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var scroll = _activeAgentSlot?.Scroll;
            var card = scroll?
                .GetVisualDescendants()
                .OfType<Border>()
                .LastOrDefault(b => b.Name == "PermissionCard");
            if (card is not null)
            {
                card.Focus();
            }
            else
            {
                Focus();
            }
        }, DispatcherPriority.Background);
    }

    private void OnFocusInputRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel?.SelectedAgent is not null)
            {
                MessageInput.Focus();
                MessageInput.CaretIndex = (MessageInput.Text ?? string.Empty).Length;
            }
        }, DispatcherPriority.Background);
    }

}
