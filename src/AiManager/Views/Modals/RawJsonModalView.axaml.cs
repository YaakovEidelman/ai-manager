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

    private RawJsonInspectorViewModel? ViewModel => DataContext as RawJsonInspectorViewModel;

    public bool IsSearchFocused => RawJsonSearchInput.IsFocused;

    public void ScrollEntryIntoView(object entry) => RawJsonEntryList.ScrollIntoView(entry);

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
}
