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

    private void OpenChangedFiles_Click(object? sender, RoutedEventArgs e)
    {
        CloseToolsFlyout();
        ViewModel?.OpenChangedFilesModal();
    }

    private void OnCopyToClipboardRequested(string text)
    {
        if (Clipboard is { } clipboard && !string.IsNullOrEmpty(text))
        {
            _ = clipboard.SetTextAsync(text);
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
            Dispatcher.UIThread.Post(() => EnsureEditAgentModal().FocusNameInput(), DispatcherPriority.Background);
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
            Dispatcher.UIThread.Post(() => EnsureNewAgentModal().FocusNameInput(), DispatcherPriority.Background);
        }
    }

    private void SidebarNewAgent_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            ViewModel.OpenNewAgent();
            Dispatcher.UIThread.Post(() => EnsureNewAgentModal().FocusNameInput(), DispatcherPriority.Background);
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

    private static void EnsureItemMaterialized(ConversationViewSlot slot, ConversationItem item)
    {
        if (slot.DisplayWindow.EnsureItemIncluded(item))
        {
            UpdateLoadEarlierButton(slot);
            slot.Scroll.UpdateLayout();
        }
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

            EnsureItemMaterialized(slot, item);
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

        EnsureItemMaterialized(slot, message);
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
                var container = slot.ItemsControl.ContainerFromItem(msg);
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
        state.SavedWindowStartIndex = state.IsPinnedToBottom ? null : slot.DisplayWindow.StartIndex;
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

}
