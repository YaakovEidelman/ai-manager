using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AiManager.Views.Modals;

public partial class EditAgentModalView : UserControl
{
    public EditAgentModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public bool IsEnvFocused => EditAgentEnvInput.IsFocused;
    public bool IsDescriptionFocused => EditAgentDescriptionInput.IsFocused;
    public TextBox DescriptionBox => EditAgentDescriptionInput;

    public void FocusNameInput() => EditAgentNameInput.Focus();

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ViewModel?.CloseEditAgent();
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }
}
