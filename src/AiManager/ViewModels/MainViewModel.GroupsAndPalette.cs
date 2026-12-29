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

    private void RefreshGroups()
    {
        foreach (var agent in _allAgents)
        {
            agent.ParentAgent = null;
            if (agent.Forks.Count > 0)
            {
                agent.Forks.Clear();
            }

            agent.NotifyForksChanged();
        }

        SyncCollection(
            NeedsYouAgents,
            _allAgents.Where(a => a.ParentAgent is null &&
                                  string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                                  a.Status == AgentStatus.NeedsYou)
                .OrderByDescending(a => a.Record.UpdatedAtUtc).ToList());
        SyncCollection(
            WorkingAgents,
            _allAgents.Where(a => a.ParentAgent is null &&
                                  string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                                  a.Status == AgentStatus.Working)
                .OrderByDescending(a => a.Record.UpdatedAtUtc).ToList());
        SyncCollection(
            DoneAgents,
            _allAgents.Where(a => a.ParentAgent is null &&
                                  string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                                  a.Status == AgentStatus.Done)
                .OrderByDescending(a => a.Record.UpdatedAtUtc).ToList());

        var desiredUngrouped = new List<AgentViewModel>(NeedsYouAgents.Count + WorkingAgents.Count + DoneAgents.Count);
        desiredUngrouped.AddRange(NeedsYouAgents);
        desiredUngrouped.AddRange(WorkingAgents);
        desiredUngrouped.AddRange(DoneAgents);
        SyncCollection(UngroupedAgents, desiredUngrouped);
        if (NeedsYouAgents.Count > 0)
        {
            IsUngroupedExpanded = true;
        }

        var desiredGroups = new List<AgentGroupViewModel>(_groupNames.Count);
        foreach (var groupName in _groupNames)
        {
            if (!_groupVmsByName.TryGetValue(groupName, out var groupVm))
            {
                groupVm = new AgentGroupViewModel(groupName);
                _groupVmsByName[groupName] = groupVm;
            }

            var members = _allAgents
                .Where(a => a.ParentAgent is null &&
                            !string.IsNullOrWhiteSpace(a.Record.GroupName) &&
                            string.Equals(a.Record.GroupName, groupName, StringComparison.OrdinalIgnoreCase))
                .OrderBy(a => a.Status switch
                {
                    AgentStatus.NeedsYou => 0,
                    AgentStatus.Working => 1,
                    _ => 2
                })
                .ThenByDescending(a => a.Record.UpdatedAtUtc)
                .ToList();

            SyncCollection(groupVm.Agents, members);
            if (members.Any(m => m.Status == AgentStatus.NeedsYou))
            {
                groupVm.IsExpanded = true;
            }

            groupVm.NotifySummaryChanged();
            desiredGroups.Add(groupVm);
        }

        SyncGroupCollection(CustomGroups, desiredGroups);

        OnPropertyChanged(nameof(HasNeedsYou));
        OnPropertyChanged(nameof(HasWorking));
        OnPropertyChanged(nameof(HasDone));
        OnPropertyChanged(nameof(HasAnyUngroupedAgents));
        OnPropertyChanged(nameof(UngroupedCountText));
        OnPropertyChanged(nameof(IsUngroupedEmpty));
        OnPropertyChanged(nameof(HasCustomGroups));
        OnPropertyChanged(nameof(HasAnyAgents));
        RefreshActiveForkFamily();
    }

    private List<AgentViewModel> GetRootAgentsOrdered()
    {
        var roots = new List<AgentViewModel>(NeedsYouAgents.Count + WorkingAgents.Count + DoneAgents.Count);
        roots.AddRange(NeedsYouAgents);
        roots.AddRange(WorkingAgents);
        roots.AddRange(DoneAgents);
        foreach (var group in CustomGroups)
        {
            roots.AddRange(group.Agents);
        }

        return roots;
    }

    private static void SyncGroupCollection(ObservableCollection<AgentGroupViewModel> target, List<AgentGroupViewModel> desired)
    {
        if (target.Count == desired.Count && target.SequenceEqual(desired))
        {
            return;
        }

        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            var currentIndex = target.IndexOf(item);
            if (currentIndex < 0)
            {
                target.Insert(i, item);
            }
            else if (currentIndex != i)
            {
                target.Move(currentIndex, i);
            }
        }
    }

    private List<AgentViewModel> GetFlatAgents()
    {
        var flat = new List<AgentViewModel>(_allAgents.Count);
        foreach (var root in GetRootAgentsOrdered())
        {
            AppendFlatAgents(root, flat);
        }

        return flat;
    }

    private static void AppendFlatAgents(AgentViewModel agent, List<AgentViewModel> flat)
    {
        flat.Add(agent);
        foreach (var fork in agent.Forks)
        {
            AppendFlatAgents(fork, flat);
        }
    }

    private void HandleActiveConversationUpdated()
    {
        if (SelectedSubagent is null)
        {
            ScrollToBottomRequested?.Invoke(false);
        }
    }

    private void HandleActiveSubagentConversationUpdated(SubagentViewModel sub)
    {
        if (ReferenceEquals(SelectedSubagent, sub))
        {
            ScrollToBottomRequested?.Invoke(false);
        }
    }

    private void OnSelectedConversationPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentViewModel.HasUserMessageDots))
        {
            OnPropertyChanged(nameof(HasActiveUserMessages));
        }
        else if (e.PropertyName is nameof(AgentViewModel.HasSubagents) or nameof(AgentViewModel.HasVisibleSubagents))
        {
            if (SelectedSubagent is { } selectedSub &&
                ReferenceEquals(selectedSub.Parent, sender) &&
                !selectedSub.Parent.Subagents.Contains(selectedSub))
            {
                SelectedSubagent = null;
            }

            NotifyThreadRibbonChanged();
        }
        else if (e.PropertyName == nameof(AgentViewModel.IsSubagentsExpanded))
        {
            if (SelectedAgent is { } a && !IsSideChatOpen)
            {
                IsThreadDeckOpen = a.IsSubagentsExpanded && IsThreadRibbonVisible;
            }

            NotifyThreadRibbonChanged();
        }
    }

    private void MergeSlashCommands(List<SlashCommandInfo> commands)
    {
        var byName = new Dictionary<string, SlashCommandInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in _liveSlashCommands)
        {
            UpsertSlashCommand(byName, cmd);
        }

        foreach (var cmd in commands)
        {
            UpsertSlashCommand(byName, cmd);
        }

        _liveSlashCommands = byName.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var snapshot = _liveSlashCommands.ToList();
        _ = Task.Run(() =>
        {
            try
            {
                _store.SaveCachedSlashCommands(snapshot);
            }
            catch
            {
            }
        });

        RebuildSlashCommands();
    }

    private void RefreshProjectSkills(string? workingDirectory)
    {
        if (string.Equals(_lastProjectSkillDir, workingDirectory, StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _lastProjectSkillDir = workingDirectory;
        var version = ++_projectSkillsRequestVersion;

        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            if (_projectSkills.Count > 0)
            {
                _projectSkills = [];
                RebuildSlashCommands();
            }

            return;
        }

        if (_projectSkillsCache.TryGetValue(workingDirectory, out var cached))
        {
            if (!_projectSkills.SequenceEqual(cached.Skills))
            {
                _projectSkills = cached.Skills;
                RebuildSlashCommands();
            }

            if (DateTimeOffset.UtcNow - cached.LoadedAt < ProjectSkillsCacheTtl)
            {
                return;
            }
        }

        if (Avalonia.Application.Current is null)
        {
            var discovered = SkillDiscoveryService.DiscoverProjectSkills(workingDirectory);
            _projectSkillsCache[workingDirectory] = (DateTimeOffset.UtcNow, discovered);
            if (!_projectSkills.SequenceEqual(discovered))
            {
                _projectSkills = discovered;
                RebuildSlashCommands();
            }

            return;
        }

        if (!_projectSkillsCache.ContainsKey(workingDirectory) && _projectSkills.Count > 0)
        {
            _projectSkills = [];
            RebuildSlashCommands();
        }

        var dirSnapshot = workingDirectory;
        _ = Task.Run(() =>
        {
            var discovered = SkillDiscoveryService.DiscoverProjectSkills(dirSnapshot);
            DispatchToUi(() =>
            {
                _projectSkillsCache[dirSnapshot] = (DateTimeOffset.UtcNow, discovered);
                if (version != _projectSkillsRequestVersion ||
                    !string.Equals(_lastProjectSkillDir, dirSnapshot, StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }

                if (!_projectSkills.SequenceEqual(discovered))
                {
                    _projectSkills = discovered;
                    RebuildSlashCommands();
                }
            });
        });
    }

    private void RebuildSlashCommands()
    {
        var merged = new Dictionary<string, SlashCommandInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var cmd in CreateDefaultSlashCommands())
        {
            UpsertSlashCommand(merged, cmd);
        }

        if (EnableChrome)
        {
            UpsertSlashCommand(merged, new SlashCommandInfo("claude-in-chrome", "Use Claude in Chrome browser tools", string.Empty, "claude"));
        }

        foreach (var cmd in _userSkills)
        {
            UpsertSlashCommand(merged, cmd);
        }

        foreach (var cmd in _projectSkills)
        {
            UpsertSlashCommand(merged, cmd);
        }

        foreach (var cmd in _liveSlashCommands)
        {
            UpsertSlashCommand(merged, cmd);
        }

        _allSlashCommands = merged.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        NotifyInputModeChanged();
        if (IsSlashPopupOpen)
        {
            UpdateSlashPopup(InputText);
        }
    }

    private static void UpsertSlashCommand(Dictionary<string, SlashCommandInfo> target, SlashCommandInfo incoming)
    {
        var cleanName = incoming.Name.Trim().TrimStart('/');
        if (string.IsNullOrWhiteSpace(cleanName))
        {
            return;
        }

        if (!target.TryGetValue(cleanName, out var existing))
        {
            target[cleanName] = new SlashCommandInfo(cleanName, incoming.Description, incoming.ArgumentHint, incoming.Source);
            return;
        }

        var desc = !string.IsNullOrWhiteSpace(incoming.Description) ? incoming.Description : existing.Description;
        var hint = !string.IsNullOrWhiteSpace(incoming.ArgumentHint) ? incoming.ArgumentHint : existing.ArgumentHint;
        var source = existing.Source is "app" or "skill"
            ? existing.Source
            : (incoming.Source is "app" or "skill"
                ? incoming.Source
                : (!string.IsNullOrWhiteSpace(incoming.Source) ? incoming.Source : existing.Source));
        target[cleanName] = new SlashCommandInfo(existing.Name, desc, hint, source);
    }

    private void UpdateSlashPopup(string text)
    {
        if (!text.StartsWith('/') || text.Contains(' ') || text.Contains('\n') || text.Contains('\r'))
        {
            IsSlashPopupOpen = false;
            return;
        }

        var query = text[1..];
        List<SlashCommandInfo> matches;
        if (string.IsNullOrEmpty(query))
        {
            matches = _allSlashCommands.Take(100).ToList();
        }
        else
        {
            matches = _allSlashCommands
                .Select(c =>
                {
                    if (c.Name.StartsWith(query, StringComparison.OrdinalIgnoreCase))
                    {
                        return (Cmd: c, Rank: 0);
                    }

                    if (c.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        return (Cmd: c, Rank: 1);
                    }

                    if (c.Description.Contains(query, StringComparison.OrdinalIgnoreCase))
                    {
                        return (Cmd: c, Rank: 2);
                    }

                    return (Cmd: c, Rank: -1);
                })
                .Where(x => x.Rank >= 0)
                .OrderBy(x => x.Rank)
                .ThenBy(x => x.Cmd.Name, StringComparer.OrdinalIgnoreCase)
                .Select(x => x.Cmd)
                .Take(100)
                .ToList();
        }

        FilteredSlashCommands.Clear();
        foreach (var match in matches)
        {
            FilteredSlashCommands.Add(match);
        }

        SelectedSlashIndex = 0;
        IsSlashPopupOpen = FilteredSlashCommands.Count > 0;
    }

    private void UpdateMentionPopup(string text, int caretIndex)
    {
        var targetAgent = SelectedSubagent?.Parent ?? SelectedAgent;
        if (IsSlashPopupOpen || targetAgent is null)
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
            return;
        }

        if (!FileMentionService.TryFindActiveMention(text, caretIndex, out var span))
        {
            _activeMentionSpan = null;
            IsMentionPopupOpen = false;
            return;
        }

        _activeMentionSpan = span;
        var dir = targetAgent.WorkingDirectory;
        var cacheValid = string.Equals(_cachedMentionDir, dir, StringComparison.OrdinalIgnoreCase) &&
                         (DateTimeOffset.UtcNow - _cachedMentionAt) < TimeSpan.FromSeconds(15);

        if (cacheValid)
        {
            PopulateFilteredMentions(_cachedMentionEntries, span.Query);
            return;
        }

        var version = ++_mentionLoadVersion;
        _ = Task.Run(() =>
        {
            var entries = FileMentionService.ListWorkspaceEntries(dir);
            DispatchToUi(() =>
            {
                if (version != _mentionLoadVersion)
                {
                    return;
                }

                _cachedMentionDir = dir;
                _cachedMentionAt = DateTimeOffset.UtcNow;
                _cachedMentionEntries = entries;

                var latestAgent = SelectedSubagent?.Parent ?? SelectedAgent;
                if (latestAgent is null ||
                    !string.Equals(latestAgent.WorkingDirectory, dir, StringComparison.OrdinalIgnoreCase) ||
                    IsSlashPopupOpen)
                {
                    return;
                }

                if (FileMentionService.TryFindActiveMention(InputText, _inputCaretIndex, out var latestSpan))
                {
                    _activeMentionSpan = latestSpan;
                    PopulateFilteredMentions(entries, latestSpan.Query);
                }
            });
        });
    }

    private void PopulateFilteredMentions(IReadOnlyList<FileMentionItem> entries, string query)
    {
        var matches = FileMentionService.FilterEntries(entries, query, 60);
        FilteredFileMentions.Clear();
        foreach (var match in matches)
        {
            FilteredFileMentions.Add(match);
        }

        SelectedMentionIndex = 0;
        IsMentionPopupOpen = FilteredFileMentions.Count > 0;
    }

    public bool SyncModelsCacheFromDiskAndCheckIfStale(string? claudePathOverride = null)
    {
        var diskCacheWrite = _store.GetModelsCacheLastWriteUtc();
        if (diskCacheWrite.HasValue &&
            (!_lastLoadedModelsCacheWriteUtc.HasValue || diskCacheWrite.Value > _lastLoadedModelsCacheWriteUtc.Value))
        {
            var diskModels = _store.LoadCachedModels();
            if (diskModels.Count > 0)
            {
                _availableModels = diskModels;
                _lastLoadedModelsCacheWriteUtc = diskCacheWrite;
                OnPropertyChanged(nameof(AvailableModels));
                RefreshAllAgentsStartupInfo();
            }
        }

        var claudePath = claudePathOverride ?? (_claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath));
        var claudeWrite = TryGetFileLastWriteUtc(claudePath);
        return _lastModelsRefreshClaudeWriteUtc is null ||
               (claudeWrite.HasValue && claudeWrite.Value > _lastModelsRefreshClaudeWriteUtc.Value);
    }

    public async Task RefreshAvailableModelsAsync(CancellationToken cancellationToken = default, bool force = false)
    {
        if (IsRefreshingModels)
        {
            return;
        }

        IsRefreshingModels = true;
        try
        {
            var configuredClaudePath = _config.ClaudePath;
            var cachedClaudePath = _claudePath;
            var lastCacheWriteUtc = _lastLoadedModelsCacheWriteUtc;
            var env = _config.Environment;
            var discoveryResult = await Task.Run(async () =>
            {
                var claudePath = cachedClaudePath ?? ClaudeLocator.FindClaudeExecutable(configuredClaudePath);
                var claudeWriteUtc = TryGetFileLastWriteUtc(claudePath);
                if (!force &&
                    lastCacheWriteUtc.HasValue &&
                    (!claudeWriteUtc.HasValue || claudeWriteUtc.Value <= lastCacheWriteUtc.Value))
                {
                    return (claudePath, claudeWriteUtc, Models: new List<ModelOptionInfo>(), CacheIsFresh: true);
                }

                var models = await ClaudeModelDiscoveryService.FetchModelsAsync(
                    claudePath,
                    env,
                    cancellationToken).ConfigureAwait(false);
                return (claudePath, claudeWriteUtc, Models: models, CacheIsFresh: false);
            }, cancellationToken).ConfigureAwait(false);

            if (discoveryResult.Models.Count > 0)
            {
                await DispatchToUiAsync(() =>
                {
                    _claudePath ??= discoveryResult.claudePath;
                    MergeAvailableModels(discoveryResult.Models, fromAuthoritativeDiscovery: true, claudeWriteUtc: discoveryResult.claudeWriteUtc);
                }).ConfigureAwait(false);
            }
            else if (discoveryResult.CacheIsFresh)
            {
                var freshWriteUtc = discoveryResult.claudeWriteUtc ?? lastCacheWriteUtc;
                await DispatchToUiAsync(() =>
                {
                    _claudePath ??= discoveryResult.claudePath;
                    _lastModelsRefreshClaudeWriteUtc = freshWriteUtc;
                }).ConfigureAwait(false);
            }
            else
            {
                await DispatchToUiAsync(() => _claudePath ??= discoveryResult.claudePath).ConfigureAwait(false);
            }
        }
        finally
        {
            await DispatchToUiAsync(() => IsRefreshingModels = false).ConfigureAwait(false);
        }
    }

    private void MergeAvailableModels(List<ModelOptionInfo> models)
    {
        MergeAvailableModels(models, fromAuthoritativeDiscovery: false);
    }

    public void MergeAvailableModels(List<ModelOptionInfo> models, bool fromAuthoritativeDiscovery, DateTime? claudeWriteUtc = null)
    {
        if (models.Count == 0)
        {
            return;
        }

        if (!fromAuthoritativeDiscovery && _hasAuthoritativeLiveModels)
        {
            var existingResolved = new HashSet<string>(
                _availableModels.Select(m => m.ResolvedModel).Where(s => !string.IsNullOrWhiteSpace(s)),
                StringComparer.OrdinalIgnoreCase);
            var hasNewerModel = models.Any(m =>
                !string.IsNullOrWhiteSpace(m.ResolvedModel) && !existingResolved.Contains(m.ResolvedModel));
            if (!hasNewerModel)
            {
                return;
            }
        }

        _availableModels = models;
        if (fromAuthoritativeDiscovery)
        {
            _hasAuthoritativeLiveModels = true;
            _lastModelsRefreshClaudeWriteUtc = claudeWriteUtc ?? TryGetFileLastWriteUtc(_claudePath);
        }

        OnPropertyChanged(nameof(AvailableModels));
        RefreshAllAgentsStartupInfo();
        var snapshot = models.ToList();
        _ = Task.Run(() =>
        {
            try
            {
                _store.SaveCachedModels(snapshot);
                _lastLoadedModelsCacheWriteUtc = _store.GetModelsCacheLastWriteUtc();
            }
            catch
            {
            }
        });
    }

    private Task RestartAgentForUpdatedCliAsync(AgentViewModel agent)
    {
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        return RestartAgentCoreAsync(agent);
    }

    private async Task RestartAgentCoreAsync(AgentViewModel agent)
    {
        try
        {
            await agent.RestartProcessAsync(
                _claudePath,
                DisableHooks,
                _config.PermissionMode,
                _config.Environment,
                EnableChrome,
                _config.AutoRemoteControl);
        }
        catch (Exception ex)
        {
            agent.ErrorMessage = ex.Message;
        }
    }

    private static DateTime? TryGetFileLastWriteUtc(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        try
        {
            return File.Exists(path) ? File.GetLastWriteTimeUtc(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private void RefreshAllAgentsStartupInfo(IReadOnlyDictionary<string, ClaudeUserSettings>? preloadedSettings = null)
    {
        foreach (var agent in _allAgents)
        {
            ClaudeUserSettings? preloaded = null;
            if (preloadedSettings is not null && !string.IsNullOrWhiteSpace(agent.WorkingDirectory))
            {
                preloadedSettings.TryGetValue(agent.WorkingDirectory, out preloaded);
            }

            agent.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels, preloadedSettings: preloaded);
        }
    }

    private static void DispatchToUi(Action action)
    {
        if (Avalonia.Application.Current is not null)
        {
            Avalonia.Threading.Dispatcher.UIThread.Post(action);
        }
        else
        {
            action();
        }
    }

    private static Task DispatchToUiAsync(Action action)
    {
        if (Avalonia.Application.Current is null || Avalonia.Threading.Dispatcher.UIThread.CheckAccess())
        {
            action();
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            try
            {
                action();
                tcs.TrySetResult();
            }
            catch (Exception ex)
            {
                tcs.TrySetException(ex);
            }
        });
        return tcs.Task;
    }

    private static List<ModelOptionInfo> CreateDefaultModels()
    {
        List<string> levels = ["low", "medium", "high", "xhigh", "max"];
        return
        [
            new("default", "claude-opus-5-5", "Default (recommended)", "Opus 5.5 · For complex work and everyday tasks", SupportedEffortLevels: levels),
            new("opus", "claude-opus-5-6", "Opus 5.6", "For complex work and everyday tasks", SupportedEffortLevels: levels),
            new("claude-opus-5-5", "claude-opus-5-5", "Opus 5.5", "For complex work and everyday tasks", SupportedEffortLevels: levels),
            new("fable", "claude-fable-5-2", "Fable 5.2", "For your toughest challenges", SupportedEffortLevels: levels),
            new("sonnet", "claude-sonnet-5-6", "Sonnet 5.6", "Most efficient for simpler tasks", SupportedEffortLevels: levels),
            new("claude-sonnet-5-5", "claude-sonnet-5-5", "Sonnet 5.5", "Most efficient for simpler tasks", SupportedEffortLevels: levels),
            new("haiku", "claude-haiku-5-5", "Haiku 5.5", "Fastest for quick answers", SupportedEffortLevels: levels)
        ];
    }

    private void RebuildPaletteItems()
    {
        var all = new List<CommandPaletteItem>
        {
            new("New Agent", Keybinds.GetDisplayShortcut(AppAction.NewAgent), "create spawn start", OpenNewAgent),
            new("New Group", Keybinds.GetDisplayShortcut(AppAction.NewGroup), "group folder organize chats create", OpenNewGroupModal),
            new("Manage All Sessions", Keybinds.GetDisplayShortcut(AppAction.OpenSessionsManager), "sessions list archive delete rename browse", () => _ = OpenSessionsManagerAsync()),
            new("Search Chats & Text", Keybinds.GetDisplayShortcut(AppAction.OpenSearch), "search find grep messages history text notes", OpenSearchModal),
            new("Changed Files & Git Diff", Keybinds.GetDisplayShortcut(AppAction.OpenChangedFiles), "git diff changes modified files patch review", OpenChangedFilesModal),
            new("Edit Agent Name & Description", Keybinds.GetDisplayShortcut(AppAction.EditAgentDetails), "rename description details", OpenEditAgent),
            new("Jump to Next Needs You", Keybinds.GetDisplayShortcut(AppAction.JumpNextNeedsYou), "next attention permission", JumpToNextNeedsYou),
            new("Previous Agent", Keybinds.GetDisplayShortcut(AppAction.PreviousAgent), "navigate up", () => SelectAdjacentAgent(-1)),
            new("Next Agent", Keybinds.GetDisplayShortcut(AppAction.NextAgent), "navigate down", () => SelectAdjacentAgent(1)),
            new("Open Agent in Terminal", Keybinds.GetDisplayShortcut(AppAction.OpenInTerminal), "escape hatch resume cli", () => _ = OpenInTerminalAsync()),
            new("Interrupt Running Agent", Keybinds.GetDisplayShortcut(AppAction.InterruptOrCancel), "stop cancel abort", () => _ = InterruptSelectedAsync()),
            new("Allow Permission (Once)", Keybinds.GetDisplayShortcut(AppAction.AllowPermission), "approve yes", () => _ = HandlePermissionShortcutAsync(true, false)),
            new("Always Allow Permission", Keybinds.GetDisplayShortcut(AppAction.AlwaysAllowPermission), "approve always session", () => _ = HandlePermissionShortcutAsync(true, true)),
            new("Deny Permission", Keybinds.GetDisplayShortcut(AppAction.DenyPermission), "reject no", () => _ = HandlePermissionShortcutAsync(false, false)),
            new("Focus Message Input", Keybinds.GetDisplayShortcut(AppAction.FocusInput), "input type message", () => FocusInputRequested?.Invoke()),
            new("Expand All Tool Groups", Keybinds.GetDisplayShortcut(AppAction.ExpandAllTools), "tools unfold open", () => SelectedAgent?.SetAllToolGroupsExpanded(true)),
            new("Collapse All Tool Groups", Keybinds.GetDisplayShortcut(AppAction.CollapseAllTools), "tools fold close", () => SelectedAgent?.SetAllToolGroupsExpanded(false)),
            new("Toggle Subagents Tree", Keybinds.GetDisplayShortcut(AppAction.ToggleSubagents), "subagent children expand collapse", ToggleSelectedSubagentsExpanded),
            new("Toggle Shells & Monitors", Keybinds.GetDisplayShortcut(AppAction.ToggleTasks), "background shell bash powershell monitor tasks", ToggleSelectedTasksDrawer),
            new("Settings & Environment Variables", Keybinds.GetDisplayShortcut(AppAction.OpenSettings), "settings env environment auto mode permission", OpenSettings),
            new("Cycle Permission Mode", Keybinds.GetDisplayShortcut(AppAction.CyclePermissionMode), "permission mode auto manual accept edits plan", () => _ = CycleSelectedPermissionModeAsync()),
            new("Switch Model", Keybinds.GetDisplayShortcut(AppAction.SwitchModel), "model opus sonnet haiku fable switch", () => OpenModelSwitcherRequested?.Invoke()),
            new("Switch Thinking Effort Level", string.Empty, "thinking effort low medium high xhigh max auto reasoning", () => OpenEffortSwitcherRequested?.Invoke()),
            new("Refresh Models from Claude CLI", string.Empty, "model refresh reload discover latest opus", () => _ = RefreshAvailableModelsAsync(force: true)),
            new("Toggle Remote Control", Keybinds.GetDisplayShortcut(AppAction.ToggleRemoteControl), "remote control mobile browser phone bridge", () => _ = ToggleSelectedRemoteControlAsync(announceUrl: true)),
            new("Toggle Session Notes", Keybinds.GetDisplayShortcut(AppAction.ToggleNotes), "notes memo scratchpad write", () =>
            {
                if (SelectedAgent is not null)
                {
                    SelectedAgent.ToggleNotes();
                    if (SelectedAgent.IsNotesOpen)
                    {
                        FocusNotesRequested?.Invoke();
                    }
                }
            }),
            new("Toggle Left Sidebar", Keybinds.GetDisplayShortcut(AppAction.ToggleSidebar), "sidebar panel hide show collapse expand left", ToggleSidebar),
            new("Keyboard Shortcuts", Keybinds.GetDisplayShortcut(AppAction.OpenShortcuts), "shortcuts keybindings keys hotkeys help reference", OpenShortcutsModal),
            new("Permissions Dashboard", Keybinds.GetDisplayShortcut(AppAction.OpenPermissions), "permissions allow deny conflict blocked rules settings", () => OpenPermissionsDashboard()),
            new("Inspect Agent Prompt & Memory", Keybinds.GetDisplayShortcut(AppAction.OpenPromptInspector), "prompt claude.md rules memory system instructions", () => OpenPromptInspector()),
            new("Open Artifacts in Browser \u2197", Keybinds.GetDisplayShortcut(AppAction.OpenArtifacts), "artifacts claude.ai browser", OpenArtifactsInBrowser),
            new("Inspect Raw JSON Responses", Keybinds.GetDisplayShortcut(AppAction.OpenRawJson), "raw json stream response payload debug inspector", () => OpenRawJsonInspector()),
            new("Toggle Built-in Terminal", Keybinds.GetDisplayShortcut(AppAction.ToggleTerminal), "terminal shell bash console drawer", ToggleSelectedTerminal),
            new("Compact Conversation Context", Keybinds.GetDisplayShortcut(AppAction.CompactConversation), "compact context tokens free", () => _ = CompactSelectedAsync()),
            new("Fork Selected Agent", Keybinds.GetDisplayShortcut(AppAction.ForkAgent), "fork branch duplicate split", () => { if (SelectedAgent is not null) _ = ForkAgentAsync(SelectedAgent); }),
            new("Open Side Chat (/btw)", Keybinds.GetDisplayShortcut(AppAction.OpenSideChat), "side chat btw aside quick question window", () => OpenSideChat()),
            new("Voice Dictation (Microphone)", Keybinds.GetDisplayShortcut(AppAction.VoiceDictation), "voice mic microphone dictate speak talk audio", () => _ = ToggleVoiceDictationAsync()),
            new("Remove Selected Agent", Keybinds.GetDisplayShortcut(AppAction.RemoveAgent), "delete close remove", () => _ = DeleteSelectedAgentAsync()),
            new("Background Host Status", string.Empty, "host daemon socket pid live sessions background", () => _ = OpenHostModalAsync()),
            new("Stop Background Host & Quit", Keybinds.GetDisplayShortcut(AppAction.ShutdownHostAndQuit), "stop kill shutdown host daemon quit exit all", () => _ = ShutdownHostAndQuitAsync())
        };

        foreach (var agent in GetFlatAgents())
        {
            var captured = agent;
            all.Add(new CommandPaletteItem(
                $"Switch to {captured.Name}",
                captured.StatusSymbol,
                $"{captured.Name} {captured.FolderShortName} {captured.WorkingDirectory}",
                () =>
                {
                    IsSessionsManagerOpen = false;
                    SelectAgent(captured);
                }));
        }

        var q = PaletteQuery.Trim();
        var filtered = string.IsNullOrEmpty(q)
            ? all
            : all.Where(i =>
                i.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                i.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        FilteredPaletteItems.Clear();
        foreach (var item in filtered)
        {
            FilteredPaletteItems.Add(item);
        }

        SelectedPaletteIndex = 0;
    }

    private static void SyncCollection(ObservableCollection<AgentViewModel> target, List<AgentViewModel> desired)
    {
        if (target.Count == desired.Count && target.SequenceEqual(desired))
        {
            return;
        }

        for (var i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Contains(target[i]))
            {
                target.RemoveAt(i);
            }
        }

        for (var i = 0; i < desired.Count; i++)
        {
            var item = desired[i];
            var currentIndex = target.IndexOf(item);
            if (currentIndex < 0)
            {
                target.Insert(i, item);
            }
            else if (currentIndex != i)
            {
                target.Move(currentIndex, i);
            }
        }
    }

    private string FormatHint(AppAction action, string label)
    {
        var shortcut = Keybinds.GetDisplayShortcut(action).ToLowerInvariant();
        return string.IsNullOrEmpty(shortcut) ? label : $"{shortcut}   {label}";
    }

    private static bool TryParseRemoteControlSlashCommand(string text, AgentViewModel agent, out bool enabled)
    {
        enabled = true;
        string? arg;
        if (string.Equals(text, "/remote-control", StringComparison.OrdinalIgnoreCase) ||
            text.StartsWith("/remote-control ", StringComparison.OrdinalIgnoreCase))
        {
            arg = text.Length > 15 ? text[15..].Trim() : string.Empty;
        }
        else if (string.Equals(text, "/rc", StringComparison.OrdinalIgnoreCase) ||
                 text.StartsWith("/rc ", StringComparison.OrdinalIgnoreCase))
        {
            arg = text.Length > 3 ? text[3..].Trim() : string.Empty;
        }
        else
        {
            return false;
        }

        if (string.Equals(arg, "off", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "stop", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "disable", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "disconnect", StringComparison.OrdinalIgnoreCase))
        {
            enabled = false;
            return true;
        }

        if (string.Equals(arg, "on", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "start", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(arg, "enable", StringComparison.OrdinalIgnoreCase))
        {
            enabled = true;
            return true;
        }

        enabled = !agent.IsRemoteControlActive || !string.IsNullOrWhiteSpace(agent.RemoteControlUrl);
        return true;
    }

    public static bool TryParseBtwSlashCommand(string text, out string question)
    {
        question = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (string.Equals(trimmed, "/btw", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (trimmed.StartsWith("/btw ", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("/btw\t", StringComparison.OrdinalIgnoreCase) ||
            trimmed.StartsWith("/btw\n", StringComparison.OrdinalIgnoreCase))
        {
            question = trimmed[4..].Trim();
            return true;
        }

        return false;
    }

    private static List<SlashCommandInfo> CreateDefaultSlashCommands() =>
    [
        new("add-dir", "Add, list, or remove extra working directories", "[path|remove <path>]", "app"),
        new("bashes", "Open background shells and tasks", string.Empty, "app"),
        new("btw", "Ask a quick side question without affecting this chat", "<question>", "app"),
        new("bug", "Report a bug in browser", string.Empty, "app"),
        new("chrome", "Show or toggle Claude in Chrome", "[on|off]", "app"),
        new("clear", "Start a new session with empty context", "[name]", "app"),
        new("compact", "Summarize conversation to free context", "[instructions]", "claude"),
        new("context", "Show current context usage", string.Empty, "claude"),
        new("copy", "Copy last assistant response to clipboard", string.Empty, "app"),
        new("cost", "Show session cost and usage", string.Empty, "claude"),
        new("diff", "Open changed files and git diff", string.Empty, "app"),
        new("effort", "Set model effort level", "<low|medium|high|xhigh|max|auto>", "app"),
        new("exit", "Stop this session's background process", string.Empty, "app"),
        new("export", "Export conversation to Markdown", "[path]", "app"),
        new("feedback", "Send feedback in browser", string.Empty, "app"),
        new("focus", "Toggle focus mode by hiding sidebars", "[on|off]", "app"),
        new("fork", "Fork conversation into a new agent", "[name]", "app"),
        new("help", "Show all available slash commands", string.Empty, "app"),
        new("hooks", "Inspect or toggle hooks", "[on|off]", "app"),
        new("ide", "Open interactive Claude CLI for IDE setup", string.Empty, "app"),
        new("init", "Initialize CLAUDE.md for this codebase", string.Empty, "claude"),
        new("install-github-app", "Open interactive Claude CLI to install GitHub App", string.Empty, "app"),
        new("install-slack-app", "Open interactive Claude CLI to install Slack App", string.Empty, "app"),
        new("keybindings", "View or edit keyboard shortcuts", "[edit]", "app"),
        new("login", "Sign in to Claude in the built-in terminal", "[--sso|--console|--email]", "app"),
        new("logout", "Sign out of Claude in the built-in terminal", string.Empty, "app"),
        new("mcp", "List, manage, or log into MCP servers", "[list|login|reconnect|enable|disable]", "app"),
        new("memory", "Open prompt, CLAUDE.md, and memory inspector", string.Empty, "app"),
        new("mode", "Set or cycle permission mode", "[auto|manual|acceptEdits|plan]", "app"),
        new("model", "Switch Claude model or open model picker", "[model]", "app"),
        new("permissions", "Open permissions dashboard", string.Empty, "app"),
        new("plan", "Enter or exit plan mode", "[on|off]", "app"),
        new("plugin", "List or manage plugins", "[list|install|uninstall|enable|disable|update]", "app"),
        new("plugins", "List or manage plugins", "[list|install|uninstall|enable|disable|update]", "app"),
        new("privacy-settings", "Open data privacy settings in browser", string.Empty, "app"),
        new("quit", "Stop this session's background process", string.Empty, "app"),
        new("rate-limit-options", "Open usage and plan settings in browser", string.Empty, "app"),
        new("release-notes", "Open Claude Code changelog and show version", string.Empty, "app"),
        new("remote-control", "Connect or disconnect Claude Remote Control", "[on|off]", "app"),
        new("rename", "Rename current session", "[name]", "app"),
        new("resume", "Open sessions manager", "[query]", "app"),
        new("review", "Review current diff or PR", string.Empty, "claude"),
        new("rewind", "Open session in terminal to rewind", string.Empty, "app"),
        new("sandbox", "Inspect or toggle sandbox setting", "[on|off]", "app"),
        new("settings", "Open app settings", "[general|appearance|environment|shortcuts]", "app"),
        new("shortcuts", "View keyboard shortcuts", "[edit]", "app"),
        new("simplify", "Review changed code for simplification", string.Empty, "claude"),
        new("status", "Show account auth, model, context, and host status", string.Empty, "app"),
        new("statusline", "Open interactive Claude CLI to configure status line", string.Empty, "app"),
        new("tasks", "Open background shells and tasks", string.Empty, "app"),
        new("terminal-setup", "Open interactive Claude CLI for terminal setup", string.Empty, "app"),
        new("theme", "Open appearance settings", string.Empty, "app"),
        new("update", "Check for and install Claude CLI updates", string.Empty, "app"),
        new("upgrade", "Check for and install Claude CLI updates", string.Empty, "app"),
        new("vim", "Open interactive Claude CLI for vim mode", string.Empty, "app"),
        new("voice", "Toggle voice dictation", string.Empty, "app")
    ];
}
