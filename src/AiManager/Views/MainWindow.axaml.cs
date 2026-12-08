using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace AiManager.Views;

public sealed partial class MainWindow : Window
{
    private MainViewModel? _subscribedViewModel;
    private bool _scrollQueued;
    private bool _forceScroll;

    public MainWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        DataContextChanged += OnDataContextChanged;
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedViewModel is not null)
        {
            _subscribedViewModel.FocusPermissionRequested -= OnFocusPermissionRequested;
            _subscribedViewModel.FocusInputRequested -= OnFocusInputRequested;
            _subscribedViewModel.ScrollToBottomRequested -= OnScrollToBottomRequested;
            _subscribedViewModel = null;
        }

        if (ViewModel is null)
        {
            return;
        }

        _subscribedViewModel = ViewModel;
        _subscribedViewModel.FocusPermissionRequested += OnFocusPermissionRequested;
        _subscribedViewModel.FocusInputRequested += OnFocusInputRequested;
        _subscribedViewModel.ScrollToBottomRequested += OnScrollToBottomRequested;
    }

    private void OnFocusPermissionRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            var card = ConversationScroll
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
            }
        }, DispatcherPriority.Background);
    }

    private void OnScrollToBottomRequested(bool force)
    {
        if (force)
        {
            _forceScroll = true;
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

            if (shouldForce || ConversationScroll.Offset.Y >= ConversationScroll.ScrollBarMaximum.Y - 80)
            {
                ConversationScroll.ScrollToEnd();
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

        var shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);

        if (vm.Keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.Global, out var globalAction))
        {
            if (globalAction == AppAction.InterruptOrCancel)
            {
                if (HandleCancelOrInterrupt(vm))
                {
                    e.Handled = true;
                    return;
                }
            }
            else if (TryExecuteGlobalAction(vm, globalAction))
            {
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
            if (e.Key == Key.Enter && !shift)
            {
                _ = vm.CreateAgentAsync();
                e.Handled = true;
            }
            else if (e.Key == Key.Enter && shift && NewAgentMessageInput.IsFocused)
            {
                InsertNewline(NewAgentMessageInput);
                e.Handled = true;
            }

            return;
        }

        if (MessageInput.IsFocused && vm.IsSlashPopupOpen)
        {
            if (e.Key == Key.Up)
            {
                vm.MoveSlashSelection(-1);
                e.Handled = true;
                return;
            }

            if (e.Key == Key.Down)
            {
                vm.MoveSlashSelection(1);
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

        if (MessageInput.IsFocused && e.Key == Key.Enter)
        {
            if (shift)
            {
                InsertNewline(MessageInput);
            }
            else
            {
                _ = vm.SendInputAsync();
            }

            e.Handled = true;
            return;
        }

        if (!MessageInput.IsFocused)
        {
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

        if (vm.IsSlashPopupOpen)
        {
            vm.IsSlashPopupOpen = false;
            return true;
        }

        if (MessageInput.IsFocused && vm.SelectedAgent is not { IsWorking: true })
        {
            Focus();
            return true;
        }

        return false;
    }

    private bool TryExecuteGlobalAction(MainViewModel vm, AppAction action)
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
                if (vm.SelectedAgent is not null)
                {
                    MessageInput.Focus();
                }
                return true;

            case AppAction.ExpandAllTools:
                vm.SelectedAgent?.SetAllToolGroupsExpanded(true);
                return true;

            case AppAction.CollapseAllTools:
                vm.SelectedAgent?.SetAllToolGroupsExpanded(false);
                return true;

            case AppAction.RemoveAgent:
                _ = vm.DeleteSelectedAgentAsync();
                return true;

            default:
                return false;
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
        if (sender is Border { DataContext: AgentViewModel agent } && ViewModel is not null)
        {
            ViewModel.SelectedAgent = agent;
            if (agent.PendingPermission is { IsResolved: false })
            {
                Focus();
            }
            else
            {
                MessageInput.Focus();
            }
        }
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
        ViewModel.ClosePalette();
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
