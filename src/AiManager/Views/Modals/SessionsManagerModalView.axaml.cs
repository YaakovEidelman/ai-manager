using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace AiManager.Views.Modals;

public partial class SessionsManagerModalView : UserControl
{
    public SessionsManagerModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public bool IsSearchFocused => SessionsSearchInput.IsFocused;
    public bool IsEditNameFocused => SessionEditNameInput.IsFocused;
    public bool IsEditDescriptionFocused => SessionEditDescriptionInput.IsFocused;
    public TextBox EditDescriptionBox => SessionEditDescriptionInput;

    public void FocusSearchInput() => SessionsSearchInput.Focus();
    public void FocusEditNameInput() => SessionEditNameInput.Focus();

    public void ScrollSessionIntoView(SessionItemViewModel session)
    {
        SessionsList.ScrollIntoView(session);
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
}
