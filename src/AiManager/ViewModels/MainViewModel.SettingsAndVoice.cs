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
    public void OpenNewAgent()
    {
        OpenNewAgentForGroup(null);
    }

    public void OpenNewAgentForGroup(string? groupName)
    {
        IsPaletteOpen = false;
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
        IsGroupModalOpen = false;
        NewAgentError = null;
        NewAgentName = string.Empty;
        NewAgentDescription = string.Empty;
        NewAgentEnvText = string.Empty;

        NewAgentGroupOptions.Clear();
        NewAgentGroupOptions.Add(NoGroupOption);
        string? matchedGroup = null;
        foreach (var existing in _groupNames)
        {
            NewAgentGroupOptions.Add(existing);
            if (!string.IsNullOrWhiteSpace(groupName) &&
                string.Equals(existing, groupName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                matchedGroup = existing;
            }
        }

        if (!string.IsNullOrWhiteSpace(groupName) && matchedGroup is null)
        {
            var trimmedGroup = groupName.Trim();
            NewAgentGroupOptions.Add(trimmedGroup);
            matchedGroup = trimmedGroup;
        }

        NewAgentSelectedGroup = matchedGroup ?? NoGroupOption;

        if (string.IsNullOrWhiteSpace(NewAgentFolder))
        {
            NewAgentFolder = !string.IsNullOrWhiteSpace(_config.LastFolder)
                ? _config.LastFolder
                : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        IsNewAgentOpen = true;
    }

    [RelayCommand]
    public void AddNewAgentBedrockEnv()
    {
        NewAgentEnvText = MergeBedrockDefaultsIntoEnvText(NewAgentEnvText);
    }

    [RelayCommand]
    public void AddEditAgentBedrockEnv()
    {
        EditAgentEnvText = MergeBedrockDefaultsIntoEnvText(EditAgentEnvText);
    }

    [RelayCommand]
    public void SetNewAgentBedrock(string value)
    {
        var useBedrock = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
        if (useBedrock)
        {
            AddNewAgentBedrockEnv();
            return;
        }

        var parsed = EnvVarParser.Parse(NewAgentEnvText);
        var keysToRemove = parsed.Keys
            .Where(k => string.Equals(k, "CLAUDE_CODE_USE_BEDROCK", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var k in keysToRemove)
        {
            parsed.Remove(k);
        }

        NewAgentEnvText = EnvVarParser.Format(parsed);
    }

    private string MergeBedrockDefaultsIntoEnvText(string currentEnvText)
    {
        var parsed = EnvVarParser.Parse(currentEnvText);
        var merged = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in parsed)
        {
            if (!string.Equals(kv.Key, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
            {
                merged[kv.Key] = kv.Value;
            }
        }

        var bedrockDefaults = BedrockHelper.BuildBedrockEnvironment(_config.BedrockEnvironment);
        merged["CLAUDE_CODE_USE_BEDROCK"] = "1";

        var hasCustomRegion = merged.ContainsKey("AWS_REGION") || merged.ContainsKey("AWS_DEFAULT_REGION");
        foreach (var kv in bedrockDefaults)
        {
            if (string.Equals(kv.Key, "CLAUDE_CODE_USE_BEDROCK", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(kv.Key, "AWS_REGION", StringComparison.OrdinalIgnoreCase) && hasCustomRegion)
            {
                continue;
            }

            if (!merged.ContainsKey(kv.Key))
            {
                merged[kv.Key] = kv.Value;
            }
        }

        return EnvVarParser.Format(merged);
    }

    [RelayCommand]
    public void CloseNewAgent()
    {
        IsNewAgentOpen = false;
        NewAgentError = null;
    }

    [RelayCommand]
    public Task CreateAgentAsync()
    {
        var folder = PlatformPaths.ExpandHome(NewAgentFolder);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            NewAgentError = "Folder does not exist.";
            return Task.CompletedTask;
        }

        var name = NewAgentName.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            if (string.IsNullOrWhiteSpace(name))
            {
                name = "agent";
            }
        }

        var description = string.IsNullOrWhiteSpace(NewAgentDescription) ? null : NewAgentDescription.Trim();
        var parsedEnv = EnvVarParser.Parse(NewAgentEnvText);
        Dictionary<string, string>? agentEnv = parsedEnv.Count > 0 ? parsedEnv : null;

        string? groupName = null;
        if (!string.IsNullOrWhiteSpace(NewAgentSelectedGroup) &&
            !string.Equals(NewAgentSelectedGroup, NoGroupOption, StringComparison.Ordinal))
        {
            groupName = EnsureGroupExists(NewAgentSelectedGroup.Trim(), saveConfig: false);
        }

        var record = new AgentRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = name,
            Description = description,
            WorkingDirectory = folder,
            Environment = agentEnv,
            GroupName = groupName,
            Status = AgentStatus.Done,
            CreatedAtUtc = DateTimeOffset.UtcNow,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
        vm.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        RegisterAgent(vm);

        _config.LastFolder = folder;
        _store.SaveConfig(_config);

        RefreshGroups();
        if (groupName is not null && _groupVmsByName.TryGetValue(groupName, out var groupVm))
        {
            groupVm.IsExpanded = true;
        }
        else if (groupName is null)
        {
            IsUngroupedExpanded = true;
        }
        SelectedAgent = vm;
        SaveAgents();
        IsNewAgentOpen = false;
        IsSessionsManagerOpen = false;
        NewAgentError = null;

        FocusInputRequested?.Invoke();
        return Task.CompletedTask;
    }

    [RelayCommand]
    public void OpenEditAgent()
    {
        if (SelectedAgent is not null)
        {
            OpenEditAgentFor(SelectedAgent);
        }
    }

    public void OpenEditAgentFor(AgentViewModel agent)
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsSettingsOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsGroupModalOpen = false;
        _editingAgent = agent;
        EditAgentName = agent.Name;
        EditAgentDescription = agent.Description ?? string.Empty;
        EditAgentEnvText = EnvVarParser.Format(agent.Record.Environment);
        EditAgentIsRunning = agent.IsProcessRunning;
        IsEditAgentOpen = true;
    }

    [RelayCommand]
    public void CloseEditAgent()
    {
        IsEditAgentOpen = false;
        _editingAgent = null;
    }

    [RelayCommand]
    public void SaveEditAgent()
    {
        var agent = _editingAgent ?? SelectedAgent;
        _editingAgent = null;
        if (agent is null)
        {
            IsEditAgentOpen = false;
            return;
        }

        var parsedEnv = EnvVarParser.Parse(EditAgentEnvText);
        agent.UpdateDetails(EditAgentName, EditAgentDescription, parsedEnv);
        agent.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        if (!string.IsNullOrWhiteSpace(agent.SessionId))
        {
            _catalog.SaveSessionMetadata(agent.SessionId, agent.Name, agent.Description);
        }

        IsEditAgentOpen = false;
    }

    [RelayCommand]
    public async Task SaveAndRestartEditAgentAsync()
    {
        var agent = _editingAgent ?? SelectedAgent;
        SaveEditAgent();
        if (agent is null)
        {
            return;
        }

        _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
        try
        {
            await agent.RestartProcessAsync(_claudePath, DisableHooks, _config.PermissionMode, _config.Environment, EnableChrome, _config.AutoRemoteControl);
        }
        catch (Exception ex)
        {
            agent.ErrorMessage = ex.Message;
        }
    }

    [RelayCommand]
    public void OpenSettings() => OpenSettingsAt("general");

    public void OpenSettingsAt(string section)
    {
        IsPaletteOpen = false;
        IsNewAgentOpen = false;
        IsEditAgentOpen = false;
        IsShellsModalOpen = false;
        IsPromptModalOpen = false;
        IsRawJsonModalOpen = false;
        ClosePermissionsModal();
        DetachRawJsonSource();
        IsDeleteAgentConfirmOpen = false;
        IsDeleteGroupConfirmOpen = false;
        IsSearchModalOpen = false;
        IsSessionsManagerOpen = false;
        IsGroupModalOpen = false;
        CancelShortcutCapture();
        SettingsPermissionMode = _config.PermissionMode ?? string.Empty;
        SettingsGlobalEnvText = EnvVarParser.Format(_config.Environment);
        SettingsBedrockEnvText = EnvVarParser.Format(_config.BedrockEnvironment);
        SettingsEnableChrome = EnableChrome;
        SettingsAutoApprovePermissions = AutoApprovePermissions;
        SettingsAutoApproveDelayText = AutoApprovePermissionDelaySeconds.ToString(CultureInfo.InvariantCulture);
        SettingsNotifyOnAgentDone = _config.NotifyOnAgentDone ?? true;
        SettingsNotifyOnAgentNeedsYou = _config.NotifyOnAgentNeedsYou ?? true;
        SettingsNotifySoundEnabled = _config.NotifySoundEnabled ?? true;
        SettingsNotifyOnlyWhenUnfocused = _config.NotifyOnlyWhenUnfocused ?? true;
        SettingsVoiceMode = EffectiveVoiceMode;
        SettingsWhisperModel = EffectiveWhisperModel;
        OnPropertyChanged(nameof(SettingsVoiceModelStatus));
        SettingsAutoRemoteControl = _config.AutoRemoteControl switch
        {
            true => "true",
            false => "false",
            _ => string.Empty
        };
        SettingsUiScale = FormatScaleSetting(ConfiguredUiScale);
        var normalizedSection = section?.Trim().ToLowerInvariant() switch
        {
            "appearance" => "appearance",
            "environment" => "environment",
            "shortcuts" => "shortcuts",
            _ => "general"
        };
        ActiveSettingsSection = normalizedSection;
        if (normalizedSection == "shortcuts")
        {
            RefreshShortcutsCatalog();
        }

        IsSettingsOpen = true;
    }

    [RelayCommand]
    public void SelectSettingsSection(string section)
    {
        CancelShortcutCapture();
        var normalized = section?.Trim().ToLowerInvariant() switch
        {
            "appearance" => "appearance",
            "environment" => "environment",
            "shortcuts" => "shortcuts",
            _ => "general"
        };
        ActiveSettingsSection = normalized;
        if (normalized == "shortcuts")
        {
            ShortcutsStatusMessage = string.Empty;
            RefreshShortcutsCatalog();
        }
    }

    [RelayCommand]
    public void CloseSettings()
    {
        CancelShortcutCapture();
        IsSettingsOpen = false;
    }

    [RelayCommand]
    public void SetSettingsPermissionMode(string mode)
    {
        SettingsPermissionMode = string.IsNullOrWhiteSpace(mode) ? string.Empty : mode.Trim();
    }

    [RelayCommand]
    public void SetSettingsEnableChrome(string value)
    {
        SettingsEnableChrome = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void SetSettingsAutoApprovePermissions(string value)
    {
        SettingsAutoApprovePermissions = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void SetSettingsNotifyOnAgentDone(string value)
    {
        SettingsNotifyOnAgentDone = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void SetSettingsNotifyOnAgentNeedsYou(string value)
    {
        SettingsNotifyOnAgentNeedsYou = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void SetSettingsNotifySoundEnabled(string value)
    {
        SettingsNotifySoundEnabled = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void SetSettingsNotifyOnlyWhenUnfocused(string value)
    {
        SettingsNotifyOnlyWhenUnfocused = string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    public void SendTestNotification()
    {
        _notificationService.SendTestNotification(new NotificationPreferences(
            SettingsNotifyOnAgentDone,
            SettingsNotifyOnAgentNeedsYou,
            SettingsNotifySoundEnabled,
            SettingsNotifyOnlyWhenUnfocused));
    }

    [RelayCommand]
    public void StepSettingsAutoApproveDelay(string delta)
    {
        var current = int.TryParse(SettingsAutoApproveDelayText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed)
            ? parsed
            : 5;
        var step = int.TryParse(delta?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedDelta)
            ? parsedDelta
            : 0;
        SettingsAutoApproveDelayText = Math.Clamp(current + step, 0, 60).ToString(CultureInfo.InvariantCulture);
    }

    private (bool Enabled, int DelaySeconds) GetAutoApproveSettings() =>
        (AutoApprovePermissions, AutoApprovePermissionDelaySeconds);

    [RelayCommand]
    public void SetSettingsVoiceMode(string value)
    {
        SettingsVoiceMode = string.Equals(value?.Trim(), "toggle", StringComparison.OrdinalIgnoreCase)
            ? "toggle"
            : "hold";
    }

    [RelayCommand]
    public void SetSettingsWhisperModel(string value)
    {
        SettingsWhisperModel = WhisperVoiceService.ResolveModel(value).Id;
    }

    public SideChatViewModel GetOrCreateSideChat(AgentViewModel agent)
    {
        if (_sideChatsByAgentId.TryGetValue(agent.Id, out var existing))
        {
            existing.RefreshVoiceTooltip(Keybinds.GetDisplayShortcut(AppAction.VoiceDictation));
            return existing;
        }

        var sideChat = new SideChatViewModel(
            agent,
            _sideChatMicFactory(),
            _voiceTranscriber,
            () => _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath),
            () => GetMergedEnvironmentFor(agent),
            () => DisableHooks,
            () => EffectiveWhisperModel,
            () => IsVoiceHoldMode);
        sideChat.RefreshVoiceTooltip(Keybinds.GetDisplayShortcut(AppAction.VoiceDictation));
        sideChat.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(SideChatViewModel.IsWorking))
            {
                OnPropertyChanged(nameof(IsSelectedSideChatWorking));
            }
        };
        _sideChatsByAgentId[agent.Id] = sideChat;
        OnPropertyChanged(nameof(IsSelectedSideChatWorking));
        return sideChat;
    }

    public SideChatViewModel? OpenSideChat(AgentViewModel? agent = null, string? initialQuestion = null)
    {
        var target = agent ?? SelectedSubagent?.Parent ?? SelectedAgent;
        if (target is null)
        {
            return null;
        }

        var sideChat = GetOrCreateSideChat(target);
        IsThreadDeckOpen = false;
        ActiveSideChat = sideChat;
        IsSideChatOpen = true;
        FocusSideChatInputRequested?.Invoke();

        if (!string.IsNullOrWhiteSpace(initialQuestion))
        {
            _ = sideChat.SendMessageAsync(initialQuestion);
        }

        return sideChat;
    }

    [RelayCommand]
    public void ToggleSideChat()
    {
        if (IsRightSidebarShowingSideChat)
        {
            CloseSideChat();
        }
        else
        {
            _ = OpenSideChat(null, null);
        }
    }

    [RelayCommand]
    public void CloseSideChat()
    {
        IsSideChatOpen = false;
    }

    [RelayCommand]
    public void OpenSideChatForSelected()
    {
        _ = OpenSideChat(null, null);
    }

    [RelayCommand]
    public Task ToggleVoiceDictationAsync()
    {
        var context = SelectedAgent?.Name;
        if (!Voice.IsActive)
        {
            VoiceDictationStarted?.Invoke();
        }

        return Voice.ToggleAsync(
            EffectiveWhisperModel,
            context,
            t => LiveVoiceTranscriptUpdated?.Invoke(t),
            t => InsertVoiceTranscriptRequested?.Invoke(t),
            () => VoiceDictationCancelled?.Invoke());
    }

    [RelayCommand]
    public Task CancelVoiceDictationAsync() => Voice.CancelAsync(() => VoiceDictationCancelled?.Invoke());

    public void DisposeSideChatForAgent(string agentId)
    {
        if (ActiveSideChat is not null && string.Equals(ActiveSideChat.ParentAgentId, agentId, StringComparison.Ordinal))
        {
            ActiveSideChat = null;
            IsSideChatOpen = false;
        }

        if (_sideChatsByAgentId.Remove(agentId, out var sideChat))
        {
            _ = sideChat.DisposeAsync();
            OnPropertyChanged(nameof(IsSelectedSideChatWorking));
        }
    }

    public async Task DisposeAllSideChatsAsync()
    {
        ActiveSideChat = null;
        IsSideChatOpen = false;
        var list = _sideChatsByAgentId.Values.ToList();
        _sideChatsByAgentId.Clear();
        foreach (var sc in list)
        {
            await sc.DisposeAsync().ConfigureAwait(false);
        }

        await Voice.DisposeAsync().ConfigureAwait(false);
        _voiceTranscriber.Dispose();
    }

    [RelayCommand]
    public void SetSettingsAutoRemoteControl(string value)
    {
        SettingsAutoRemoteControl = value?.Trim() ?? string.Empty;
    }

    [RelayCommand]
    public void SetSettingsUiScale(string value)
    {
        SettingsUiScale = value?.Trim() ?? string.Empty;
    }

    public void UpdateEffectiveUiScale(double layoutMultiplier, double renderScaling)
    {
        var totalPct = (int)Math.Round(layoutMultiplier * Math.Max(0.5, renderScaling) * 100.0);
        EffectiveUiScaleLabel = ConfiguredUiScale.HasValue
            ? $"{(int)Math.Round(ConfiguredUiScale.Value * 100)}%"
            : $"auto ({totalPct}%)";
    }

    [RelayCommand]
    public void SaveSettings()
    {
        _config.PermissionMode = string.IsNullOrWhiteSpace(SettingsPermissionMode)
            ? null
            : SettingsPermissionMode.Trim();
        _config.EnableChrome = SettingsEnableChrome;
        _config.AutoApprovePermissions = SettingsAutoApprovePermissions;
        var parsedAutoDelay = int.TryParse(SettingsAutoApproveDelayText?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var delayVal)
            ? delayVal
            : 5;
        var clampedAutoDelay = Math.Clamp(parsedAutoDelay, 0, 60);
        _config.AutoApprovePermissionDelaySeconds = clampedAutoDelay;
        SettingsAutoApproveDelayText = clampedAutoDelay.ToString(CultureInfo.InvariantCulture);
        _config.NotifyOnAgentDone = SettingsNotifyOnAgentDone;
        _config.NotifyOnAgentNeedsYou = SettingsNotifyOnAgentNeedsYou;
        _config.NotifySoundEnabled = SettingsNotifySoundEnabled;
        _config.NotifyOnlyWhenUnfocused = SettingsNotifyOnlyWhenUnfocused;
        _config.VoiceMode = string.Equals(SettingsVoiceMode, "toggle", StringComparison.OrdinalIgnoreCase)
            ? "toggle"
            : "hold";
        _config.WhisperModel = WhisperVoiceService.ResolveModel(SettingsWhisperModel).Id;
        OnPropertyChanged(nameof(AutoApprovePermissions));
        OnPropertyChanged(nameof(AutoApprovePermissionDelaySeconds));
        OnPropertyChanged(nameof(EffectiveVoiceMode));
        OnPropertyChanged(nameof(IsVoiceHoldMode));
        OnPropertyChanged(nameof(EffectiveWhisperModel));
        OnPropertyChanged(nameof(VoiceButtonTooltip));
        var updatedVoiceKey = Keybinds.GetDisplayShortcut(AppAction.VoiceDictation);
        foreach (var sc in _sideChatsByAgentId.Values)
        {
            sc.RefreshVoiceTooltip(updatedVoiceKey);
        }
        if (!AutoApprovePermissions)
        {
            foreach (var agent in _allAgents)
            {
                agent.CancelPendingAutoApprove();
            }
        }
        _config.AutoRemoteControl = SettingsAutoRemoteControl switch
        {
            "true" => true,
            "false" => false,
            _ => null
        };
        if (string.IsNullOrWhiteSpace(SettingsUiScale))
        {
            _config.UiScale = null;
        }
        else if (double.TryParse(SettingsUiScale, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale) &&
                 parsedScale > 0)
        {
            _config.UiScale = DisplayScaleService.ClampScale(parsedScale);
        }
        else
        {
            _config.UiScale = null;
        }

        ConfiguredUiScale = _config.UiScale;
        var parsedEnv = EnvVarParser.Parse(SettingsGlobalEnvText);
        _config.Environment = parsedEnv.Count == 0 ? null : parsedEnv;
        var parsedBedrock = EnvVarParser.Parse(SettingsBedrockEnvText);
        _config.BedrockEnvironment = parsedBedrock.Count == 0 ? null : parsedBedrock;
        _store.SaveConfig(_config);
        RefreshAllAgentsStartupInfo();
        RebuildSlashCommands();
        CancelShortcutCapture();
        IsSettingsOpen = false;
    }

    private bool IsScaleSelected(double target)
    {
        return double.TryParse(SettingsUiScale, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
               Math.Abs(val - target) < 0.005;
    }

    private static string FormatScaleSetting(double? scale)
    {
        if (scale is not > 0)
        {
            return string.Empty;
        }

        var clamped = DisplayScaleService.ClampScale(scale.Value);
        if (Math.Abs(clamped - 1.0) < 0.005)
        {
            return "1.0";
        }

        if (Math.Abs(clamped - 2.0) < 0.005)
        {
            return "2.0";
        }

        return clamped.ToString("0.##", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    public async Task OpenSessionsManagerAsync()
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
        IsGroupModalOpen = false;
        IsSessionsManagerOpen = true;
        await SessionsManager.LoadAsync(GetOpenSessionIds());
    }

    [RelayCommand]
    public void CloseSessionsManager()
    {
        IsSessionsManagerOpen = false;
    }

    private async Task OpenSessionFromManagerAsync(SessionItemViewModel item)
    {
        if (item.IsArchived)
        {
            var restored = _catalog.UnarchiveSession(item.Session);
            item.UpdateSession(restored);
        }

        var vm = OpenDiscoveredSessionIntoWorkspace(item.Session, item.DisplayTitle, item.Description);
        SessionsManager.RefreshOpenBadges(GetOpenSessionIds());
        IsSessionsManagerOpen = false;
        FocusInputRequested?.Invoke();
        await Task.CompletedTask;
    }

    private AgentViewModel OpenDiscoveredSessionIntoWorkspace(
        DiscoveredSession session,
        string? displayTitleOverride = null,
        string? descriptionOverride = null)
    {
        var existing = _allAgents.FirstOrDefault(a =>
            string.Equals(a.SessionId, session.SessionId, StringComparison.Ordinal));
        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(displayTitleOverride) || descriptionOverride is not null)
            {
                existing.UpdateDetails(displayTitleOverride ?? existing.Name, descriptionOverride);
            }

            SelectAgent(existing);
            return existing;
        }

        var folder = session.WorkingDirectory;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
        {
            folder = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        var fallbackTitle = !string.IsNullOrWhiteSpace(session.UserName)
            ? session.UserName
            : !string.IsNullOrWhiteSpace(session.CustomTitle)
                ? session.CustomTitle
                : !string.IsNullOrWhiteSpace(session.FirstPrompt)
                    ? session.FirstPrompt
                    : session.SessionId;

        var record = new AgentRecord
        {
            Id = Guid.NewGuid().ToString("N")[..12],
            Name = string.IsNullOrWhiteSpace(displayTitleOverride) ? fallbackTitle : displayTitleOverride,
            Description = descriptionOverride ?? session.UserDescription,
            WorkingDirectory = folder,
            SessionId = session.SessionId,
            Status = AgentStatus.Done,
            CreatedAtUtc = session.CreatedAtUtc,
            UpdatedAtUtc = DateTimeOffset.UtcNow
        };

        var vm = new AgentViewModel(record, OnAgentChanged, MergeSlashCommands, onAvailableModels: MergeAvailableModels, getHostClient: () => _hostClient, getAutoApproveSettings: GetAutoApproveSettings, onModelSwitchNeedsRestart: RestartAgentForUpdatedCliAsync);
        vm.LoadTranscriptFromDisk();
        vm.ApplyStartupInfo(_config.Environment, _config.PermissionMode, _availableModels);
        RegisterAgent(vm);

        RefreshGroups();
        SelectAgent(vm);
        SaveAgents();
        return vm;
    }

    private async Task StopAndRemoveAgentBySessionIdAsync(string sessionId)
    {
        var matches = _allAgents
            .Where(a => string.Equals(a.SessionId, sessionId, StringComparison.Ordinal))
            .ToList();

        if (matches.Count == 0)
        {
            return;
        }

        foreach (var agent in matches)
        {
            DisposeSideChatForAgent(agent.Id);
            await agent.StopProcessAsync();
            UnregisterAgent(agent);
            AgentRemoved?.Invoke(agent);
        }

        RefreshGroups();
        SaveAgents();
        if (SelectedAgent is not null && matches.Contains(SelectedAgent))
        {
            SelectedAgent = GetFlatAgents().FirstOrDefault();
        }
    }

    private void ApplySessionMetadataToActiveAgent(string sessionId, string? name, string? description)
    {
        foreach (var agent in _allAgents)
        {
            if (string.Equals(agent.SessionId, sessionId, StringComparison.Ordinal))
            {
                var nextName = string.IsNullOrWhiteSpace(name) ? agent.Name : name;
                agent.UpdateDetails(nextName, description);
            }
        }
    }

    private HashSet<string> GetOpenSessionIds()
    {
        return _allAgents
            .Select(a => a.SessionId)
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Cast<string>()
            .ToHashSet(StringComparer.Ordinal);
    }

    [RelayCommand]
    public void OpenPalette()
    {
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
        IsGroupModalOpen = false;
        PaletteQuery = string.Empty;
        RebuildPaletteItems();
        IsPaletteOpen = true;
    }

    [RelayCommand]
    public void ClosePalette()
    {
        IsPaletteOpen = false;
    }

    [RelayCommand]
    public void OpenChangedFilesModal()
    {
        if (SelectedAgent is null)
        {
            return;
        }

        SelectedAgent.EnsureTranscriptLoadedSync();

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
        IsSearchModalOpen = false;
        IsHostModalOpen = false;

        _ = GitDiff.OpenAsync(SelectedAgent);
    }
}
