using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AiManager.Views.Modals;

public partial class CommandPaletteModalView : UserControl
{
    public CommandPaletteModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public void FocusSearchInput() => PaletteSearchInput.Focus();

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        ViewModel?.ClosePalette();
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void PaletteList_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        ViewModel?.ExecuteSelectedPaletteItem();
    }
}
