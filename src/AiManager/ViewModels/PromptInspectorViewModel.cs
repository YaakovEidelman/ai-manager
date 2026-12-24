using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class PromptInspectorViewModel : ObservableObject
{
    private readonly Func<IReadOnlyDictionary<string, string>?> _getGlobalEnvironment;
    private readonly Func<AgentViewModel?> _getFallbackAgent;

    public PromptInspectorViewModel(
        Func<IReadOnlyDictionary<string, string>?>? getGlobalEnvironment = null,
        Func<AgentViewModel?>? getFallbackAgent = null)
    {
        _getGlobalEnvironment = getGlobalEnvironment ?? (() => null);
        _getFallbackAgent = getFallbackAgent ?? (() => null);
    }

    public ObservableCollection<PromptSourceItem> Sources { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private bool _isOpen;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Title))]
    private AgentViewModel? _targetAgent;

    [ObservableProperty]
    private PromptSourceItem? _selectedSource;

    [ObservableProperty]
    private string _summary = string.Empty;

    public string Title => TargetAgent is not null
        ? $"agent prompt & memory · {TargetAgent.HeaderName}"
        : "agent prompt & memory";

    public void Open(AgentViewModel target)
    {
        TargetAgent = target;
        Refresh();
        IsOpen = true;
    }

    [RelayCommand]
    public void Refresh()
    {
        var target = TargetAgent ?? _getFallbackAgent();
        if (target is null)
        {
            return;
        }

        var prevKey = SelectedSource is not null
            ? (SelectedSource.Title, SelectedSource.DisplayPath)
            : default((string, string)?);

        var mergedEnv = EnvVarParser.Merge(_getGlobalEnvironment(), target.Record.Environment);
        var collected = PromptInspectorService.CollectSources(
            target.WorkingDirectory,
            target.SessionId,
            target.ModelName,
            target.PermissionMode,
            target.IsBedrock,
            target.BedrockRegion,
            mergedEnv,
            target.Notes);

        Sources.Clear();
        foreach (var item in collected)
        {
            Sources.Add(item);
        }

        var totalTokens = Sources.Sum(s => s.EstimatedTokens);
        var tokStr = totalTokens >= 1000 ? $"{totalTokens / 1000.0:0.0}k" : totalTokens.ToString();
        Summary = $"{Sources.Count} sources in load order · ~{tokStr} tokens";

        PromptSourceItem? match = null;
        if (prevKey is not null)
        {
            match = Sources.FirstOrDefault(s =>
                string.Equals(s.Title, prevKey.Value.Item1, StringComparison.Ordinal) &&
                string.Equals(s.DisplayPath, prevKey.Value.Item2, StringComparison.Ordinal));
        }

        var nextSelection = match ?? Sources.FirstOrDefault();
        if (nextSelection is not null)
        {
            SelectSource(nextSelection);
        }
        else
        {
            SelectedSource = null;
        }
    }

    public void SelectSource(PromptSourceItem source)
    {
        foreach (var item in Sources)
        {
            item.IsSelected = ReferenceEquals(item, source);
        }

        SelectedSource = source;
    }

    public void SelectAdjacent(int delta)
    {
        if (Sources.Count <= 1)
        {
            return;
        }

        var currentIdx = SelectedSource is not null ? Sources.IndexOf(SelectedSource) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + Sources.Count) % Sources.Count;
        SelectSource(Sources[nextIdx]);
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
    }

    public void ClearIfAgent(AgentViewModel agent)
    {
        if (ReferenceEquals(TargetAgent, agent))
        {
            TargetAgent = null;
            SelectedSource = null;
            Sources.Clear();
            IsOpen = false;
        }
    }
}
