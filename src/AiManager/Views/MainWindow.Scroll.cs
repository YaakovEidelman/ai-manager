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

            slot.PendingProgrammaticScrollToEnd = true;
            slot.PendingProgrammaticOffsetY = null;
            slot.Scroll.ScrollToEnd();
        }
        finally
        {
            _programmaticScrollDepth--;
        }
    }

    private const int SmoothScrollIdleGraceFrames = 8;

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
        _smoothScrollIdleFrames = 0;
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
        _smoothScrollIdleFrames = 0;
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
            _smoothScrollIdleFrames++;
            if (_smoothScrollIdleFrames >= SmoothScrollIdleGraceFrames)
            {
                StopSmoothScroll();
                return;
            }

            _smoothScrollFramePending = true;
            RequestAnimationFrame(OnSmoothScrollFrame);
            return;
        }

        _smoothScrollIdleFrames = 0;
        var nextY = ConversationScrollState.ComputeNextSmoothScrollY(currentY, targetY, dt);
        if (targetY - nextY <= 0.5)
        {
            nextY = targetY;
        }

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

}
