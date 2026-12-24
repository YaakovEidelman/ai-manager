using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AiManager.Views.Modals;

public partial class ConfirmModalsView : UserControl
{
    public ConfirmModalsView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public void FocusGroupNameInput()
    {
        GroupModalNameInput.Focus();
        GroupModalNameInput.SelectAll();
    }

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!ReferenceEquals(e.Source, sender) || ViewModel is null)
        {
            return;
        }

        if (ViewModel.IsDeleteAgentConfirmOpen)
        {
            ViewModel.CancelDeleteAgent();
        }
        else if (ViewModel.IsDeleteGroupConfirmOpen)
        {
            ViewModel.CancelDeleteGroup();
        }
        else if (ViewModel.IsGroupModalOpen)
        {
            ViewModel.CloseGroupModal();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }
}
