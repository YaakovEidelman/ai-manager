using AiManager.Models;
using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AiManager.Views.Modals;

public partial class SettingsModalView : UserControl
{
    public SettingsModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public void FocusShortcutsSearch()
    {
        ShortcutsSearchInput.Focus();
    }

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            ViewModel?.CloseSettings();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void ShortcutAssign_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ShortcutItem item } && ViewModel is not null)
        {
            TopLevel.GetTopLevel(this)?.Focus();
            ViewModel.BeginShortcutCapture(item);
        }
    }

    private void ShortcutClear_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ShortcutItem item } && ViewModel is not null)
        {
            ViewModel.ClearShortcut(item);
        }
    }

    private void ShortcutReset_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ShortcutItem item } && ViewModel is not null)
        {
            ViewModel.ResetShortcut(item);
        }
    }
}
