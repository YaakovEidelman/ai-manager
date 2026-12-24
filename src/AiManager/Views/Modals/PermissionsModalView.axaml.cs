using AiManager.Models;
using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AiManager.Views.Modals;

public partial class PermissionsModalView : UserControl
{
    public PermissionsModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public bool IsRuleInputFocused => PermissionRuleInput.IsFocused;

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            ViewModel?.ClosePermissionsModal();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void ReplaceConflict_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermissionConflictItem conflict } && ViewModel is not null)
        {
            ViewModel.ReplaceConflictWithAllow(conflict);
        }
    }

    private void RemoveConflictDeny_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermissionConflictItem conflict } && ViewModel is not null)
        {
            ViewModel.RemovePermissionRule(conflict.DenyRule);
        }
    }

    private void RemoveConflictAllow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermissionConflictItem conflict } && ViewModel is not null)
        {
            ViewModel.RemovePermissionRule(conflict.AllowRule);
        }
    }

    private void AddBlockedExact_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BlockedPermissionItemViewModel item } && ViewModel is not null)
        {
            ViewModel.AddPermissionRuleToSelectedScope(item.ExactRule, PermissionRuleKind.Allow);
        }
    }

    private void AddBlockedBroad_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BlockedPermissionItemViewModel item } &&
            item.HasBroadRule &&
            ViewModel is not null)
        {
            ViewModel.AddPermissionRuleToSelectedScope(item.BroadRule!, PermissionRuleKind.Allow);
        }
    }

    private void ReplaceBlockedDeny_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: BlockedPermissionItemViewModel item } && ViewModel is not null)
        {
            ViewModel.ReplaceBlockedDenyWithAllow(item);
        }
    }

    private void RemovePermissionRule_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PermissionRuleEntry rule } && ViewModel is not null)
        {
            ViewModel.RemovePermissionRule(rule);
        }
    }
}
