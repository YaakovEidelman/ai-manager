using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using Avalonia.Input;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;


namespace AiManager.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{

    [RelayCommand]
    public void OpenSearchModal()
    {
        GitDiff.Close();
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = false;

        IsSearchModalOpen = true;
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            _ = ExecuteSearchAsync();
        }
        else
        {
            SearchResults.Clear();
            SelectedSearchResult = null;
            SearchStatusSummary = "Type to search across chats";
            OnPropertyChanged(nameof(HasSearchResults));
            OnPropertyChanged(nameof(SearchEmptyStateText));
        }
    }

    [RelayCommand]
    public void CloseSearchModal()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        IsSearchingHistory = false;
        IsSearchModalOpen = false;
    }

    [RelayCommand]
    public void SetSearchScope(string? scope)
    {
        var normalized = scope switch
        {
            "current" => "current",
            "history" => "history",
            _ => "open"
        };
        SearchScope = normalized;
    }

    public async Task ExecuteSearchAsync()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = new CancellationTokenSource();
        var ct = _searchCts.Token;

        var query = SearchQuery.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            IsSearchingHistory = false;
            SearchResults.Clear();
            SelectedSearchResult = null;
            SearchStatusSummary = "Type to search across chats";
            OnPropertyChanged(nameof(HasSearchResults));
            OnPropertyChanged(nameof(SearchEmptyStateText));
            return;
        }

        var prevId = SelectedSearchResult?.Id;
        var restrictAgent = SearchScope == "current" ? SelectedAgent : null;
        var openMatches = ChatSearchService.SearchOpenAgents(_allAgents, query, restrictAgent);
        ReplaceSearchResults(openMatches, prevId);

        if (SearchScope != "history")
        {
            IsSearchingHistory = false;
            SearchStatusSummary = FormatSearchSummary(openMatches.Count, includeHistory: false);
            return;
        }

        if (query.Length < 2)
        {
            IsSearchingHistory = false;
            SearchStatusSummary = $"{FormatSearchSummary(openMatches.Count, includeHistory: false)} · type 2+ chars for history";
            return;
        }

        IsSearchingHistory = true;
        SearchStatusSummary = $"{FormatSearchSummary(openMatches.Count, includeHistory: false)} · scanning history...";

        try
        {
            await Task.Delay(120, ct);
            var openSessionIds = GetOpenSessionIds();
            var sessions = await _catalog.ScanAllSessionsAsync(ct);
            var remaining = Math.Max(0, ChatSearchService.MaxResults - openMatches.Count);
            var historyMatches = remaining > 0
                ? await ChatSearchService.SearchHistorySessionsAsync(sessions, openSessionIds, query, remaining, ct)
                : new List<ChatSearchResultItem>();

            if (ct.IsCancellationRequested)
            {
                return;
            }

            var combined = new List<ChatSearchResultItem>(openMatches.Count + historyMatches.Count);
            combined.AddRange(openMatches);
            combined.AddRange(historyMatches);
            ReplaceSearchResults(combined, SelectedSearchResult?.Id ?? prevId);
            SearchStatusSummary = FormatSearchSummary(combined.Count, includeHistory: true);
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (!ct.IsCancellationRequested)
            {
                IsSearchingHistory = false;
                OnPropertyChanged(nameof(SearchEmptyStateText));
            }
        }
    }

    private void ReplaceSearchResults(IReadOnlyList<ChatSearchResultItem> items, string? preferredId)
    {
        SearchResults.Clear();
        foreach (var item in items)
        {
            SearchResults.Add(item);
        }

        OnPropertyChanged(nameof(HasSearchResults));
        OnPropertyChanged(nameof(SearchEmptyStateText));

        var match = !string.IsNullOrEmpty(preferredId)
            ? SearchResults.FirstOrDefault(r => string.Equals(r.Id, preferredId, StringComparison.Ordinal))
            : null;
        var next = match ?? SearchResults.FirstOrDefault();
        if (next is not null)
        {
            SelectSearchResult(next);
        }
        else
        {
            SelectedSearchResult = null;
        }
    }

    private static string FormatSearchSummary(int count, bool includeHistory)
    {
        var label = count == 1 ? "1 match" : $"{count} matches";
        if (count >= ChatSearchService.MaxResults)
        {
            label = $"{ChatSearchService.MaxResults}+ matches";
        }

        return includeHistory ? $"{label} (open & history)" : label;
    }

    public void SelectSearchResult(ChatSearchResultItem item)
    {
        foreach (var existing in SearchResults)
        {
            existing.IsSelected = ReferenceEquals(existing, item);
        }

        SelectedSearchResult = item;
    }

    public void SelectAdjacentSearchResult(int delta)
    {
        if (SearchResults.Count <= 1)
        {
            return;
        }

        var currentIdx = SelectedSearchResult is not null ? SearchResults.IndexOf(SelectedSearchResult) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + SearchResults.Count) % SearchResults.Count;
        SelectSearchResult(SearchResults[nextIdx]);
    }

    [RelayCommand]
    public async Task JumpToSelectedSearchResultAsync()
    {
        var item = SelectedSearchResult;
        if (item is null)
        {
            return;
        }

        CloseSearchModal();

        if (item.Subagent is not null)
        {
            SelectSubagent(item.Subagent);
            if (item.TargetItem is not null)
            {
                ScrollToConversationItemRequested?.Invoke(item.TargetItem, true);
            }

            return;
        }

        if (item.Agent is not null)
        {
            SelectAgent(item.Agent);
            if (item.TargetItem is not null)
            {
                ScrollToConversationItemRequested?.Invoke(item.TargetItem, false);
            }

            return;
        }

        if (item.HistorySession is not null)
        {
            if (item.HistorySession.IsArchived)
            {
                var restored = _catalog.UnarchiveSession(item.HistorySession);
                OpenDiscoveredSessionIntoWorkspace(restored);
            }
            else
            {
                OpenDiscoveredSessionIntoWorkspace(item.HistorySession);
            }

            FocusInputRequested?.Invoke();
        }

        await Task.CompletedTask;
    }

    public void ExecuteSelectedPaletteItem()
    {
        if (FilteredPaletteItems.Count == 0)
        {
            return;
        }

        var idx = Math.Clamp(SelectedPaletteIndex, 0, FilteredPaletteItems.Count - 1);
        var item = FilteredPaletteItems[idx];
        IsPaletteOpen = false;
        item.Execute();
    }

    [RelayCommand]
    public void JumpToNextNeedsYou()
    {
        var needsYou = _allAgents
            .Where(a => a.Status == AgentStatus.NeedsYou)
            .OrderByDescending(a => a.Record.UpdatedAtUtc)
            .ToList();
        if (needsYou.Count == 0)
        {
            return;
        }

        IsSessionsManagerOpen = false;

        var currentIdx = SelectedAgent is not null ? needsYou.IndexOf(SelectedAgent) : -1;
        var nextIdx = currentIdx >= 0 ? (currentIdx + 1) % needsYou.Count : 0;
        var target = needsYou[nextIdx];
        for (var p = target.ParentAgent; p is not null; p = p.ParentAgent)
        {
            p.IsForksExpanded = true;
        }

        var root = FindRootAgent(target);
        if (!string.IsNullOrWhiteSpace(root.Record.GroupName) &&
            _groupVmsByName.TryGetValue(root.Record.GroupName, out var groupVm))
        {
            groupVm.IsExpanded = true;
        }

        SelectAgent(target);

        if (SelectedAgent?.PendingPermission is { IsResolved: false })
        {
            FocusPermissionRequested?.Invoke();
        }
        else
        {
            FocusInputRequested?.Invoke();
        }
    }

    public void SelectAdjacentAgent(int delta)
    {
        var nodes = GetVisibleSidebarNodes();
        if (nodes.Count == 0)
        {
            return;
        }

        var current = (object?)SelectedSubagent ?? SelectedAgent;
        if (current is null)
        {
            SelectNode(nodes[0]);
            return;
        }

        var idx = nodes.IndexOf(current);
        if (idx < 0)
        {
            SelectNode(nodes[0]);
            return;
        }

        var nextIdx = Math.Clamp(idx + delta, 0, nodes.Count - 1);
        if (nextIdx == idx)
        {
            return;
        }

        SelectNode(nodes[nextIdx]);
    }

    private void SelectNode(object node)
    {
        if (node is SubagentViewModel sub)
        {
            SelectSubagent(sub);
        }
        else if (node is AgentViewModel agent)
        {
            SelectAgent(agent);
        }
    }

    private List<object> GetVisibleSidebarNodes()
    {
        var nodes = new List<object>();
        if (IsUngroupedExpanded)
        {
            foreach (var root in NeedsYouAgents)
            {
                AppendVisibleNodes(root, nodes);
            }

            foreach (var root in WorkingAgents)
            {
                AppendVisibleNodes(root, nodes);
            }

            foreach (var root in DoneAgents)
            {
                AppendVisibleNodes(root, nodes);
            }
        }

        foreach (var group in CustomGroups)
        {
            if (!group.IsExpanded)
            {
                continue;
            }

            foreach (var root in group.Agents)
            {
                AppendVisibleNodes(root, nodes);
            }
        }

        return nodes;
    }

    private static void AppendVisibleNodes(AgentViewModel agent, List<object> nodes)
    {
        nodes.Add(agent);
        if (agent.IsSubagentsExpanded)
        {
            AppendVisibleSubagents(agent.VisibleSubagents, nodes);
        }

        if (agent.IsForksExpanded)
        {
            foreach (var fork in agent.Forks)
            {
                AppendVisibleNodes(fork, nodes);
            }
        }
    }

    private static void AppendVisibleSubagents(IEnumerable<SubagentViewModel> subagents, List<object> nodes)
    {
        foreach (var sub in subagents)
        {
            nodes.Add(sub);
            if (sub.IsChildrenExpanded)
            {
                AppendVisibleSubagents(sub.VisibleChildSubagents, nodes);
            }
        }
    }

    public void AcceptSelectedSlashCommand()
    {
        if (!IsSlashPopupOpen || FilteredSlashCommands.Count == 0)
        {
            return;
        }

        var idx = Math.Clamp(SelectedSlashIndex, 0, FilteredSlashCommands.Count - 1);
        var cmd = FilteredSlashCommands[idx];
        InputText = $"/{cmd.Name} ";
        IsSlashPopupOpen = false;
    }

    public void MoveSlashSelection(int delta)
    {
        if (FilteredSlashCommands.Count == 0)
        {
            return;
        }

        SelectedSlashIndex = (SelectedSlashIndex + delta + FilteredSlashCommands.Count) % FilteredSlashCommands.Count;
    }

    public void MoveMentionSelection(int delta)
    {
        if (FilteredFileMentions.Count == 0)
        {
            return;
        }

        SelectedMentionIndex = (SelectedMentionIndex + delta + FilteredFileMentions.Count) % FilteredFileMentions.Count;
    }

    public int AcceptSelectedMention()
    {
        if (!IsMentionPopupOpen || FilteredFileMentions.Count == 0 || _activeMentionSpan is null)
        {
            return _inputCaretIndex;
        }

        var idx = Math.Clamp(SelectedMentionIndex, 0, FilteredFileMentions.Count - 1);
        var item = FilteredFileMentions[idx];
        var (newText, newCaret) = FileMentionService.ApplyMention(InputText, _activeMentionSpan, item);

        _hasExternalCaretSync = true;
        _inputCaretIndex = newCaret;
        InputText = newText;

        if (item.IsDirectory)
        {
            UpdateMentionPopup(newText, newCaret);
        }
        else
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
        }

        return newCaret;
    }

    public void MovePaletteSelection(int delta)
    {
        if (FilteredPaletteItems.Count == 0)
        {
            return;
        }

        SelectedPaletteIndex = (SelectedPaletteIndex + delta + FilteredPaletteItems.Count) % FilteredPaletteItems.Count;
    }

    [RelayCommand]
    public Task OpenInTerminalAsync()
    {
        return SelectedAgent is not null
            ? OpenAgentInTerminalAsync(SelectedAgent)
            : Task.CompletedTask;
    }

    public async Task OpenAgentInTerminalAsync(AgentViewModel agent)
    {
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        if (string.IsNullOrWhiteSpace(_claudePath))
        {
            agent.ErrorMessage = "claude CLI not found on PATH";
            agent.Status = AgentStatus.NeedsYou;
            RefreshGroups();
            return;
        }

        if (agent.IsInExternalTerminal)
        {
            await ReloadAndResumeAgentAsync(agent);
            return;
        }

        await agent.StopProcessAsync();

        var spec = TerminalLauncher.BuildLaunchSpec(
            agent.WorkingDirectory,
            agent.SessionId,
            _claudePath,
            _config.Terminal,
            enableChrome: EnableChrome);

        if (spec is null)
        {
            agent.ErrorMessage = "No supported terminal emulator found";
            agent.Status = AgentStatus.NeedsYou;
            RefreshGroups();
            return;
        }

        agent.IsInExternalTerminal = true;
        agent.ErrorMessage = null;

        try
        {
            var launchedAt = DateTimeOffset.UtcNow;
            var mergedEnv = EnvVarParser.Merge(_config.Environment, agent.Record.Environment);
            var proc = TerminalLauncher.Start(spec, mergedEnv);
            if (proc is null)
            {
                agent.IsInExternalTerminal = false;
                agent.ErrorMessage = "Failed to start terminal";
                return;
            }

            await proc.WaitForExitAsync();
            var elapsed = DateTimeOffset.UtcNow - launchedAt;
            proc.Dispose();

            if (OperatingSystem.IsWindows() && elapsed < TimeSpan.FromMilliseconds(1500))
            {
                return;
            }

            await ReloadAndResumeAgentAsync(agent);
        }
        catch (Exception ex)
        {
            agent.IsInExternalTerminal = false;
            agent.ErrorMessage = ex.Message;
        }
    }

    public async Task ReloadAndResumeAgentAsync(AgentViewModel agent)
    {
        agent.IsInExternalTerminal = false;
        agent.LoadTranscriptFromDisk();
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        if (!string.IsNullOrWhiteSpace(_claudePath) && !string.IsNullOrWhiteSpace(agent.SessionId))
        {
            try
            {
                await agent.EnsureProcessStartedAsync(_claudePath, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl);
            }
            catch (Exception ex)
            {
                agent.ErrorMessage = ex.Message;
            }
        }
    }

    public async Task InterruptSelectedAsync()
    {
        if (SelectedAgent is not null)
        {
            await SelectedAgent.InterruptAsync();
        }
    }

    public async Task<bool> HandlePermissionShortcutAsync(bool allow, bool always)
    {
        var prompt = SelectedAgent?.PendingPermission;
        if (SelectedAgent is null || prompt is null || prompt.IsResolved)
        {
            return false;
        }

        await SelectedAgent.RespondPermissionAsync(prompt, allow, always);
        FocusInputRequested?.Invoke();
        return true;
    }

    public Task DeleteSelectedAgentAsync()
    {
        return SelectedAgent is not null
            ? CloseAgentAsync(SelectedAgent)
            : Task.CompletedTask;
    }

    public Task CloseAgentAsync(AgentViewModel agent)
    {
        return RemoveAgentFromWorkspaceAsync(agent);
    }

    public async Task ArchiveAgentAsync(AgentViewModel agent)
    {
        await RemoveAgentFromWorkspaceAsync(agent);
        if (!string.IsNullOrWhiteSpace(agent.SessionId))
        {
            _catalog.ArchiveSessionById(agent.SessionId, agent.WorkingDirectory);
        }
    }

    public void RequestDeleteAgent(AgentViewModel agent)
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsGroupModalOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        PendingDeleteAgent = agent;
        IsDeleteAgentConfirmOpen = true;
    }

    public void RequestDeleteGroup(string groupName)
    {
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return;
        }

        CloseOtherModalsForGroup();
        IsGroupModalOpen = false;
        PendingDeleteGroupName = groupName;
        PendingDeleteGroupChatCount = _allAgents.Count(a =>
            !string.IsNullOrWhiteSpace(a.Record.GroupName) &&
            string.Equals(a.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase));
        IsDeleteGroupConfirmOpen = true;
    }

    [RelayCommand]
    public void ConfirmDeleteGroupOnly()
    {
        var groupName = PendingDeleteGroupName;
        PendingDeleteGroupName = string.Empty;
        PendingDeleteGroupChatCount = 0;
        IsDeleteGroupConfirmOpen = false;
        if (!string.IsNullOrWhiteSpace(groupName))
        {
            DeleteGroup(groupName);
        }
    }

    [RelayCommand]
    public async Task ConfirmDeleteGroupAndChatsAsync()
    {
        var groupName = PendingDeleteGroupName;
        PendingDeleteGroupName = string.Empty;
        PendingDeleteGroupChatCount = 0;
        IsDeleteGroupConfirmOpen = false;
        if (string.IsNullOrWhiteSpace(groupName))
        {
            return;
        }

        var members = _allAgents
            .Where(a => !string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                        string.Equals(a.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        foreach (var agent in members)
        {
            await PermanentlyDeleteAgentAsync(agent);
        }

        DeleteGroup(groupName);
    }

    [RelayCommand]
    public void CancelDeleteGroup()
    {
        PendingDeleteGroupName = string.Empty;
        PendingDeleteGroupChatCount = 0;
        IsDeleteGroupConfirmOpen = false;
    }

    [RelayCommand]
    public void OpenNewGroupModal()
    {
        CloseOtherModalsForGroup();
        _renamingGroupName = null;
        _pendingGroupAssignAgent = null;
        GroupModalTitle = "new group";
        GroupModalName = string.Empty;
        GroupModalError = null;
        IsGroupModalOpen = true;
        FocusGroupModalRequested?.Invoke();
    }

    public void OpenNewGroupModalForAgent(AgentViewModel agent)
    {
        CloseOtherModalsForGroup();
        _renamingGroupName = null;
        _pendingGroupAssignAgent = agent;
        GroupModalTitle = $"new group for {agent.Name}";
        GroupModalName = string.Empty;
        GroupModalError = null;
        IsGroupModalOpen = true;
        FocusGroupModalRequested?.Invoke();
    }

    public void OpenRenameGroupModal(AgentGroupViewModel group)
    {
        CloseOtherModalsForGroup();
        _renamingGroupName = group.Name;
        _pendingGroupAssignAgent = null;
        GroupModalTitle = "rename group";
        GroupModalName = group.Name;
        GroupModalError = null;
        IsGroupModalOpen = true;
        FocusGroupModalRequested?.Invoke();
    }

    [RelayCommand]
    public void CloseGroupModal()
    {
        IsGroupModalOpen = false;
        GroupModalError = null;
        _renamingGroupName = null;
        _pendingGroupAssignAgent = null;
    }

    [RelayCommand]
    public void SubmitGroupModal()
    {
        var trimmed = GroupModalName.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            GroupModalError = "Enter a group name.";
            return;
        }

        if (_renamingGroupName is not null)
        {
            if (!RenameGroup(_renamingGroupName, trimmed))
            {
                GroupModalError = "A group with that name already exists.";
                return;
            }
        }
        else
        {
            CreateGroup(trimmed, _pendingGroupAssignAgent);
        }

        CloseGroupModal();
    }

    public bool CreateGroup(string name, AgentViewModel? assignAgent = null)
    {
        var trimmed = name.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        var canonical = EnsureGroupExists(trimmed, saveConfig: true);
        if (assignAgent is not null)
        {
            var root = FindRootAgent(assignAgent);
            root.Record.GroupName = canonical;
            if (_groupVmsByName.TryGetValue(canonical, out var groupVm))
            {
                groupVm.IsExpanded = true;
            }

            SaveAgents();
        }

        RefreshGroups();
        return true;
    }

    public bool RenameGroup(string oldName, string newName)
    {
        var trimmedNew = newName.Trim();
        if (string.IsNullOrWhiteSpace(trimmedNew))
        {
            return false;
        }

        var oldIdx = _groupNames.FindIndex(g => string.Equals(g, oldName, StringComparison.OrdinalIgnoreCase));
        if (oldIdx < 0)
        {
            return false;
        }

        var conflictIdx = _groupNames.FindIndex(g => string.Equals(g, trimmedNew, StringComparison.OrdinalIgnoreCase));
        if (conflictIdx >= 0 && conflictIdx != oldIdx)
        {
            return false;
        }

        var actualOld = _groupNames[oldIdx];
        _groupNames[oldIdx] = trimmedNew;
        if (_groupVmsByName.Remove(actualOld, out var vm))
        {
            vm.Name = trimmedNew;
            _groupVmsByName[trimmedNew] = vm;
        }

        foreach (var agent in _allAgents)
        {
            if (!string.IsNullOrWhiteSpace(agent.Record.GroupName) &&
                string.Equals(agent.Record.GroupName, actualOld, StringComparison.OrdinalIgnoreCase))
            {
                agent.Record.GroupName = trimmedNew;
            }
        }

        PersistGroupsConfig();
        SaveAgents();
        RefreshGroups();
        return true;
    }

    public void DeleteGroup(string groupName)
    {
        var idx = _groupNames.FindIndex(g => string.Equals(g, groupName, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0)
        {
            _groupNames.RemoveAt(idx);
        }

        _groupVmsByName.Remove(groupName);
        var changedAgents = false;
        foreach (var agent in _allAgents)
        {
            if (!string.IsNullOrWhiteSpace(agent.Record.GroupName) &&
                string.Equals(agent.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase))
            {
                agent.Record.GroupName = null;
                changedAgents = true;
            }
        }

        PersistGroupsConfig();
        if (changedAgents)
        {
            SaveAgents();
        }

        RefreshGroups();
    }

    public void MoveAgentToGroup(AgentViewModel agent, string? groupName)
    {
        var root = FindRootAgent(agent);
        if (string.IsNullOrWhiteSpace(groupName))
        {
            root.Record.GroupName = null;
        }
        else
        {
            var canonical = EnsureGroupExists(groupName.Trim(), saveConfig: true);
            root.Record.GroupName = canonical;
            if (_groupVmsByName.TryGetValue(canonical, out var groupVm))
            {
                groupVm.IsExpanded = true;
            }
        }

        RefreshGroups();
        SaveAgents();
    }

    public string? GetAgentGroupName(AgentViewModel agent)
    {
        return FindRootAgent(agent).Record.GroupName;
    }

    public bool CanDropAgentOnGroup(AgentViewModel? agent, AgentGroupViewModel? targetGroup)
    {
        if (agent is null || targetGroup is null)
        {
            return false;
        }

        var currentGroup = GetAgentGroupName(agent);
        return !string.Equals(currentGroup, targetGroup.Name, StringComparison.OrdinalIgnoreCase);
    }

    public bool CanDropAgentToUngrouped(AgentViewModel? agent)
    {
        return agent is not null && !string.IsNullOrWhiteSpace(GetAgentGroupName(agent));
    }

    public bool DropAgentOnGroup(AgentViewModel? agent, AgentGroupViewModel? targetGroup)
    {
        if (!CanDropAgentOnGroup(agent, targetGroup))
        {
            return false;
        }

        MoveAgentToGroup(agent!, targetGroup!.Name);
        return true;
    }

    [RelayCommand]
    public void ToggleUngroupedExpanded()
    {
        IsUngroupedExpanded = !IsUngroupedExpanded;
    }

    public bool DropAgentToUngrouped(AgentViewModel? agent)
    {
        if (!CanDropAgentToUngrouped(agent))
        {
            return false;
        }

        MoveAgentToGroup(agent!, null);
        IsUngroupedExpanded = true;
        return true;
    }

    public void SetSidebarDropTarget(AgentGroupViewModel? group, bool ungrouped)
    {
        foreach (var candidate in CustomGroups)
        {
            candidate.IsDropTarget = ReferenceEquals(candidate, group);
        }

        IsUngroupedDropTarget = ungrouped;
    }

    public void ClearSidebarDragState()
    {
        IsDraggingGroupedAgent = false;
        IsUngroupedDropTarget = false;
        foreach (var group in CustomGroups)
        {
            group.IsDropTarget = false;
        }
    }

    [RelayCommand]
    public async Task OpenHostModalAsync()
    {
        CloseOtherModalsForGroup();
        IsGroupModalOpen = false;
        IsHostModalOpen = true;
        await RefreshHostModalAsync();
    }

    [RelayCommand]
    public async Task RefreshHostModalAsync()
    {
        IsHostModalRefreshing = true;
        try
        {
            var items = new List<HostSessionDisplayItem>();
            var now = DateTimeOffset.UtcNow;

            if (_hostClient is { IsConnected: true } client)
            {
                try
                {
                    var sessions = await client.ListSessionsAsync();
                    HostActiveSessionCount = sessions.Count(s => s.IsRunning);
                    foreach (var s in sessions
                        .OrderByDescending(x => x.IsRunning)
                        .ThenByDescending(x => x.LastActivityUtc))
                    {
                        var agent = _allAgents.FirstOrDefault(a =>
                            string.Equals(a.Id, s.AgentId, StringComparison.Ordinal));
                        var folderFallback = string.IsNullOrWhiteSpace(s.WorkingDirectory)
                            ? s.AgentId
                            : Path.GetFileName(s.WorkingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                        var displayName = !string.IsNullOrWhiteSpace(agent?.Name)
                            ? agent.Name
                            : (!string.IsNullOrWhiteSpace(folderFallback) ? folderFallback : s.AgentId);

                        items.Add(new HostSessionDisplayItem
                        {
                            AgentId = s.AgentId,
                            AgentName = displayName,
                            WorkingDirectory = s.WorkingDirectory,
                            ClaudeSessionId = s.ClaudeSessionId,
                            IsRunning = s.IsRunning,
                            StatusText = s.IsRunning
                                ? "running"
                                : (s.ExitCode.HasValue ? $"exited ({s.ExitCode.Value})" : "stopped"),
                            BufferedLinesText = $"{s.BufferedLineCount:N0} lines",
                            LastActivityText = FormatRelativeTime(s.LastActivityUtc, now)
                        });
                    }
                }
                catch
                {
                }
            }
            else
            {
                var runningLocal = _allAgents.Where(a => a.IsProcessRunning).ToList();
                foreach (var a in runningLocal)
                {
                    items.Add(new HostSessionDisplayItem
                    {
                        AgentId = a.Id,
                        AgentName = a.Name,
                        WorkingDirectory = a.WorkingDirectory,
                        ClaudeSessionId = a.SessionId,
                        IsRunning = true,
                        StatusText = "running (local)",
                        BufferedLinesText = "in-process",
                        LastActivityText = FormatRelativeTime(a.Record.UpdatedAtUtc, now)
                    });
                }
            }

            HostSessions.Clear();
            foreach (var item in items)
            {
                HostSessions.Add(item);
            }

            OnPropertyChanged(nameof(HasHostSessions));
            OnPropertyChanged(nameof(HostSessionsSummaryText));
        }
        finally
        {
            IsHostModalRefreshing = false;
        }
    }

    [RelayCommand]
    public void CloseHostModal()
    {
        IsHostModalOpen = false;
    }

    private static string FormatRelativeTime(DateTimeOffset utc, DateTimeOffset nowUtc)
    {
        var elapsed = nowUtc - utc;
        if (elapsed < TimeSpan.FromMinutes(1))
        {
            return "just now";
        }

        return $"{PromptCacheHelper.FormatDuration(elapsed)} ago";
    }

    private void CloseOtherModalsForGroup()
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsSessionsManagerOpen = false;
        IsHostModalOpen = false;
    }

    protected override void OnPropertyChanged(System.ComponentModel.PropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.PropertyName is nameof(IsPaletteOpen) or nameof(IsNewAgentOpen) or nameof(IsEditAgentOpen) or
            nameof(IsSettingsOpen) or nameof(IsDeleteAgentConfirmOpen) or nameof(IsDeleteGroupConfirmOpen) or
            nameof(IsGroupModalOpen) or nameof(IsShellsModalOpen) or nameof(IsPromptModalOpen) or
            nameof(IsRawJsonModalOpen) or nameof(IsPermissionsModalOpen) or nameof(IsSessionsManagerOpen) or
            nameof(IsSearchModalOpen) or nameof(IsHostModalOpen))
        {
            OnPropertyChanged(nameof(HasAnyOverlayModalOpen));
        }
        else if (e.PropertyName == nameof(HasActiveSelection))
        {
            OnPropertyChanged(nameof(IsEmptyWorkspaceVisible));
            OnPropertyChanged(nameof(IsChatWorkspaceVisible));
        }
    }

    private string EnsureGroupExists(string name, bool saveConfig)
    {
        foreach (var existing in _groupNames)
        {
            if (string.Equals(existing, name, StringComparison.OrdinalIgnoreCase))
            {
                return existing;
            }
        }

        _groupNames.Add(name);
        if (!_groupVmsByName.ContainsKey(name))
        {
            _groupVmsByName[name] = new AgentGroupViewModel(name);
        }

        if (saveConfig)
        {
            PersistGroupsConfig();
        }

        return name;
    }

    private void PersistGroupsConfig()
    {
        _config.Groups = _groupNames.Count == 0 ? null : _groupNames.ToList();
        _store.SaveConfig(_config);
    }

    private static AgentViewModel FindRootAgent(AgentViewModel agent)
    {
        var current = agent;
        var steps = 0;
        while (current.ParentAgent is not null && steps++ < 32)
        {
            current = current.ParentAgent;
        }

        return current;
    }

    [RelayCommand]
    public async Task ConfirmDeleteAgentAsync()
    {
        var agent = PendingDeleteAgent;
        PendingDeleteAgent = null;
        IsDeleteAgentConfirmOpen = false;
        if (agent is null)
        {
            return;
        }

        await PermanentlyDeleteAgentAsync(agent);
    }

    private async Task PermanentlyDeleteAgentAsync(AgentViewModel agent)
    {
        await RemoveAgentFromWorkspaceAsync(agent);
        agent.CleanupChildrenOnDelete();
        if (!string.IsNullOrWhiteSpace(agent.SessionId))
        {
            _catalog.DeleteSessionById(agent.SessionId, agent.WorkingDirectory);
        }
    }

    [RelayCommand]
    public void CancelDeleteAgent()
    {
        PendingDeleteAgent = null;
        IsDeleteAgentConfirmOpen = false;
    }

    public void DismissSubagent(SubagentViewModel subagent)
    {
        if (ReferenceEquals(SelectedSubagent, subagent))
        {
            SelectedSubagent = null;
        }

        subagent.Parent.RemoveSubagent(subagent);
    }

    private async Task RemoveAgentFromWorkspaceAsync(AgentViewModel agent)
    {
        if (ReferenceEquals(ShellsModalAgent, agent))
        {
            IsShellsModalOpen = false;
            ShellsModalAgent = null;
            SelectedShellTask = null;
        }

        if (ReferenceEquals(PromptModalAgent, agent))
        {
            IsPromptModalOpen = false;
            PromptModalAgent = null;
            SelectedPromptSource = null;
            PromptSources.Clear();
        }

        if (ReferenceEquals(_rawJsonSourceAgent, agent) ||
            (_rawJsonSourceSubagent is not null && ReferenceEquals(_rawJsonSourceSubagent.Parent, agent)))
        {
            CloseRawJsonModal();
            FilteredRawJsonEntries.Clear();
            SelectedRawJsonEntry = null;
        }

        if (ReferenceEquals(_permissionsModalAgent, agent))
        {
            ClosePermissionsModal();
            ActivePermissionRules.Clear();
            PermissionConflicts.Clear();
            DashboardBlockedPermissions.Clear();
        }

        if (ReferenceEquals(_editingAgent, agent))
        {
            IsEditAgentOpen = false;
            _editingAgent = null;
        }

        if (SelectedSubagent is not null && ReferenceEquals(SelectedSubagent.Parent, agent))
        {
            SelectedSubagent = null;
        }

        DisposeSideChatForAgent(agent.Id);
        await agent.StopProcessAsync();
        foreach (var child in _allAgents.Where(a => string.Equals(a.Record.ParentAgentId, agent.Id, StringComparison.Ordinal)))
        {
            child.Record.IsFork = true;
            child.Record.ParentAgentId = agent.Record.ParentAgentId;
        }

        UnregisterAgent(agent);
        AgentRemoved?.Invoke(agent);
        RefreshGroups();
        SaveAgents();

        if (ReferenceEquals(SelectedAgent, agent))
        {
            var flat = GetFlatAgents();
            SelectedAgent = flat.FirstOrDefault();
        }
    }

    public async Task InitializeHostAsync(string? socketPathOverride = null, bool autoStartHost = true)
    {
        var client = new AgentHostClient();
        var connected = await client.ConnectOrStartAsync(socketPathOverride, autoStartHost);
        if (!connected)
        {
            await client.DisposeAsync();
            IsHostConnected = false;
            return;
        }

        _hostClient = client;
        client.AgentsChanged += sourceClientId =>
        {
            if (!string.Equals(sourceClientId, client.ClientId, StringComparison.Ordinal))
            {
                DispatchToUi(() => _ = SyncAgentsFromHostAsync());
            }
        };
        client.SessionStarted += (agentId, sourceClientId) =>
        {
            DispatchToUi(() => _ = HandleHostSessionStartedAsync(agentId, sourceClientId));
        };
        client.SessionExited += (_, _, _) =>
        {
            DispatchToUi(() => _ = RefreshHostSessionCountAsync());
        };
        client.StdinEventReceived += (agentId, sourceClientId, stdinEv) =>
        {
            if (!string.Equals(sourceClientId, client.ClientId, StringComparison.Ordinal))
            {
                DispatchToUi(() =>
                {
                    var match = _allAgents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal));
                    match?.ApplyRemoteStdinEvent(stdinEv);
                });
            }
        };
        client.HostShuttingDown += () => DispatchToUi(HandleHostDisconnected);
        client.Disconnected += () => DispatchToUi(HandleHostDisconnected);

        IsHostConnected = true;
        HostPid = client.HostPid;

        try
        {
            var sessions = await client.ListSessionsAsync();
            if (sessions.Any(s => s.IsRunning && _allAgents.All(a => !string.Equals(a.Id, s.AgentId, StringComparison.Ordinal))))
            {
                SyncAgentsFromDiskCore();
            }

            foreach (var session in sessions)
            {
                if (!session.IsRunning)
                {
                    continue;
                }

                var agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, session.AgentId, StringComparison.Ordinal));
                if (agent is not null && !agent.IsProcessRunning)
                {
                    var payload = await client.AttachSessionAsync(session.AgentId);
                    if (payload is not null)
                    {
                        agent.AttachToHostSession(client, payload);
                        TryRestorePendingSubagent(agent);
                    }
                }
            }

            HostActiveSessionCount = sessions.Count(s => s.IsRunning);
            RefreshGroups();
        }
        catch
        {
        }
    }

    public async Task DisconnectWindowAsync()
    {
        PersistSelectedChatToConfig();
        var client = _hostClient;
        if (client is { IsConnected: true })
        {
            if (_isDirtyForSave)
            {
                await FlushSaveAsync();
            }

            foreach (var agent in _allAgents)
            {
                agent.DetachProcess();
            }

            _hostClient = null;
            IsHostConnected = false;
            HostPid = null;
            HostActiveSessionCount = 0;
            await client.DisposeAsync();
            return;
        }

        await ShutdownAllAsync();
    }

    [RelayCommand]
    public async Task ShutdownHostAndQuitAsync()
    {
        PersistSelectedChatToConfig();
        if (_isDirtyForSave)
        {
            await FlushSaveAsync();
        }

        var client = _hostClient;
        _hostClient = null;

        if (client is { IsConnected: true })
        {
            foreach (var agent in _allAgents)
            {
                agent.DetachProcess();
            }

            await client.ShutdownHostAsync();
            await client.DisposeAsync();
        }
        else
        {
            var tasks = _allAgents.Select(a => a.StopProcessAsync()).ToList();
            await Task.WhenAll(tasks);
        }

        IsHostConnected = false;
        HostPid = null;
        HostActiveSessionCount = 0;
        RequestAppExit?.Invoke();
    }

    public async Task ShutdownAllAsync()
    {
        PersistSelectedChatToConfig();
        SaveAgents();
        await FlushSaveAsync();
        var tasks = _allAgents.Select(a => a.StopProcessAsync()).ToList();
        await Task.WhenAll(tasks);
    }

    private async Task SyncAgentsFromHostAsync()
    {
        SyncAgentsFromDiskCore();
        var client = _hostClient;
        if (client is not { IsConnected: true })
        {
            return;
        }

        try
        {
            var sessions = await client.ListSessionsAsync();
            foreach (var session in sessions)
            {
                if (!session.IsRunning)
                {
                    continue;
                }

                var agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, session.AgentId, StringComparison.Ordinal));
                if (agent is not null && !agent.IsProcessRunning)
                {
                    var payload = await client.AttachSessionAsync(session.AgentId);
                    if (payload is not null)
                    {
                        agent.AttachToHostSession(client, payload);
                        TryRestorePendingSubagent(agent);
                    }
                }
            }

            HostActiveSessionCount = sessions.Count(s => s.IsRunning);
            RefreshGroups();
        }
        catch
        {
        }
    }

    private async Task HandleHostSessionStartedAsync(string agentId, string? sourceClientId)
    {
        var client = _hostClient;
        if (client is not { IsConnected: true })
        {
            return;
        }

        await RefreshHostSessionCountAsync();
        if (string.Equals(sourceClientId, client.ClientId, StringComparison.Ordinal))
        {
            return;
        }

        var agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal));
        if (agent is null)
        {
            SyncAgentsFromDiskCore();
            agent = _allAgents.FirstOrDefault(a => string.Equals(a.Id, agentId, StringComparison.Ordinal));
        }

        if (agent is not null && !agent.IsProcessRunning)
        {
            try
            {
                var payload = await client.AttachSessionAsync(agentId);
                if (payload is not null)
                {
                    agent.AttachToHostSession(client, payload);
                    RefreshGroups();
                }
            }
            catch
            {
            }
        }
    }

    private async Task RefreshHostSessionCountAsync()
    {
        var client = _hostClient;
        if (client is not { IsConnected: true })
        {
            HostActiveSessionCount = 0;
            return;
        }

        try
        {
            var sessions = await client.ListSessionsAsync();
            HostActiveSessionCount = sessions.Count(s => s.IsRunning);
        }
        catch
        {
        }
    }

    private void HandleHostDisconnected()
    {
        IsHostConnected = false;
        HostPid = null;
        HostActiveSessionCount = 0;
        _hostClient = null;
        foreach (var agent in _allAgents)
        {
            if (agent.IsProcessRunning || agent.Status == AgentStatus.Working)
            {
                agent.DetachProcess(resetWorkingStatus: true);
            }
        }
    }

    private void SyncAgentsFromDiskCore()
    {
        var latestConfig = _store.LoadConfig();
        if (latestConfig.Groups is not null)
        {
            foreach (var group in latestConfig.Groups)
            {
                if (!string.IsNullOrWhiteSpace(group))
                {
                    EnsureGroupExists(group.Trim(), saveConfig: false);
                }
            }
        }

        var records = _store.LoadAgents();
        var byId = _allAgents.ToDictionary(a => a.Id, StringComparer.Ordinal);
        var desiredIds = new HashSet<string>(records.Select(r => r.Id), StringComparer.Ordinal);

        for (var i = _allAgents.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(_allAgents[i].Id))
            {
                var removed = _allAgents[i];
                DisposeSideChatForAgent(removed.Id);
                removed.DetachProcess();
                _allAgents.RemoveAt(i);
                AgentRemoved?.Invoke(removed);
            }
        }

        foreach (var record in records)
        {
            if (!string.IsNullOrWhiteSpace(record.GroupName))
            {
                record.GroupName = EnsureGroupExists(record.GroupName.Trim(), saveConfig: false);
            }

            if (byId.TryGetValue(record.Id, out var existing))
            {
                existing.Record.GroupName = record.GroupName;
                existing.Name = record.Name;
                existing.Description = record.Description;
                existing.Record.Name = record.Name;
                existing.Record.Description = record.Description;
                if (record.IsFork)
                {
                    existing.Record.IsFork = true;
                }

                if (!string.IsNullOrWhiteSpace(record.EffortLevel) && string.IsNullOrWhiteSpace(existing.EffortLevel))
                {
                    existing.EffortLevel = record.EffortLevel;
                }

                if (record.LastViewedAtUtc is { } diskViewedUtc &&
                    (existing.Record.LastViewedAtUtc is null || diskViewedUtc > existing.Record.LastViewedAtUtc.Value))
                {
                    existing.Record.LastViewedAtUtc = diskViewedUtc;
                }

                existing.MergeDismissedSubagentIds(record.DismissedSubagentIds);
                if (!string.IsNullOrWhiteSpace(record.SessionId) && string.IsNullOrWhiteSpace(existing.SessionId))
                {
                    existing.SessionId = record.SessionId;
                }
            }
            else
            {
                var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
                vm.LoadTranscriptFromDisk();
                vm.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
                RegisterAgent(vm);
            }
        }

        RefreshGroups();
        if (SelectedAgent is not null && !_allAgents.Contains(SelectedAgent))
        {
            SelectedAgent = GetFlatAgents().FirstOrDefault();
        }
    }

    private void LoadPersistedAgents()
    {
        if (_config.Groups is not null)
        {
            foreach (var group in _config.Groups)
            {
                if (!string.IsNullOrWhiteSpace(group))
                {
                    EnsureGroupExists(group.Trim(), saveConfig: false);
                }
            }
        }

        var records = _store.LoadAgents();
        foreach (var record in records)
        {
            if (!string.IsNullOrWhiteSpace(record.GroupName))
            {
                record.GroupName = EnsureGroupExists(record.GroupName.Trim(), saveConfig: false);
            }

            var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
            var projectsOverride = !string.IsNullOrWhiteSpace(_userProfileOverride)
                ? Path.Combine(_userProfileOverride, ".claude", "projects")
                : null;
            vm.LoadTranscriptFromDisk(projectsOverride);
            RegisterAgent(vm);
        }

        RefreshGroups();
        RestoreSelectedChatFromConfig();
    }

    private void RestoreSelectedChatFromConfig()
    {
        var flat = GetFlatAgents();
        AgentViewModel? initialAgent = null;
        if (!string.IsNullOrWhiteSpace(_config.LastSelectedAgentId))
        {
            initialAgent = _allAgents.FirstOrDefault(a =>
                string.Equals(a.Id, _config.LastSelectedAgentId, StringComparison.Ordinal));
        }

        initialAgent ??= flat.FirstOrDefault();

        _isRestoringPersistedState = true;
        try
        {
            SelectedAgent = initialAgent;
            if (initialAgent is not null && !string.IsNullOrWhiteSpace(_config.LastSelectedSubagentId))
            {
                var restoredSub = initialAgent.FindSubagentByKey(_config.LastSelectedSubagentId);
                if (restoredSub is not null)
                {
                    if (initialAgent.HasVisibleSubagents)
                    {
                        initialAgent.IsSubagentsExpanded = true;
                    }

                    ExpandSubagentAncestors(restoredSub);
                    SelectedSubagent = restoredSub;
                }
                else
                {
                    _pendingRestoreAgentId = initialAgent.Id;
                    _pendingRestoreSubagentId = _config.LastSelectedSubagentId;
                }
            }
        }
        finally
        {
            _isRestoringPersistedState = false;
        }
    }

    private void TryRestorePendingSubagent(AgentViewModel agent)
    {
        if (_pendingRestoreSubagentId is null ||
            !string.Equals(_pendingRestoreAgentId, agent.Id, StringComparison.Ordinal) ||
            !ReferenceEquals(SelectedAgent, agent) ||
            SelectedSubagent is not null)
        {
            return;
        }

        var lateSub = agent.FindSubagentByKey(_pendingRestoreSubagentId);
        if (lateSub is null)
        {
            return;
        }

        _isRestoringPersistedState = true;
        try
        {
            if (agent.HasVisibleSubagents)
            {
                agent.IsSubagentsExpanded = true;
            }

            ExpandSubagentAncestors(lateSub);
            SelectedSubagent = lateSub;
        }
        finally
        {
            _isRestoringPersistedState = false;
        }

        _pendingRestoreSubagentId = null;
        _pendingRestoreAgentId = null;
    }

    private void OnAgentChanged(AgentViewModel _)
    {
        RefreshGroups();
        SaveAgents();
    }

    private void SaveAgents()
    {
        var snapshot = CreateAgentRecordSnapshot();
        _isDirtyForSave = true;

        lock (_saveQueueLock)
        {
            _queuedSaveSnapshot = snapshot;
            if (!_isSaveWorkerRunning)
            {
                _isSaveWorkerRunning = true;
                _pendingSaveTask = Task.Run(DrainSaveQueueAsync);
            }
        }
    }

    private List<AgentRecord> CreateAgentRecordSnapshot()
    {
        return _allAgents
            .Select(a => new AgentRecord
            {
                Id = a.Record.Id,
                Name = a.Record.Name,
                Description = a.Record.Description,
                WorkingDirectory = a.Record.WorkingDirectory,
                SessionId = a.Record.SessionId,
                Status = a.Record.Status,
                ParentAgentId = a.Record.ParentAgentId,
                ParentToolUseId = a.Record.ParentToolUseId,
                WorktreePath = a.Record.WorktreePath,
                PermissionMode = a.Record.PermissionMode,
                Model = a.Record.Model,
                EffortLevel = a.Record.EffortLevel,
                GroupName = a.Record.GroupName,
                Notes = a.Record.Notes,
                DraftInput = a.Record.DraftInput,
                Environment = a.Record.Environment is { Count: > 0 }
                    ? new Dictionary<string, string>(a.Record.Environment, StringComparer.Ordinal)
                    : null,
                IsViewed = a.Record.IsViewed,
                IsFork = a.Record.IsFork,
                IsSubagentsExpanded = a.Record.IsSubagentsExpanded,
                ShowCompletedSubagents = a.Record.ShowCompletedSubagents,
                ExpandedSubagentIds = a.Record.ExpandedSubagentIds is { Count: > 0 }
                    ? new List<string>(a.Record.ExpandedSubagentIds)
                    : null,
                DismissedSubagentIds = a.Record.DismissedSubagentIds is { Count: > 0 }
                    ? new List<string>(a.Record.DismissedSubagentIds)
                    : null,
                CreatedAtUtc = a.Record.CreatedAtUtc,
                UpdatedAtUtc = a.Record.UpdatedAtUtc,
                LastViewedAtUtc = a.Record.LastViewedAtUtc
            })
            .ToList();
    }

    private async Task DrainSaveQueueAsync()
    {
        while (true)
        {
            List<AgentRecord>? batch;
            lock (_saveQueueLock)
            {
                batch = _queuedSaveSnapshot;
                _queuedSaveSnapshot = null;
                if (batch is null)
                {
                    _isSaveWorkerRunning = false;
                    return;
                }
            }

            await _saveLock.WaitAsync().ConfigureAwait(false);
            try
            {
                _store.SaveAgents(batch);
            }
            finally
            {
                _saveLock.Release();
            }

            bool queueEmptyNow;
            lock (_saveQueueLock)
            {
                queueEmptyNow = _queuedSaveSnapshot is null;
            }

            if (queueEmptyNow)
            {
                _isDirtyForSave = false;
                var client = _hostClient;
                if (client is { IsConnected: true })
                {
                    _ = client.NotifyAgentsChangedAsync();
                }
            }
        }
    }

    private async Task FlushSaveAsync()
    {
        try
        {
            await _pendingSaveTask.ConfigureAwait(false);
        }
        catch
        {
        }

        await _saveLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _store.SaveAgents(CreateAgentRecordSnapshot());
            _isDirtyForSave = false;
        }
        finally
        {
            _saveLock.Release();
        }
    }
}
