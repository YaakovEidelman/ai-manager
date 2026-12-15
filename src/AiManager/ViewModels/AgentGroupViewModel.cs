using System.Collections.ObjectModel;
using AiManager.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class AgentGroupViewModel : ObservableObject
{
    public AgentGroupViewModel(string name)
    {
        _name = name;
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderTitle))]
    private string _name;

    public string HeaderTitle => Name.ToUpperInvariant();

    public ObservableCollection<AgentViewModel> Agents { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandChevron))]
    private bool _isExpanded = true;

    [ObservableProperty]
    private bool _isDropTarget;

    public string ExpandChevron => IsExpanded ? "\u25be" : "\u25b8";

    public bool HasNeedsYou => Agents.Any(a => a.Status == AgentStatus.NeedsYou);

    public string CountText => Agents.Count.ToString();

    public bool IsEmpty => Agents.Count == 0;

    [RelayCommand]
    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
    }

    public void NotifySummaryChanged()
    {
        OnPropertyChanged(nameof(HasNeedsYou));
        OnPropertyChanged(nameof(CountText));
        OnPropertyChanged(nameof(IsEmpty));
    }
}
