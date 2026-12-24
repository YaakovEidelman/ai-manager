using System.Collections.ObjectModel;
using AiManager.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class RawJsonInspectorViewModel : ObservableObject
{
    private int _formatVersion;
    private bool _suppressFilterRefresh;
    private AgentViewModel? _sourceAgent;
    private SubagentViewModel? _sourceSubagent;

    public ObservableCollection<RawJsonEntry> FilteredEntries { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _title = "raw json";

    [ObservableProperty]
    private string _summary = string.Empty;

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterAssistant))]
    [NotifyPropertyChangedFor(nameof(IsFilterResult))]
    [NotifyPropertyChangedFor(nameof(IsFilterSystem))]
    [NotifyPropertyChangedFor(nameof(IsFilterUser))]
    [NotifyPropertyChangedFor(nameof(IsFilterControl))]
    private string _categoryFilter = "all";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedEntry))]
    [NotifyPropertyChangedFor(nameof(SelectedCopyText))]
    private RawJsonEntry? _selectedEntry;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FormatToggleLabel))]
    [NotifyPropertyChangedFor(nameof(SelectedCopyText))]
    private bool _isPretty = true;

    [ObservableProperty]
    private string _selectedDisplayText = string.Empty;

    [ObservableProperty]
    private bool _isSelectedLoading;

    [ObservableProperty]
    private bool _isSelectedTruncated;

    [ObservableProperty]
    private bool _showFullPayload;

    [ObservableProperty]
    private string _selectedTruncatedHint = string.Empty;

    public bool HasSelectedEntry => SelectedEntry is not null;
    public string SelectedCopyText => SelectedEntry is null
        ? string.Empty
        : IsPretty ? SelectedEntry.PrettyJson : SelectedEntry.RawJson;
    public string FormatToggleLabel => IsPretty ? "pretty" : "raw";
    public bool IsFilterAll => string.Equals(CategoryFilter, "all", StringComparison.Ordinal);
    public bool IsFilterAssistant => string.Equals(CategoryFilter, "assistant", StringComparison.Ordinal);
    public bool IsFilterResult => string.Equals(CategoryFilter, "result", StringComparison.Ordinal);
    public bool IsFilterSystem => string.Equals(CategoryFilter, "system", StringComparison.Ordinal);
    public bool IsFilterUser => string.Equals(CategoryFilter, "user", StringComparison.Ordinal);
    public bool IsFilterControl => string.Equals(CategoryFilter, "control", StringComparison.Ordinal);

    partial void OnSearchTextChanged(string value)
    {
        if (!_suppressFilterRefresh)
        {
            RefreshFilter();
        }
    }

    partial void OnCategoryFilterChanged(string value)
    {
        if (!_suppressFilterRefresh)
        {
            RefreshFilter();
        }
    }

    partial void OnSelectedEntryChanged(RawJsonEntry? oldValue, RawJsonEntry? newValue)
    {
        if (oldValue is not null)
        {
            oldValue.IsSelected = false;
        }

        if (newValue is not null)
        {
            newValue.IsSelected = true;
        }

        ShowFullPayload = false;
        UpdateSelectedDisplay();
    }

    partial void OnIsPrettyChanged(bool value)
    {
        UpdateSelectedDisplay();
    }

    public void Open(AgentViewModel? agent, SubagentViewModel? subagent, RawJsonEntry? initialEntry = null)
    {
        if (subagent is null && agent is null)
        {
            return;
        }

        AttachSource(agent, subagent);
        Title = subagent is not null
            ? $"raw json · {subagent.HeaderName}"
            : $"raw json · {agent!.HeaderName}";
        _suppressFilterRefresh = true;
        try
        {
            SearchText = string.Empty;
            CategoryFilter = "all";
        }
        finally
        {
            _suppressFilterRefresh = false;
        }

        RefreshFilter(initialEntry ?? GetCurrentSource().LastOrDefault());
        IsOpen = true;
    }

    [RelayCommand]
    public void Close()
    {
        IsOpen = false;
        _formatVersion++;
        DetachSource();
        FilteredEntries.Clear();
        SelectedEntry = null;
    }

    [RelayCommand]
    public void SetCategoryFilter(string category)
    {
        CategoryFilter = string.IsNullOrWhiteSpace(category) ? "all" : category.Trim().ToLowerInvariant();
    }

    [RelayCommand]
    public void ToggleFormat()
    {
        IsPretty = !IsPretty;
    }

    [RelayCommand]
    public void ShowFull()
    {
        ShowFullPayload = true;
        UpdateSelectedDisplay();
    }

    public void SelectEntry(RawJsonEntry entry)
    {
        SelectedEntry = entry;
    }

    public void SelectAdjacent(int delta)
    {
        if (FilteredEntries.Count <= 1)
        {
            return;
        }

        var currentIdx = SelectedEntry is not null ? FilteredEntries.IndexOf(SelectedEntry) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + FilteredEntries.Count) % FilteredEntries.Count;
        SelectedEntry = FilteredEntries[nextIdx];
    }

    public void DetachSource()
    {
        if (_sourceAgent is not null)
        {
            _sourceAgent.RawJsonEntryAdded -= OnEntryAdded;
            _sourceAgent = null;
        }

        if (_sourceSubagent is not null)
        {
            _sourceSubagent.RawJsonEntryAdded -= OnEntryAdded;
            _sourceSubagent = null;
        }
    }

    public void ClearIfAgent(AgentViewModel agent)
    {
        if (ReferenceEquals(_sourceAgent, agent) || ReferenceEquals(_sourceSubagent?.Parent, agent))
        {
            Close();
        }
    }

    private void AttachSource(AgentViewModel? agent, SubagentViewModel? sub)
    {
        DetachSource();
        _sourceAgent = agent;
        _sourceSubagent = sub;
        if (_sourceAgent is not null)
        {
            _sourceAgent.RawJsonEntryAdded += OnEntryAdded;
        }

        if (_sourceSubagent is not null)
        {
            _sourceSubagent.RawJsonEntryAdded += OnEntryAdded;
        }
    }

    private void OnEntryAdded(RawJsonEntry entry)
    {
        if (!IsOpen)
        {
            return;
        }

        var category = CategoryFilter;
        var query = SearchText.Trim();
        if (MatchesFilter(entry, category, query))
        {
            entry.IsSelected = false;
            FilteredEntries.Add(entry);
            while (FilteredEntries.Count > 500)
            {
                FilteredEntries.RemoveAt(0);
            }
        }

        UpdateSummary(GetCurrentSource());

        if (SelectedEntry is null && FilteredEntries.Count > 0)
        {
            SelectedEntry = FilteredEntries[^1];
        }
    }

    private IReadOnlyList<RawJsonEntry> GetCurrentSource()
    {
        if (_sourceSubagent is not null)
        {
            return _sourceSubagent.RawJsonEntries;
        }

        if (_sourceAgent is not null)
        {
            return _sourceAgent.RawJsonEntries;
        }

        return [];
    }

    private void RefreshFilter(RawJsonEntry? preferredSelection = null)
    {
        var source = GetCurrentSource();
        var category = CategoryFilter;
        var query = SearchText.Trim();
        var currentSelected = preferredSelection ?? SelectedEntry;

        FilteredEntries.Clear();
        foreach (var entry in source)
        {
            if (!MatchesFilter(entry, category, query))
            {
                continue;
            }

            entry.IsSelected = false;
            FilteredEntries.Add(entry);
        }

        UpdateSummary(source);

        var nextSelection = currentSelected is not null && FilteredEntries.Contains(currentSelected)
            ? currentSelected
            : FilteredEntries.LastOrDefault();

        if (!ReferenceEquals(SelectedEntry, nextSelection))
        {
            SelectedEntry = nextSelection;
        }
        else if (nextSelection is not null)
        {
            nextSelection.IsSelected = true;
            UpdateSelectedDisplay();
        }
        else
        {
            UpdateSelectedDisplay();
        }
    }

    private static bool MatchesFilter(RawJsonEntry entry, string category, string query)
    {
        if (!string.Equals(category, "all", StringComparison.Ordinal) &&
            !string.Equals(entry.FilterCategory, category, StringComparison.Ordinal))
        {
            return false;
        }

        return entry.MatchesSearch(query);
    }

    private void UpdateSummary(IReadOnlyList<RawJsonEntry> source)
    {
        var llmCount = 0;
        for (var i = 0; i < source.Count; i++)
        {
            if (source[i].IsLlmOutput)
            {
                llmCount++;
            }
        }

        Summary = FilteredEntries.Count == source.Count
            ? $"{source.Count} events · {llmCount} llm outputs"
            : $"{FilteredEntries.Count} of {source.Count} events · {llmCount} llm outputs";
    }

    private void UpdateSelectedDisplay()
    {
        var version = ++_formatVersion;
        var entry = SelectedEntry;
        if (entry is null)
        {
            SelectedDisplayText = string.Empty;
            IsSelectedLoading = false;
            IsSelectedTruncated = false;
            SelectedTruncatedHint = string.Empty;
            return;
        }

        var pretty = IsPretty;
        var showFull = ShowFullPayload;
        if (!pretty || !entry.IsLargePayload || entry.IsPrettyCached)
        {
            var full = pretty ? entry.PrettyJson : entry.RawJson;
            ApplySelectedText(entry, full, showFull);
            IsSelectedLoading = false;
            return;
        }

        IsSelectedLoading = true;
        IsSelectedTruncated = false;
        SelectedTruncatedHint = string.Empty;
        SelectedDisplayText = $"formatting {entry.SizeLabel} json...";
        _ = FormatSelectedAsync(entry, version);
    }

    private async Task FormatSelectedAsync(RawJsonEntry entry, int version)
    {
        var formatted = await Task.Run(() => entry.PrettyJson);
        if (version != _formatVersion || !ReferenceEquals(SelectedEntry, entry))
        {
            return;
        }

        ApplySelectedText(entry, formatted, ShowFullPayload);
        IsSelectedLoading = false;
    }

    private void ApplySelectedText(RawJsonEntry entry, string fullText, bool showFull)
    {
        if (showFull)
        {
            SelectedDisplayText = fullText;
            IsSelectedTruncated = false;
            SelectedTruncatedHint = string.Empty;
            return;
        }

        var (displayText, isTruncated) = RawJsonEntry.SliceForDisplay(fullText);
        SelectedDisplayText = displayText;
        IsSelectedTruncated = isTruncated;
        SelectedTruncatedHint = isTruncated
            ? $"showing first {RawJsonEntry.DefaultDisplayCharLimit / 1024} KB of {entry.SizeLabel} · copy copies full json"
            : string.Empty;
    }
}
