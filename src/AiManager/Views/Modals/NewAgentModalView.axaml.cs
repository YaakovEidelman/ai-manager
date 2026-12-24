using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;

namespace AiManager.Views.Modals;

public partial class NewAgentModalView : UserControl
{
    public NewAgentModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public bool IsEnvFocused => NewAgentEnvInput.IsFocused;

    public void FocusNameInput() => NewAgentNameInput.Focus();

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ViewModel?.CloseNewAgent();
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private async void BrowseFolder_Click(object? sender, RoutedEventArgs e)
    {
        if (ViewModel is null || TopLevel.GetTopLevel(this) is not { StorageProvider: { } storage })
        {
            return;
        }

        var folders = await storage.OpenFolderPickerAsync(new FolderPickerOpenOptions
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
