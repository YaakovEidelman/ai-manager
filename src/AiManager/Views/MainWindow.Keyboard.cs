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
                EnsureCommandPaletteModal().ScrollSelectedIntoView();
                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                vm.MovePaletteSelection(1);
                EnsureCommandPaletteModal().ScrollSelectedIntoView();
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
            if (_newAgentModal is { IsEnvFocused: true } && !(e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.Key == Key.Enter))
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
            else if (_editAgentModal is { IsEnvFocused: true })
            {
                return;
            }
            else if (e.Key == Key.Enter && !shift)
            {
                vm.SaveEditAgent();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && shift && _editAgentModal is { IsDescriptionFocused: true } editModal)
            {
                InsertNewline(editModal.DescriptionBox);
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
                    _searchModal?.BringResultIntoView(selectedMatch);
                }

                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                vm.SelectAdjacentSearchResult(1);
                if (vm.SelectedSearchResult is { } selectedMatch)
                {
                    _searchModal?.BringResultIntoView(selectedMatch);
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
            if (_rawJsonModal is not { IsSearchFocused: true })
            {
                if (e.Key == Key.Up)
                {
                    vm.SelectAdjacentRawJsonEntry(-1);
                    if (vm.SelectedRawJsonEntry is { } selectedEntry)
                    {
                        _rawJsonModal?.ScrollEntryIntoView(selectedEntry);
                    }

                    e.Handled = true;
                }
                else if (e.Key == Key.Down)
                {
                    vm.SelectAdjacentRawJsonEntry(1);
                    if (vm.SelectedRawJsonEntry is { } selectedEntry)
                    {
                        _rawJsonModal?.ScrollEntryIntoView(selectedEntry);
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
            if (_permissionsModal is { IsRuleInputFocused: true } && e.Key == Key.Enter)
            {
                vm.AddCustomAllowRule();
                e.Handled = true;
            }
            else if (_permissionsModal is not { IsRuleInputFocused: true } &&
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

        if (vm.GitDiff.IsOpen)
        {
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
            _voiceHoldSideChat = null;
            _ = activeScVoice.Voice.CancelAsync();
            return true;
        }

        if (vm.Voice.IsActive)
        {
            _mainVoiceHoldKeyDown = false;
            _voiceHoldSideChat = null;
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

        if (vm.GitDiff.IsOpen)
        {
            vm.GitDiff.Close();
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

            if (_sessionsManagerModal is { IsSearchFocused: true } && !string.IsNullOrEmpty(vm.SessionsManager.SearchQuery))
            {
                vm.SessionsManager.SearchQuery = string.Empty;
                return true;
            }

            if (_sessionsManagerModal is { } smModal && (smModal.IsSearchFocused || smModal.IsEditNameFocused || smModal.IsEditDescriptionFocused))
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
                    Dispatcher.UIThread.Post(() => EnsureNewAgentModal().FocusNameInput(), DispatcherPriority.Background);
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
                    Dispatcher.UIThread.Post(() => EnsureCommandPaletteModal().FocusSearchInput(), DispatcherPriority.Background);
                }
                return true;

            case AppAction.JumpNextNeedsYou:
                if (hasOpenModal) return false;
                vm.JumpToNextNeedsYou();
                return true;

            case AppAction.PreviousAgent:
                if (hasOpenModal) return false;
                vm.SelectAdjacentAgent(-1);
                return true;

            case AppAction.NextAgent:
                if (hasOpenModal) return false;
                vm.SelectAdjacentAgent(1);
                return true;

            case AppAction.OpenInTerminal:
                if (hasOpenModal) return false;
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
                if (hasOpenModal) return false;
                vm.SelectedAgent?.SetAllToolGroupsExpanded(true);
                return true;

            case AppAction.CollapseAllTools:
                if (hasOpenModal) return false;
                vm.SelectedAgent?.SetAllToolGroupsExpanded(false);
                return true;

            case AppAction.RemoveAgent:
                if (hasOpenModal) return false;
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
                    Dispatcher.UIThread.Post(() => EnsureSessionsManagerModal().FocusSearchInput(), DispatcherPriority.Background);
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
                    Dispatcher.UIThread.Post(() => EnsureEditAgentModal().FocusNameInput(), DispatcherPriority.Background);
                }
                return true;

            case AppAction.ToggleSubagents:
                if (hasOpenModal) return false;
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
                if (hasOpenModal) return false;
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
                if (hasOpenModal) return false;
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
                    Dispatcher.UIThread.Post(() => EnsureSettingsModal().FocusShortcutsSearch(), DispatcherPriority.Background);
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

            case AppAction.OpenChangedFiles:
                if (vm.GitDiff.IsOpen)
                {
                    vm.GitDiff.Close();
                }
                else
                {
                    vm.OpenChangedFilesModal();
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
                            _voiceHoldSideChat = targetSideChat;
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

        var smModal = EnsureSessionsManagerModal();
        if (ctrl && e.Key == Key.A &&
            !smModal.IsSearchFocused &&
            !smModal.IsEditNameFocused &&
            !smModal.IsEditDescriptionFocused)
        {
            sm.ToggleSelectAllFiltered();
            e.Handled = true;
            return;
        }

        var isEditingMeta = smModal.IsEditNameFocused || smModal.IsEditDescriptionFocused;
        if (isEditingMeta)
        {
            if (e.Key == Key.Enter && !shift && smModal.IsEditNameFocused)
            {
                sm.SaveSelectedDetails();
                Focus();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && shift && smModal.IsEditDescriptionFocused)
            {
                InsertNewline(smModal.EditDescriptionBox);
                e.Handled = true;
            }

            return;
        }

        if (smModal.IsSearchFocused)
        {
            if (e.Key == Key.Up)
            {
                sm.MoveSelection(-1);
                if (sm.SelectedSession is not null)
                {
                    smModal.ScrollSessionIntoView(sm.SelectedSession);
                }

                e.Handled = true;
            }
            else if (e.Key == Key.Down)
            {
                sm.MoveSelection(1);
                if (sm.SelectedSession is not null)
                {
                    smModal.ScrollSessionIntoView(sm.SelectedSession);
                }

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
                smModal.ScrollSessionIntoView(sm.SelectedSession);
            }
            e.Handled = true;
            return;
        }

        if (shift && e.Key == Key.Down)
        {
            sm.MoveSelectionAndToggle(1);
            if (sm.SelectedSession is not null)
            {
                smModal.ScrollSessionIntoView(sm.SelectedSession);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Up)
        {
            sm.MoveSelection(-1);
            if (sm.SelectedSession is not null)
            {
                smModal.ScrollSessionIntoView(sm.SelectedSession);
            }
            e.Handled = true;
            return;
        }

        if (e.Key == Key.Down)
        {
            sm.MoveSelection(1);
            if (sm.SelectedSession is not null)
            {
                smModal.ScrollSessionIntoView(sm.SelectedSession);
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
                    smModal.FocusSearchInput();
                    e.Handled = true;
                    break;
                case Key.E:
                    smModal.FocusEditNameInput();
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

}
