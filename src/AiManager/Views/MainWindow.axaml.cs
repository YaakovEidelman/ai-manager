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
    private const int MaxCachedAgentSlots = 14;
    private const int MaxCachedSubagentSlots = 6;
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
    private bool _voiceHoldTargetsSideChat;
    private LiveDictationAnchor? _mainVoiceAnchor;
    private LiveDictationAnchor? _sideChatVoiceAnchor;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        AddHandler(PointerMovedEvent, OnWindowPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(PointerReleasedEvent, OnWindowPointerReleased, RoutingStrategies.Tunnel);
        PointerCaptureLost += OnWindowPointerCaptureLost;
        Deactivated += (_, _) =>
        {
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

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedViewModel is not null)
        {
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
            _subscribedViewModel.PropertyChanged -= OnViewModelPropertyChanged;
            HookActiveSideChat(null);
            _subscribedViewModel = null;
        }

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
        _subscribedViewModel.PropertyChanged += OnViewModelPropertyChanged;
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
        Dispatcher.UIThread.Post(ShowModelSwitcherFlyout, DispatcherPriority.Background);
    }

    private void OnOpenEffortSwitcherRequested()
    {
        Dispatcher.UIThread.Post(ShowEffortSwitcherFlyout, DispatcherPriority.Background);
    }

    private void OnFocusGroupModalRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            GroupModalNameInput.Focus();
            GroupModalNameInput.SelectAll();
        }, DispatcherPriority.Background);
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
        _mainVoiceHoldKeyDown = false;
        _voiceHoldTargetsSideChat = false;
        HookActiveSideChat(null);

        if (_subscribedViewModel is not null)
        {
            _ = _subscribedViewModel.DisposeAllSideChatsAsync();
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

        if (e.PropertyName == nameof(MainViewModel.IsSearchModalOpen))
        {
            if (ViewModel.IsSearchModalOpen)
            {
                Dispatcher.UIThread.Post(() =>
                {
                    ChatSearchInput.Focus();
                    ChatSearchInput.SelectAll();
                }, DispatcherPriority.Background);
            }

            return;
        }

        if (e.PropertyName == nameof(MainViewModel.IsRawJsonModalOpen))
        {
            if (ViewModel.IsRawJsonModalOpen && ViewModel.SelectedRawJsonEntry is { } selectedEntry)
            {
                Dispatcher.UIThread.Post(() => RawJsonEntryList.ScrollIntoView(selectedEntry), DispatcherPriority.Render);
            }

            return;
        }

        if (e.PropertyName != nameof(MainViewModel.IsShellsModalOpen))
        {
            return;
        }

        if (ViewModel.IsShellsModalOpen)
        {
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
            var wasNearBottom = ShellOutputScroll.Offset.Y >= ShellOutputScroll.ScrollBarMaximum.Y - 60;
            ViewModel.RefreshSelectedShellOutput();
            if (wasNearBottom)
            {
                Dispatcher.UIThread.Post(() => ShellOutputScroll.ScrollToEnd(), DispatcherPriority.Render);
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

    private void ScrollSlotToBottomProgrammatically(ConversationViewSlot slot, bool forceLayout)
    {
        StopSmoothScroll();
        StopKeyboardScroll();
        _programmaticScrollDepth++;
        try
        {
            if (slot.BottomSpacer.Height != 0)
            {
                slot.BottomSpacer.Height = 0;
            }

            if (forceLayout)
            {
                slot.Scroll.UpdateLayout();
            }

            slot.Scroll.ScrollToEnd();
        }
        finally
        {
            _programmaticScrollDepth--;
        }
    }

    private void StartSmoothScrollToBottom(ConversationViewSlot slot)
    {
        if (_isSwitchingSlot || _isJumpingToDot || !slot.Scroll.IsVisible)
        {
            return;
        }

        if (slot.BottomSpacer.Height > 0.5)
        {
            return;
        }

        var state = GetOwnerScrollState(slot.Owner);
        if (state is { IsPinnedToBottom: false })
        {
            return;
        }

        _smoothScrollTargetSlot = slot;
        _smoothScrollActive = true;
        if (!_smoothScrollFramePending)
        {
            _smoothScrollFramePending = true;
            RequestAnimationFrame(OnSmoothScrollFrame);
        }
    }

    private void StopSmoothScroll()
    {
        _smoothScrollActive = false;
        _smoothScrollTargetSlot = null;
        _lastSmoothScrollFrame = null;
        _pendingSmoothScrollOffsetY = null;
    }

    private void StopKeyboardScroll()
    {
        _keyboardScrollActive = false;
        _keyboardScrollTargetSlot = null;
        _lastKeyboardScrollFrame = null;
        _keyboardScrollDirection = 0;
    }

    private bool ScrollActiveConversationByLine(int direction)
    {
        if (ViewModel is null || !ViewModel.HasActiveSelection)
        {
            return false;
        }

        var slot = ViewModel.IsViewingSubagent ? _activeSubagentSlot : _activeAgentSlot;
        if (slot is null || !slot.Scroll.IsVisible)
        {
            return false;
        }

        StopSmoothScroll();
        var maxY = slot.Scroll.ScrollBarMaximum.Y;
        if (maxY <= 0.5)
        {
            return true;
        }

        var nextTarget = ConversationScrollState.ComputeNextKeyboardScrollTargetY(
            slot.Scroll.Offset.Y,
            _keyboardScrollTargetY,
            _keyboardScrollActive && ReferenceEquals(_keyboardScrollTargetSlot, slot),
            _keyboardScrollDirection,
            direction,
            maxY);

        _keyboardScrollTargetSlot = slot;
        _keyboardScrollTargetY = nextTarget;
        _keyboardScrollDirection = direction >= 0 ? 1 : -1;
        _keyboardScrollActive = true;
        slot.UserScrolledManually = true;

        var state = GetOwnerScrollState(slot.Owner);
        if (direction < 0)
        {
            state?.UnpinAt(nextTarget, slot.BottomSpacer.Height);
        }
        else
        {
            state?.Capture(nextTarget, maxY, slot.BottomSpacer.Height);
        }

        if (!_keyboardScrollFramePending)
        {
            _keyboardScrollFramePending = true;
            RequestAnimationFrame(OnKeyboardScrollFrame);
        }

        return true;
    }

    private void OnKeyboardScrollFrame(TimeSpan timestamp)
    {
        _keyboardScrollFramePending = false;
        var slot = _keyboardScrollTargetSlot;
        if (!_keyboardScrollActive || slot is null || _isSwitchingSlot || _isJumpingToDot || !slot.Scroll.IsVisible)
        {
            StopKeyboardScroll();
            return;
        }

        var isCurrent = slot.IsSubagent
            ? ReferenceEquals(_activeSubagentSlot, slot)
            : ReferenceEquals(_activeAgentSlot, slot);
        if (!isCurrent)
        {
            StopKeyboardScroll();
            return;
        }

        var dt = _lastKeyboardScrollFrame is { } prev
            ? (timestamp - prev).TotalSeconds
            : 1.0 / 60.0;
        _lastKeyboardScrollFrame = timestamp;

        var maxY = slot.Scroll.ScrollBarMaximum.Y;
        _keyboardScrollTargetY = Math.Clamp(_keyboardScrollTargetY, 0.0, Math.Max(0.0, maxY));
        var currentY = slot.Scroll.Offset.Y;
        var nextY = ConversationScrollState.ComputeNextKeyboardScrollY(currentY, _keyboardScrollTargetY, dt);

        _programmaticScrollDepth++;
        try
        {
            if (slot.BottomSpacer.Height > 0.5)
            {
                var contentHeightWithoutSpacer = Math.Max(0, slot.Scroll.Extent.Height - slot.BottomSpacer.Height);
                if (nextY + slot.Scroll.Viewport.Height <= contentHeightWithoutSpacer - 4)
                {
                    slot.BottomSpacer.Height = 0;
                }
            }

            slot.Scroll.Offset = new Vector(slot.Scroll.Offset.X, nextY);
        }
        finally
        {
            _programmaticScrollDepth--;
        }

        var state = GetOwnerScrollState(slot.Owner);
        if (_keyboardScrollDirection < 0)
        {
            state?.UnpinAt(nextY, slot.BottomSpacer.Height);
        }
        else
        {
            state?.Capture(nextY, slot.Scroll.ScrollBarMaximum.Y, slot.BottomSpacer.Height);
        }

        QueueActiveDotUpdate(slot.IsSubagent);

        if (Math.Abs(_keyboardScrollTargetY - nextY) <= 0.5)
        {
            StopKeyboardScroll();
            return;
        }

        _keyboardScrollFramePending = true;
        RequestAnimationFrame(OnKeyboardScrollFrame);
    }

    private void OnSmoothScrollFrame(TimeSpan timestamp)
    {
        _smoothScrollFramePending = false;
        var slot = _smoothScrollTargetSlot;
        if (!_smoothScrollActive || slot is null || _isSwitchingSlot || _isJumpingToDot || !slot.Scroll.IsVisible)
        {
            StopSmoothScroll();
            return;
        }

        var isCurrent = slot.IsSubagent
            ? ReferenceEquals(_activeSubagentSlot, slot)
            : ReferenceEquals(_activeAgentSlot, slot);
        if (!isCurrent || slot.BottomSpacer.Height > 0.5)
        {
            StopSmoothScroll();
            return;
        }

        var state = GetOwnerScrollState(slot.Owner);
        if (state is { IsPinnedToBottom: false })
        {
            StopSmoothScroll();
            return;
        }

        var dt = _lastSmoothScrollFrame is { } prev
            ? (timestamp - prev).TotalSeconds
            : 1.0 / 60.0;
        _lastSmoothScrollFrame = timestamp;

        var currentY = slot.Scroll.Offset.Y;
        var targetY = slot.Scroll.ScrollBarMaximum.Y;
        if (targetY <= currentY + 0.5)
        {
            StopSmoothScroll();
            return;
        }

        var nextY = ConversationScrollState.ComputeNextSmoothScrollY(currentY, targetY, dt);
        _pendingSmoothScrollOffsetY = nextY;
        _programmaticScrollDepth++;
        try
        {
            slot.Scroll.Offset = new Vector(slot.Scroll.Offset.X, nextY);
        }
        finally
        {
            _programmaticScrollDepth--;
        }

        if (targetY - nextY <= 0.5)
        {
            StopSmoothScroll();
            return;
        }

        _smoothScrollFramePending = true;
        RequestAnimationFrame(OnSmoothScrollFrame);
    }

    private void OnScrollToBottomRequested(bool force)
    {
        if (force)
        {
            _forceScroll = true;
            if (_pendingColdSwitchAction is not null)
            {
                var action = _pendingColdSwitchAction;
                CancelPendingColdSwitch();
                action();
            }
        }

        if (_scrollQueued)
        {
            return;
        }

        _scrollQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            var shouldForce = _forceScroll;
            _scrollQueued = false;
            _forceScroll = false;

            var isSub = ViewModel?.IsViewingSubagent == true;
            var slot = isSub ? _activeSubagentSlot : _activeAgentSlot;
            if (slot is null)
            {
                return;
            }

            var spacer = slot.BottomSpacer;
            var state = GetOwnerScrollState(slot.Owner);

            if (shouldForce)
            {
                state?.PinToBottom();
                slot.UserScrolledManually = false;
                ScrollSlotToBottomProgrammatically(slot, forceLayout: true);
            }
            else if (spacer.Height <= 0.5 && (state is null || state.IsPinnedToBottom))
            {
                StartSmoothScrollToBottom(slot);
            }
        }, DispatcherPriority.Render);
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null)
        {
            return;
        }

        if (vm.IsSettingsOpen && vm.IsCapturingShortcut)
        {
            if (vm.AssignCapturedShortcut(e.Key, e.KeyModifiers))
            {
                e.Handled = true;
            }

            return;
        }

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        var focusedBefore = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var isTextBoxFocusedBefore = focusedBefore is TextBox;
        var hasOpenModal = vm.HasAnyOverlayModalOpen;

        if (focusedBefore is TextBox { Classes: var queuedClasses, DataContext: AiManager.Models.QueuedMessageItem editingQueued } queuedTb &&
            queuedClasses.Contains("queued-edit-input"))
        {
            if (e.Key == Key.Enter)
            {
                if (shift)
                {
                    InsertNewline(queuedTb);
                }
                else if (editingQueued.CanSaveEdit)
                {
                    _ = editingQueued.SaveEditCommand.ExecuteAsync(null);
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.Escape)
            {
                editingQueued.CancelEditCommand.Execute(null);
                MessageInput.Focus();
                e.Handled = true;
                return;
            }
        }

        if (SideChatInput.IsFocused && !hasOpenModal)
        {
            if (e.Key == Key.Return && !shift)
            {
                if (vm.ActiveSideChat is { } activeSc)
                {
                    _ = activeSc.SendMessageAsync();
                }

                e.Handled = true;
                return;
            }
        }

        if (MessageInput.IsFocused &&
            !hasOpenModal &&
            !vm.IsSlashPopupOpen &&
            !vm.IsMentionPopupOpen &&
            !SideTerminalControl.IsFocused &&
            vm.Keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.Composer, out var composerAction))
        {
            if (ExecuteComposerAction(vm, composerAction))
            {
                e.Handled = true;
                return;
            }
        }

        if (vm.Keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.Global, out var globalAction))
        {
            if (SideTerminalControl.IsFocused &&
                globalAction != AppAction.ToggleTerminal &&
                globalAction != AppAction.CommandPalette)
            {
                return;
            }

            var normalizedMods = KeyChord.NormalizeModifiers(e.KeyModifiers);
            var isUnmodifiedTypingKey = !normalizedMods.HasFlag(KeyModifiers.Control) &&
                !normalizedMods.HasFlag(KeyModifiers.Alt) &&
                !normalizedMods.HasFlag(KeyModifiers.Meta) &&
                e.Key != Key.Escape &&
                e.Key != Key.Tab &&
                e.Key is not (>= Key.F1 and <= Key.F12);

            if (!(isUnmodifiedTypingKey && (isTextBoxFocusedBefore || hasOpenModal)))
            {
                if (globalAction == AppAction.InterruptOrCancel)
                {
                    if (HandleCancelOrInterrupt(vm))
                    {
                        e.Handled = true;
                        return;
                    }
                }
                else if (TryExecuteGlobalAction(vm, globalAction, hasOpenModal, isTextBoxFocusedBefore, e.Key))
                {
                    e.Handled = true;
                    return;
                }
            }
        }

        if (!hasOpenModal &&
            !SideTerminalControl.IsFocused &&
            KeyChord.NormalizeModifiers(e.KeyModifiers) == KeyModifiers.Control &&
            KeybindRegistry.NormalizeKey(e.Key) == Key.OemQuestion &&
            vm.SelectedAgent is not null)
        {
            MessageInput.Focus();
            MessageInput.CaretIndex = (MessageInput.Text ?? string.Empty).Length;
            e.Handled = true;
            return;
        }

        if (SideTerminalControl.IsFocused)
        {
            return;
        }

        if (!hasOpenModal &&
            KeyChord.NormalizeModifiers(e.KeyModifiers) == KeyModifiers.Control &&
            e.Key == Key.C)
        {
            if (focusedBefore is TextBox focusedTextBox &&
                focusedTextBox.SelectionStart != focusedTextBox.SelectionEnd)
            {
                return;
            }

            var coordinator = GetActiveSelectionCoordinator();
            if (coordinator is not null && coordinator.HasSelection)
            {
                _ = coordinator.CopySelectionToClipboardAsync(this);
                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape && HandleEscapeFallback(vm))
        {
            e.Handled = true;
            return;
        }

        if (vm.IsPaletteOpen)
        {
            if (e.Key == Key.Up)
            {
                vm.MovePaletteSelection(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                vm.MovePaletteSelection(1);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                vm.ExecuteSelectedPaletteItem();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsNewAgentOpen)
        {
            if (NewAgentEnvInput.IsFocused && !(e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Enter))
            {
                return;
            }

            if (e.Key == Key.Enter && !shift)
            {
                _ = vm.CreateAgentAsync();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsEditAgentOpen)
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (ctrl && e.Key == Key.S)
            {
                vm.SaveEditAgent();
                e.Handled = true;
            }
            else if (EditAgentEnvInput.IsFocused)
            {
                return;
            }
            else if (e.Key == Key.Enter && !shift)
            {
                vm.SaveEditAgent();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && shift && EditAgentDescriptionInput.IsFocused)
            {
                InsertNewline(EditAgentDescriptionInput);
                e.Handled = true;
            }

            return;
        }

        if (vm.IsSettingsOpen)
        {
            if (e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.S)
            {
                vm.SaveSettings();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsDeleteAgentConfirmOpen)
        {
            if (e.KeyModifiers == KeyModifiers.None)
            {
                if (e.Key == Key.Y)
                {
                    _ = vm.ConfirmDeleteAgentAsync();
                    e.Handled = true;
                }
                else if (e.Key == Key.N)
                {
                    vm.CancelDeleteAgent();
                    e.Handled = true;
                }
            }

            return;
        }

        if (vm.IsHostModalOpen)
        {
            return;
        }

        if (vm.IsGroupModalOpen)
        {
            if (e.Key == Key.Enter && !shift)
            {
                vm.SubmitGroupModal();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsShellsModalOpen)
        {
            var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
            if (e.Key == Key.Left || (ctrl && shift && e.Key == Key.Tab))
            {
                vm.SelectAdjacentShellTask(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Right || (ctrl && !shift && e.Key == Key.Tab))
            {
                vm.SelectAdjacentShellTask(1);
                e.Handled = true;
            }
            else if (vm.Keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.Modal, out var shellModalAction) &&
                     shellModalAction == AppAction.RefreshModal)
            {
                vm.RefreshSelectedShellOutput();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsDeleteGroupConfirmOpen)
        {
            return;
        }

        if (vm.IsSearchModalOpen)
        {
            if (e.Key == Key.Up)
            {
                vm.SelectAdjacentSearchResult(-1);
                if (vm.SelectedSearchResult is { } selectedMatch)
                {
                    (SearchResultsList.ContainerFromItem(selectedMatch) as Control)?.BringIntoView();
                }

                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                vm.SelectAdjacentSearchResult(1);
                if (vm.SelectedSearchResult is { } selectedMatch)
                {
                    (SearchResultsList.ContainerFromItem(selectedMatch) as Control)?.BringIntoView();
                }

                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                _ = vm.JumpToSelectedSearchResultAsync();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsRawJsonModalOpen)
        {
            if (!RawJsonSearchInput.IsFocused)
            {
                if (e.Key == Key.Up)
                {
                    vm.SelectAdjacentRawJsonEntry(-1);
                    if (vm.SelectedRawJsonEntry is { } selectedEntry)
                    {
                        RawJsonEntryList.ScrollIntoView(selectedEntry);
                    }

                    e.Handled = true;
                }
                else if (e.Key == Key.Down)
                {
                    vm.SelectAdjacentRawJsonEntry(1);
                    if (vm.SelectedRawJsonEntry is { } selectedEntry)
                    {
                        RawJsonEntryList.ScrollIntoView(selectedEntry);
                    }

                    e.Handled = true;
                }
            }

            return;
        }

        if (vm.IsShortcutsModalOpen)
        {
            return;
        }

        if (vm.IsPermissionsModalOpen)
        {
            if (PermissionRuleInput.IsFocused && e.Key == Key.Enter)
            {
                vm.AddCustomAllowRule();
                e.Handled = true;
            }
            else if (!PermissionRuleInput.IsFocused &&
                     vm.Keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.Modal, out var permModalAction) &&
                     permModalAction == AppAction.RefreshModal)
            {
                vm.RefreshPermissionsDashboard();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsPromptModalOpen)
        {
            if (e.Key == Key.Up)
            {
                vm.SelectAdjacentPromptSource(-1);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                vm.SelectAdjacentPromptSource(1);
                e.Handled = true;
            }
            else if (vm.Keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.Modal, out var promptModalAction) &&
                     promptModalAction == AppAction.RefreshModal)
            {
                vm.RefreshPromptInspector();
                e.Handled = true;
            }

            return;
        }

        if (vm.IsSessionsManagerOpen)
        {
            HandleSessionsManagerKeyDown(vm, e);
            return;
        }

        if (MessageInput.IsFocused && vm.IsSlashPopupOpen)
        {
            if (e.Key == Key.Up)
            {
                vm.MoveSlashSelection(-1);
                if (SlashCommandList.SelectedItem is not null)
                {
                    SlashCommandList.ScrollIntoView(SlashCommandList.SelectedItem);
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.Down)
            {
                vm.MoveSlashSelection(1);
                if (SlashCommandList.SelectedItem is not null)
                {
                    SlashCommandList.ScrollIntoView(SlashCommandList.SelectedItem);
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.Tab || e.Key == Key.Enter)
            {
                vm.AcceptSelectedSlashCommand();
                MessageInput.CaretIndex = vm.InputText.Length;
                e.Handled = true;
                return;
            }
        }

        if (MessageInput.IsFocused && vm.IsMentionPopupOpen)
        {
            if (e.Key == Key.Up)
            {
                vm.MoveMentionSelection(-1);
                if (MentionList.SelectedItem is not null)
                {
                    MentionList.ScrollIntoView(MentionList.SelectedItem);
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.Down)
            {
                vm.MoveMentionSelection(1);
                if (MentionList.SelectedItem is not null)
                {
                    MentionList.ScrollIntoView(MentionList.SelectedItem);
                }

                e.Handled = true;
                return;
            }

            if (e.Key == Key.Tab || e.Key == Key.Enter)
            {
                var caret = vm.AcceptSelectedMention();
                MessageInput.CaretIndex = caret;
                e.Handled = true;
                return;
            }
        }

        if (MessageInput.IsFocused && !vm.IsSlashPopupOpen && !vm.IsMentionPopupOpen)
        {
            if (e.KeyModifiers == KeyModifiers.None)
            {
                if (e.Key == Key.Up && (string.IsNullOrEmpty(vm.InputText) || vm.IsPromptHistoryBrowsing))
                {
                    if (vm.RecallPreviousPrompt())
                    {
                        MessageInput.CaretIndex = vm.InputText.Length;
                        e.Handled = true;
                        return;
                    }
                }
                else if (e.Key == Key.Down && vm.IsPromptHistoryBrowsing)
                {
                    if (vm.RecallNextPrompt())
                    {
                        MessageInput.CaretIndex = vm.InputText.Length;
                        e.Handled = true;
                        return;
                    }
                }
                else if (vm.IsPromptHistoryBrowsing &&
                         e.Key is Key.Left or Key.Right or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                {
                    vm.ExitPromptHistoryBrowsing();
                }
            }
            else if (vm.IsPromptHistoryBrowsing &&
                     e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)
            {
                vm.ExitPromptHistoryBrowsing();
            }
        }

        var focusedElement = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        var isQuestionCustomFocused = focusedElement is TextBox { Classes: var tbClasses } && tbClasses.Contains("question-custom-input");
        var isAnyTextBoxFocused = focusedElement is TextBox;

        if (isQuestionCustomFocused &&
            e.Key == Key.Enter &&
            vm.SelectedAgent?.PendingQuestion is { IsResolved: false } activeCustomQuestion)
        {
            _ = activeCustomQuestion.ContinueOrSubmitAsync();
            e.Handled = true;
            return;
        }

        if (!isAnyTextBoxFocused)
        {
            if (vm.SelectedAgent?.PendingQuestion is { IsResolved: false } pendingQ)
            {
                if (e.KeyModifiers == KeyModifiers.None)
                {
                    var number = e.Key switch
                    {
                        Key.D1 or Key.NumPad1 => 1,
                        Key.D2 or Key.NumPad2 => 2,
                        Key.D3 or Key.NumPad3 => 3,
                        Key.D4 or Key.NumPad4 => 4,
                        Key.D5 or Key.NumPad5 => 5,
                        Key.D6 or Key.NumPad6 => 6,
                        Key.D7 or Key.NumPad7 => 7,
                        Key.D8 or Key.NumPad8 => 8,
                        Key.D9 or Key.NumPad9 => 9,
                        _ => 0
                    };
                    if (number > 0)
                    {
                        pendingQ.SelectOptionByNumber(number);
                        e.Handled = true;
                        return;
                    }

                    if (e.Key == Key.Left && pendingQ.CanGoPrevious)
                    {
                        pendingQ.PreviousStep();
                        e.Handled = true;
                        return;
                    }

                    if (e.Key == Key.Right)
                    {
                        pendingQ.GoToStep(pendingQ.CurrentStepIndex + 1);
                        e.Handled = true;
                        return;
                    }

                    if (e.Key == Key.Enter)
                    {
                        _ = pendingQ.ContinueOrSubmitAsync();
                        e.Handled = true;
                        return;
                    }
                }
            }

            if (vm.SelectedAgent?.PendingPermission is { IsResolved: false } &&
                vm.Keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.PermissionPrompt, out var permAction))
            {
                if (ExecutePermissionAction(vm, permAction))
                {
                    e.Handled = true;
                    return;
                }
            }

            if (e.Key == Key.Enter && vm.SelectedAgent is { IsInExternalTerminal: true })
            {
                _ = vm.ReloadAndResumeAgentAsync(vm.SelectedAgent);
                e.Handled = true;
            }
        }
    }

    private bool HandleCancelOrInterrupt(MainViewModel vm)
    {
        if (vm.ActiveSideChat is { Voice.IsActive: true } activeScVoice)
        {
            _mainVoiceHoldKeyDown = false;
            _voiceHoldTargetsSideChat = false;
            _ = activeScVoice.Voice.CancelAsync();
            return true;
        }

        if (vm.Voice.IsActive)
        {
            _mainVoiceHoldKeyDown = false;
            _voiceHoldTargetsSideChat = false;
            _ = vm.Voice.CancelAsync();
            return true;
        }

        if (SideChatInput.IsFocused && vm.IsRightSidebarShowingSideChat)
        {
            if (vm.ActiveSideChat is { IsWorking: true } activeSc)
            {
                _ = activeSc.InterruptCommand.ExecuteAsync(null);
            }
            else
            {
                vm.CloseSideChat();
                MessageInput.Focus();
            }

            return true;
        }

        if (HandleEscapeFallback(vm))
        {
            return true;
        }

        if (vm.SelectedAgent is { IsWorking: true })
        {
            _ = vm.InterruptSelectedAsync();
            return true;
        }

        return false;
    }

    private bool HandleEscapeFallback(MainViewModel vm)
    {
        if (_isDraggingAgent)
        {
            CancelSidebarAgentDrag();
            return true;
        }

        if (vm.IsPaletteOpen)
        {
            vm.ClosePalette();
            return true;
        }

        if (vm.IsNewAgentOpen)
        {
            vm.CloseNewAgent();
            return true;
        }

        if (vm.IsEditAgentOpen)
        {
            vm.CloseEditAgent();
            return true;
        }

        if (vm.IsSettingsOpen)
        {
            vm.CloseSettings();
            return true;
        }

        if (vm.IsDeleteAgentConfirmOpen)
        {
            vm.CancelDeleteAgent();
            return true;
        }

        if (vm.IsDeleteGroupConfirmOpen)
        {
            vm.CancelDeleteGroup();
            return true;
        }

        if (vm.IsSearchModalOpen)
        {
            vm.CloseSearchModal();
            return true;
        }

        if (vm.IsHostModalOpen)
        {
            vm.CloseHostModal();
            return true;
        }

        if (vm.IsGroupModalOpen)
        {
            vm.CloseGroupModal();
            return true;
        }

        if (vm.IsShellsModalOpen)
        {
            vm.CloseShellsModal();
            return true;
        }

        if (vm.IsPromptModalOpen)
        {
            vm.ClosePromptModal();
            return true;
        }

        if (vm.IsRawJsonModalOpen)
        {
            vm.CloseRawJsonModal();
            return true;
        }

        if (vm.IsShortcutsModalOpen)
        {
            vm.CloseShortcutsModal();
            return true;
        }

        if (vm.IsPermissionsModalOpen)
        {
            vm.ClosePermissionsModal();
            return true;
        }

        if (vm.IsSessionsManagerOpen)
        {
            if (vm.SessionsManager.IsConfirmingDelete)
            {
                vm.SessionsManager.CancelDelete();
                return true;
            }

            if (SessionsSearchInput.IsFocused && !string.IsNullOrEmpty(vm.SessionsManager.SearchQuery))
            {
                vm.SessionsManager.SearchQuery = string.Empty;
                return true;
            }

            if (SessionsSearchInput.IsFocused || SessionEditNameInput.IsFocused || SessionEditDescriptionInput.IsFocused)
            {
                Focus();
                return true;
            }

            if (vm.SessionsManager.HasCheckedSessions)
            {
                vm.SessionsManager.ClearChecked();
                return true;
            }

            vm.CloseSessionsManager();
            return true;
        }

        if (vm.IsSlashPopupOpen)
        {
            vm.IsSlashPopupOpen = false;
            return true;
        }

        if (vm.IsMentionPopupOpen)
        {
            vm.IsMentionPopupOpen = false;
            return true;
        }

        if (MessageInput.IsFocused && vm.CancelPromptHistoryBrowsing())
        {
            return true;
        }

        if (vm.SelectedAgent is not null && vm.SelectedAgent.CancelAnyActiveQueuedEdit())
        {
            return true;
        }

        if (SessionNotesInput.IsFocused && vm.SelectedAgent is { IsNotesOpen: true })
        {
            vm.SelectedAgent.IsNotesOpen = false;
            Focus();
            return true;
        }

        if (vm.SelectedAgent is { HasRunningLocalShell: true, IsWorking: false })
        {
            vm.SelectedAgent.StopRunningLocalShells();
            return true;
        }

        if (TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox focusedTextBox &&
            focusedTextBox.Classes.Contains("question-custom-input"))
        {
            Focus();
            return true;
        }

        if (MessageInput.IsFocused && vm.SelectedAgent is not { IsWorking: true })
        {
            Focus();
            return true;
        }

        if (vm.SelectedAgent?.PendingQuestion is { IsResolved: false } pendingQuestion)
        {
            _ = pendingQuestion.CancelAsync();
            return true;
        }

        if (vm.IsViewingSubagent && vm.SelectedAgent is not { IsWorking: true })
        {
            vm.ReturnToParentAgent();
            return true;
        }

        return false;
    }

    private bool ExecuteComposerAction(MainViewModel vm, AppAction action)
    {
        switch (action)
        {
            case AppAction.SendMessage:
                _ = vm.SendInputAsync();
                return true;

            case AppAction.InsertNewLine:
                InsertNewline(MessageInput);
                return true;

            case AppAction.SendMessageNow:
                _ = vm.SendInputNowAsync();
                return true;

            default:
                return false;
        }
    }

    private bool TryExecuteGlobalAction(
        MainViewModel vm,
        AppAction action,
        bool hasOpenModal,
        bool isTextBoxFocused,
        Key key)
    {
        switch (action)
        {
            case AppAction.NewAgent:
                if (vm.IsNewAgentOpen)
                {
                    vm.CloseNewAgent();
                }
                else
                {
                    vm.OpenNewAgent();
                    Dispatcher.UIThread.Post(() => NewAgentNameInput.Focus(), DispatcherPriority.Background);
                }
                return true;

            case AppAction.CommandPalette:
                if (vm.IsPaletteOpen)
                {
                    vm.ClosePalette();
                }
                else
                {
                    vm.OpenPalette();
                    Dispatcher.UIThread.Post(() => PaletteSearchInput.Focus(), DispatcherPriority.Background);
                }
                return true;

            case AppAction.JumpNextNeedsYou:
                vm.JumpToNextNeedsYou();
                return true;

            case AppAction.PreviousAgent:
                vm.SelectAdjacentAgent(-1);
                return true;

            case AppAction.NextAgent:
                vm.SelectAdjacentAgent(1);
                return true;

            case AppAction.OpenInTerminal:
                _ = vm.OpenInTerminalAsync();
                return true;

            case AppAction.FocusInput:
                if (!hasOpenModal && vm.SelectedAgent is not null)
                {
                    MessageInput.Focus();
                    MessageInput.CaretIndex = (MessageInput.Text ?? string.Empty).Length;
                    return true;
                }
                return false;

            case AppAction.ExpandAllTools:
                vm.SelectedAgent?.SetAllToolGroupsExpanded(true);
                return true;

            case AppAction.CollapseAllTools:
                vm.SelectedAgent?.SetAllToolGroupsExpanded(false);
                return true;

            case AppAction.RemoveAgent:
                _ = vm.DeleteSelectedAgentAsync();
                return true;

            case AppAction.OpenSessionsManager:
                if (vm.IsSessionsManagerOpen)
                {
                    vm.CloseSessionsManager();
                }
                else
                {
                    _ = vm.OpenSessionsManagerAsync();
                    Dispatcher.UIThread.Post(() => SessionsSearchInput.Focus(), DispatcherPriority.Background);
                }
                return true;

            case AppAction.EditAgentDetails:
                if (vm.IsEditAgentOpen)
                {
                    vm.CloseEditAgent();
                }
                else
                {
                    vm.OpenEditAgent();
                    Dispatcher.UIThread.Post(() => EditAgentNameInput.Focus(), DispatcherPriority.Background);
                }
                return true;

            case AppAction.ToggleSubagents:
                vm.ToggleSelectedSubagentsExpanded();
                return true;

            case AppAction.ToggleTasks:
                vm.ToggleSelectedTasksDrawer();
                return true;

            case AppAction.OpenSettings:
                if (vm.IsSettingsOpen)
                {
                    vm.CloseSettings();
                }
                else
                {
                    vm.OpenSettings();
                }
                return true;

            case AppAction.CyclePermissionMode:
                if (vm.HasAnyOverlayModalOpen)
                {
                    return false;
                }

                _ = vm.CycleSelectedPermissionModeAsync();
                return true;

            case AppAction.ToggleTerminal:
                vm.ToggleSelectedTerminal();
                return true;

            case AppAction.SwitchModel:
                if (!hasOpenModal && vm.SelectedAgent is not null)
                {
                    ShowModelSwitcherFlyout();
                    return true;
                }
                return false;

            case AppAction.ToggleSidebar:
                vm.ToggleSidebar();
                return true;

            case AppAction.OpenShortcuts:
                if (vm.IsShortcutsModalOpen)
                {
                    vm.CloseShortcutsModal();
                }
                else
                {
                    vm.OpenShortcutsModal();
                    Dispatcher.UIThread.Post(() => ShortcutsSearchInput.Focus(), DispatcherPriority.Background);
                }
                return true;

            case AppAction.OpenPermissions:
                if (vm.IsPermissionsModalOpen)
                {
                    vm.ClosePermissionsModal();
                }
                else
                {
                    vm.OpenPermissionsDashboard();
                }
                return true;

            case AppAction.PreviousUserMessage:
                if (!hasOpenModal && vm.HasActiveSelection)
                {
                    NavigateUserMessage(-1);
                    return true;
                }
                return false;

            case AppAction.NextUserMessage:
                if (!hasOpenModal && vm.HasActiveSelection)
                {
                    NavigateUserMessage(1);
                    return true;
                }
                return false;

            case AppAction.ScrollChatDown:
                if (!hasOpenModal && vm.HasActiveSelection)
                {
                    return ScrollActiveConversationByLine(1);
                }
                return false;

            case AppAction.ScrollChatUp:
                if (!hasOpenModal && vm.HasActiveSelection)
                {
                    return ScrollActiveConversationByLine(-1);
                }
                return false;

            case AppAction.ExpandSubagents:
                if (hasOpenModal || (isTextBoxFocused && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End))
                {
                    return false;
                }

                if (vm.SelectedSubagent is { HasVisibleChildSubagents: true } activeExpandSub)
                {
                    activeExpandSub.IsChildrenExpanded = true;
                    return true;
                }

                if (vm.SelectedSubagent is null && vm.SelectedAgent is { HasVisibleSubagents: true })
                {
                    vm.SelectedAgent.IsSubagentsExpanded = true;
                    return true;
                }
                return false;

            case AppAction.CollapseSubagents:
                if (hasOpenModal || (isTextBoxFocused && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End))
                {
                    return false;
                }

                if (vm.SelectedSubagent is { } activeCollapseSub)
                {
                    if (activeCollapseSub.IsChildrenExpanded)
                    {
                        activeCollapseSub.IsChildrenExpanded = false;
                    }
                    else
                    {
                        vm.ReturnToParentAgent();
                    }
                    return true;
                }

                if (vm.SelectedAgent is { HasSubagents: true })
                {
                    vm.SelectedAgent.IsSubagentsExpanded = false;
                    return true;
                }
                return false;

            case AppAction.NewGroup:
                if (vm.IsHostModalOpen)
        {
            vm.CloseHostModal();
            return true;
        }

        if (vm.IsGroupModalOpen)
                {
                    vm.CloseGroupModal();
                }
                else
                {
                    vm.OpenNewGroupModal();
                }
                return true;

            case AppAction.ToggleNotes:
                if (!hasOpenModal && vm.SelectedAgent is not null)
                {
                    vm.SelectedAgent.ToggleNotes();
                    if (vm.SelectedAgent.IsNotesOpen)
                    {
                        OnFocusNotesRequested();
                    }
                    return true;
                }
                return false;

            case AppAction.OpenPromptInspector:
                if (vm.IsPromptModalOpen)
                {
                    vm.ClosePromptModal();
                }
                else
                {
                    vm.OpenPromptInspector();
                }
                return true;

            case AppAction.OpenArtifacts:
                vm.OpenArtifactsInBrowser();
                return true;

            case AppAction.OpenSearch:
                if (vm.IsSearchModalOpen)
                {
                    vm.CloseSearchModal();
                }
                else
                {
                    vm.OpenSearchModal();
                }
                return true;

            case AppAction.OpenRawJson:
                if (vm.IsRawJsonModalOpen)
                {
                    vm.CloseRawJsonModal();
                }
                else
                {
                    vm.OpenRawJsonInspector();
                }
                return true;

            case AppAction.ToggleRemoteControl:
                if (!hasOpenModal && vm.SelectedAgent is not null)
                {
                    _ = vm.ToggleSelectedRemoteControlAsync(announceUrl: true);
                    return true;
                }
                return false;

            case AppAction.CompactConversation:
                if (!hasOpenModal && vm.SelectedAgent is not null)
                {
                    _ = vm.CompactSelectedAsync();
                    return true;
                }
                return false;

            case AppAction.ForkAgent:
                if (!hasOpenModal && vm.SelectedAgent is { HasSessionId: true } forkTarget)
                {
                    _ = vm.ForkAgentAsync(forkTarget);
                    return true;
                }
                return false;

            case AppAction.OpenSideChat:
                if (!hasOpenModal && vm.SelectedAgent is not null)
                {
                    var wasOpen = vm.IsRightSidebarShowingSideChat;
                    vm.ToggleSideChat();
                    if (wasOpen)
                    {
                        MessageInput.Focus();
                    }
                    return true;
                }
                return false;

            case AppAction.VoiceDictation:
                if (!hasOpenModal && vm.SelectedAgent is not null)
                {
                    var targetSideChat = SideChatInput.IsFocused && vm.IsRightSidebarShowingSideChat ? vm.ActiveSideChat : null;
                    if (vm.IsVoiceHoldMode)
                    {
                        if (!_mainVoiceHoldKeyDown)
                        {
                            _mainVoiceHoldKeyDown = true;
                            _voiceHoldTargetsSideChat = targetSideChat is not null;
                            if (targetSideChat is not null)
                            {
                                OnSideChatVoiceDictationStarted();
                                _ = targetSideChat.Voice.StartAsync(
                                    targetSideChat.GetWhisperModelId(),
                                    targetSideChat.GetVoiceContextPrompt(),
                                    holdMode: true,
                                    onLiveTranscript: OnSideChatLiveVoiceTranscriptUpdated,
                                    onCancelled: OnSideChatVoiceDictationCancelled);
                            }
                            else
                            {
                                OnMainVoiceDictationStarted();
                                _ = vm.Voice.StartAsync(
                                    vm.EffectiveWhisperModel,
                                    vm.SelectedAgent.Name,
                                    holdMode: true,
                                    onLiveTranscript: OnMainLiveVoiceTranscriptUpdated,
                                    onCancelled: OnMainVoiceDictationCancelled);
                            }
                        }
                    }
                    else
                    {
                        if (targetSideChat is not null)
                        {
                            _ = targetSideChat.ToggleVoiceCommand.ExecuteAsync(null);
                        }
                        else
                        {
                            _ = vm.ToggleVoiceDictationAsync();
                        }
                    }

                    return true;
                }
                return false;

            case AppAction.ShutdownHostAndQuit:
                _ = vm.ShutdownHostAndQuitAsync();
                return true;

            default:
                return false;
        }
    }

    private void HandleSessionsManagerKeyDown(MainViewModel vm, KeyEventArgs e)
    {
        var sm = vm.SessionsManager;
        var ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (ctrl && e.Key == Key.S)
        {
            sm.SaveSelectedDetails();
            e.Handled = true;
            return;
        }

        if (ctrl && e.Key == Key.A &&
            !SessionsSearchInput.IsFocused &&
            !SessionEditNameInput.IsFocused &&
            !SessionEditDescriptionInput.IsFocused)
        {
            sm.ToggleSelectAllFiltered();
            e.Handled = true;
            return;
        }

        var isEditingMeta = SessionEditNameInput.IsFocused || SessionEditDescriptionInput.IsFocused;
        if (isEditingMeta)
        {
            if (e.Key == Key.Enter && !shift && SessionEditNameInput.IsFocused)
            {
                sm.SaveSelectedDetails();
                Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && shift && SessionEditDescriptionInput.IsFocused)
            {
                InsertNewline(SessionEditDescriptionInput);
                e.Handled = true;
            }

            return;
        }

        if (SessionsSearchInput.IsFocused)
        {
            if (e.Key == Key.Up)
            {
                sm.MoveSelection(-1);
                SessionsList.ScrollIntoView(sm.SelectedSession!);
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                sm.MoveSelection(1);
                SessionsList.ScrollIntoView(sm.SelectedSession!);
                e.Handled = true;
            }
            else if (e.Key == Key.Enter)
            {
                _ = sm.OpenSelectedAsync();
                e.Handled = true;
            }

            return;
        }

        if (sm.IsConfirmingDelete && e.KeyModifiers == KeyModifiers.None)
        {
            if (e.Key == Key.Y)
            {
                _ = sm.ConfirmDeleteSelectedAsync();
                e.Handled = true;
                return;
            }

            if (e.Key == Key.N)
            {
                sm.CancelDelete();
                e.Handled = true;
                return;
            }
        }

        if (shift && e.Key == Key.Up)
        {
            sm.MoveSelectionAndToggle(-1);
            if (sm.SelectedSession is not null)
            {
                SessionsList.ScrollIntoView(sm.SelectedSession);
            }
            e.Handled = true;
            return;
        }

        if (shift && e.Key == Key.Down)
        {
            sm.MoveSelectionAndToggle(1);
            if (sm.SelectedSession is not null)
            {
                SessionsList.ScrollIntoView(sm.SelectedSession);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up)
        {
            sm.MoveSelection(-1);
            if (sm.SelectedSession is not null)
            {
                SessionsList.ScrollIntoView(sm.SelectedSession);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down)
        {
            sm.MoveSelection(1);
            if (sm.SelectedSession is not null)
            {
                SessionsList.ScrollIntoView(sm.SelectedSession);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Enter)
        {
            _ = sm.OpenSelectedAsync();
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Delete)
        {
            sm.RequestDeleteSelected();
            e.Handled = true;
            return;
        }

        if (e.KeyModifiers == KeyModifiers.None)
        {
            switch (e.Key)
            {
                case Key.Space:
                case Key.X:
                    sm.ToggleCheckedSelected();
                    e.Handled = true;
                    break;
                case Key.OemQuestion:
                case Key.Divide:
                    SessionsSearchInput.Focus();
                    e.Handled = true;
                    break;
                case Key.E:
                    SessionEditNameInput.Focus();
                    e.Handled = true;
                    break;
                case Key.A:
                    _ = sm.ToggleArchiveSelectedAsync();
                    e.Handled = true;
                    break;
                case Key.R:
                    _ = vm.OpenSessionsManagerAsync();
                    e.Handled = true;
                    break;
            }
        }
    }

    private static bool ExecutePermissionAction(MainViewModel vm, AppAction action)
    {
        switch (action)
        {
            case AppAction.AllowPermission:
                _ = vm.HandlePermissionShortcutAsync(true, false);
                return true;
            case AppAction.AlwaysAllowPermission:
                _ = vm.HandlePermissionShortcutAsync(true, true);
                return true;
            case AppAction.DenyPermission:
                _ = vm.HandlePermissionShortcutAsync(false, false);
                return true;
            default:
                return false;
        }
    }

    private static void InsertNewline(TextBox textBox)
    {
        var text = textBox.Text ?? string.Empty;
        var caret = Math.Clamp(textBox.CaretIndex, 0, text.Length);
        textBox.Text = text.Insert(caret, "\n");
        textBox.CaretIndex = caret + 1;
    }

    private void AgentRow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: AgentViewModel agent } row &&
            !IsInsideButton(e.Source as Visual, row) &&
            e.GetCurrentPoint(this).Properties.IsLeftButtonPressed &&
            ViewModel is not null)
        {
            ViewModel.SelectAgent(agent);
            if (agent.PendingPermission is { IsResolved: false })
            {
                Focus();
            }
            else
            {
                MessageInput.Focus();
                MessageInput.CaretIndex = (MessageInput.Text ?? string.Empty).Length;
            }

            if (ViewModel.HasCustomGroups)
            {
                _dragCandidateAgent = agent;
                _dragCandidateRow = row;
                _dragStartPoint = e.GetPosition(DragOverlayCanvas);
                _isDraggingAgent = false;
            }
        }
    }

    private void OnWindowPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragCandidateAgent is null || ViewModel is null)
        {
            return;
        }

        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            CancelSidebarAgentDrag(e.Pointer);
            return;
        }

        var overlayPos = e.GetPosition(DragOverlayCanvas);
        if (!_isDraggingAgent)
        {
            var dx = overlayPos.X - _dragStartPoint.X;
            var dy = overlayPos.Y - _dragStartPoint.Y;
            if (dx * dx + dy * dy < 36.0)
            {
                return;
            }

            _isDraggingAgent = true;
            e.Pointer.Capture(this);
            _dragCandidateRow?.Classes.Add("dragging");
            ViewModel.IsDraggingGroupedAgent = ViewModel.CanDropAgentToUngrouped(_dragCandidateAgent);
            DragGhostTitle.Text = _dragCandidateAgent.Name;
            DragGhostCard.IsVisible = true;
        }

        Canvas.SetLeft(DragGhostCard, Math.Max(4, overlayPos.X + 12));
        Canvas.SetTop(DragGhostCard, Math.Max(4, overlayPos.Y - 14));

        var sidebarPos = e.GetPosition(SidebarScrollViewer);
        TryAutoScrollSidebar(sidebarPos);
        UpdateSidebarDropTarget(sidebarPos);
    }

    private void OnWindowPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_dragCandidateAgent is null)
        {
            return;
        }

        if (_isDraggingAgent && ViewModel is not null)
        {
            var agent = _dragCandidateAgent;
            var targetGroup = _hoveredDropGroup;
            var targetUngrouped = _hoveredUngrouped;
            CancelSidebarAgentDrag(e.Pointer);

            if (targetGroup is not null)
            {
                ViewModel.DropAgentOnGroup(agent, targetGroup);
            }
            else if (targetUngrouped)
            {
                ViewModel.DropAgentToUngrouped(agent);
            }

            e.Handled = true;
        }
        else
        {
            _dragCandidateAgent = null;
            _dragCandidateRow = null;
        }
    }

    private void OnWindowPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (_isDraggingAgent)
        {
            CancelSidebarAgentDrag();
        }
    }

    private void TryAutoScrollSidebar(Point sidebarPos)
    {
        var width = SidebarScrollViewer.Bounds.Width;
        var height = SidebarScrollViewer.Bounds.Height;
        if (sidebarPos.X < 0 || sidebarPos.X > width || sidebarPos.Y < 0 || sidebarPos.Y > height)
        {
            return;
        }

        var maxY = Math.Max(0, SidebarScrollViewer.Extent.Height - SidebarScrollViewer.Viewport.Height);
        if (maxY <= 0)
        {
            return;
        }

        var current = SidebarScrollViewer.Offset;
        if (sidebarPos.Y < 28)
        {
            SidebarScrollViewer.Offset = new Vector(current.X, Math.Max(0, current.Y - 10));
        }
        else if (sidebarPos.Y > height - 28)
        {
            SidebarScrollViewer.Offset = new Vector(current.X, Math.Min(maxY, current.Y + 10));
        }
    }

    private void UpdateSidebarDropTarget(Point sidebarPos)
    {
        if (_dragCandidateAgent is null || ViewModel is null)
        {
            return;
        }

        if (sidebarPos.X < 0 || sidebarPos.Y < 0 ||
            sidebarPos.X > SidebarScrollViewer.Bounds.Width ||
            sidebarPos.Y > SidebarScrollViewer.Bounds.Height)
        {
            _hoveredDropGroup = null;
            _hoveredUngrouped = false;
            ViewModel.SetSidebarDropTarget(null, false);
            DragGhostHint.Text = "drag onto a group";
            return;
        }

        foreach (var hit in SidebarScrollViewer.GetVisualsAt(sidebarPos))
        {
            foreach (var ancestor in hit.GetSelfAndVisualAncestors())
            {
                if (ReferenceEquals(ancestor, SidebarScrollViewer))
                {
                    break;
                }

                if (ancestor is Border { DataContext: AgentGroupViewModel group } card &&
                    card.Classes.Contains("sidebar-group-card"))
                {
                    if (ViewModel.CanDropAgentOnGroup(_dragCandidateAgent, group))
                    {
                        _hoveredDropGroup = group;
                        _hoveredUngrouped = false;
                        ViewModel.SetSidebarDropTarget(group, false);
                        DragGhostHint.Text = $"drop into {group.Name}";
                    }
                    else
                    {
                        _hoveredDropGroup = null;
                        _hoveredUngrouped = false;
                        ViewModel.SetSidebarDropTarget(null, false);
                        DragGhostHint.Text = $"already in {group.Name}";
                    }

                    return;
                }

                if (ReferenceEquals(ancestor, SidebarUngroupedZone))
                {
                    if (ViewModel.CanDropAgentToUngrouped(_dragCandidateAgent))
                    {
                        _hoveredDropGroup = null;
                        _hoveredUngrouped = true;
                        ViewModel.SetSidebarDropTarget(null, true);
                        DragGhostHint.Text = "drop to ungroup";
                    }
                    else
                    {
                        _hoveredDropGroup = null;
                        _hoveredUngrouped = false;
                        ViewModel.SetSidebarDropTarget(null, false);
                        DragGhostHint.Text = "drag onto a group";
                    }

                    return;
                }
            }
        }

        _hoveredDropGroup = null;
        _hoveredUngrouped = false;
        ViewModel.SetSidebarDropTarget(null, false);
        DragGhostHint.Text = "drag onto a group";
    }

    private void CancelSidebarAgentDrag(IPointer? pointer = null)
    {
        if (pointer is not null && ReferenceEquals(pointer.Captured, this))
        {
            pointer.Capture(null);
        }

        _dragCandidateRow?.Classes.Remove("dragging");
        _dragCandidateAgent = null;
        _dragCandidateRow = null;
        _isDraggingAgent = false;
        _hoveredDropGroup = null;
        _hoveredUngrouped = false;
        DragGhostCard.IsVisible = false;
        ViewModel?.ClearSidebarDragState();
    }

    private void SubagentRow_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: SubagentViewModel subagent } row &&
            !IsInsideButton(e.Source as Visual, row) &&
            ViewModel is not null)
        {
            e.Handled = true;
            ViewModel.SelectSubagent(subagent);
            Focus();
        }
    }

    private static bool IsInsideButton(Visual? source, Visual container)
    {
        var current = source;
        while (current is not null && !ReferenceEquals(current, container))
        {
            if (current is Button)
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    private void OpenShellsModal_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        if (sender is Button { DataContext: AgentViewModel agent })
        {
            ViewModel?.OpenShellsModal(agent);
        }
        else
        {
            ViewModel?.OpenShellsModal();
        }
    }

    private void ShellTab_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BackgroundTaskViewModel task })
        {
            ViewModel?.SelectShellTask(task);
        }
    }

    private void ShellTabDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BackgroundTaskViewModel task })
        {
            ViewModel?.DismissBackgroundTask(task);
        }
    }

    private void ClearCompletedShells_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AgentViewModel agent })
        {
            ViewModel?.ClearCompletedShellTasks(agent);
        }
        else
        {
            ViewModel?.ClearCompletedShellTasks();
        }
    }

    private void ClearCompletedShellsModal_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ClearCompletedShellTasks();
    }

    private void JumpToForkParent_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.JumpToForkParent();
    }

    private void ToggleNotes_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        if (ViewModel?.SelectedAgent is not { } agent)
        {
            return;
        }

        agent.ToggleNotes();
        if (agent.IsNotesOpen)
        {
            OnFocusNotesRequested();
        }
    }

    private void ToggleTerminal_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.ToggleSelectedTerminal();
    }

    private void RestartTerminal_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var (cols, rows) = SideTerminalControl.CurrentGridSize;
        ViewModel.RestartSelectedTerminal(cols, rows);
    }

    private void OpenExternalFromTerminal_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _ = ViewModel.OpenInTerminalAsync();
        }
    }

    private void CloseToolsFlyout()
    {
        ChatToolsButton.Flyout?.Hide();
    }

    private void OpenPromptInspector_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.OpenPromptInspector();
    }

    private void OpenArtifacts_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.OpenArtifactsInBrowser();
    }

    private void OpenInExternalTerminal_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        if (ViewModel is not null)
        {
            _ = ViewModel.OpenInTerminalAsync();
        }
    }

    private void ToggleSideChat_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ToggleSideChat();
    }

    private void CloseSideChat_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.CloseSideChat();
        MessageInput.Focus();
    }

    private void HookActiveSideChat(SideChatViewModel? sideChat)
    {
        if (ReferenceEquals(_subscribedSideChat, sideChat))
        {
            return;
        }

        if (_subscribedSideChat is not null)
        {
            _subscribedSideChat.ScrollToBottomRequested -= OnSideChatScrollToBottomRequested;
            _subscribedSideChat.VoiceDictationStarted -= OnSideChatVoiceDictationStarted;
            _subscribedSideChat.LiveVoiceTranscriptUpdated -= OnSideChatLiveVoiceTranscriptUpdated;
            _subscribedSideChat.VoiceDictationCancelled -= OnSideChatVoiceDictationCancelled;
            _subscribedSideChat.InsertTranscriptRequested -= OnInsertSideChatTranscriptRequested;
            _subscribedSideChat.FocusInputRequested -= OnFocusSideChatInputRequested;
            _subscribedSideChat = null;
            _sideChatVoiceAnchor = null;
        }

        if (sideChat is not null)
        {
            _subscribedSideChat = sideChat;
            _subscribedSideChat.ScrollToBottomRequested += OnSideChatScrollToBottomRequested;
            _subscribedSideChat.VoiceDictationStarted += OnSideChatVoiceDictationStarted;
            _subscribedSideChat.LiveVoiceTranscriptUpdated += OnSideChatLiveVoiceTranscriptUpdated;
            _subscribedSideChat.VoiceDictationCancelled += OnSideChatVoiceDictationCancelled;
            _subscribedSideChat.InsertTranscriptRequested += OnInsertSideChatTranscriptRequested;
            _subscribedSideChat.FocusInputRequested += OnFocusSideChatInputRequested;
            OnSideChatScrollToBottomRequested();
        }
    }

    private void OnSideChatScrollToBottomRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SideChatScrollViewer.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private void OnFocusSideChatInputRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SideChatInput.Focus();
            SideChatInput.CaretIndex = (SideChatInput.Text ?? string.Empty).Length;
        });
    }

    private void OnSideChatVoiceDictationStarted()
    {
        var anchor = LiveDictationAnchor.FromTextAndSelection(
            SideChatInput.Text,
            SideChatInput.SelectionStart,
            SideChatInput.SelectionEnd);
        _sideChatVoiceAnchor = anchor;
    }

    private void OnSideChatLiveVoiceTranscriptUpdated(string transcript)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var anchor = _sideChatVoiceAnchor ?? LiveDictationAnchor.FromTextAndSelection(
                SideChatInput.Text,
                SideChatInput.CaretIndex,
                SideChatInput.CaretIndex);
            _sideChatVoiceAnchor = anchor;
            var (newText, newCaret) = VoiceDictationController.ApplyLiveTranscript(anchor, transcript);
            SideChatInput.Text = newText;
            SideChatInput.CaretIndex = newCaret;
            SideChatInput.Focus();
        });
    }

    private void OnSideChatVoiceDictationCancelled()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_sideChatVoiceAnchor is { } anchor)
            {
                SideChatInput.Text = anchor.BeforeCaret + anchor.AfterCaret;
                SideChatInput.CaretIndex = anchor.BeforeCaret.Length;
                _sideChatVoiceAnchor = null;
            }
        });
    }

    private void OnInsertSideChatTranscriptRequested(string transcript)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var anchor = _sideChatVoiceAnchor ?? LiveDictationAnchor.FromTextAndSelection(
                SideChatInput.Text,
                SideChatInput.CaretIndex,
                SideChatInput.CaretIndex);
            _sideChatVoiceAnchor = null;
            var (newText, newCaret) = VoiceDictationController.ApplyLiveTranscript(anchor, transcript);
            SideChatInput.Text = newText;
            SideChatInput.CaretIndex = newCaret;
            SideChatInput.Focus();
        });
    }

    private void OnMainVoiceDictationStarted()
    {
        var anchor = LiveDictationAnchor.FromTextAndSelection(
            MessageInput.Text,
            MessageInput.SelectionStart,
            MessageInput.SelectionEnd);
        _mainVoiceAnchor = anchor;
    }

    private void OnMainLiveVoiceTranscriptUpdated(string transcript)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var anchor = _mainVoiceAnchor ?? LiveDictationAnchor.FromTextAndSelection(
                MessageInput.Text,
                MessageInput.CaretIndex,
                MessageInput.CaretIndex);
            _mainVoiceAnchor = anchor;
            var (newText, newCaret) = VoiceDictationController.ApplyLiveTranscript(anchor, transcript);
            MessageInput.Text = newText;
            MessageInput.CaretIndex = newCaret;
            MessageInput.Focus();
        });
    }

    private void OnMainVoiceDictationCancelled()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_mainVoiceAnchor is { } anchor)
            {
                MessageInput.Text = anchor.BeforeCaret + anchor.AfterCaret;
                MessageInput.CaretIndex = anchor.BeforeCaret.Length;
                _mainVoiceAnchor = null;
            }
        });
    }

    private void OnInsertVoiceTranscriptRequested(string transcript)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var anchor = _mainVoiceAnchor ?? LiveDictationAnchor.FromTextAndSelection(
                MessageInput.Text,
                MessageInput.CaretIndex,
                MessageInput.CaretIndex);
            _mainVoiceAnchor = null;
            var (newText, newCaret) = VoiceDictationController.ApplyLiveTranscript(anchor, transcript);
            MessageInput.Text = newText;
            MessageInput.CaretIndex = newCaret;
            MessageInput.Focus();
        });
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        var vm = ViewModel;
        if (vm is null || !_mainVoiceHoldKeyDown)
        {
            return;
        }

        if (ShouldReleaseVoiceHold(vm.Keybinds, e.Key, e.KeyModifiers))
        {
            FinishMainVoiceHoldIfActive();
            e.Handled = true;
        }
    }

    private void FinishMainVoiceHoldIfActive()
    {
        if (!_mainVoiceHoldKeyDown || ViewModel is null)
        {
            return;
        }

        var targetsSideChat = _voiceHoldTargetsSideChat;
        _mainVoiceHoldKeyDown = false;
        _voiceHoldTargetsSideChat = false;

        if (targetsSideChat && ViewModel.ActiveSideChat is { } activeSc)
        {
            _ = activeSc.Voice.StopAndTranscribeAsync(OnInsertSideChatTranscriptRequested);
            return;
        }

        _ = ViewModel.Voice.StopAndTranscribeAsync(OnInsertVoiceTranscriptRequested);
    }

    internal static bool ShouldReleaseVoiceHold(KeybindRegistry keybinds, Key releasedKey, KeyModifiers modifiers)
    {
        if (keybinds.TryMatch(releasedKey, modifiers, KeybindScope.Global, out var action) &&
            action == AppAction.VoiceDictation)
        {
            return true;
        }

        var display = keybinds.GetDisplayShortcut(AppAction.VoiceDictation);
        if (!KeyChord.TryParse(display, out var chord))
        {
            return true;
        }

        if (KeybindRegistry.NormalizeKey(releasedKey) == KeybindRegistry.NormalizeKey(chord.Key))
        {
            return true;
        }

        if (chord.Modifiers.HasFlag(KeyModifiers.Control) && releasedKey is Key.LeftCtrl or Key.RightCtrl)
        {
            return true;
        }

        if (chord.Modifiers.HasFlag(KeyModifiers.Alt) && releasedKey is Key.LeftAlt or Key.RightAlt)
        {
            return true;
        }

        if (chord.Modifiers.HasFlag(KeyModifiers.Shift) && releasedKey is Key.LeftShift or Key.RightShift)
        {
            return true;
        }

        if (chord.Modifiers.HasFlag(KeyModifiers.Meta) && releasedKey is Key.LWin or Key.RWin)
        {
            return true;
        }

        return false;
    }

    private void OpenSearch_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.OpenSearchModal();
    }

    private void SearchResultRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.ChatSearchResultItem item } && ViewModel is not null)
        {
            ViewModel.SelectSearchResult(item);
        }
    }

    private void SearchResultRow_DoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.ChatSearchResultItem item } && ViewModel is not null)
        {
            ViewModel.SelectSearchResult(item);
            _ = ViewModel.JumpToSelectedSearchResultAsync();
        }
    }

    private void PromptSourceRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.PromptSourceItem source } && ViewModel is not null)
        {
            ViewModel.SelectPromptSource(source);
        }
    }

    private void OpenRawJson_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.OpenRawJsonInspector();
    }

    private void PreviousUserMessage_Click(object? sender, RoutedEventArgs e)
    {
        NavigateUserMessage(-1);
    }

    private void NextUserMessage_Click(object? sender, RoutedEventArgs e)
    {
        NavigateUserMessage(1);
    }

    private void QueuedEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AiManager.Models.QueuedMessageItem item } btn || ViewModel is null)
        {
            return;
        }

        var itemsHost = btn.GetVisualAncestors().OfType<ItemsControl>().FirstOrDefault();
        if (ViewModel.EditQueuedMessage(item))
        {
            return;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (itemsHost is null)
            {
                return;
            }

            var editBox = itemsHost.GetVisualDescendants()
                .OfType<TextBox>()
                .FirstOrDefault(tb => tb.Classes.Contains("queued-edit-input") && ReferenceEquals(tb.DataContext, item));
            if (editBox is not null)
            {
                editBox.Focus();
                editBox.CaretIndex = (editBox.Text ?? string.Empty).Length;
            }
        }, DispatcherPriority.Background);
    }

    private void RemoteControlButton_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        var vm = ViewModel;
        var target = vm?.SelectedSubagent?.Parent ?? vm?.SelectedAgent;
        if (vm is null || target is null)
        {
            return;
        }

        if (!target.IsRemoteControlConnected && !target.IsRemoteControlConnecting)
        {
            _ = vm.SetSelectedRemoteControlAsync(true);
            return;
        }

        var flyout = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight
        };

        flyout.Items.Add(new MenuItem
        {
            Header = target.IsRemoteControlConnected ? "Remote Control connected" : "Connecting Remote Control...",
            IsEnabled = false
        });

        if (target.HasRemoteControlUrl)
        {
            var url = target.RemoteControlUrl!;
            var openItem = new MenuItem { Header = "Open in browser" };
            openItem.Click += (_, _) => LinkLauncher.Open(url);
            flyout.Items.Add(openItem);

            var copyItem = new MenuItem { Header = "Copy remote link" };
            copyItem.Click += async (_, _) =>
            {
                var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
                if (clipboard is not null)
                {
                    try
                    {
                        await clipboard.SetTextAsync(url);
                    }
                    catch
                    {
                    }
                }
            };
            flyout.Items.Add(copyItem);
        }

        flyout.Items.Add(new Separator());

        var disconnectItem = new MenuItem { Header = "Disconnect" };
        disconnectItem.Classes.Add("danger");
        disconnectItem.Click += (_, _) => _ = vm.SetSelectedRemoteControlAsync(false);
        flyout.Items.Add(disconnectItem);

        Dispatcher.UIThread.Post(() => flyout.ShowAt(ChatToolsButton), DispatcherPriority.Background);
    }

    private void PermissionModeMenu_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string mode } && ViewModel is not null)
        {
            _ = ViewModel.SetSelectedPermissionModeAsync(mode);
        }
    }

    private void ModelSwitcherButton_Click(object? sender, RoutedEventArgs e)
    {
        ShowModelSwitcherFlyout();
    }

    private void EffortSwitcherButton_Click(object? sender, RoutedEventArgs e)
    {
        ShowEffortSwitcherFlyout();
    }

    private void ShowEffortSwitcherFlyout()
    {
        var vm = ViewModel;
        var target = vm?.SelectedSubagent?.Parent ?? vm?.SelectedAgent;
        if (vm is null || target is null)
        {
            return;
        }

        var flyout = new MenuFlyout
        {
            Placement = PlacementMode.TopEdgeAlignedLeft
        };

        var activeLevel = AgentViewModel.NormalizeEffortLevel(target.EffortLevel) ?? "auto";
        var supported = vm.GetSupportedEffortLevelsFor(target);
        var options = new List<string> { "auto" };
        foreach (var level in supported)
        {
            var normalized = AgentViewModel.NormalizeEffortLevel(level);
            if (normalized is not null && !options.Contains(normalized, StringComparer.OrdinalIgnoreCase))
            {
                options.Add(normalized);
            }
        }

        foreach (var level in options)
        {
            var isActive = string.Equals(activeLevel, level, StringComparison.OrdinalIgnoreCase);
            var display = FormatEffortDisplayName(level);
            var item = new MenuItem
            {
                Header = isActive ? $"\u2713 {display}" : $"  {display}"
            };
            if (Math.Abs(_activeLayoutScale - 1.0) >= 0.005)
            {
                item.FontSize = 12.0 * _activeLayoutScale;
            }

            ToolTip.SetTip(item, GetEffortDescription(level));
            var chosen = level;
            item.Click += (_, _) => _ = vm.SetSelectedEffortLevelAsync(chosen);
            flyout.Items.Add(item);
        }

        flyout.ShowAt(EffortSwitcherButton);
    }

    private static string FormatEffortDisplayName(string level) => level.ToLowerInvariant() switch
    {
        "auto" => "Auto",
        "low" => "Low",
        "medium" => "Medium",
        "high" => "High",
        "xhigh" => "Extra High",
        "max" => "Max",
        _ => level
    };

    private static string GetEffortDescription(string level) => level.ToLowerInvariant() switch
    {
        "auto" => "Let Claude decide thinking effort for the session",
        "low" => "Quick, straightforward responses with minimal overhead",
        "medium" => "Balanced thinking depth and speed",
        "high" => "Thorough reasoning and implementation",
        "xhigh" => "Deeper reasoning than high, just below max",
        "max" => "Maximum reasoning depth; uses more tokens and time",
        _ => string.Empty
    };

    private void ShowModelSwitcherFlyout()
    {
        var vm = ViewModel;
        var target = vm?.SelectedSubagent?.Parent ?? vm?.SelectedAgent;
        if (vm is null || target is null)
        {
            return;
        }

        var isStale = vm.SyncModelsCacheFromDiskAndCheckIfStale();

        var flyout = new MenuFlyout
        {
            Placement = PlacementMode.TopEdgeAlignedLeft
        };
        _activeModelFlyout = flyout;
        flyout.Closed += (_, _) =>
        {
            if (ReferenceEquals(_activeModelFlyout, flyout))
            {
                _activeModelFlyout = null;
            }
        };

        var primary = vm.AvailableModels.Where(m => !m.IsOverflow).ToList();
        var overflow = vm.AvailableModels.Where(m => m.IsOverflow).ToList();

        foreach (var option in primary)
        {
            var menuItem = CreateModelMenuItem(vm, target, option);
            if (Math.Abs(_activeLayoutScale - 1.0) >= 0.005)
            {
                menuItem.FontSize = 12.0 * _activeLayoutScale;
            }

            flyout.Items.Add(menuItem);
        }

        if (overflow.Count > 0)
        {
            flyout.Items.Add(new Separator());
            var moreItem = new MenuItem { Header = "More models" };
            if (Math.Abs(_activeLayoutScale - 1.0) >= 0.005)
            {
                moreItem.FontSize = 12.0 * _activeLayoutScale;
            }

            foreach (var option in overflow)
            {
                var subItem = CreateModelMenuItem(vm, target, option);
                if (Math.Abs(_activeLayoutScale - 1.0) >= 0.005)
                {
                    subItem.FontSize = 12.0 * _activeLayoutScale;
                }

                moreItem.Items.Add(subItem);
            }

            flyout.Items.Add(moreItem);
        }

        flyout.Items.Add(new Separator());
        var refreshItem = new MenuItem
        {
            Header = vm.IsRefreshingModels ? "Refreshing models..." : "Refresh models",
            IsEnabled = !vm.IsRefreshingModels
        };
        if (Math.Abs(_activeLayoutScale - 1.0) >= 0.005)
        {
            refreshItem.FontSize = 12.0 * _activeLayoutScale;
        }

        refreshItem.Click += (_, _) => _ = RefreshModelsAndReopenFlyoutAsync(reopenIfClosed: true);
        flyout.Items.Add(refreshItem);

        flyout.ShowAt(ModelSwitcherButton);

        if (isStale && !vm.IsRefreshingModels)
        {
            _ = RefreshModelsAndReopenFlyoutAsync(reopenIfClosed: false);
        }
    }

    private async Task RefreshModelsAndReopenFlyoutAsync(bool reopenIfClosed)
    {
        var vm = ViewModel;
        if (vm is null)
        {
            return;
        }

        await vm.RefreshAvailableModelsAsync();
        Dispatcher.UIThread.Post(() =>
        {
            if (ViewModel != vm || !ModelSwitcherButton.IsEffectivelyVisible || vm.HasAnyOverlayModalOpen)
            {
                return;
            }

            if (_activeModelFlyout is not null)
            {
                _activeModelFlyout.Hide();
                ShowModelSwitcherFlyout();
            }
            else if (reopenIfClosed)
            {
                ShowModelSwitcherFlyout();
            }
        }, DispatcherPriority.Background);
    }

    private static MenuItem CreateModelMenuItem(MainViewModel vm, AgentViewModel agent, ModelOptionInfo option)
    {
        var active = IsActiveModel(agent, option);
        var label = active ? $"\u2713 {option.DisplayName}" : $"  {option.DisplayName}";
        var item = new MenuItem
        {
            Header = label
        };
        var tooltipParts = new List<string>();
        if (!string.IsNullOrWhiteSpace(option.Description))
        {
            tooltipParts.Add(option.Description);
        }

        if (!string.IsNullOrWhiteSpace(option.ResolvedModel) &&
            !string.Equals(option.ResolvedModel, option.Value, StringComparison.OrdinalIgnoreCase))
        {
            tooltipParts.Add(option.ResolvedModel);
        }

        if (tooltipParts.Count > 0)
        {
            ToolTip.SetTip(item, string.Join("\n", tooltipParts));
        }

        item.Click += (_, _) => _ = vm.SetSelectedModelAsync(option);
        return item;
    }

    private static bool IsActiveModel(AgentViewModel agent, ModelOptionInfo option)
    {
        var configured = agent.Record.Model;
        if (string.Equals(option.Value, "default", StringComparison.OrdinalIgnoreCase))
        {
            return string.IsNullOrWhiteSpace(configured) ||
                   string.Equals(configured, "default", StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(agent.ModelName) && !AgentViewModel.IsModelAlias(agent.ModelName))
        {
            return string.Equals(agent.ModelName, option.ResolvedModel, StringComparison.OrdinalIgnoreCase);
        }

        if (!string.IsNullOrWhiteSpace(configured))
        {
            return string.Equals(configured, option.Value, StringComparison.OrdinalIgnoreCase) ||
                   string.Equals(configured, option.ResolvedModel, StringComparison.OrdinalIgnoreCase);
        }

        return false;
    }

    private void AgentMenuEdit_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            ViewModel.OpenEditAgentFor(agent);
            Dispatcher.UIThread.Post(() => EditAgentNameInput.Focus(), DispatcherPriority.Background);
        }
    }

    private void AgentMenuFlyout_Opening(object? sender, EventArgs e)
    {
        if (sender is not MenuFlyout flyout || ViewModel is null)
        {
            return;
        }

        var agent = flyout.Target?.DataContext as AgentViewModel;
        if (agent is null)
        {
            return;
        }

        var moveMenu = flyout.Items
            .OfType<MenuItem>()
            .FirstOrDefault(m => string.Equals(m.Tag as string, "move-to-group", StringComparison.Ordinal));
        if (moveMenu is null)
        {
            return;
        }

        moveMenu.Items.Clear();
        var currentGroup = ViewModel.GetAgentGroupName(agent);

        foreach (var group in ViewModel.CustomGroups)
        {
            var groupName = group.Name;
            var isCurrent = !string.IsNullOrWhiteSpace(currentGroup) &&
                            string.Equals(currentGroup, groupName, StringComparison.OrdinalIgnoreCase);
            var item = new MenuItem
            {
                Header = isCurrent ? $"\u2713 {groupName}" : $"  {groupName}"
            };
            item.Click += (_, _) => ViewModel.MoveAgentToGroup(agent, groupName);
            moveMenu.Items.Add(item);
        }

        if (!string.IsNullOrWhiteSpace(currentGroup))
        {
            if (moveMenu.Items.Count > 0)
            {
                moveMenu.Items.Add(new Separator());
            }

            var removeItem = new MenuItem { Header = "Remove from group" };
            removeItem.Click += (_, _) => ViewModel.MoveAgentToGroup(agent, null);
            moveMenu.Items.Add(removeItem);
        }

        if (moveMenu.Items.Count > 0)
        {
            moveMenu.Items.Add(new Separator());
        }

        var createItem = new MenuItem { Header = "+ New group..." };
        createItem.Click += (_, _) => ViewModel.OpenNewGroupModalForAgent(agent);
        moveMenu.Items.Add(createItem);
    }

    private void NewGroupButton_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.OpenNewGroupModal();
    }

    private void GroupHeaderNewAgent_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: AgentGroupViewModel group } && ViewModel is not null)
        {
            e.Handled = true;
            ViewModel.OpenNewAgentForGroup(group.Name);
            Dispatcher.UIThread.Post(() => NewAgentNameInput.Focus(), DispatcherPriority.Background);
        }
    }

    private void SidebarNewAgent_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.OpenNewAgent();
            Dispatcher.UIThread.Post(() => NewAgentNameInput.Focus(), DispatcherPriority.Background);
        }
    }

    private void GroupMenuRename_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentGroupViewModel group } && ViewModel is not null)
        {
            ViewModel.OpenRenameGroupModal(group);
        }
    }

    private void GroupMenuDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentGroupViewModel group } && ViewModel is not null)
        {
            ViewModel.RequestDeleteGroup(group.Name);
        }
    }

    private void AgentMenuFork_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            _ = ViewModel.ForkAgentAsync(agent);
        }
    }

    private void AgentMenuTerminal_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            _ = ViewModel.OpenAgentInTerminalAsync(agent);
        }
    }

    private void AgentMenuShells_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            ViewModel.SelectAgent(agent);
            ViewModel.OpenShellsModal(agent);
        }
    }

    private void AgentMenuToggleDoneSubagents_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            ViewModel.ToggleAgentCompletedSubagents(agent);
        }
    }

    private void AgentMenuClose_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            _ = ViewModel.CloseAgentAsync(agent);
        }
    }

    private void AgentMenuArchive_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            _ = ViewModel.ArchiveAgentAsync(agent);
        }
    }

    private void AgentMenuDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            ViewModel.RequestDeleteAgent(agent);
        }
    }

    private void SubagentMenuOpen_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: SubagentViewModel sub } && ViewModel is not null)
        {
            ViewModel.SelectSubagent(sub);
        }
    }

    private void SubagentMenuStop_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: SubagentViewModel sub })
        {
            _ = sub.StopCommand.ExecuteAsync(null);
        }
    }

    private void SubagentMenuDismiss_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: SubagentViewModel sub } && ViewModel is not null)
        {
            ViewModel.DismissSubagent(sub);
        }
    }

    private void SubagentDelete_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SubagentViewModel sub } && ViewModel is not null)
        {
            ViewModel.DismissSubagent(sub);
        }
    }

    private void BackToParent_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ReturnToParentAgent();
    }

    private void SidebarSubagentChip_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            ViewModel.OpenAgentCrewDeck(agent);
            e.Handled = true;
        }
    }

    private void ToggleThreadDeck_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ToggleThreadDeck();
    }

    private void ToggleCompletedSubagentsInline_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedAgent is { } agent)
        {
            ViewModel.ToggleAgentCompletedSubagents(agent);
        }
    }

    private void ClearCompletedSubagents_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.DismissAllCompletedSubagentsForSelected();
    }

    private void SubagentStopInline_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: SubagentViewModel sub })
        {
            _ = sub.StopCommand.ExecuteAsync(null);
            e.Handled = true;
        }
    }

    private void ForkFamilyNode_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: ForkFamilyNode node } && ViewModel is not null)
        {
            ViewModel.SelectAgent(node.Agent);
            e.Handled = true;
        }
    }

    private void ForkCurrentAgent_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel?.SelectedAgent is { } agent)
        {
            _ = ViewModel.ForkAgentAsync(agent);
        }
    }

    private void BranchFamilyButton_Click(object? sender, RoutedEventArgs e)
    {
        var vm = ViewModel;
        if (sender is not Button btn || vm is null || vm.ActiveForkFamily.Count == 0)
        {
            return;
        }

        var flyout = new MenuFlyout
        {
            Placement = PlacementMode.BottomEdgeAlignedRight
        };

        foreach (var node in vm.ActiveForkFamily)
        {
            var indent = node.Depth > 0 ? new string(' ', node.Depth * 3) + "\u21b3 " : "\u25c9 ";
            var check = node.IsCurrent ? "\u2713 " : string.Empty;
            var suffix = node.HasSubagents ? $" ({node.Agent.Subagents.Count})" : string.Empty;
            var item = new MenuItem
            {
                Header = $"{check}{indent}{node.StatusSymbol} {node.Name}{suffix}"
            };
            if (Math.Abs(_activeLayoutScale - 1.0) >= 0.005)
            {
                item.FontSize = 12.0 * _activeLayoutScale;
            }

            var target = node.Agent;
            item.Click += (_, _) => vm.SelectAgent(target);
            flyout.Items.Add(item);
        }

        if (vm.SelectedAgent is { HasSessionId: true } current)
        {
            flyout.Items.Add(new Separator());
            var forkItem = new MenuItem
            {
                Header = "+ Fork current chat"
            };
            if (Math.Abs(_activeLayoutScale - 1.0) >= 0.005)
            {
                forkItem.FontSize = 12.0 * _activeLayoutScale;
            }

            forkItem.Click += (_, _) => _ = vm.ForkAgentAsync(current);
            flyout.Items.Add(forkItem);
        }

        flyout.ShowAt(btn);
    }

    public static (double TargetY, double SpacerHeight) CalculateJumpScrollLayout(
        double containerY,
        double viewportHeight,
        double contentHeightWithoutSpacer,
        double topPadding = 16)
    {
        var targetY = Math.Max(0, containerY - topPadding);
        var requiredExtent = targetY + Math.Max(0, viewportHeight);
        var spacerHeight = Math.Max(0, requiredExtent - Math.Max(0, contentHeightWithoutSpacer));
        return (targetY, spacerHeight);
    }

    private void MessageCounter_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor || ViewModel is null)
        {
            return;
        }

        var isSub = ViewModel.IsViewingSubagent;
        IReadOnlyList<UserMessageDotViewModel>? dots = isSub
            ? ViewModel.SelectedSubagent?.UserMessageDots
            : ViewModel.SelectedAgent?.UserMessageDots;
        var activeNum = isSub
            ? ViewModel.SelectedSubagent?.ActiveUserMessageNumber ?? 0
            : ViewModel.SelectedAgent?.ActiveUserMessageNumber ?? 0;

        if (dots is null || dots.Count == 0)
        {
            return;
        }

        var entries = FlattenDots(dots);
        ShowMessageJumpPopover(anchor, $"all messages ({entries.Count})", entries, activeNum, isSub);
    }

    private void MessageDot_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button btn || btn.DataContext is not UserMessageDotViewModel dot || ViewModel is null)
        {
            return;
        }

        var isSub = ViewModel.IsViewingSubagent;
        if (!dot.IsMerged)
        {
            JumpToConversationMessage(dot.Message, dot.Index, dot.StartMessageIndex, isSub);
            return;
        }

        IReadOnlyList<UserMessageDotViewModel>? allDots = isSub
            ? ViewModel.SelectedSubagent?.UserMessageDots
            : ViewModel.SelectedAgent?.UserMessageDots;
        var activeNum = isSub
            ? ViewModel.SelectedSubagent?.ActiveUserMessageNumber ?? 0
            : ViewModel.SelectedAgent?.ActiveUserMessageNumber ?? 0;

        var dotEntries = new List<(UserMessageItem Message, int DotIndex, int MessageNumber)>(dot.Messages.Count);
        for (var i = 0; i < dot.Messages.Count; i++)
        {
            dotEntries.Add((dot.Messages[i], dot.Index, dot.StartMessageIndex + i));
        }

        ShowMessageJumpPopover(btn, $"messages {dot.RangeLabel}", dotEntries, activeNum, isSub, allDots);
    }

    private static List<(UserMessageItem Message, int DotIndex, int MessageNumber)> FlattenDots(
        IReadOnlyList<UserMessageDotViewModel> dots)
    {
        var list = new List<(UserMessageItem, int, int)>();
        foreach (var d in dots)
        {
            for (var i = 0; i < d.Messages.Count; i++)
            {
                list.Add((d.Messages[i], d.Index, d.StartMessageIndex + i));
            }
        }

        return list;
    }

    private void ShowMessageJumpPopover(
        Control anchor,
        string initialHeader,
        IReadOnlyList<(UserMessageItem Message, int DotIndex, int MessageNumber)> initialEntries,
        int activeMessageNumber,
        bool isSub,
        IReadOnlyList<UserMessageDotViewModel>? allDots = null)
    {
        var primaryBrush = GetThemeBrush("TextPrimary", Brushes.Black);
        var dimBrush = GetThemeBrush("TextDim", Brushes.Gray);
        var borderBrush = GetThemeBrush("BorderSubtle", Brushes.LightGray);

        var flyout = new Flyout
        {
            Placement = PlacementMode.LeftEdgeAlignedTop
        };
        flyout.FlyoutPresenterClasses.Add("jump-flyout-presenter");

        var card = new Border();
        card.Classes.Add("jump-popover");

        var rootPanel = new StackPanel { Spacing = 6 };
        var headerGrid = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(6, 4, 6, 2)
        };

        var headerLabel = new TextBlock
        {
            Text = initialHeader,
            FontSize = 11,
            FontWeight = FontWeight.SemiBold,
            Foreground = dimBrush,
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetColumn(headerLabel, 0);
        headerGrid.Children.Add(headerLabel);

        var listPanel = new StackPanel { Spacing = 2 };
        Button? activeRow = null;

        void PopulateList(IReadOnlyList<(UserMessageItem Message, int DotIndex, int MessageNumber)> entries)
        {
            listPanel.Children.Clear();
            activeRow = null;
            foreach (var (msg, dotIdx, msgNum) in entries)
            {
                var isActive = msgNum == activeMessageNumber;
                var rowBtn = new Button();
                rowBtn.Classes.Add("jump-popover-row");
                if (isActive)
                {
                    rowBtn.Classes.Add("active");
                    activeRow = rowBtn;
                }

                var label = new TextBlock
                {
                    Text = UserMessageDotViewModel.FormatPreview(msgNum, msg.Text),
                    FontSize = 12,
                    Foreground = isActive ? primaryBrush : dimBrush,
                    FontWeight = isActive ? FontWeight.Medium : FontWeight.Normal,
                    TextTrimming = TextTrimming.CharacterEllipsis
                };
                rowBtn.Content = label;
                rowBtn.Click += (_, _) =>
                {
                    flyout.Hide();
                    JumpToConversationMessage(msg, dotIdx, msgNum, isSub);
                };
                listPanel.Children.Add(rowBtn);
            }
        }

        if (allDots is { Count: > 1 })
        {
            var allEntries = FlattenDots(allDots);
            var showAllBtn = new Button();
            showAllBtn.Classes.Add("flat-action");
            showAllBtn.Content = new TextBlock
            {
                Text = $"all ({allEntries.Count})",
                FontSize = 10.5,
                Foreground = dimBrush
            };
            showAllBtn.Click += (_, _) =>
            {
                headerLabel.Text = $"all messages ({allEntries.Count})";
                showAllBtn.IsVisible = false;
                PopulateList(allEntries);
                Dispatcher.UIThread.Post(() => activeRow?.BringIntoView(), DispatcherPriority.Render);
            };
            Grid.SetColumn(showAllBtn, 1);
            headerGrid.Children.Add(showAllBtn);
        }

        rootPanel.Children.Add(headerGrid);
        rootPanel.Children.Add(new Border
        {
            Height = 1,
            Background = borderBrush,
            Margin = new Thickness(2, 0, 2, 2)
        });

        PopulateList(initialEntries);

        var scroll = new ScrollViewer
        {
            MaxHeight = 340,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = listPanel
        };
        rootPanel.Children.Add(scroll);

        card.Child = rootPanel;
        flyout.Content = Math.Abs(_activeLayoutScale - 1.0) >= 0.005
            ? new LayoutTransformControl
            {
                LayoutTransform = new ScaleTransform(_activeLayoutScale, _activeLayoutScale),
                Child = card
            }
            : card;
        flyout.Opened += (_, _) =>
        {
            if (activeRow is not null)
            {
                Dispatcher.UIThread.Post(() => activeRow.BringIntoView(), DispatcherPriority.Render);
            }
        };
        flyout.ShowAt(anchor);
    }

    private IBrush GetThemeBrush(string key, IBrush fallback)
    {
        if (this.TryFindResource(key, out var localRes) && localRes is IBrush localBrush)
        {
            return localBrush;
        }

        if (Application.Current is not null &&
            Application.Current.TryFindResource(key, out var appRes) &&
            appRes is IBrush appBrush)
        {
            return appBrush;
        }

        return fallback;
    }

    private void OnScrollToConversationItemRequested(ConversationItem item, bool isSubagent)
    {
        Dispatcher.UIThread.Post(() =>
        {
            var slot = isSubagent ? _activeSubagentSlot : _activeAgentSlot;
            if (slot is null)
            {
                return;
            }

            var container = slot.ItemsControl.ContainerFromItem(item) as Control
                ?? slot.ItemsControl.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => ReferenceEquals(c.DataContext, item));
            if (container is not null)
            {
                JumpToContainerElement(slot, container, navMessageNumber: null, afterJump: null);
            }
        }, DispatcherPriority.Render);
    }

    private bool JumpToContainerElement(
        ConversationViewSlot slot,
        Control container,
        int? navMessageNumber,
        Action? afterJump)
    {
        var scroll = slot.Scroll;
        var spacer = slot.BottomSpacer;
        if (scroll.Content is not Visual contentVisual)
        {
            return false;
        }

        var pt = container.TranslatePoint(new Point(0, 0), contentVisual);
        if (!pt.HasValue)
        {
            return false;
        }

        var contentHeightWithoutSpacer = Math.Max(0, scroll.Extent.Height - spacer.Height);
        var (targetY, neededSpacer) = CalculateJumpScrollLayout(
            pt.Value.Y,
            scroll.Viewport.Height,
            contentHeightWithoutSpacer);

        _isJumpingToDot = true;
        _programmaticScrollDepth++;
        try
        {
            spacer.Height = neededSpacer;
            scroll.UpdateLayout();
            scroll.Offset = new Vector(scroll.Offset.X, targetY);
            if (GetOwnerScrollState(slot.Owner) is { } jumpState)
            {
                if (neededSpacer > 0.5 || targetY < scroll.ScrollBarMaximum.Y - 2)
                {
                    jumpState.UnpinAt(scroll.Offset.Y, neededSpacer);
                }
                else
                {
                    jumpState.Capture(scroll.Offset.Y, scroll.ScrollBarMaximum.Y, neededSpacer);
                }

                if (navMessageNumber.HasValue)
                {
                    jumpState.NavMessageIndex = navMessageNumber.Value - 1;
                }
            }
        }
        finally
        {
            _programmaticScrollDepth--;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _programmaticScrollDepth++;
            try
            {
                scroll.Offset = new Vector(scroll.Offset.X, targetY);
                if (GetOwnerScrollState(slot.Owner) is { } settledState)
                {
                    if (spacer.Height > 0.5 || scroll.Offset.Y < scroll.ScrollBarMaximum.Y - 2)
                    {
                        settledState.UnpinAt(scroll.Offset.Y, spacer.Height);
                    }
                    else
                    {
                        settledState.Capture(scroll.Offset.Y, scroll.ScrollBarMaximum.Y, spacer.Height);
                    }

                    if (navMessageNumber.HasValue)
                    {
                        settledState.NavMessageIndex = navMessageNumber.Value - 1;
                    }
                }
            }
            finally
            {
                _programmaticScrollDepth--;
            }

            afterJump?.Invoke();
            _isJumpingToDot = false;
        }, DispatcherPriority.Render);
        return true;
    }

    private void JumpToConversationMessage(UserMessageItem message, int dotIndex, int messageNumber, bool isSub)
    {
        if (ViewModel is null)
        {
            return;
        }

        var slot = isSub ? _activeSubagentSlot : _activeAgentSlot;
        if (slot is null)
        {
            return;
        }

        var container = slot.ItemsControl.ContainerFromItem(message) as Control
            ?? slot.ItemsControl.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => ReferenceEquals(c.DataContext, message));

        if (container is not null &&
            JumpToContainerElement(
                slot,
                container,
                messageNumber,
                () =>
                {
                    if (isSub)
                    {
                        ViewModel.SelectedSubagent?.SetActiveUserMessage(dotIndex, messageNumber);
                    }
                    else
                    {
                        ViewModel.SelectedAgent?.SetActiveUserMessage(dotIndex, messageNumber);
                    }
                }))
        {
            return;
        }

        if (isSub)
        {
            ViewModel.SelectedSubagent?.SetActiveUserMessage(dotIndex, messageNumber);
        }
        else
        {
            ViewModel.SelectedAgent?.SetActiveUserMessage(dotIndex, messageNumber);
        }
    }

    private void NavigateUserMessage(int direction)
    {
        StopKeyboardScroll();
        if (ViewModel is null || !ViewModel.HasActiveSelection)
        {
            return;
        }

        var isSub = ViewModel.IsViewingSubagent;
        var slot = isSub ? _activeSubagentSlot : _activeAgentSlot;
        IReadOnlyList<UserMessageDotViewModel>? dots = isSub
            ? ViewModel.SelectedSubagent?.UserMessageDots
            : ViewModel.SelectedAgent?.UserMessageDots;
        if (slot is null || dots is null || dots.Count == 0)
        {
            return;
        }

        var entries = FlattenDots(dots);
        if (entries.Count == 0)
        {
            return;
        }

        var targetYs = new List<double>(entries.Count);
        if (slot.Scroll.Content is Visual contentVisual)
        {
            foreach (var (msg, _, _) in entries)
            {
                var container = slot.ItemsControl.ContainerFromItem(msg)
                    ?? slot.ItemsControl.GetVisualDescendants().OfType<Control>().FirstOrDefault(c => ReferenceEquals(c.DataContext, msg));
                if (container?.TranslatePoint(new Point(0, 0), contentVisual) is { } pt)
                {
                    targetYs.Add(Math.Max(0, pt.Y - 16));
                }
            }
        }

        IReadOnlyList<double> resolvedYs = targetYs.Count == entries.Count ? targetYs : [];
        var contentHeightWithoutSpacer = Math.Max(0, slot.Scroll.Extent.Height - slot.BottomSpacer.Height);
        var bottomScrollY = Math.Max(0, contentHeightWithoutSpacer - slot.Scroll.Viewport.Height);
        var state = GetOwnerScrollState(slot.Owner);

        var target = ConversationScrollState.ResolveUserMessageNavigation(
            entries.Count,
            direction,
            state?.NavMessageIndex,
            resolvedYs,
            slot.Scroll.Offset.Y,
            bottomScrollY,
            slot.BottomSpacer.Height);

        if (target.ScrollToBottom)
        {
            ScrollConversationToBottom(isSub);
            return;
        }

        if (target.MessageIndex is int targetIdx && targetIdx >= 0 && targetIdx < entries.Count)
        {
            var entry = entries[targetIdx];
            JumpToConversationMessage(entry.Message, entry.DotIndex, entry.MessageNumber, isSub);
        }
    }

    private void ScrollConversationToBottom(bool isSub)
    {
        if (ViewModel is null)
        {
            return;
        }

        var slot = isSub ? _activeSubagentSlot : _activeAgentSlot;
        if (slot is null)
        {
            return;
        }

        var scroll = slot.Scroll;
        var spacer = slot.BottomSpacer;
        _isJumpingToDot = true;
        slot.UserScrolledManually = false;
        _programmaticScrollDepth++;
        try
        {
            spacer.Height = 0;
            GetOwnerScrollState(slot.Owner)?.PinToBottom();
            scroll.UpdateLayout();
            scroll.ScrollToEnd();
        }
        finally
        {
            _programmaticScrollDepth--;
        }

        Dispatcher.UIThread.Post(() =>
        {
            _programmaticScrollDepth++;
            try
            {
                scroll.ScrollToEnd();
                GetOwnerScrollState(slot.Owner)?.PinToBottom();
            }
            finally
            {
                _programmaticScrollDepth--;
            }

            if (isSub)
            {
                if (ViewModel.SelectedSubagent is { UserMessageDots.Count: > 0 } sub)
                {
                    var lastDot = sub.UserMessageDots[^1];
                    sub.SetActiveUserMessage(lastDot.Index, sub.TotalUserMessages);
                }
            }
            else if (ViewModel.SelectedAgent is { UserMessageDots.Count: > 0 } agent)
            {
                var lastDot = agent.UserMessageDots[^1];
                agent.SetActiveUserMessage(lastDot.Index, agent.TotalUserMessages);
            }

            _isJumpingToDot = false;
        }, DispatcherPriority.Render);
    }

    private static ConversationScrollState? GetOwnerScrollState(object? owner) => owner switch
    {
        AgentViewModel agent => agent.ScrollState,
        SubagentViewModel subagent => subagent.ScrollState,
        _ => null
    };

    private static void CaptureSlotScrollState(ConversationViewSlot? slot)
    {
        if (slot is null || !slot.HasCompletedInitialLayout || !slot.Scroll.IsVisible)
        {
            return;
        }

        var state = GetOwnerScrollState(slot.Owner);
        if (state is null)
        {
            return;
        }

        state.CaptureForSlotDeactivation(slot.Scroll.Offset.Y, slot.Scroll.ScrollBarMaximum.Y, slot.BottomSpacer.Height);
    }

    private ConversationSelectionCoordinator? GetActiveSelectionCoordinator()
    {
        var isSub = ViewModel?.IsViewingSubagent == true;
        return (isSub ? _activeSubagentSlot : _activeAgentSlot)?.Selection;
    }

    private void OnAgentRemoved(AgentViewModel agent)
    {
        if (_agentSlots.Remove(agent, out var slot))
        {
            if (ReferenceEquals(_activeAgentSlot, slot))
            {
                _activeAgentSlot = null;
            }

            DisposeSlot(slot, ConversationScrollHost);
        }

        var subKeysToRemove = _subagentSlots.Keys.Where(s => ReferenceEquals(s.Parent, agent)).ToList();
        foreach (var sub in subKeysToRemove)
        {
            if (_subagentSlots.Remove(sub, out var subSlot))
            {
                if (ReferenceEquals(_activeSubagentSlot, subSlot))
                {
                    _activeSubagentSlot = null;
                }

                DisposeSlot(subSlot, SubagentConversationScrollHost);
            }
        }
    }

    private void ClearAllConversationSlots()
    {
        CancelPendingColdSwitch();
        _agentSwitchVersion++;
        _subagentSwitchVersion++;
        _activeAgentSlot = null;
        _activeSubagentSlot = null;

        foreach (var slot in _agentSlots.Values)
        {
            DisposeSlot(slot, ConversationScrollHost);
        }

        _agentSlots.Clear();

        foreach (var slot in _subagentSlots.Values)
        {
            DisposeSlot(slot, SubagentConversationScrollHost);
        }

        _subagentSlots.Clear();
    }

    private static void DisposeSlot(ConversationViewSlot slot, Grid host)
    {
        slot.Selection.Dispose();
        slot.ItemsControl.ItemsSource = null;
        host.Children.Remove(slot.Scroll);
    }

    private void CancelPendingColdSwitch()
    {
        _pendingColdSwitchAction = null;
        _coldSwitchTimer?.Stop();
    }

    private void ScheduleColdSwitch(Action action)
    {
        _pendingColdSwitchAction = action;
        if (_coldSwitchTimer is null)
        {
            _coldSwitchTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromMilliseconds(60)
            };
            _coldSwitchTimer.Tick += (_, _) =>
            {
                _coldSwitchTimer.Stop();
                var pending = _pendingColdSwitchAction;
                _pendingColdSwitchAction = null;
                pending?.Invoke();
            };
        }
        else
        {
            _coldSwitchTimer.Stop();
        }

        _coldSwitchTimer.Start();
    }

    private void ActivateAgentSlot(AgentViewModel? agent, bool allowRapidDebounce)
    {
        CancelPendingColdSwitch();
        var version = ++_agentSwitchVersion;
        ActivateConversationSlot(
            agent,
            agent?.Items,
            agent?.ScrollState,
            isSubagent: false,
            version,
            allowRapidDebounce,
            _agentSlots,
            ConversationScrollHost,
            MaxCachedAgentSlots,
            () => _activeAgentSlot,
            s => _activeAgentSlot = s,
            (target, expectedVersion) =>
                expectedVersion == _agentSwitchVersion &&
                ReferenceEquals(ViewModel?.SelectedAgent, target));
    }

    private void ActivateSubagentSlot(SubagentViewModel? subagent, bool allowRapidDebounce)
    {
        CancelPendingColdSwitch();
        var version = ++_subagentSwitchVersion;
        ActivateConversationSlot(
            subagent,
            subagent?.Items,
            subagent?.ScrollState,
            isSubagent: true,
            version,
            allowRapidDebounce,
            _subagentSlots,
            SubagentConversationScrollHost,
            MaxCachedSubagentSlots,
            () => _activeSubagentSlot,
            s => _activeSubagentSlot = s,
            (target, expectedVersion) =>
                expectedVersion == _subagentSwitchVersion &&
                ReferenceEquals(ViewModel?.SelectedSubagent, target));
    }

    private void ActivateConversationSlot<TOwner>(
        TOwner? owner,
        System.Collections.IEnumerable? itemsSource,
        ConversationScrollState? scrollState,
        bool isSubagent,
        int version,
        bool allowRapidDebounce,
        Dictionary<TOwner, ConversationViewSlot> cache,
        Grid hostGrid,
        int maxCapacity,
        Func<ConversationViewSlot?> getActiveSlot,
        Action<ConversationViewSlot?> setActiveSlot,
        Func<TOwner, int, bool> isStillTarget) where TOwner : class
    {
        var now = Environment.TickCount64;
        var isRapidSwitch = allowRapidDebounce && _lastSwitchTickMs > 0 && now - _lastSwitchTickMs < RapidSwitchThresholdMs;
        _lastSwitchTickMs = now;

        var currentActive = getActiveSlot();
        if (owner is null || itemsSource is null || scrollState is null)
        {
            if (currentActive is not null)
            {
                _isSwitchingSlot = true;
                try
                {
                    currentActive.Scroll.IsVisible = false;
                    setActiveSlot(null);
                }
                finally
                {
                    _isSwitchingSlot = false;
                }
            }

            return;
        }

        if (cache.TryGetValue(owner, out var warmSlot))
        {
            _isSwitchingSlot = true;
            try
            {
                if (currentActive is not null && !ReferenceEquals(currentActive, warmSlot))
                {
                    currentActive.Scroll.IsVisible = false;
                }

                warmSlot.Scroll.IsVisible = true;
                warmSlot.LastUsedTick = ++_slotTickCounter;
                setActiveSlot(warmSlot);
            }
            finally
            {
                _isSwitchingSlot = false;
            }

            RestoreWarmSlotScroll(warmSlot, scrollState, version, isSubagent);
            return;
        }

        if (currentActive is not null)
        {
            _isSwitchingSlot = true;
            try
            {
                currentActive.Scroll.IsVisible = false;
                setActiveSlot(null);
            }
            finally
            {
                _isSwitchingSlot = false;
            }
        }

        void Materialize()
        {
            if (!isStillTarget(owner, version))
            {
                return;
            }

            if (cache.TryGetValue(owner, out var existingSlot))
            {
                _isSwitchingSlot = true;
                try
                {
                    existingSlot.Scroll.IsVisible = true;
                    existingSlot.LastUsedTick = ++_slotTickCounter;
                    setActiveSlot(existingSlot);
                }
                finally
                {
                    _isSwitchingSlot = false;
                }

                RestoreWarmSlotScroll(existingSlot, scrollState, version, isSubagent);
                return;
            }

            if (cache.Count >= maxCapacity)
            {
                EvictLruSlot(cache, hostGrid, getActiveSlot());
            }

            var newSlot = CreateConversationSlot(owner, isSubagent, itemsSource);
            cache[owner] = newSlot;
            hostGrid.Children.Add(newSlot.Scroll);

            _isSwitchingSlot = true;
            try
            {
                newSlot.Scroll.IsVisible = true;
                newSlot.LastUsedTick = ++_slotTickCounter;
                setActiveSlot(newSlot);
            }
            finally
            {
                _isSwitchingSlot = false;
            }

            RestoreColdSlotScroll(newSlot, scrollState, version, isSubagent);
        }

        if (isRapidSwitch)
        {
            ScheduleColdSwitch(Materialize);
        }
        else
        {
            Materialize();
        }
    }

    private ConversationViewSlot CreateConversationSlot(
        object owner,
        bool isSubagent,
        System.Collections.IEnumerable itemsSource)
    {
        var itemsPanelTemplate = this.TryFindResource("ConversationItemsPanel", out var resource) &&
                                 resource is ITemplate<Panel?> panelTemplate
            ? panelTemplate
            : null;

        var itemsControl = new ItemsControl
        {
            ItemsSource = itemsSource,
            Margin = new Thickness(44, 22, 52, 22),
            MaxWidth = 820,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (itemsPanelTemplate is not null)
        {
            itemsControl.ItemsPanel = itemsPanelTemplate;
        }

        var bottomSpacer = new Border
        {
            Height = 0,
            IsHitTestVisible = false
        };

        var stack = new StackPanel();
        stack.Children.Add(itemsControl);
        stack.Children.Add(bottomSpacer);

        var scroll = new ScrollViewer
        {
            Focusable = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = stack,
            IsVisible = false
        };
        ScrollViewer.SetBringIntoViewOnFocusChange(scroll, false);

        var selection = new ConversationSelectionCoordinator(
            scroll,
            () => ViewModel?.SelectedAgent?.WorkingDirectory);

        var slot = new ConversationViewSlot(
            owner,
            isSubagent,
            scroll,
            itemsControl,
            bottomSpacer,
            selection,
            ++_slotTickCounter);

        scroll.AddHandler(InputElement.PointerWheelChangedEvent, (_, args) => OnSlotPointerWheelChanged(slot, args), RoutingStrategies.Tunnel);
        scroll.ScrollChanged += (_, args) => OnSlotScrollChanged(slot, args);
        return slot;
    }

    private static void EvictLruSlot<TOwner>(
        Dictionary<TOwner, ConversationViewSlot> cache,
        Grid hostGrid,
        ConversationViewSlot? activeSlot) where TOwner : class
    {
        TOwner? oldestKey = null;
        ConversationViewSlot? oldestSlot = null;
        var oldestTick = long.MaxValue;

        foreach (var pair in cache)
        {
            if (ReferenceEquals(pair.Value, activeSlot))
            {
                continue;
            }

            if (pair.Value.LastUsedTick < oldestTick)
            {
                oldestTick = pair.Value.LastUsedTick;
                oldestKey = pair.Key;
                oldestSlot = pair.Value;
            }
        }

        if (oldestKey is not null && oldestSlot is not null)
        {
            CaptureSlotScrollState(oldestSlot);
            cache.Remove(oldestKey);
            DisposeSlot(oldestSlot, hostGrid);
        }
    }

    private bool IsSlotStillCurrent(ConversationViewSlot slot, int version, bool isSubagent)
    {
        if (isSubagent)
        {
            return version == _subagentSwitchVersion && ReferenceEquals(_activeSubagentSlot, slot);
        }

        return version == _agentSwitchVersion && ReferenceEquals(_activeAgentSlot, slot);
    }

    private void RestoreWarmSlotScroll(
        ConversationViewSlot slot,
        ConversationScrollState state,
        int version,
        bool isSubagent)
    {
        slot.UserScrolledManually = false;

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsSlotStillCurrent(slot, version, isSubagent) || slot.UserScrolledManually)
            {
                return;
            }

            ApplyScrollStateToSlot(slot, state);
            slot.HasCompletedInitialLayout = true;
            QueueActiveDotUpdate(isSubagent);
        }, DispatcherPriority.Render);

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsSlotStillCurrent(slot, version, isSubagent) || slot.UserScrolledManually)
            {
                return;
            }

            ApplyScrollStateToSlot(slot, state);
            slot.HasCompletedInitialLayout = true;
            QueueActiveDotUpdate(isSubagent);
        }, DispatcherPriority.Loaded);
    }

    private void RestoreColdSlotScroll(
        ConversationViewSlot slot,
        ConversationScrollState state,
        int version,
        bool isSubagent)
    {
        slot.UserScrolledManually = false;
        slot.HasCompletedInitialLayout = false;

        _isSwitchingSlot = true;
        try
        {
            slot.BottomSpacer.Height = state.IsPinnedToBottom ? 0 : state.BottomSpacerHeight;
        }
        finally
        {
            _isSwitchingSlot = false;
        }

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsSlotStillCurrent(slot, version, isSubagent) || slot.UserScrolledManually)
            {
                return;
            }

            ApplyScrollStateToSlot(slot, state);
        }, DispatcherPriority.Render);

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsSlotStillCurrent(slot, version, isSubagent))
            {
                return;
            }

            if (!slot.UserScrolledManually)
            {
                ApplyScrollStateToSlot(slot, state);
            }

            slot.HasCompletedInitialLayout = true;
            QueueActiveDotUpdate(isSubagent);
        }, DispatcherPriority.Loaded);

        Dispatcher.UIThread.Post(() =>
        {
            if (!IsSlotStillCurrent(slot, version, isSubagent))
            {
                return;
            }

            if (!slot.UserScrolledManually)
            {
                ApplyScrollStateToSlot(slot, state);
            }

            slot.HasCompletedInitialLayout = true;
            QueueActiveDotUpdate(isSubagent);
        }, DispatcherPriority.Background);
    }

    private void ApplyScrollStateToSlot(ConversationViewSlot slot, ConversationScrollState state)
    {
        StopSmoothScroll();
        StopKeyboardScroll();
        _isSwitchingSlot = true;
        _programmaticScrollDepth++;
        try
        {
            if (!state.HasSavedPosition || state.IsPinnedToBottom)
            {
                if (slot.BottomSpacer.Height != 0)
                {
                    slot.BottomSpacer.Height = 0;
                    slot.Scroll.UpdateLayout();
                }

                if (slot.Scroll.ScrollBarMaximum.Y > slot.Scroll.Offset.Y + 0.5)
                {
                    slot.Scroll.ScrollToEnd();
                }

                return;
            }

            if (Math.Abs(slot.BottomSpacer.Height - state.BottomSpacerHeight) > 0.5)
            {
                slot.BottomSpacer.Height = state.BottomSpacerHeight;
                slot.Scroll.UpdateLayout();
            }

            var targetY = state.ResolveRestoreOffset(slot.Scroll.ScrollBarMaximum.Y);
            if (Math.Abs(slot.Scroll.Offset.Y - targetY) > 1.0)
            {
                slot.Scroll.Offset = new Vector(0, targetY);
            }
        }
        finally
        {
            _programmaticScrollDepth--;
            _isSwitchingSlot = false;
        }
    }

    private void OnSlotPointerWheelChanged(ConversationViewSlot slot, PointerWheelEventArgs e)
    {
        StopKeyboardScroll();
        if (_isSwitchingSlot || !slot.Scroll.IsVisible || !slot.HasCompletedInitialLayout)
        {
            return;
        }

        var isCurrent = slot.IsSubagent
            ? ReferenceEquals(_activeSubagentSlot, slot)
            : ReferenceEquals(_activeAgentSlot, slot);
        if (!isCurrent)
        {
            return;
        }

        if (e.Delta.Y > 0 && slot.Scroll.ScrollBarMaximum.Y > 0.5)
        {
            StopSmoothScroll();
            slot.UserScrolledManually = true;
            GetOwnerScrollState(slot.Owner)?.UnpinAt(slot.Scroll.Offset.Y, slot.BottomSpacer.Height);
        }
    }

    private void OnSlotScrollChanged(ConversationViewSlot slot, ScrollChangedEventArgs e)
    {
        if (_isSwitchingSlot || _programmaticScrollDepth > 0 || _isJumpingToDot || !slot.Scroll.IsVisible)
        {
            return;
        }

        var isCurrent = slot.IsSubagent
            ? ReferenceEquals(_activeSubagentSlot, slot)
            : ReferenceEquals(_activeAgentSlot, slot);
        if (!isCurrent)
        {
            return;
        }

        if (slot.BottomSpacer.Height > 0)
        {
            var contentHeightWithoutSpacer = Math.Max(0, slot.Scroll.Extent.Height - slot.BottomSpacer.Height);
            if (slot.Scroll.Offset.Y + slot.Scroll.Viewport.Height <= contentHeightWithoutSpacer - 4)
            {
                _programmaticScrollDepth++;
                try
                {
                    slot.BottomSpacer.Height = 0;
                }
                finally
                {
                    _programmaticScrollDepth--;
                }
            }
        }

        var isOwnSmoothStep = _pendingSmoothScrollOffsetY is double expectedY &&
                              e.OffsetDelta.Y >= -0.5 &&
                              Math.Abs(slot.Scroll.Offset.Y - expectedY) <= 2.0;
        if (isOwnSmoothStep)
        {
            _pendingSmoothScrollOffsetY = null;
        }
        else if (Math.Abs(e.OffsetDelta.Y) > 0.5)
        {
            slot.UserScrolledManually = true;
        }

        if (slot.HasCompletedInitialLayout && GetOwnerScrollState(slot.Owner) is { } state)
        {
            var shouldFollowBottom = state.ApplyScrollDelta(
                e.OffsetDelta.Y,
                e.ExtentDelta.Y,
                slot.Scroll.Offset.Y,
                slot.Scroll.ScrollBarMaximum.Y,
                slot.BottomSpacer.Height);
            if (!state.IsPinnedToBottom)
            {
                StopSmoothScroll();
            }
            else if (shouldFollowBottom)
            {
                StartSmoothScrollToBottom(slot);
            }
        }

        QueueActiveDotUpdate(slot.IsSubagent);
    }

    private void QueueActiveDotUpdate(bool isSubagent)
    {
        if (_activeDotUpdateQueued)
        {
            return;
        }

        _activeDotUpdateQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _activeDotUpdateQueued = false;
            if (ViewModel is null)
            {
                return;
            }

            if (isSubagent || ViewModel.IsViewingSubagent)
            {
                if (ViewModel.SelectedSubagent is { HasUserMessageDots: true } sub && _activeSubagentSlot is not null)
                {
                    UpdateActiveDotFromScroll(
                        _activeSubagentSlot.Scroll,
                        _activeSubagentSlot.ItemsControl,
                        sub.UserMessageDots,
                        sub.SetActiveUserMessage);
                }

                return;
            }

            if (ViewModel.SelectedAgent is { HasUserMessageDots: true } agent && _activeAgentSlot is not null)
            {
                UpdateActiveDotFromScroll(
                    _activeAgentSlot.Scroll,
                    _activeAgentSlot.ItemsControl,
                    agent.UserMessageDots,
                    agent.SetActiveUserMessage);
            }
        }, DispatcherPriority.Background);
    }

    private static void UpdateActiveDotFromScroll(
        ScrollViewer scroll,
        ItemsControl itemsControl,
        IReadOnlyList<UserMessageDotViewModel> dots,
        Action<int, int> setActive)
    {
        if (scroll.Content is not Visual contentVisual || dots.Count == 0)
        {
            return;
        }

        var threshold = scroll.Offset.Y + 48;
        var activeDotIndex = dots[0].Index;
        var activeMessageNumber = dots[0].StartMessageIndex;

        foreach (var dot in dots)
        {
            for (var i = 0; i < dot.Messages.Count; i++)
            {
                var msg = dot.Messages[i];
                var container = itemsControl.ContainerFromItem(msg);
                if (container is null)
                {
                    continue;
                }

                var pt = container.TranslatePoint(new Point(0, 0), contentVisual);
                if (pt.HasValue && pt.Value.Y <= threshold)
                {
                    activeDotIndex = dot.Index;
                    activeMessageNumber = dot.StartMessageIndex + i;
                }
            }
        }

        setActive(activeDotIndex, activeMessageNumber);
    }

    private sealed class ConversationViewSlot
    {
        public ConversationViewSlot(
            object owner,
            bool isSubagent,
            ScrollViewer scroll,
            ItemsControl itemsControl,
            Border bottomSpacer,
            ConversationSelectionCoordinator selection,
            long lastUsedTick)
        {
            Owner = owner;
            IsSubagent = isSubagent;
            Scroll = scroll;
            ItemsControl = itemsControl;
            BottomSpacer = bottomSpacer;
            Selection = selection;
            LastUsedTick = lastUsedTick;
        }

        public object Owner { get; }
        public bool IsSubagent { get; }
        public ScrollViewer Scroll { get; }
        public ItemsControl ItemsControl { get; }
        public Border BottomSpacer { get; }
        public ConversationSelectionCoordinator Selection { get; }
        public long LastUsedTick { get; set; }
        public bool HasCompletedInitialLayout { get; set; }
        public bool UserScrolledManually { get; set; }
    }

    private void PermissionCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border card)
        {
            card.Focus();
        }
    }

    private void SlashCommandList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.AcceptSelectedSlashCommand();
            MessageInput.Focus();
            MessageInput.CaretIndex = ViewModel.InputText.Length;
        }
    }

    private void MentionList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (ViewModel is not null)
        {
            var caret = ViewModel.AcceptSelectedMention();
            MessageInput.Focus();
            MessageInput.CaretIndex = caret;
        }
    }

    private void PaletteList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        ViewModel?.ExecuteSelectedPaletteItem();
    }

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        ViewModel.CloseNewAgent();
        ViewModel.CloseEditAgent();
        ViewModel.CloseSettings();
        ViewModel.ClosePalette();
        ViewModel.CloseShellsModal();
        ViewModel.ClosePromptModal();
        ViewModel.CloseRawJsonModal();
        ViewModel.CloseShortcutsModal();
        ViewModel.ClosePermissionsModal();
        ViewModel.CancelDeleteAgent();
        ViewModel.CancelDeleteGroup();
        ViewModel.CloseSearchModal();
        ViewModel.CloseGroupModal();
        ViewModel.CloseHostModal();
    }

    private void HostStatus_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed || ViewModel is null)
        {
            return;
        }

        e.Handled = true;
        _ = ViewModel.OpenHostModalAsync();
    }

    private void SidebarSessions_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        if (ViewModel is not null)
        {
            _ = ViewModel.OpenSessionsManagerAsync();
            Dispatcher.UIThread.Post(() => SessionsSearchInput.Focus(), DispatcherPriority.Background);
        }
    }

    private void ShortcutAssign_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.ShortcutItem item } && ViewModel is not null)
        {
            Focus();
            ViewModel.BeginShortcutCapture(item);
        }
    }

    private void ShortcutClear_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.ShortcutItem item } && ViewModel is not null)
        {
            ViewModel.ClearShortcut(item);
        }
    }

    private void ShortcutReset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.ShortcutItem item } && ViewModel is not null)
        {
            ViewModel.ResetShortcut(item);
        }
    }

    private void OpenPermissions_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.OpenPermissionsDashboard();
    }

    private void ReplaceConflict_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.PermissionConflictItem conflict } && ViewModel is not null)
        {
            ViewModel.ReplaceConflictWithAllow(conflict);
        }
    }

    private void RemoveConflictDeny_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.PermissionConflictItem conflict } && ViewModel is not null)
        {
            ViewModel.RemovePermissionRule(conflict.DenyRule);
        }
    }

    private void RemoveConflictAllow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.PermissionConflictItem conflict } && ViewModel is not null)
        {
            ViewModel.RemovePermissionRule(conflict.AllowRule);
        }
    }

    private void AddBlockedExact_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.BlockedPermissionItemViewModel item } && ViewModel is not null)
        {
            ViewModel.AddPermissionRuleToSelectedScope(item.ExactRule, AiManager.Models.PermissionRuleKind.Allow);
        }
    }

    private void AddBlockedBroad_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.BlockedPermissionItemViewModel item } &&
            item.HasBroadRule &&
            ViewModel is not null)
        {
            ViewModel.AddPermissionRuleToSelectedScope(item.BroadRule!, AiManager.Models.PermissionRuleKind.Allow);
        }
    }

    private void ReplaceBlockedDeny_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.BlockedPermissionItemViewModel item } && ViewModel is not null)
        {
            ViewModel.ReplaceBlockedDenyWithAllow(item);
        }
    }

    private void RemovePermissionRule_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AiManager.Models.PermissionRuleEntry rule } && ViewModel is not null)
        {
            ViewModel.RemovePermissionRule(rule);
        }
    }

    private void SidebarSettings_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.OpenSettings();
    }

    private void RefreshSessions_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _ = ViewModel.OpenSessionsManagerAsync();
        }
    }

    private void SessionCheck_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Border { DataContext: SessionItemViewModel item } && ViewModel is not null)
        {
            var extendRange = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
            ViewModel.SessionsManager.ToggleChecked(item, extendRange);
            e.Handled = true;
        }
    }

    private void SessionsList_DoubleTapped(object? sender, TappedEventArgs e)
    {
        if (IsInsideCheckHit(e.Source as Visual))
        {
            return;
        }

        if (ViewModel?.SessionsManager.SelectedSession is not null)
        {
            _ = ViewModel.SessionsManager.OpenSelectedAsync();
        }
    }

    private static bool IsInsideCheckHit(Visual? source)
    {
        var current = source;
        while (current is not null)
        {
            if (current is Border { Name: "SessionCheckHit" })
            {
                return true;
            }

            current = current.GetVisualParent();
        }

        return false;
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private async void BrowseFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select working folder",
            AllowMultiple = false
        });

        var first = folders.FirstOrDefault();
        if (first is not null)
        {
            ViewModel.NewAgentFolder = first.Path.LocalPath;
        }
    }
}
