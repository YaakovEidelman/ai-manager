using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AiManager.Views.Modals;

public partial class ShellsModalView : UserControl
{
    public ShellsModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public bool IsOutputNearBottom() =>
        ShellOutputScroll.Offset.Y >= ShellOutputScroll.ScrollBarMaximum.Y - 60;

    public void ScrollOutputToEnd() => ShellOutputScroll.ScrollToEnd();

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            ViewModel?.CloseShellsModal();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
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

    private void ClearCompletedShellsModal_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel?.ClearCompletedShellTasks();
    }
}
