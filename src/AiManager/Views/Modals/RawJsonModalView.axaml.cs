using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;

namespace AiManager.Views.Modals;

public partial class RawJsonModalView : UserControl
{
    public RawJsonModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public bool IsSearchFocused => RawJsonSearchInput.IsFocused;

    public void ScrollEntryIntoView(object entry) => RawJsonEntryList.ScrollIntoView(entry);

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            ViewModel?.CloseRawJsonModal();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }
}
