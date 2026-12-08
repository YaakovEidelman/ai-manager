using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class SessionsManagerViewModel : ObservableObject
{
    private readonly ClaudeSessionCatalog _catalog;
    private readonly Func<string, Task> _beforeRemoveOrArchiveSession;
    private readonly Action<string, string?, string?> _onMetadataSaved;
    private readonly Func<SessionItemViewModel, Task> _onOpenSession;
    private List<SessionItemViewModel> _allSessions = [];
    private CancellationTokenSource? _scanCts;

    public SessionsManagerViewModel(
        ClaudeSessionCatalog catalog,
        Func<string, Task> beforeRemoveOrArchiveSession,
        Action<string, string?, string?> onMetadataSaved,
        Func<SessionItemViewModel, Task> onOpenSession)
    {
        _catalog = catalog;
        _beforeRemoveOrArchiveSession = beforeRemoveOrArchiveSession;
        _onMetadataSaved = onMetadataSaved;
        _onOpenSession = onOpenSession;
    }

    public ObservableCollection<SessionItemViewModel> FilteredSessions { get; } = [];

    [ObservableProperty]
    private bool _isLoading;

    [ObservableProperty]
    private string _searchQuery = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilterAll))]
    [NotifyPropertyChangedFor(nameof(IsFilterActive))]
    [NotifyPropertyChangedFor(nameof(IsFilterArchived))]
    private string _filterMode = "All";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ArchiveActionLabel))]
    private SessionItemViewModel? _selectedSession;

    [ObservableProperty]
    private string _editName = string.Empty;

    [ObservableProperty]
    private string _editDescription = string.Empty;

    [ObservableProperty]
    private bool _isConfirmingDelete;

    [ObservableProperty]
    private string? _statusMessage;

    [ObservableProperty]
    private string _countSummary = "0 sessions";

    public bool IsFilterAll => FilterMode == "All";
    public bool IsFilterActive => FilterMode == "Active";
    public bool IsFilterArchived => FilterMode == "Archived";
    public string ArchiveActionLabel => SelectedSession?.IsArchived == true ? "[a] unarchive" : "[a] archive";

    partial void OnSearchQueryChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnFilterModeChanged(string value)
    {
        ApplyFilter();
    }

    partial void OnSelectedSessionChanged(SessionItemViewModel? value)
    {
        IsConfirmingDelete = false;
        StatusMessage = null;
        if (value is null)
        {
            EditName = string.Empty;
            EditDescription = string.Empty;
            return;
        }

        EditName = value.Session.UserName ?? string.Empty;
        EditDescription = value.Session.UserDescription ?? string.Empty;
    }

    public async Task LoadAsync(HashSet<string> openSessionIds)
    {
        _scanCts?.Cancel();
        _scanCts?.Dispose();
        var cts = new CancellationTokenSource();
        _scanCts = cts;

        IsLoading = true;
        StatusMessage = null;

        try
        {
            var discovered = await _catalog.ScanAllSessionsAsync(cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            var prevId = SelectedSession?.SessionId;
            _allSessions = discovered
                .Select(s => new SessionItemViewModel(s, openSessionIds.Contains(s.SessionId)))
                .ToList();

            ApplyFilter(prevId);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            StatusMessage = ex.Message;
        }
        finally
        {
            if (_scanCts == cts)
            {
                IsLoading = false;
            }
        }
    }

    public void RefreshOpenBadges(HashSet<string> openSessionIds)
    {
        foreach (var item in _allSessions)
        {
            item.IsOpenInSidebar = openSessionIds.Contains(item.SessionId);
        }
    }

    [RelayCommand]
    public void SetFilter(string mode)
    {
        FilterMode = mode;
    }

    [RelayCommand]
    public async Task OpenSelectedAsync()
    {
        if (SelectedSession is null)
        {
            return;
        }

        await _onOpenSession(SelectedSession);
    }

    [RelayCommand]
    public void SaveSelectedDetails()
    {
        var item = SelectedSession;
        if (item is null)
        {
            return;
        }

        var cleanName = string.IsNullOrWhiteSpace(EditName) ? null : EditName.Trim();
        var cleanDesc = string.IsNullOrWhiteSpace(EditDescription) ? null : EditDescription.Trim();

        _catalog.SaveSessionMetadata(item.SessionId, cleanName, cleanDesc);
        item.UpdateMetadata(cleanName, cleanDesc);
        _onMetadataSaved(item.SessionId, cleanName, cleanDesc);
        StatusMessage = "saved";
    }

    [RelayCommand]
    public async Task ToggleArchiveSelectedAsync()
    {
        var item = SelectedSession;
        if (item is null)
        {
            return;
        }

        IsConfirmingDelete = false;
        if (!item.IsArchived)
        {
            await _beforeRemoveOrArchiveSession(item.SessionId);
            var archived = _catalog.ArchiveSession(item.Session);
            item.UpdateSession(archived);
            item.IsOpenInSidebar = false;
            StatusMessage = "archived locally";
        }
        else
        {
            var unarchived = _catalog.UnarchiveSession(item.Session);
            item.UpdateSession(unarchived);
            StatusMessage = "restored to active";
        }

        OnPropertyChanged(nameof(ArchiveActionLabel));
        ApplyFilter(item.SessionId);
    }

    [RelayCommand]
    public void RequestDeleteSelected()
    {
        if (SelectedSession is null)
        {
            return;
        }

        IsConfirmingDelete = true;
        StatusMessage = null;
    }

    [RelayCommand]
    public void CancelDelete()
    {
        IsConfirmingDelete = false;
    }

    [RelayCommand]
    public async Task ConfirmDeleteSelectedAsync()
    {
        var item = SelectedSession;
        if (item is null)
        {
            return;
        }

        IsConfirmingDelete = false;
        var currentIndex = FilteredSessions.IndexOf(item);
        await _beforeRemoveOrArchiveSession(item.SessionId);
        var result = _catalog.DeleteSession(item.Session);

        _allSessions.Remove(item);
        ApplyFilter();

        if (FilteredSessions.Count > 0)
        {
            var nextIdx = Math.Clamp(currentIndex, 0, FilteredSessions.Count - 1);
            SelectedSession = FilteredSessions[nextIdx];
        }

        StatusMessage = !string.IsNullOrWhiteSpace(result.RemoteBridgeSessionId)
            ? $"deleted locally (remote copy {result.RemoteBridgeSessionId} cannot be deleted from local CLI)"
            : "deleted locally";
    }

    public void MoveSelection(int delta)
    {
        if (FilteredSessions.Count == 0)
        {
            return;
        }

        var idx = SelectedSession is null ? -1 : FilteredSessions.IndexOf(SelectedSession);
        var next = idx < 0 ? 0 : Math.Clamp(idx + delta, 0, FilteredSessions.Count - 1);
        SelectedSession = FilteredSessions[next];
    }

    private void ApplyFilter(string? preserveSessionId = null)
    {
        var targetId = preserveSessionId ?? SelectedSession?.SessionId;
        var q = SearchQuery.Trim();

        var matches = _allSessions.Where(s =>
        {
            if (FilterMode == "Active" && s.IsArchived)
            {
                return false;
            }

            if (FilterMode == "Archived" && !s.IsArchived)
            {
                return false;
            }

            if (string.IsNullOrEmpty(q))
            {
                return true;
            }

            return s.DisplayTitle.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (s.Description?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || s.WorkingDirectory.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (s.GitBranch?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || (s.Session.FirstPrompt?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || (s.Session.LastPrompt?.Contains(q, StringComparison.OrdinalIgnoreCase) ?? false)
                || s.SessionId.Contains(q, StringComparison.OrdinalIgnoreCase);
        }).ToList();

        FilteredSessions.Clear();
        foreach (var match in matches)
        {
            FilteredSessions.Add(match);
        }

        CountSummary = matches.Count == _allSessions.Count
            ? $"{_allSessions.Count} sessions"
            : $"{matches.Count} of {_allSessions.Count}";

        if (targetId is not null)
        {
            SelectedSession = FilteredSessions.FirstOrDefault(s => s.SessionId == targetId)
                ?? FilteredSessions.FirstOrDefault();
        }
        else
        {
            SelectedSession = FilteredSessions.FirstOrDefault();
        }
    }
}
