using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AiManager.Views.Modals;

public partial class HostModalView : UserControl
{
    public HostModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            ViewModel?.CloseHostModal();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }
}
