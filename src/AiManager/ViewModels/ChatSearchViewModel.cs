using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class ChatSearchViewModel : ObservableObject
{
    private readonly Func<IReadOnlyList<AgentViewModel>> _getOpenAgents;
    private readonly Func<AgentViewModel?> _getSelectedAgent;
    private readonly Func<ISet<string>> _getOpenSessionIds;
    private readonly ClaudeSessionCatalog _catalog;
    private readonly Action<ChatSearchResultItem> _onJump;
    private CancellationTokenSource? _searchCts;

    public ChatSearchViewModel(
        ClaudeSessionCatalog catalog,
        Func<IReadOnlyList<AgentViewModel>> getOpenAgents,
        Func<AgentViewModel?> getSelectedAgent,
        Func<ISet<string>> getOpenSessionIds,
        Action<ChatSearchResultItem> onJump)
    {
        _catalog = catalog;
        _getOpenAgents = getOpenAgents;
        _getSelectedAgent = getSelectedAgent;
        _getOpenSessionIds = getOpenSessionIds;
        _onJump = onJump;
    }

    public ObservableCollection<ChatSearchResultItem> Results { get; } = [];

    [ObservableProperty]
    private bool _isOpen;

    [ObservableProperty]
    private string _query = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsScopeOpen))]
    [NotifyPropertyChangedFor(nameof(IsScopeCurrent))]
    [NotifyPropertyChangedFor(nameof(IsScopeHistory))]
    private string _scope = "open";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EmptyStateText))]
    private bool _isSearchingHistory;

    [ObservableProperty]
    private string _statusSummary = "Type to search across chats";

    [ObservableProperty]
    private ChatSearchResultItem? _selectedResult;

    public bool HasResults => Results.Count > 0;
    public bool IsScopeOpen => Scope == "open";
    public bool IsScopeCurrent => Scope == "current";
    public bool IsScopeHistory => Scope == "history";
    public string EmptyStateText => IsSearchingHistory
        ? "Searching history..."
        : string.IsNullOrWhiteSpace(Query)
            ? "Type words to search messages, tool output, notes, or chat titles"
            : "No matches found";

    partial void OnQueryChanged(string value)
    {
        OnPropertyChanged(nameof(EmptyStateText));
        if (IsOpen)
        {
            _ = ExecuteSearchAsync();
        }
    }

    partial void OnScopeChanged(string value)
    {
        if (IsOpen)
        {
            _ = ExecuteSearchAsync();
        }
    }

    public void Open()
    {
        IsOpen = true;
        if (!string.IsNullOrWhiteSpace(Query))
        {
            _ = ExecuteSearchAsync();
        }
        else
        {
            Results.Clear();
            SelectedResult = null;
            StatusSummary = "Type to search across chats";
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(EmptyStateText));
        }
    }

    [RelayCommand]
    public void Close()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        IsSearchingHistory = false;
        IsOpen = false;
    }

    [RelayCommand]
    public void SetScope(string? scope)
    {
        Scope = scope switch
        {
            "current" => "current",
            "history" => "history",
            _ => "open"
        };
    }

    public async Task ExecuteSearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        var trimmed = Query.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            IsSearchingHistory = false;
            Results.Clear();
            SelectedResult = null;
            StatusSummary = "Type to search across chats";
            OnPropertyChanged(nameof(HasResults));
            OnPropertyChanged(nameof(EmptyStateText));
            return;
        }

        var openAgents = _getOpenAgents();
        var unloaded = openAgents.Where(a => !a.HasLoadedTranscript).ToList();
        if (unloaded.Count > 0)
        {
            IsSearchingHistory = true;
            StatusSummary = "Loading chat transcripts...";
            try
            {
                await Task.WhenAll(unloaded.Select(a => a.EnsureTranscriptLoadedAsync()));
            }
            catch
            {
                if (!ct.IsCancellationRequested)
                {
                    IsSearchingHistory = false;
                    StatusSummary = "Search error loading transcripts";
                }
                return;
            }

            if (ct.IsCancellationRequested)
            {
                return;
            }
        }

        var prevId = SelectedResult?.Id;
        var restrictAgent = Scope == "current" ? _getSelectedAgent() : null;
        var openMatches = ChatSearchService.SearchOpenAgents(openAgents, trimmed, restrictAgent);
        ReplaceResults(openMatches, prevId);

        if (Scope != "history")
        {
            IsSearchingHistory = false;
            StatusSummary = FormatSummary(openMatches.Count, includeHistory: false);
            return;
        }

        if (trimmed.Length < 2)
        {
            IsSearchingHistory = false;
            StatusSummary = $"{FormatSummary(openMatches.Count, includeHistory: false)} · type 2+ chars for history";
            return;
        }

        IsSearchingHistory = true;
        StatusSummary = $"{FormatSummary(openMatches.Count, includeHistory: false)} · scanning history...";

        try
        {
            await Task.Delay(120, ct);
            var openSessionIds = _getOpenSessionIds();
            var sessions = await _catalog.ScanAllSessionsAsync(ct);
            var remaining = Math.Max(0, ChatSearchService.MaxResults - openMatches.Count);
            var historyMatches = remaining > 0
                ? await ChatSearchService.SearchHistorySessionsAsync(sessions, openSessionIds, trimmed, remaining, ct)
                : new List<ChatSearchResultItem>();

            if (ct.IsCancellationRequested)
            {
                return;
            }

            var combined = new List<ChatSearchResultItem>(openMatches.Count + historyMatches.Count);
            combined.AddRange(openMatches);
            combined.AddRange(historyMatches);
            ReplaceResults(combined, SelectedResult?.Id ?? prevId);
            StatusSummary = FormatSummary(combined.Count, includeHistory: true);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsSearchingHistory = false;
                OnPropertyChanged(nameof(EmptyStateText));
            }
        }
    }

    public void SelectResult(ChatSearchResultItem item)
    {
        foreach (var existing in Results)
        {
            existing.IsSelected = ReferenceEquals(existing, item);
        }

        SelectedResult = item;
    }

    public void SelectAdjacent(int delta)
    {
        if (Results.Count <= 1)
        {
            return;
        }

        var currentIdx = SelectedResult is not null ? Results.IndexOf(SelectedResult) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + Results.Count) % Results.Count;
        SelectResult(Results[nextIdx]);
    }

    [RelayCommand]
    public Task JumpToSelectedAsync()
    {
        var item = SelectedResult;
        if (item is null)
        {
            return Task.CompletedTask;
        }

        Close();
        _onJump(item);
        return Task.CompletedTask;
    }

    private void ReplaceResults(IReadOnlyList<ChatSearchResultItem> items, string? preferredId)
    {
        Results.Clear();
        foreach (var item in items)
        {
            Results.Add(item);
        }

        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(EmptyStateText));

        var match = !string.IsNullOrEmpty(preferredId)
            ? Results.FirstOrDefault(r => string.Equals(r.Id, preferredId, StringComparison.Ordinal))
            : null;
        var next = match ?? Results.FirstOrDefault();
        if (next is not null)
        {
            SelectResult(next);
        }
        else
        {
            SelectedResult = null;
        }
    }

    private static string FormatSummary(int count, bool includeHistory)
    {
        var label = count == 1 ? "1 match" : $"{count} matches";
        if (count >= ChatSearchService.MaxResults)
        {
            label = $"{ChatSearchService.MaxResults}+ matches";
        }

        return includeHistory ? $"{label} (open & history)" : label;
    }
}
