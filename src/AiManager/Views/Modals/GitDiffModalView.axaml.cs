using AiManager.Services;
using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AiManager.Views.Modals;

public partial class GitDiffModalView : UserControl
{
    public GitDiffModalView()
    {
        InitializeComponent();
    }

    private GitDiffViewModel? ViewModel => DataContext as GitDiffViewModel;

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            ViewModel?.Close();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private async void FileRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChangedFileItem file } && ViewModel is not null)
        {
            await ViewModel.SelectFileAsync(file);
        }
    }
}
