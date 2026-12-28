using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.VisualTree;

namespace AiManager.Views.Modals;

public partial class CommandPaletteModalView : UserControl
{
    public CommandPaletteModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public void FocusSearchInput() => PaletteSearchInput.Focus();

    public void ScrollSelectedIntoView()
    {
        if (PaletteList.SelectedItem is not null)
        {
            PaletteList.ScrollIntoView(PaletteList.SelectedItem);
        }
    }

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
        if (e.InitialPressMouseButton != MouseButton.Left ||
            (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>() is null)
        {
            return;
        }

        ViewModel?.ExecuteSelectedPaletteItem();
    }
}
