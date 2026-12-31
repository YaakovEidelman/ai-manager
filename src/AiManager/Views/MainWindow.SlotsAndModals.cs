using System.Collections.ObjectModel;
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
        slot.DisplayWindow.Dispose();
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
        ObservableCollection<ConversationItem>? itemsSource,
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
        _isJumpingToDot = false;
        _jumpVersion++;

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

            var newSlot = CreateConversationSlot(owner, isSubagent, itemsSource, scrollState);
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

    private static string FormatLoadEarlierLabel(int hiddenCount) =>
        hiddenCount == 1
            ? "show 1 earlier message"
            : $"show earlier messages ({hiddenCount} hidden)";

    private static void UpdateLoadEarlierButton(ConversationViewSlot slot)
    {
        slot.LoadEarlierButton.IsVisible = slot.DisplayWindow.HasHiddenItems;
        if (slot.DisplayWindow.HasHiddenItems)
        {
            slot.LoadEarlierButton.Content = FormatLoadEarlierLabel(slot.DisplayWindow.HiddenCount);
        }
    }

    private void PrependOlderMessagesPreservingScroll(
        ConversationViewSlot slot,
        int batchSize = ConversationDisplayWindow.DefaultLoadMoreBatchSize)
    {
        if (slot.IsLoadingEarlier || !slot.DisplayWindow.HasHiddenItems)
        {
            return;
        }

        slot.IsLoadingEarlier = true;
        _programmaticScrollDepth++;
        try
        {
            var oldExtent = slot.Scroll.Extent.Height;
            var oldOffset = slot.Scroll.Offset.Y;
            var added = slot.DisplayWindow.LoadMore(batchSize);
            if (added > 0)
            {
                UpdateLoadEarlierButton(slot);
                slot.Scroll.UpdateLayout();
                var delta = Math.Max(0, slot.Scroll.Extent.Height - oldExtent);
                var targetOffset = oldOffset + delta;
                slot.PendingProgrammaticOffsetY = targetOffset;
                slot.PendingProgrammaticScrollToEnd = false;
                slot.Scroll.Offset = new Vector(slot.Scroll.Offset.X, targetOffset);
                if (_keyboardScrollActive && ReferenceEquals(_keyboardScrollTargetSlot, slot))
                {
                    _keyboardScrollTargetY += delta;
                }
                if (GetOwnerScrollState(slot.Owner) is { } state && !state.IsPinnedToBottom)
                {
                    state.UnpinAt(slot.Scroll.Offset.Y, slot.BottomSpacer.Height);
                    state.SavedWindowStartIndex = slot.DisplayWindow.StartIndex;
                }
            }
        }
        finally
        {
            _programmaticScrollDepth--;
            slot.IsLoadingEarlier = false;
        }
    }

    private ConversationViewSlot CreateConversationSlot(
        object owner,
        bool isSubagent,
        ObservableCollection<ConversationItem> itemsSource,
        ConversationScrollState scrollState)
    {
        var itemsPanelTemplate = this.TryFindResource("ConversationItemsPanel", out var resource) &&
                                 resource is ITemplate<Panel?> panelTemplate
            ? panelTemplate
            : null;

        int? initialStart = !scrollState.IsPinnedToBottom ? scrollState.SavedWindowStartIndex : null;
        var displayWindow = new ConversationDisplayWindow(
            itemsSource,
            ConversationDisplayWindow.DefaultInitialTailCount,
            initialStart);

        var itemsControl = new ItemsControl
        {
            ItemsSource = displayWindow.VisibleItems,
            Margin = new Thickness(44, 22, 52, 22),
            MaxWidth = 820,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        if (itemsPanelTemplate is not null)
        {
            itemsControl.ItemsPanel = itemsPanelTemplate;
        }

        var loadEarlierBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Margin = new Thickness(0, 14, 0, 0),
            FontSize = 11.5,
            IsVisible = displayWindow.HasHiddenItems,
            Content = FormatLoadEarlierLabel(displayWindow.HiddenCount)
        };
        loadEarlierBtn.Classes.Add("btn-subtle");

        var bottomSpacer = new Border
        {
            Height = 0,
            IsHitTestVisible = false
        };

        var stack = new StackPanel();
        stack.Children.Add(loadEarlierBtn);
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
            displayWindow,
            loadEarlierBtn,
            selection,
            ++_slotTickCounter);

        loadEarlierBtn.Click += (_, _) => PrependOlderMessagesPreservingScroll(slot);
        displayWindow.HiddenCountChanged += () => UpdateLoadEarlierButton(slot);
        displayWindow.TailRebuilt += () =>
        {
            var currentVersion = isSubagent ? _subagentSwitchVersion : _agentSwitchVersion;
            if (IsSlotStillCurrent(slot, currentVersion, isSubagent))
            {
                RestoreColdSlotScroll(slot, scrollState, currentVersion, isSubagent);
            }
        };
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
                    slot.PendingProgrammaticScrollToEnd = true;
                    slot.PendingProgrammaticOffsetY = null;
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
                slot.PendingProgrammaticOffsetY = targetY;
                slot.PendingProgrammaticScrollToEnd = false;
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
        if (_isSwitchingSlot || !slot.Scroll.IsVisible)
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
            slot.PendingProgrammaticScrollToEnd = false;
            slot.PendingProgrammaticOffsetY = null;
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

        var isOwnProgrammatic =
            (slot.PendingProgrammaticScrollToEnd && e.OffsetDelta.Y >= -0.5 && slot.Scroll.Offset.Y >= slot.Scroll.ScrollBarMaximum.Y - 4.0) ||
            (slot.PendingProgrammaticOffsetY is double progY && Math.Abs(slot.Scroll.Offset.Y - progY) <= 2.5);
        if (isOwnProgrammatic)
        {
            slot.PendingProgrammaticScrollToEnd = false;
            slot.PendingProgrammaticOffsetY = null;
            QueueActiveDotUpdate(slot.IsSubagent);
            return;
        }

        var isLayoutShrinkClamp = e.OffsetDelta.Y < -0.5 &&
            (e.ExtentDelta.Y < -0.5 || e.ViewportDelta.Y > 0.5) &&
            slot.BottomSpacer.Height <= 0.5 &&
            slot.Scroll.Offset.Y >= slot.Scroll.ScrollBarMaximum.Y - ConversationScrollState.BottomSnapTolerance &&
            GetOwnerScrollState(slot.Owner) is { IsPinnedToBottom: true };

        var isOwnSmoothStep = (_smoothScrollActive && ReferenceEquals(_smoothScrollTargetSlot, slot) && e.OffsetDelta.Y >= -0.5) ||
            (_pendingSmoothScrollOffsetY is double expectedY &&
             e.OffsetDelta.Y >= -0.5 &&
             (Math.Abs(slot.Scroll.Offset.Y - expectedY) <= 4.0 ||
              slot.Scroll.Offset.Y >= slot.Scroll.ScrollBarMaximum.Y - 4.0));
        if (isOwnSmoothStep)
        {
            _pendingSmoothScrollOffsetY = null;
        }
        else if (Math.Abs(e.OffsetDelta.Y) > 0.5 && !isLayoutShrinkClamp)
        {
            slot.PendingProgrammaticScrollToEnd = false;
            slot.PendingProgrammaticOffsetY = null;
            slot.UserScrolledManually = true;
        }

        if (GetOwnerScrollState(slot.Owner) is { } state)
        {
            if (slot.HasCompletedInitialLayout)
            {
                var shouldFollowBottom = state.ApplyScrollDelta(
                    e.OffsetDelta.Y,
                    e.ExtentDelta.Y,
                    slot.Scroll.Offset.Y,
                    slot.Scroll.ScrollBarMaximum.Y,
                    slot.BottomSpacer.Height,
                    e.ViewportDelta.Y);
                if (!state.IsPinnedToBottom)
                {
                    StopSmoothScroll();
                }
                else if (shouldFollowBottom)
                {
                    StartSmoothScrollToBottom(slot);
                }
            }
            else if (!slot.UserScrolledManually &&
                     state.IsPinnedToBottom &&
                     slot.BottomSpacer.Height <= 0.5 &&
                     e.ExtentDelta.Y > 0.5 &&
                     slot.Scroll.ScrollBarMaximum.Y > slot.Scroll.Offset.Y + 0.5)
            {
                ScrollSlotToBottomProgrammatically(slot, forceLayout: false);
            }
        }

        QueueActiveDotUpdate(slot.IsSubagent);

        if (slot.HasCompletedInitialLayout &&
            slot.UserScrolledManually &&
            e.OffsetDelta.Y < -0.5 &&
            !slot.IsLoadingEarlier &&
            slot.DisplayWindow.HasHiddenItems &&
            slot.Scroll.Offset.Y <= 360 &&
            GetOwnerScrollState(slot.Owner) is not { IsPinnedToBottom: true })
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (slot.Scroll.IsVisible &&
                    slot.UserScrolledManually &&
                    !slot.IsLoadingEarlier &&
                    slot.DisplayWindow.HasHiddenItems &&
                    slot.Scroll.Offset.Y <= 360 &&
                    GetOwnerScrollState(slot.Owner) is not { IsPinnedToBottom: true })
                {
                    PrependOlderMessagesPreservingScroll(slot);
                }
            }, DispatcherPriority.Background);
        }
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
            ConversationDisplayWindow displayWindow,
            Button loadEarlierButton,
            ConversationSelectionCoordinator selection,
            long lastUsedTick)
        {
            Owner = owner;
            IsSubagent = isSubagent;
            Scroll = scroll;
            ItemsControl = itemsControl;
            BottomSpacer = bottomSpacer;
            DisplayWindow = displayWindow;
            LoadEarlierButton = loadEarlierButton;
            Selection = selection;
            LastUsedTick = lastUsedTick;
        }

        public object Owner { get; }
        public bool IsSubagent { get; }
        public ScrollViewer Scroll { get; }
        public ItemsControl ItemsControl { get; }
        public Border BottomSpacer { get; }
        public ConversationDisplayWindow DisplayWindow { get; }
        public Button LoadEarlierButton { get; }
        public ConversationSelectionCoordinator Selection { get; }
        public long LastUsedTick { get; set; }
        public bool HasCompletedInitialLayout { get; set; }
        public bool UserScrolledManually { get; set; }
        public bool IsLoadingEarlier { get; set; }
        public double? PendingProgrammaticOffsetY { get; set; }
        public bool PendingProgrammaticScrollToEnd { get; set; }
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
        if (e.InitialPressMouseButton != MouseButton.Left ||
            (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is null)
        {
            return;
        }

        if (ViewModel is not null)
        {
            ViewModel.AcceptSelectedSlashCommand();
            MessageInput.Focus();
            MessageInput.CaretIndex = ViewModel.InputText.Length;
        }
    }

    private void MentionList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (e.InitialPressMouseButton != MouseButton.Left ||
            (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is null)
        {
            return;
        }

        if (ViewModel is not null)
        {
            var caret = ViewModel.AcceptSelectedMention();
            MessageInput.Focus();
            MessageInput.CaretIndex = caret;
        }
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
            Dispatcher.UIThread.Post(() => EnsureSessionsManagerModal().FocusSearchInput(), DispatcherPriority.Background);
        }
    }

    private void OpenPermissions_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.OpenPermissionsDashboard();
    }

    private void SidebarSettings_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.OpenSettings();
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }
}
