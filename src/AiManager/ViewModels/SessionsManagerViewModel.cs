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
    private int _lastToggledIndex = -1;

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
    public int CheckedCount => FilteredSessions.Count(s => s.IsChecked);
    public bool HasCheckedSessions => CheckedCount > 0;
    public bool AreAllFilteredChecked => FilteredSessions.Count > 0 && CheckedCount == FilteredSessions.Count;
    public string CheckedSummary => CheckedCount == 1 ? "1 selected" : $"{CheckedCount} selected";
    public string SelectAllLabel => AreAllFilteredChecked ? "[ctrl+a] none" : "[ctrl+a] all";
    public string DeleteActionLabel => CheckedCount > 0 ? $"[del] delete ({CheckedCount})" : "[del] delete";

    public string ArchiveActionLabel
    {
        get
        {
            if (CheckedCount > 0)
            {
                var allArchived = FilteredSessions.Where(s => s.IsChecked).All(s => s.IsArchived);
                return allArchived ? $"[a] unarchive ({CheckedCount})" : $"[a] archive ({CheckedCount})";
            }

            return SelectedSession?.IsArchived == true ? "[a] unarchive" : "[a] archive";
        }
    }

    public string DeleteConfirmPrompt
    {
        get
        {
            var targets = GetActionTargets();
            if (targets.Count <= 1)
            {
                return "permanently delete local session files?";
            }

            var remoteCount = targets.Count(t => t.HasRemoteCopy);
            return remoteCount > 0
                ? $"permanently delete {targets.Count} local sessions? ({remoteCount} have remote copies that cannot be deleted via local CLI)"
                : $"permanently delete {targets.Count} local sessions?";
        }
    }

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
            _lastToggledIndex = -1;
            NotifyCheckedChanged();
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
        var targets = GetActionTargets();
        if (targets.Count == 0)
        {
            return;
        }

        IsConfirmingDelete = false;

        if (targets.Count == 1)
        {
            var item = targets[0];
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

            item.IsChecked = false;
            ApplyFilter(item.SessionId);
            NotifyCheckedChanged();
            return;
        }

        var allArchived = targets.All(t => t.IsArchived);
        if (allArchived)
        {
            foreach (var item in targets)
            {
                var unarchived = _catalog.UnarchiveSession(item.Session);
                item.UpdateSession(unarchived);
                item.IsChecked = false;
            }

            StatusMessage = $"restored {targets.Count} sessions to active";
        }
        else
        {
            var archivedCount = 0;
            foreach (var item in targets)
            {
                if (!item.IsArchived)
                {
                    await _beforeRemoveOrArchiveSession(item.SessionId);
                    var archived = _catalog.ArchiveSession(item.Session);
                    item.UpdateSession(archived);
                    item.IsOpenInSidebar = false;
                    archivedCount++;
                }

                item.IsChecked = false;
            }

            StatusMessage = $"archived {archivedCount} sessions locally";
        }

        ApplyFilter(SelectedSession?.SessionId);
        NotifyCheckedChanged();
    }

    public void ToggleChecked(SessionItemViewModel item, bool extendRange = false)
    {
        var idx = FilteredSessions.IndexOf(item);
        if (idx < 0)
        {
            return;
        }

        IsConfirmingDelete = false;

        if (extendRange && _lastToggledIndex >= 0 && _lastToggledIndex < FilteredSessions.Count)
        {
            var targetState = !item.IsChecked;
            var start = Math.Min(_lastToggledIndex, idx);
            var end = Math.Max(_lastToggledIndex, idx);
            for (var i = start; i <= end; i++)
            {
                FilteredSessions[i].IsChecked = targetState;
            }
        }
        else
        {
            item.IsChecked = !item.IsChecked;
        }

        _lastToggledIndex = idx;
        NotifyCheckedChanged();
    }

    public void ToggleCheckedSelected()
    {
        if (SelectedSession is not null)
        {
            ToggleChecked(SelectedSession, extendRange: false);
        }
    }

    public void MoveSelectionAndToggle(int delta)
    {
        if (FilteredSessions.Count == 0)
        {
            return;
        }

        if (SelectedSession is not null && !SelectedSession.IsChecked)
        {
            SelectedSession.IsChecked = true;
        }

        MoveSelection(delta);

        if (SelectedSession is not null)
        {
            SelectedSession.IsChecked = true;
            _lastToggledIndex = FilteredSessions.IndexOf(SelectedSession);
        }

        NotifyCheckedChanged();
    }

    [RelayCommand]
    public void ToggleSelectAllFiltered()
    {
        IsConfirmingDelete = false;
        var nextState = !AreAllFilteredChecked;
        foreach (var item in FilteredSessions)
        {
            item.IsChecked = nextState;
        }

        _lastToggledIndex = -1;
        NotifyCheckedChanged();
    }

    [RelayCommand]
    public void ClearChecked()
    {
        IsConfirmingDelete = false;
        foreach (var item in _allSessions)
        {
            item.IsChecked = false;
        }

        _lastToggledIndex = -1;
        NotifyCheckedChanged();
    }

    [RelayCommand]
    public void RequestDeleteSelected()
    {
        if (GetActionTargets().Count == 0)
        {
            return;
        }

        IsConfirmingDelete = true;
        StatusMessage = null;
        OnPropertyChanged(nameof(DeleteConfirmPrompt));
    }

    [RelayCommand]
    public void CancelDelete()
    {
        IsConfirmingDelete = false;
    }

    [RelayCommand]
    public async Task ConfirmDeleteSelectedAsync()
    {
        var targets = GetActionTargets();
        if (targets.Count == 0)
        {
            return;
        }

        IsConfirmingDelete = false;
        var firstIndex = FilteredSessions.IndexOf(targets[0]);

        foreach (var target in targets)
        {
            await _beforeRemoveOrArchiveSession(target.SessionId);
        }

        var sessionsToDelete = targets.Select(t => t.Session).ToList();
        var results = await Task.Run(() => _catalog.DeleteSessions(sessionsToDelete));

        foreach (var target in targets)
        {
            target.IsChecked = false;
            _allSessions.Remove(target);
        }

        _lastToggledIndex = -1;
        ApplyFilter();

        if (FilteredSessions.Count > 0)
        {
            var nextIdx = Math.Clamp(firstIndex, 0, FilteredSessions.Count - 1);
            SelectedSession = FilteredSessions[nextIdx];
        }

        NotifyCheckedChanged();

        if (targets.Count == 1)
        {
            var remoteId = results.FirstOrDefault()?.RemoteBridgeSessionId;
            StatusMessage = !string.IsNullOrWhiteSpace(remoteId)
                ? $"deleted locally (remote copy {remoteId} cannot be deleted from local CLI)"
                : "deleted locally";
        }
        else
        {
            var remoteCount = results.Count(r => !string.IsNullOrWhiteSpace(r.RemoteBridgeSessionId));
            StatusMessage = remoteCount > 0
                ? $"deleted {targets.Count} sessions locally ({remoteCount} had remote copies)"
                : $"deleted {targets.Count} sessions locally";
        }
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

        var matchSet = new HashSet<SessionItemViewModel>(matches);
        foreach (var session in _allSessions)
        {
            if (session.IsChecked && !matchSet.Contains(session))
            {
                session.IsChecked = false;
            }
        }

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

        _lastToggledIndex = -1;
        NotifyCheckedChanged();
    }

    private List<SessionItemViewModel> GetActionTargets()
    {
        var checkedItems = FilteredSessions.Where(s => s.IsChecked).ToList();
        if (checkedItems.Count > 0)
        {
            return checkedItems;
        }

        return SelectedSession is not null ? [SelectedSession] : [];
    }

    private void NotifyCheckedChanged()
    {
        OnPropertyChanged(nameof(CheckedCount));
        OnPropertyChanged(nameof(HasCheckedSessions));
        OnPropertyChanged(nameof(AreAllFilteredChecked));
        OnPropertyChanged(nameof(CheckedSummary));
        OnPropertyChanged(nameof(SelectAllLabel));
        OnPropertyChanged(nameof(DeleteActionLabel));
        OnPropertyChanged(nameof(DeleteConfirmPrompt));
        OnPropertyChanged(nameof(ArchiveActionLabel));
    }
}
