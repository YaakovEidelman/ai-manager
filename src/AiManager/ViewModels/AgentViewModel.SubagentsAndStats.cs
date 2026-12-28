using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class AgentViewModel : ObservableObject
{
    private SubagentViewModel GetOrCreateSubagent(
        string toolUseId,
        string? taskId,
        string? description,
        string? subagentType,
        int spawnDepth,
        bool isLive,
        string? parentSubagentId = null)
    {
        var existing = (!string.IsNullOrWhiteSpace(toolUseId) ? FindSubagent(toolUseId) : null)
            ?? (!string.IsNullOrWhiteSpace(taskId) ? FindSubagent(taskId) : null);

        var parentSub = !string.IsNullOrWhiteSpace(parentSubagentId) ? FindSubagent(parentSubagentId) : null;
        var resolvedDepth = parentSub is not null ? Math.Max(spawnDepth, parentSub.SpawnDepth + 1) : spawnDepth;

        if (existing is not null)
        {
            if (!string.IsNullOrWhiteSpace(toolUseId) && string.IsNullOrWhiteSpace(existing.ToolUseId))
            {
                existing.ToolUseId = toolUseId;
            }

            if (!string.IsNullOrWhiteSpace(taskId) && string.IsNullOrWhiteSpace(existing.TaskId))
            {
                existing.TaskId = taskId;
            }

            if (!string.IsNullOrWhiteSpace(parentSubagentId) && string.IsNullOrWhiteSpace(existing.ParentSubagentId))
            {
                existing.ParentSubagentId = parentSubagentId;
            }

            if (!string.IsNullOrWhiteSpace(description) &&
                (string.IsNullOrWhiteSpace(existing.Name) || existing.Name == existing.SubagentType))
            {
                existing.Name = description;
            }

            if (!string.IsNullOrWhiteSpace(subagentType))
            {
                existing.SubagentType = subagentType;
            }

            if (resolvedDepth > existing.SpawnDepth)
            {
                existing.SpawnDepth = resolvedDepth;
            }

            if (ShouldRestoreChildrenExpanded(toolUseId, taskId) && !existing.IsChildrenExpanded)
            {
                _isSyncingSubagentPersistence = true;
                try
                {
                    existing.IsChildrenExpanded = true;
                }
                finally
                {
                    _isSyncingSubagentPersistence = false;
                }
            }

            return existing;
        }

        var created = new SubagentViewModel(
            this,
            toolUseId,
            taskId ?? string.Empty,
            string.IsNullOrWhiteSpace(description) ? (subagentType ?? "Agent") : description,
            subagentType ?? "Agent",
            resolvedDepth)
        {
            ParentSubagentId = string.IsNullOrWhiteSpace(parentSubagentId) ? null : parentSubagentId
        };

        if (isLive)
        {
            created.Status = AgentStatus.Working;
        }

        if (ShouldRestoreChildrenExpanded(toolUseId, taskId))
        {
            _isSyncingSubagentPersistence = true;
            try
            {
                created.IsChildrenExpanded = true;
            }
            finally
            {
                _isSyncingSubagentPersistence = false;
            }
        }

        created.PropertyChanged += OnSubagentPropertyChanged;
        Subagents.Add(created);
        if (!_suppressSubagentRefresh)
        {
            NotifySubagentsSummaryChanged();
        }

        return created;
    }

    private bool ShouldRestoreChildrenExpanded(string? toolUseId, string? taskId)
    {
        return (!string.IsNullOrWhiteSpace(toolUseId) && _restoredExpandedSubagentIds.Contains(toolUseId)) ||
               (!string.IsNullOrWhiteSpace(taskId) && _restoredExpandedSubagentIds.Contains(taskId));
    }

    private void OnSubagentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SubagentViewModel.IsChildrenExpanded) ||
            _isSyncingSubagentPersistence ||
            _isLoadingTranscript)
        {
            return;
        }

        if (sender is SubagentViewModel changedSub)
        {
            if (changedSub.IsChildrenExpanded)
            {
                var key = GetSubagentPersistenceKey(changedSub);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    _restoredExpandedSubagentIds.Add(key);
                }
            }
            else if (changedSub.VisibleChildSubagents.Count > 0)
            {
                if (!string.IsNullOrWhiteSpace(changedSub.ToolUseId))
                {
                    _restoredExpandedSubagentIds.Remove(changedSub.ToolUseId);
                }

                if (!string.IsNullOrWhiteSpace(changedSub.TaskId))
                {
                    _restoredExpandedSubagentIds.Remove(changedSub.TaskId);
                }
            }
        }

        var ids = Subagents
            .Where(s => s.IsChildrenExpanded)
            .Select(GetSubagentPersistenceKey)
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Distinct(StringComparer.Ordinal)
            .ToList();
        Record.ExpandedSubagentIds = ids.Count > 0 ? ids : null;
        _onChanged(this);
    }

    private void RefreshVisibleSubagents()
    {
        var byId = new Dictionary<string, SubagentViewModel>(StringComparer.Ordinal);
        foreach (var sub in Subagents)
        {
            if (!string.IsNullOrWhiteSpace(sub.ToolUseId) && !byId.ContainsKey(sub.ToolUseId))
            {
                byId[sub.ToolUseId] = sub;
            }

            if (!string.IsNullOrWhiteSpace(sub.TaskId) && !byId.ContainsKey(sub.TaskId))
            {
                byId[sub.TaskId] = sub;
            }
        }

        var childrenByParent = new Dictionary<SubagentViewModel, List<SubagentViewModel>>();
        foreach (var sub in Subagents)
        {
            var candidateParent = !string.IsNullOrWhiteSpace(sub.ParentSubagentId) &&
                                  byId.TryGetValue(sub.ParentSubagentId, out var foundParent)
                ? foundParent
                : null;
            if (candidateParent is not null && !WouldCreateCycle(sub, candidateParent))
            {
                sub.ParentSubagent = candidateParent;
                if (!childrenByParent.TryGetValue(candidateParent, out var list))
                {
                    list = [];
                    childrenByParent[candidateParent] = list;
                }

                list.Add(sub);
            }
            else
            {
                sub.ParentSubagent = null;
            }
        }

        foreach (var sub in Subagents)
        {
            var desiredChildren = childrenByParent.TryGetValue(sub, out var list) ? list : [];
            SyncFilteredCollection(sub.ChildSubagents, desiredChildren);
        }

        foreach (var root in Subagents.Where(s => s.ParentSubagent is null))
        {
            root.RefreshVisibleChildren(ShowCompletedSubagents);
        }

        var desiredRoots = Subagents
            .Where(s => s.ParentSubagent is null && (ShowCompletedSubagents || !s.IsDone || s.HasVisibleChildSubagents))
            .ToList();
        SyncFilteredCollection(VisibleSubagents, desiredRoots);
        var desiredFlat = new List<SubagentViewModel>();
        AppendFlatSubagents(VisibleSubagents, desiredFlat);
        SyncFilteredCollection(FlatVisibleSubagents, desiredFlat);
        var allOrdered = new List<SubagentViewModel>();
        var seenAll = new HashSet<SubagentViewModel>();
        AppendAllFlatSubagents(Subagents.Where(s => s.ParentSubagent is null), allOrdered, seenAll);
        SyncFilteredCollection(ActiveFlatSubagents, allOrdered.Where(s => !s.IsDone).ToList());
        SyncFilteredCollection(CompletedFlatSubagents, allOrdered.Where(s => s.IsDone).ToList());
        if (VisibleSubagents.Count > 0 && _restoreExpandedWhenSubagentsAppear && !IsSubagentsExpanded)
        {
            _restoreExpandedWhenSubagentsAppear = false;
            _isAutoCollapsingSubagents = true;
            try
            {
                IsSubagentsExpanded = true;
            }
            finally
            {
                _isAutoCollapsingSubagents = false;
            }
        }
        else if (VisibleSubagents.Count == 0 && IsSubagentsExpanded)
        {
            if (_isLoadingTranscript)
            {
                _isAutoCollapsingSubagents = true;
                try
                {
                    IsSubagentsExpanded = false;
                }
                finally
                {
                    _isAutoCollapsingSubagents = false;
                }
            }
            else
            {
                IsSubagentsExpanded = false;
            }
        }
    }

    private static bool WouldCreateCycle(SubagentViewModel sub, SubagentViewModel candidateParent)
    {
        var current = candidateParent;
        var steps = 0;
        while (current is not null && steps++ < 16)
        {
            if (ReferenceEquals(current, sub))
            {
                return true;
            }

            current = current.ParentSubagent;
        }

        return false;
    }

    private void RefreshVisibleBackgroundTasks()
    {
        var desired = BackgroundTasks.Where(t => ShowCompletedTasks || t.IsRunning).ToList();
        SyncFilteredCollection(VisibleBackgroundTasks, desired);
    }

    private static void SyncFilteredCollection<T>(ObservableCollection<T> target, List<T> desired)
    {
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
            if (i < target.Count && ReferenceEquals(target[i], item))
            {
                continue;
            }

            var existingIndex = target.IndexOf(item);
            if (existingIndex >= 0)
            {
                target.Move(existingIndex, i);
            }
            else
            {
                target.Insert(i, item);
            }
        }
    }

    private void NotifySubagentsSummaryChanged()
    {
        RefreshVisibleSubagents();
        OnPropertyChanged(nameof(HasSubagents));
        OnPropertyChanged(nameof(ActiveSubagentsCount));
        OnPropertyChanged(nameof(HasActiveSubagents));
        OnPropertyChanged(nameof(ActiveSubagentsCountText));
        OnPropertyChanged(nameof(CompletedSubagentsCount));
        OnPropertyChanged(nameof(CompletedSubagentsCountText));
        OnPropertyChanged(nameof(HasCompletedSubagents));
        OnPropertyChanged(nameof(HasVisibleSubagents));
        OnPropertyChanged(nameof(HasExpandedSubagents));
        OnPropertyChanged(nameof(ToggleCompletedSubagentsLabel));
        OnPropertyChanged(nameof(SubagentCountText));
        OnPropertyChanged(nameof(SubagentsHeaderText));
        OnPropertyChanged(nameof(HasWorkingSubagent));
        OnPropertyChanged(nameof(HasNeedsYouSubagent));
        OnPropertyChanged(nameof(HasHiddenCompletedSubagents));
        OnPropertyChanged(nameof(HiddenCompletedBadgeText));
        OnPropertyChanged(nameof(HasSidebarSubagentChip));
        OnPropertyChanged(nameof(SidebarSubagentChipText));
        OnPropertyChanged(nameof(SidebarSubagentChipTooltip));
        OnPropertyChanged(nameof(SubagentsCrewSummary));
        OnPropertyChanged(nameof(ShowDoneShortLabel));
    }

    private static void AppendFlatSubagents(IEnumerable<SubagentViewModel> nodes, List<SubagentViewModel> target)
    {
        foreach (var node in nodes)
        {
            target.Add(node);
            if (node.VisibleChildSubagents.Count > 0)
            {
                AppendFlatSubagents(node.VisibleChildSubagents, target);
            }
        }
    }

    private static void AppendAllFlatSubagents(
        IEnumerable<SubagentViewModel> nodes,
        List<SubagentViewModel> target,
        HashSet<SubagentViewModel> seen)
    {
        foreach (var node in nodes)
        {
            if (!seen.Add(node))
            {
                continue;
            }

            target.Add(node);
            if (node.ChildSubagents.Count > 0)
            {
                AppendAllFlatSubagents(node.ChildSubagents, target, seen);
            }
        }
    }

    private void LoadHistoricalSubagentsFromDisk(string parentTranscriptPath)
    {
        var snapshots = TranscriptLoader.ScanHistoricalSubagents(parentTranscriptPath, SessionId);
        ApplyHistoricalSubagentSnapshots(snapshots);
    }

    private void ApplyHistoricalSubagentSnapshots(IReadOnlyList<HistoricalSubagentSnapshot> snapshots)
    {
        if (snapshots.Count == 0)
        {
            return;
        }

        _suppressSubagentRefresh = true;
        try
        {
            foreach (var snap in snapshots)
            {
                var parentSubagentId = snap.ParentSubagentId;
                if (string.IsNullOrWhiteSpace(parentSubagentId) &&
                    _subagentParentByToolUseId.TryGetValue(snap.ToolUseId, out var mappedParent))
                {
                    parentSubagentId = mappedParent;
                }

                if (IsSubagentDismissed(snap.ToolUseId, snap.TaskId))
                {
                    continue;
                }

                var sub = GetOrCreateSubagent(
                    snap.ToolUseId,
                    snap.TaskId,
                    snap.Description,
                    snap.SubagentType,
                    snap.SpawnDepth,
                    isLive: false,
                    parentSubagentId: parentSubagentId);
                sub.TranscriptFilePath = snap.FilePath;
                if (_subagentPromptByToolUseId.TryGetValue(snap.ToolUseId, out var savedPrompt))
                {
                    sub.SetInitialPrompt(savedPrompt.Prompt, savedPrompt.Timestamp);
                }

                sub.Status = AgentStatus.Done;
            }
        }
        finally
        {
            _suppressSubagentRefresh = false;
            NotifySubagentsSummaryChanged();
        }
    }

    private void HandleProcessExited(int exitCode, string? stderr)
    {
        _dispatch(() =>
        {
            if (_stoppingIntentional)
            {
                return;
            }

            CancelInterruptAckGrace();
            CancelPendingAutoApprove();
            _permissions.ClearAllPending();
            PendingPermission = null;
            PendingQuestion = null;
            _pendingSilentEffortTurns = 0;
            _queuedSilentEffortLevel = null;
            _pendingExpectedResolvedModel = null;
            var wasWorkingOrPrompting = Status is AgentStatus.Working or AgentStatus.NeedsYou;
            _parentWasWorkingBeforePrompt = false;
            _process = null;
            MarkActiveChildrenStopped();
            ResetRemoteControlState();
            OnPropertyChanged(nameof(IsProcessRunning));
            if (Status == AgentStatus.Working || (wasWorkingOrPrompting && exitCode != 0))
            {
                ErrorMessage = !string.IsNullOrWhiteSpace(stderr)
                    ? stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim()
                    : $"claude exited with code {exitCode}";
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
            else if (Status == AgentStatus.NeedsYou && string.IsNullOrWhiteSpace(ErrorMessage))
            {
                Status = AgentStatus.Done;
                SyncRecord();
            }
        });
    }

    private void ResetRemoteControlState()
    {
        IsRemoteControlConnected = false;
        IsRemoteControlConnecting = false;
        RemoteControlUrl = null;
        _announceNextRemoteUrl = false;
    }

    private async Task SendAutoRemoteControlAsync(ClaudeAgentProcess proc)
    {
        try
        {
            await proc.SendRemoteControlAsync(true);
        }
        catch (Exception ex)
        {
            _dispatch(() =>
            {
                IsRemoteControlConnecting = false;
                ErrorMessage = ex.Message;
            });
        }
    }

    private BackgroundTaskViewModel? FindBackgroundTask(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return BackgroundTasks.FirstOrDefault(t =>
            string.Equals(t.TaskId, id, StringComparison.Ordinal) ||
            string.Equals(t.ToolUseId, id, StringComparison.Ordinal));
    }

    private BackgroundTaskViewModel GetOrCreateBackgroundTask(
        string taskId,
        string? toolUseId,
        string taskType,
        string description,
        string? command,
        string? outputFile,
        DateTimeOffset startedAtUtc)
    {
        var existing = (!string.IsNullOrWhiteSpace(taskId) ? FindBackgroundTask(taskId) : null)
            ?? (!string.IsNullOrWhiteSpace(toolUseId) ? FindBackgroundTask(toolUseId) : null);

        string? resolvedCommand = command;
        string effectiveType = taskType;
        if (!string.IsNullOrWhiteSpace(toolUseId) && _toolMetaById.TryGetValue(toolUseId, out var meta))
        {
            if (string.Equals(meta.ToolName, "Monitor", StringComparison.OrdinalIgnoreCase) &&
                !effectiveType.Contains("monitor", StringComparison.OrdinalIgnoreCase))
            {
                effectiveType = "monitor";
            }

            if (string.IsNullOrWhiteSpace(resolvedCommand) && !string.IsNullOrWhiteSpace(meta.Target))
            {
                resolvedCommand = meta.Target;
            }
        }

        var resolvedDescription = !string.IsNullOrWhiteSpace(description)
            ? description
            : !string.IsNullOrWhiteSpace(resolvedCommand)
                ? resolvedCommand
                : effectiveType.Contains("monitor", StringComparison.OrdinalIgnoreCase)
                    ? "monitor"
                    : "shell";

        if (existing is not null)
        {
            if (string.IsNullOrWhiteSpace(existing.SessionId) && !string.IsNullOrWhiteSpace(SessionId))
            {
                existing.SessionId = SessionId;
            }

            if (!string.IsNullOrWhiteSpace(toolUseId) && string.IsNullOrWhiteSpace(existing.ToolUseId))
            {
                existing.ToolUseId = toolUseId;
            }

            if (effectiveType.Contains("monitor", StringComparison.OrdinalIgnoreCase) &&
                !existing.TaskType.Contains("monitor", StringComparison.OrdinalIgnoreCase))
            {
                existing.TaskType = effectiveType;
            }

            if (!string.IsNullOrWhiteSpace(description))
            {
                existing.Description = description;
            }
            else if (string.IsNullOrWhiteSpace(existing.Description) || existing.Description == existing.TaskId)
            {
                existing.Description = resolvedDescription;
            }

            if (!string.IsNullOrWhiteSpace(resolvedCommand) && string.IsNullOrWhiteSpace(existing.Command))
            {
                existing.Command = resolvedCommand;
            }

            if (!string.IsNullOrWhiteSpace(outputFile) && string.IsNullOrWhiteSpace(existing.OutputFile))
            {
                existing.OutputFile = outputFile;
            }

            return existing;
        }

        var created = new BackgroundTaskViewModel(
            taskId,
            toolUseId,
            effectiveType,
            resolvedDescription,
            resolvedCommand,
            outputFile,
            startedAtUtc,
            StopTaskAsync)
        {
            SessionId = SessionId
        };

        BackgroundTasks.Insert(0, created);
        return created;
    }

    private void MarkActiveChildrenStopped()
    {
        var taskChanged = false;
        foreach (var task in BackgroundTasks)
        {
            if (task.IsRunning)
            {
                task.Status = "stopped";
                taskChanged = true;
            }
        }

        if (taskChanged)
        {
            NotifyTasksChanged();
        }

        var subChanged = false;
        foreach (var sub in Subagents)
        {
            if (sub.Status != AgentStatus.Done)
            {
                sub.Status = AgentStatus.Done;
                subChanged = true;
            }
        }

        if (subChanged)
        {
            NotifySubagentsSummaryChanged();
        }
    }

    private void NotifyTasksChanged()
    {
        RefreshVisibleBackgroundTasks();
        OnPropertyChanged(nameof(HasBackgroundTasks));
        OnPropertyChanged(nameof(HasCompletedBackgroundTasks));
        OnPropertyChanged(nameof(HasVisibleBackgroundTasks));
        OnPropertyChanged(nameof(ToggleCompletedTasksLabel));
        OnPropertyChanged(nameof(RunningTasksCount));
        OnPropertyChanged(nameof(HasRunningTasks));
        OnPropertyChanged(nameof(TasksBadgeText));
        OnPropertyChanged(nameof(ShellCountText));
    }

    public static bool IsSyntheticModel(string? model) => UsageAndCacheTracker.IsSyntheticModel(model);

    private void SyncUsagePropertiesFromTracker()
    {
        ContextUsedTokens = _usageTracker.ContextUsedTokens;
        ContextWindowTokens = _usageTracker.ContextWindowTokens;
        LastInputTokens = _usageTracker.LastInputTokens;
        LastCacheCreationTokens = _usageTracker.LastCacheCreationTokens;
        LastCacheReadTokens = _usageTracker.LastCacheReadTokens;
        TotalCostUsd = _usageTracker.TotalCostUsd;
        NotifyCacheClockChanged();
    }

    private void ApplyCompactBoundaryStats(CompactBoundaryEvent compactEv)
    {
        _usageTracker.ApplyCompactBoundary(compactEv);
        if (!_suppressMetadataNotifications)
        {
            SyncUsagePropertiesFromTracker();
        }
    }

    private void ApplyUsageUpdate(UsageUpdateEvent u)
    {
        var result = _usageTracker.ApplyUsageUpdate(u, ModelName, FormatShortModel, UtcNowProvider);
        if (result.UpdatedModel is not null)
        {
            ModelName = result.UpdatedModel;
        }

        if (!_suppressMetadataNotifications &&
            (result.ContextWindowChanged || result.CostChanged || result.CacheStatsChanged))
        {
            SyncUsagePropertiesFromTracker();
        }
    }

    private void OnItemsCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_suppressItemsChanged)
        {
            return;
        }

        RebuildUserMessageDots();
    }

    private void RebuildUserMessageDots()
    {
        UserMessageDots.Clear();
        foreach (var dot in UserMessageDotViewModel.BuildDots(Items))
        {
            UserMessageDots.Add(dot);
        }

        TotalUserMessages = UserMessageDots.Count > 0 ? UserMessageDots[^1].EndMessageIndex : 0;
        ActiveUserMessageNumber = TotalUserMessages;
        if (UserMessageDots.Count > 0)
        {
            UserMessageDots[^1].IsActive = true;
        }

        OnPropertyChanged(nameof(HasUserMessageDots));
    }

    public static string FormatTokens(int tokens)
    {
        if (tokens >= 999_950)
        {
            return $"{tokens / 1_000_000.0:0.#}M";
        }

        if (tokens >= 1_000)
        {
            return $"{tokens / 1_000.0:0.#}k";
        }

        return tokens.ToString();
    }

    public static string FormatShortModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model) ||
            string.Equals(model.Trim(), "default", StringComparison.OrdinalIgnoreCase) ||
            IsSyntheticModel(model))
        {
            return "model: default";
        }

        var shortName = model.Trim();
        var anthropicIdx = shortName.IndexOf("anthropic.", StringComparison.OrdinalIgnoreCase);
        if (anthropicIdx >= 0)
        {
            shortName = shortName[(anthropicIdx + 10)..];
        }

        var colonIdx = shortName.IndexOf(':');
        if (colonIdx > 0)
        {
            shortName = shortName[..colonIdx];
        }

        var bracketIdx = shortName.IndexOf('[');
        if (bracketIdx > 0)
        {
            shortName = shortName[..bracketIdx];
        }

        var vIdx = shortName.LastIndexOf("-v", StringComparison.OrdinalIgnoreCase);
        if (vIdx > 0 && shortName[(vIdx + 2)..].Length > 0 && shortName[(vIdx + 2)..].All(char.IsDigit))
        {
            shortName = shortName[..vIdx];
        }

        if (shortName.StartsWith("claude-", StringComparison.OrdinalIgnoreCase))
        {
            shortName = shortName[7..];
        }

        var parts = shortName.Split('-', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 &&
            int.TryParse(parts[1], out _) &&
            int.TryParse(parts[2], out _) &&
            (parts.Length == 3 || parts[3].Length == 8))
        {
            return $"{parts[0]} {parts[1]}.{parts[2]}";
        }

        if (parts.Length >= 2 && int.TryParse(parts[1], out _) && parts.Length == 2)
        {
            return $"{parts[0]} {parts[1]}";
        }

        return shortName;
    }

    private static string FormatPermissionMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode))
        {
            return "mode: default";
        }

        return mode.Trim().ToLowerInvariant() switch
        {
            "auto" => "mode: auto",
            "manual" or "default" => "mode: manual",
            "acceptedits" => "mode: accept edits",
            "plan" => "mode: plan",
            "dontask" => "mode: don't ask",
            _ => $"mode: {mode}"
        };
    }

    private void SyncRecord()
    {
        if (_isReplayingHostBuffer)
        {
            return;
        }

        Record.SessionId = SessionId;
        Record.Status = Status;
        Record.IsViewed = IsViewed;
        Record.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _onChanged(this);
    }

    private static string GetFolderShortName(string workingDirectory)
    {
        var trimmed = workingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmed))
        {
            return workingDirectory;
        }

        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private void HandleRawJsonLine(string line)
    {
        var entry = _rawJson.ParseNext(line);
        if (entry is null)
        {
            return;
        }

        _dispatch(() => AppendRawJsonEntry(entry));
    }

    public void RecordRawJsonLine(string line)
    {
        var entry = _rawJson.ParseNext(line);
        if (entry is null)
        {
            return;
        }

        AppendRawJsonEntry(entry);
    }

    private void AppendRawJsonEntry(RawJsonEntry entry)
    {
        _rawJson.AppendEntry(entry);
        OnPropertyChanged(nameof(HasRawJsonEntries));
        OnPropertyChanged(nameof(RawJsonCountText));
        OnPropertyChanged(nameof(RawJsonButtonLabel));

        if (!string.IsNullOrWhiteSpace(entry.ParentToolUseId))
        {
            FindSubagent(entry.ParentToolUseId)?.RecordRawJsonLine(entry.RawJson);
        }
    }

    public void RecordBlockedPermission(
        string toolName,
        string? target,
        string? reason,
        string? toolUseId,
        DateTimeOffset timestamp)
    {
        if (!_permissions.RecordBlocked(toolName, target, reason, toolUseId, timestamp))
        {
            return;
        }

        OnPropertyChanged(nameof(HasBlockedPermissions));
        OnPropertyChanged(nameof(BlockedPermissionsCountText));
        OnPropertyChanged(nameof(PermissionsButtonLabel));
        BlockedPermissionsChanged?.Invoke();
    }

    private static (int Count, ConversationItem? LastItem, int LastAssistantLength) GetMeaningfulItemsSnapshot(
        ObservableCollection<ConversationItem> items)
    {
        var count = 0;
        ConversationItem? last = null;
        for (var i = 0; i < items.Count; i++)
        {
            if (items[i] is ResponseTimestampItem)
            {
                continue;
            }

            count++;
            last = items[i];
        }

        if (count == 0)
        {
            return (0, null, 0);
        }

        var len = (last as AssistantMessageItem)?.Markdown.Length ?? 0;
        return (count, last, len);
    }
}
