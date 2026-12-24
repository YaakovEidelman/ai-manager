using AiManager.Models;
using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AiManager.Views.Modals;

public partial class SearchModalView : UserControl
{
    public SearchModalView()
    {
        InitializeComponent();
    }

    private MainViewModel? ViewModel => DataContext as MainViewModel;

    public void FocusSearchInput()
    {
        ChatSearchInput.Focus();
        ChatSearchInput.SelectAll();
    }

    public void BringResultIntoView(object item)
    {
        (SearchResultsList.ContainerFromItem(item) as Control)?.BringIntoView();
    }

    private void Backdrop_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (ReferenceEquals(e.Source, sender))
        {
            ViewModel?.CloseSearchModal();
        }
    }

    private void ModalCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        e.Handled = true;
    }

    private void SearchResultRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChatSearchResultItem item } && ViewModel is not null)
        {
            ViewModel.SelectSearchResult(item);
        }
    }

    private void SearchResultRow_DoubleTapped(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: ChatSearchResultItem item } && ViewModel is not null)
        {
            ViewModel.SelectSearchResult(item);
            _ = ViewModel.JumpToSelectedSearchResultAsync();
        }
    }
}
