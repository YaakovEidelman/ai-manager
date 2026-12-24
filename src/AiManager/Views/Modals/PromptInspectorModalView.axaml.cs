using AiManager.Models;
using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace AiManager.Views.Modals;

public partial class PromptInspectorModalView : UserControl
{
    public PromptInspectorModalView()
    {
        InitializeComponent();
    }

    private PromptInspectorViewModel? ViewModel => DataContext as PromptInspectorViewModel;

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

    private void PromptSourceRow_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PromptSourceItem source } && ViewModel is not null)
        {
            ViewModel.SelectSource(source);
        }
    }
}
