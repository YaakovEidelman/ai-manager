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
    public void SelectAgent(AgentViewModel agent)
    {
        if (ReferenceEquals(SelectedAgent, agent) && SelectedSubagent is null)
        {
            return;
        }

        if (SelectedSubagent is not null)
        {
            if (!ReferenceEquals(SelectedAgent, agent))
            {
                _isBatchSelecting = true;
                try
                {
                    SelectedSubagent = null;
                }
                finally
                {
                    _isBatchSelecting = false;
                }
            }
            else
            {
                SelectedSubagent = null;
            }
        }

        SelectedAgent = agent;
    }

    public void SelectSubagent(SubagentViewModel subagent)
    {
        if (ReferenceEquals(SelectedSubagent, subagent) && ReferenceEquals(SelectedAgent, subagent.Parent))
        {
            return;
        }

        subagent.EnsureTranscriptLoaded();
        var parentChanged = !ReferenceEquals(SelectedAgent, subagent.Parent);
        if (parentChanged)
        {
            _isBatchSelecting = true;
            try
            {
                SelectedAgent = subagent.Parent;
            }
            finally
            {
                _isBatchSelecting = false;
            }

            RefreshProjectSkills(subagent.Parent.WorkingDirectory);
            RefreshActiveForkFamily();
            if (IsSideChatOpen)
            {
                ActiveSideChat = GetOrCreateSideChat(subagent.Parent);
                IsThreadDeckOpen = false;
            }
            else
            {
                IsThreadDeckOpen = IsThreadRibbonVisible && subagent.Parent.IsSubagentsExpanded;
            }

            OnPropertyChanged(nameof(IsSelectedSideChatWorking));
            OnPropertyChanged(nameof(ActiveRightSidebarSubagents));
            OnPropertyChanged(nameof(CompletedRightSidebarSubagents));
            NotifyThreadRibbonChanged();
        }

        SelectedSubagent = subagent;
    }

    [RelayCommand]
    public void ReturnToParentAgent()
    {
        if (SelectedSubagent is null)
        {
            return;
        }

        if (SelectedSubagent.ParentSubagent is { } parentSub)
        {
            SelectSubagent(parentSub);
            return;
        }

        var parent = SelectedSubagent.Parent;
        SelectedSubagent = null;
        SelectedAgent = parent;
    }

    public void ToggleSelectedSubagentsExpanded()
    {
        if (SelectedSubagent is { HasVisibleChildSubagents: true } sub)
        {
            sub.ToggleChildrenExpanded();
            return;
        }

        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        target?.ToggleSubagentsExpanded();
    }

    public void ToggleSelectedTasksDrawer()
    {
        if (IsShellsModalOpen)
        {
            CloseShellsModal();
        }
        else
        {
            OpenShellsModal();
        }
    }

    public void OpenShellsModal(AgentViewModel? agent = null, BackgroundTaskViewModel? task = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null || target.BackgroundTasks.Count == 0)
        {
            return;
        }

        CloseAllModals();
        if (!target.HasRunningTasks && target.HasCompletedBackgroundTasks && !target.ShowCompletedTasks)
        {
            target.ShowCompletedTasks = true;
        }

        ShellsModalAgent = target;

        var pick = task
            ?? target.VisibleBackgroundTasks.FirstOrDefault(t => t.IsRunning)
            ?? target.VisibleBackgroundTasks.FirstOrDefault()
            ?? target.BackgroundTasks[0];
        SelectShellTask(pick);
        IsShellsModalOpen = true;
    }

    public void SelectShellTask(BackgroundTaskViewModel task)
    {
        if (ShellsModalAgent is not null)
        {
            foreach (var item in ShellsModalAgent.BackgroundTasks)
            {
                item.IsSelected = ReferenceEquals(item, task);
            }
        }
        else
        {
            task.IsSelected = true;
        }

        SelectedShellTask = task;
        task.RefreshOutput();
    }

    public void SelectAdjacentShellTask(int delta)
    {
        if (ShellsModalAgent is null || ShellsModalAgent.VisibleBackgroundTasks.Count <= 1)
        {
            return;
        }

        var list = ShellsModalAgent.VisibleBackgroundTasks;
        var currentIdx = SelectedShellTask is not null ? list.IndexOf(SelectedShellTask) : 0;
        if (currentIdx < 0)
        {
            currentIdx = 0;
        }

        var nextIdx = (currentIdx + delta + list.Count) % list.Count;
        SelectShellTask(list[nextIdx]);
    }

    [RelayCommand]
    public void CloseShellsModal()
    {
        IsShellsModalOpen = false;
    }

    [RelayCommand]
    public void RefreshSelectedShellOutput()
    {
        SelectedShellTask?.RefreshOutput();
    }

    private void DetachRawJsonSource() => RawJsonInspector.DetachSource();

    private async Task RestartAgentWithCurrentSettingsAsync(AgentViewModel target)
    {
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        await target.RestartProcessAsync(
            _claudePath,
            DisableHooks,
            _config.PermissionMode,
            _config.Environment,
            EnableChrome,
            _config.AutoRemoteControl);
    }

    private void CloseAllModals()
    {
        GitDiff.Close();
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        PromptInspector.Close();
        RawJsonInspector.Close();
        PermissionsDashboard.Close();
        ChatSearch.Close();
        CancelShortcutCapture();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = false;
        IsHostModalOpen = false;
    }

    public void OpenPromptInspector(AgentViewModel? agent = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        target.EnsureTranscriptLoadedSync();
        CloseAllModals();
        PromptInspector.Open(target);
    }

    [RelayCommand]
    public void RefreshPromptInspector() => PromptInspector.Refresh();

    public void SelectPromptSource(PromptSourceItem source) => PromptInspector.SelectSource(source);

    public void SelectAdjacentPromptSource(int delta) => PromptInspector.SelectAdjacent(delta);

    [RelayCommand]
    public void ClosePromptModal() => PromptInspector.Close();

    [RelayCommand]
    public void OpenArtifactsInBrowser()
    {
        ExternalUrlLauncher(DefaultClaudeArtifactsUrl);
    }

    public void OpenRawJsonInspector(RawJsonEntry? initialEntry = null)
    {
        var sub = IsViewingSubagent ? SelectedSubagent : null;
        var agent = sub is null ? SelectedAgent : null;
        if (sub is null && agent is null)
        {
            return;
        }

        agent?.EnsureTranscriptLoadedSync();
        CloseAllModals();
        RawJsonInspector.Open(agent, sub, initialEntry);
    }

    [RelayCommand]
    public void ToggleSidebar()
    {
        IsSidebarOpen = !IsSidebarOpen;
        _config.IsSidebarOpen = IsSidebarOpen;
        _store.SaveConfig(_config);
    }

    [RelayCommand]
    public void OpenShortcutsModal()
    {
        ShortcutsStatusMessage = string.Empty;
        if (!string.IsNullOrEmpty(ShortcutsSearchText))
        {
            ShortcutsSearchText = string.Empty;
        }

        OpenSettingsAt("shortcuts");
    }

    [RelayCommand]
    public void CloseShortcutsModal()
    {
        CloseSettings();
    }

    public void OpenPermissionsDashboard(AgentViewModel? agent = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        CloseAllModals();
        PermissionsDashboard.Open(target);
    }

    [RelayCommand]
    public void ClosePermissionsModal() => PermissionsDashboard.Close();

    [RelayCommand]
    public void RefreshPermissionsDashboard() => PermissionsDashboard.Refresh();

    [RelayCommand]
    public void SetPermissionsTargetScope(string scope) => PermissionsDashboard.SetTargetScope(scope);

    public void AddPermissionRuleToSelectedScope(string rule, PermissionRuleKind kind) =>
        PermissionsDashboard.AddRuleToSelectedScope(rule, kind);

    [RelayCommand]
    public void AddCustomAllowRule() => PermissionsDashboard.AddCustomAllowRule();

    [RelayCommand]
    public void AddCustomDenyRule() => PermissionsDashboard.AddCustomDenyRule();

    public void RemovePermissionRule(PermissionRuleEntry entry) => PermissionsDashboard.RemoveRule(entry);

    public void ReplaceConflictWithAllow(PermissionConflictItem conflict) =>
        PermissionsDashboard.ReplaceConflictWithAllow(conflict);

    public void ReplaceBlockedDenyWithAllow(BlockedPermissionItemViewModel item, bool useBroad = false) =>
        PermissionsDashboard.ReplaceBlockedDenyWithAllow(item, useBroad);

    [RelayCommand]
    public Task ApplyPermissionsToRunningAgentAsync() => PermissionsDashboard.ApplyToRunningAgentAsync();

    public void BeginShortcutCapture(ShortcutItem item)
    {
        if (!item.HasConfigKey)
        {
            return;
        }

        CancelShortcutCapture();
        item.IsCapturing = true;
        CapturingShortcutItem = item;
        ShortcutsStatusMessage = $"press new key combo for {item.ActionName} · backspace to clear · esc to cancel";
    }

    public void CancelShortcutCapture()
    {
        if (CapturingShortcutItem is not null)
        {
            CapturingShortcutItem.IsCapturing = false;
            CapturingShortcutItem = null;
        }
    }

    public bool AssignCapturedShortcut(Key key, KeyModifiers modifiers)
    {
        if (CapturingShortcutItem is not { ConfigKey: { } configKey } item)
        {
            return false;
        }

        if (key is Key.None or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift
            or Key.LeftAlt or Key.RightAlt or Key.LWin or Key.RWin or Key.System or Key.DeadCharProcessed)
        {
            return true;
        }

        var normalizedMods = KeyChord.NormalizeModifiers(modifiers);
        if (key == Key.Escape && normalizedMods == KeyModifiers.None)
        {
            CancelShortcutCapture();
            ShortcutsStatusMessage = string.Empty;
            return true;
        }

        if ((key == Key.Back || key == Key.Delete) && normalizedMods == KeyModifiers.None)
        {
            ClearShortcut(item);
            return true;
        }

        var chord = new KeyChord(KeybindRegistry.NormalizeKey(key), normalizedMods);
        AssignShortcut(configKey, chord.FormatDisplay());
        return true;
    }

    public void AssignShortcut(string configKey, string spec)
    {
        var def = KeybindRegistry.Definitions.FirstOrDefault(d =>
            string.Equals(d.ConfigKey, configKey, StringComparison.OrdinalIgnoreCase));
        if (def is null)
        {
            return;
        }

        CancelShortcutCapture();
        _config.Keybindings ??= new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        var trimmed = spec?.Trim() ?? string.Empty;
        string statusMessage;

        if (!string.IsNullOrWhiteSpace(trimmed) &&
            !string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase) &&
            KeyChord.TryParse(trimmed, out var newChord))
        {
            var normalizedDisplay = newChord.FormatDisplay();
            string? conflictKey = null;
            if (Keybinds.TryFindActionForChord(newChord, def.Scope, out var conflictAction) &&
                conflictAction != def.Action)
            {
                var conflictDef = KeybindRegistry.Definitions.FirstOrDefault(d => d.Action == conflictAction);
                if (conflictDef is not null)
                {
                    if (string.IsNullOrWhiteSpace(conflictDef.DefaultSpec))
                    {
                        _config.Keybindings.Remove(conflictDef.ConfigKey);
                    }
                    else
                    {
                        _config.Keybindings[conflictDef.ConfigKey] = "none";
                    }

                    conflictKey = conflictDef.ConfigKey;
                }
            }

            if (string.Equals(normalizedDisplay, Keybinds.GetDefaultDisplayShortcut(def.Action), StringComparison.OrdinalIgnoreCase))
            {
                _config.Keybindings.Remove(def.ConfigKey);
            }
            else
            {
                _config.Keybindings[def.ConfigKey] = normalizedDisplay;
            }

            statusMessage = conflictKey is not null
                ? $"assigned {normalizedDisplay} to {def.ConfigKey} (cleared {conflictKey})"
                : $"assigned {normalizedDisplay} to {def.ConfigKey}";
        }
        else
        {
            if (string.IsNullOrWhiteSpace(def.DefaultSpec))
            {
                _config.Keybindings.Remove(def.ConfigKey);
            }
            else
            {
                _config.Keybindings[def.ConfigKey] = "none";
            }

            statusMessage = $"cleared shortcut for {def.ConfigKey}";
        }

        if (_config.Keybindings.Count == 0)
        {
            _config.Keybindings = null;
        }

        ApplyKeybindsUpdated(statusMessage);
    }

    public void ClearShortcut(ShortcutItem item)
    {
        if (!item.HasConfigKey)
        {
            return;
        }

        AssignShortcut(item.ConfigKey!, string.Empty);
    }

    public void ResetShortcut(ShortcutItem item)
    {
        if (!item.HasConfigKey)
        {
            return;
        }

        CancelShortcutCapture();
        if (_config.Keybindings is not null)
        {
            _config.Keybindings.Remove(item.ConfigKey!);
            if (_config.Keybindings.Count == 0)
            {
                _config.Keybindings = null;
            }
        }

        ApplyKeybindsUpdated($"reset {item.ActionName} to default");
    }

    [RelayCommand]
    public void ResetAllShortcuts()
    {
        CancelShortcutCapture();
        _config.Keybindings = null;
        ApplyKeybindsUpdated("reset all shortcuts to defaults");
    }

    private void ApplyKeybindsUpdated(string statusMessage)
    {
        _store.SaveConfig(_config);
        Keybinds = new KeybindRegistry(_config.Keybindings);
        ShortcutsStatusMessage = statusMessage;
        OnPropertyChanged(nameof(HasAnyCustomShortcuts));
        OnPropertyChanged(nameof(EmptyHintNewAgent));
        OnPropertyChanged(nameof(EmptyHintSessions));
        OnPropertyChanged(nameof(EmptyHintCommands));
        OnPropertyChanged(nameof(SidebarSessionsShortcut));
        OnPropertyChanged(nameof(SidebarSettingsShortcut));
        OnPropertyChanged(nameof(PreviousMessageTooltip));
        OnPropertyChanged(nameof(NextMessageTooltip));
        OnPropertyChanged(nameof(ComposerQueueHint));
        OnPropertyChanged(nameof(VoiceButtonTooltip));
        var voiceShortcut = Keybinds.GetDisplayShortcut(AppAction.VoiceDictation);
        foreach (var sideChat in _sideChatsByAgentId.Values)
        {
            sideChat.RefreshVoiceTooltip(voiceShortcut);
        }
        RefreshShortcutsCatalog();
    }

    private void RefreshShortcutsCatalog()
    {
        CancelShortcutCapture();
        ShortcutGroups.Clear();
        foreach (var group in ShortcutsCatalogService.BuildGroups(Keybinds, ShortcutsSearchText))
        {
            ShortcutGroups.Add(group);
        }
    }

    [RelayCommand]
    public void CloseRawJsonModal() => RawJsonInspector.Close();

    public void SelectRawJsonEntry(RawJsonEntry entry) => RawJsonInspector.SelectEntry(entry);

    public void SelectAdjacentRawJsonEntry(int delta) => RawJsonInspector.SelectAdjacent(delta);

    public void DismissBackgroundTask(BackgroundTaskViewModel task)
    {
        AgentViewModel? owner = null;
        if (ShellsModalAgent is not null && ShellsModalAgent.BackgroundTasks.Contains(task))
        {
            owner = ShellsModalAgent;
        }
        else
        {
            foreach (var agent in _allAgents)
            {
                if (agent.BackgroundTasks.Contains(task))
                {
                    owner = agent;
                    break;
                }
            }
        }

        if (owner is null || !owner.RemoveBackgroundTask(task))
        {
            return;
        }

        SyncShellsModalSelectionAfterRemoval(owner, task);
    }

    [RelayCommand]
    public void ClearCompletedShellTasks(AgentViewModel? agent = null)
    {
        var target = agent ?? ShellsModalAgent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        if (target.ClearCompletedBackgroundTasks() > 0)
        {
            SyncShellsModalSelectionAfterRemoval(target, null);
        }
    }

    private void SyncShellsModalSelectionAfterRemoval(AgentViewModel owner, BackgroundTaskViewModel? removedTask)
    {
        if (!IsShellsModalOpen || !ReferenceEquals(ShellsModalAgent, owner))
        {
            return;
        }

        var visible = owner.VisibleBackgroundTasks;
        if (visible.Count == 0)
        {
            SelectedShellTask = null;
            CloseShellsModal();
            return;
        }

        var needsReselect = removedTask is not null
            ? ReferenceEquals(SelectedShellTask, removedTask)
            : SelectedShellTask is null || !visible.Contains(SelectedShellTask);

        if (needsReselect)
        {
            var next = visible.FirstOrDefault(t => t.IsRunning) ?? visible[0];
            SelectShellTask(next);
        }
    }

    [RelayCommand]
    public void ToggleShellsModalCompleted()
    {
        if (ShellsModalAgent is null)
        {
            return;
        }

        ShellsModalAgent.ShowCompletedTasks = !ShellsModalAgent.ShowCompletedTasks;
        SyncShellsModalSelectionAfterRemoval(ShellsModalAgent, null);
    }

    public void ToggleThreadDeck()
    {
        if (!IsThreadRibbonVisible)
        {
            IsThreadDeckOpen = false;
            return;
        }

        var next = !IsThreadDeckOpen;
        IsThreadDeckOpen = next;
        if (SelectedAgent is { HasVisibleSubagents: true } a && a.IsSubagentsExpanded != next)
        {
            a.IsSubagentsExpanded = next;
        }
    }

    public void OpenAgentCrewDeck(AgentViewModel agent)
    {
        SelectAgent(agent);
        if (!agent.HasVisibleSubagents && agent.HasCompletedSubagents)
        {
            agent.ShowCompletedSubagents = true;
        }

        if (agent.HasVisibleSubagents)
        {
            agent.IsSubagentsExpanded = true;
        }

        RefreshActiveForkFamily();
        IsSideChatOpen = false;
        IsThreadDeckOpen = IsThreadRibbonVisible;
    }

    public void DismissAllCompletedSubagentsForSelected()
    {
        if (SelectedAgent is not { } agent)
        {
            return;
        }

        var done = agent.Subagents.Where(s => s.IsDone).ToList();
        foreach (var sub in done)
        {
            DismissSubagent(sub);
        }
    }

    private void RefreshActiveForkFamily()
    {
        ActiveForkFamily.Clear();
        NotifyThreadRibbonChanged();
    }

    private void NotifyThreadRibbonChanged()
    {
        OnPropertyChanged(nameof(HasActiveForkFamily));
        OnPropertyChanged(nameof(ActiveForkFamilyLabel));
        OnPropertyChanged(nameof(HasOtherNeedsYouFork));
        OnPropertyChanged(nameof(HasOtherWorkingFork));
        OnPropertyChanged(nameof(IsThreadRibbonVisible));
        OnPropertyChanged(nameof(IsThreadDeckVisible));
        OnPropertyChanged(nameof(IsRightSidebarVisible));
        OnPropertyChanged(nameof(IsRightSidebarShowingSideChat));
        OnPropertyChanged(nameof(IsRightSidebarShowingSubagents));
        OnPropertyChanged(nameof(ActiveRightSidebarSubagents));
        OnPropertyChanged(nameof(CompletedRightSidebarSubagents));
        OnPropertyChanged(nameof(RightSidebarWidth));
        OnPropertyChanged(nameof(ThreadDeckToggleLabel));
        OnPropertyChanged(nameof(ThreadDeckChevron));
        OnPropertyChanged(nameof(SubagentsPanelButtonText));
        OnPropertyChanged(nameof(SubagentsPanelButtonLabel));
        OnPropertyChanged(nameof(SubagentsPanelCountBadge));
        OnPropertyChanged(nameof(HasSubagentsPanelCountBadge));
        if (!IsThreadRibbonVisible && IsThreadDeckOpen)
        {
            IsThreadDeckOpen = false;
        }
    }

    public void ToggleAgentCompletedSubagents(AgentViewModel agent)
    {
        agent.ShowCompletedSubagents = !agent.ShowCompletedSubagents;
        if (agent.ShowCompletedSubagents && agent.HasVisibleSubagents)
        {
            agent.IsSubagentsExpanded = true;
        }
    }

    private void HandleCompactRequested()
    {
        _ = CompactSelectedAsync();
    }

    public async Task CompactSelectedAsync()
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        await target.SendMessageAsync(
            "/compact",
            _claudePath,
            DisableHooks,
            _config.PermissionMode,
            _config.Environment,
            EnableChrome,
            _config.AutoRemoteControl,
            slashDescription: "Summarize conversation to free context");
    }

    public async Task SetSelectedPermissionModeAsync(string mode)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        await target.SetPermissionModeAsync(mode);
    }

    public Task CycleSelectedPermissionModeAsync()
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return Task.CompletedTask;
        }

        var current = (target.PermissionMode ?? _config.PermissionMode ?? "auto").Trim().ToLowerInvariant();
        var next = current switch
        {
            "auto" => "manual",
            "manual" or "default" => "acceptEdits",
            "acceptedits" => "plan",
            _ => "auto"
        };

        return target.SetPermissionModeAsync(next);
    }

    public async Task SetSelectedModelAsync(ModelOptionInfo option)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        target.SupportsEffort = option.SupportsEffort;
        await target.SetModelAsync(option.Value, option.ResolvedModel);
    }

    public async Task SetSelectedEffortLevelAsync(string effortLevel)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        await target.SetEffortLevelAsync(effortLevel);
    }

    public IReadOnlyList<string> GetSupportedEffortLevelsFor(AgentViewModel? agent)
    {
        if (agent is not null)
        {
            var candidates = new[] { agent.ModelName, agent.Record.Model };
            foreach (var candidate in candidates)
            {
                if (string.IsNullOrWhiteSpace(candidate))
                {
                    continue;
                }

                var match = _availableModels.FirstOrDefault(m =>
                    string.Equals(m.ResolvedModel, candidate.Trim(), StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.Value, candidate.Trim(), StringComparison.OrdinalIgnoreCase));
                if (match?.SupportedEffortLevels is { Count: > 0 })
                {
                    return match.SupportedEffortLevels;
                }
            }
        }

        return ["low", "medium", "high", "xhigh", "max"];
    }

    public async Task SetSelectedRemoteControlAsync(bool enabled, bool announceUrl = false)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        await target.SetRemoteControlAsync(
            enabled,
            _claudePath,
            DisableHooks,
            _config.PermissionMode,
            _config.Environment,
            EnableChrome,
            announceUrl);
    }

    public Task ToggleSelectedRemoteControlAsync(bool announceUrl = false)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return Task.CompletedTask;
        }

        return SetSelectedRemoteControlAsync(!target.IsRemoteControlActive, announceUrl);
    }

    public void JumpToForkParent()
    {
        if (SelectedAgent?.ParentAgent is { } parent)
        {
            SelectAgent(parent);
        }
    }

    public void ToggleSelectedTerminal()
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        target.ToggleTerminal();
        if (target.IsTerminalOpen)
        {
            FocusTerminalRequested?.Invoke();
        }
    }

    public IReadOnlyDictionary<string, string>? GetMergedEnvironmentFor(AgentViewModel? agent)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return _config.Environment;
        }

        return EnvVarParser.Merge(_config.Environment, target.Record.Environment);
    }

    public void RestartSelectedTerminal(int cols, int rows)
    {
        var target = SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return;
        }

        target.RestartTerminal(_config.Environment, cols, rows);
        FocusTerminalRequested?.Invoke();
    }

    public bool EditQueuedMessage(QueuedMessageItem item)
    {
        var agent = SelectedAgent;
        if (agent is null || !agent.QueuedMessages.Contains(item))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(InputText))
        {
            var text = item.Text;
            agent.CancelAnyActiveQueuedEdit();
            agent.RemoveQueuedMessage(item);
            InputText = text;
            FocusInputRequested?.Invoke();
            return true;
        }

        agent.BeginEditQueuedMessage(item);
        return false;
    }

    [RelayCommand]
    public Task SendInputAsync() => SendInputInternalAsync(false);

    [RelayCommand]
    public Task SendInputNowAsync() => SendInputInternalAsync(true);

    private async Task SendInputInternalAsync(bool sendImmediately)
    {
        var targetAgent = SelectedSubagent?.Parent ?? SelectedAgent;
        if (targetAgent is null)
        {
            return;
        }

        var text = InputText.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (TryParseBtwSlashCommand(text, out var btwQuestion))
        {
            InputText = string.Empty;
            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
            OpenSideChat(targetAgent, string.IsNullOrWhiteSpace(btwQuestion) ? null : btwQuestion);
            return;
        }

        ExitPromptHistoryBrowsing(persistDraft: false);
        targetAgent.RecordSentPrompt(text);

        if (text.StartsWith('!'))
        {
            var switchedFromSubagent = SelectedSubagent is not null;
            if (SelectedSubagent is not null)
            {
                SelectedSubagent.DraftInput = string.Empty;
                SelectedSubagent = null;
                SelectedAgent = targetAgent;
            }

            if (!switchedFromSubagent)
            {
                InputText = string.Empty;
            }

            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
            if (AgentViewModel.TryParseBangCommand(text, out var bangCommand))
            {
                _ = targetAgent.RunLocalShellCommandAsync(bangCommand, _config.Environment);
                targetAgent.ScrollState.PinToBottom();
                if (ReferenceEquals(SelectedAgent, targetAgent) && SelectedSubagent is null)
                {
                    ScrollToBottomRequested?.Invoke(true);
                }
            }

            return;
        }

        if (SelectedSubagent is null &&
            (string.Equals(text, "/fork", StringComparison.OrdinalIgnoreCase) ||
             text.StartsWith("/fork ", StringComparison.OrdinalIgnoreCase)))
        {
            InputText = string.Empty;
            IsSlashPopupOpen = false;
            var forkName = text.Length > 5 ? text[5..].Trim() : null;
            await ForkAgentAsync(targetAgent, forkName);
            return;
        }

        if (SelectedSubagent is null && TryParseRemoteControlSlashCommand(text, targetAgent, out var rcEnabled))
        {
            InputText = string.Empty;
            IsSlashPopupOpen = false;
            _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
            targetAgent.ScrollState.PinToBottom();
            await targetAgent.SetRemoteControlAsync(
                rcEnabled,
                _claudePath,
                DisableHooks,
                _config.PermissionMode,
                _config.Environment,
                EnableChrome,
                announceUrl: true);
            if (ReferenceEquals(SelectedAgent, targetAgent) && SelectedSubagent is null)
            {
                ScrollToBottomRequested?.Invoke(true);
            }
            return;
        }

        if (SelectedSubagent is null && await TryHandleLocalSlashCommandAsync(targetAgent, text))
        {
            InputText = string.Empty;
            IsSlashPopupOpen = false;
            IsMentionPopupOpen = false;
            targetAgent.ScrollState.PinToBottom();
            if (ReferenceEquals(SelectedAgent, targetAgent) && SelectedSubagent is null)
            {
                ScrollToBottomRequested?.Invoke(true);
            }
            return;
        }

        var outgoing = SelectedSubagent is not null
            ? $"[Regarding subagent \"{SelectedSubagent.Name}\" ({SelectedSubagent.SubagentType})]: {text}"
            : text;

        var sentFromSubagent = SelectedSubagent is not null;
        if (SelectedSubagent is not null)
        {
            SelectedSubagent.DraftInput = string.Empty;
            SelectedSubagent = null;
            SelectedAgent = targetAgent;
        }

        if (!sentFromSubagent)
        {
            InputText = string.Empty;
        }

        IsSlashPopupOpen = false;
        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        string? slashDescription = null;
        if (!sentFromSubagent && AgentViewModel.TryParseSlashCommand(outgoing, out var cmdToken, out _))
        {
            var cmdName = cmdToken[1..];
            slashDescription = _allSlashCommands
                .FirstOrDefault(c => string.Equals(c.Name, cmdName, StringComparison.OrdinalIgnoreCase))
                ?.Description;
        }

        targetAgent.ScrollState.PinToBottom();
        await targetAgent.SendMessageAsync(outgoing, _claudePath, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl, sendImmediately, slashDescription);
        if (ReferenceEquals(SelectedAgent, targetAgent) && SelectedSubagent is null)
        {
            ScrollToBottomRequested?.Invoke(true);
        }
    }

    public async Task ForkAgentAsync(AgentViewModel source, string? customName = null)
    {
        if (string.IsNullOrWhiteSpace(source.SessionId))
        {
            source.ErrorMessage = "send a message before forking";
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        if (string.IsNullOrWhiteSpace(_claudePath))
        {
            source.ErrorMessage = "claude CLI not found on PATH";
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var name = string.IsNullOrWhiteSpace(customName)
            ? source.Name
            : customName.Trim();

        var record = new AgentRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = name,
            Description = source.Description,
            WorkingDirectory = source.WorkingDirectory,
            SessionId = null,
            ParentAgentId = null,
            IsFork = true,
            GroupName = source.Record.GroupName,
            PermissionMode = source.Record.PermissionMode,
            Model = source.Record.Model,
            EffortLevel = source.Record.EffortLevel,
            Environment = source.Record.Environment is { Count: > 0 }
                ? new Dictionary<string, string>(source.Record.Environment, StringComparer.Ordinal)
                : null,
            Status = AgentStatus.Done,
            CreatedAtUtc = now,
            UpdatedAtUtc = now
        };

        var forked = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
        forked.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        var transcriptPath = PlatformPaths.FindTranscriptPath(source.WorkingDirectory, source.SessionId);
        if (transcriptPath is not null)
        {
            forked.LoadTranscriptFromPath(transcriptPath);
        }

        RegisterAgent(forked);
        source.IsForksExpanded = true;
        RefreshGroups();
        SelectAgent(forked);
        SaveAgents();

        try
        {
            await forked.StartForkedProcessAsync(_claudePath, source.SessionId, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl);
        }
        catch (Exception ex)
        {
            forked.ErrorMessage = ex.Message;
            forked.Status = AgentStatus.NeedsYou;
            RefreshGroups();
            SaveAgents();
        }

        FocusInputRequested?.Invoke();
    }
}
