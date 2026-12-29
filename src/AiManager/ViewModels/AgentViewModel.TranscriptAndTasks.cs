using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Diagnostics;
using System.Text;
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
    public void MarkTranscriptDeferred(string? projectsDirOverride = null)
    {
        if (string.IsNullOrWhiteSpace(SessionId))
        {
            _hasLoadedTranscript = true;
            return;
        }

        _deferredProjectsDirOverride = projectsDirOverride;
        _hasLoadedTranscript = false;
    }

    public void EnsureTranscriptLoadedSync(string? projectsDirOverride = null)
    {
        if (_hasLoadedTranscript)
        {
            return;
        }

        LoadTranscriptFromDisk(projectsDirOverride ?? _deferredProjectsDirOverride);
        _hasLoadedTranscript = true;
    }

    public Task EnsureTranscriptLoadedAsync(string? projectsDirOverride = null)
    {
        if (_hasLoadedTranscript || string.IsNullOrWhiteSpace(SessionId))
        {
            _hasLoadedTranscript = true;
            return Task.CompletedTask;
        }

        lock (_transcriptLoadLock)
        {
            if (_hasLoadedTranscript)
            {
                return Task.CompletedTask;
            }

            if (_transcriptLoadTask is { IsCompleted: false } existing)
            {
                return existing;
            }

            var overrideDir = projectsDirOverride ?? _deferredProjectsDirOverride;
            var sessionId = SessionId;
            var workDir = WorkingDirectory;
            _transcriptLoadTask = LoadTranscriptCoreAsync(workDir, sessionId, overrideDir);
            return _transcriptLoadTask;
        }
    }

    private async Task LoadTranscriptCoreAsync(string workDir, string sessionId, string? projectsDirOverride)
    {
        var path = await Task.Run(() => PlatformPaths.FindTranscriptPath(workDir, sessionId, projectsDirOverride)).ConfigureAwait(false);
        if (path is null || !File.Exists(path))
        {
            var branch = await Task.Run(() => GitBranchReader.ReadBranch(workDir)).ConfigureAwait(false);
            var emptyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            _dispatch(() =>
            {
                GitBranch = branch;
                _hasLoadedTranscript = true;
                emptyTcs.TrySetResult();
            });
            await emptyTcs.Task.ConfigureAwait(false);
            return;
        }

        var parseResult = await Task.Run(() =>
        {
            var snapshot = TranscriptLoader.ParseFileOffThread(path, RawJsonBuffer.MaxEntries, sessionId);
            var branch = GitBranchReader.ReadBranch(workDir);
            return (snapshot, branch);
        }).ConfigureAwait(false);

        var applyTcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _dispatch(() =>
        {
            try
            {
                if (!string.Equals(SessionId, sessionId, StringComparison.Ordinal))
                {
                    return;
                }

                ApplyParsedTranscriptSnapshot(path, parseResult.snapshot, parseResult.branch);
            }
            finally
            {
                applyTcs.TrySetResult();
            }
        });
        await applyTcs.Task.ConfigureAwait(false);
    }

    private void ApplyParsedTranscriptSnapshot(
        string transcriptPath,
        ParsedTranscriptSnapshot snapshot,
        string? branch)
    {
        _isLoadingTranscript = true;
        try
        {
            BackgroundTasks.Clear();
            _toolMetaById.Clear();
            _subagentPromptByToolUseId.Clear();
            _subagentParentByToolUseId.Clear();
            _permissions.ClearBlocked();
            OnPropertyChanged(nameof(HasBlockedPermissions));
            OnPropertyChanged(nameof(PermissionsButtonLabel));
            BlockedPermissionsChanged?.Invoke();
            _rawJson.Clear();
            _todoTracker.Clear();
            IsTodoPanelDismissed = false;
            NotifyTodoStateChanged();
            _usageTracker.Reset(ModelName);
            SyncUsagePropertiesFromTracker();

            _builder = snapshot.Builder;
            Items.ReplaceAll(snapshot.Items);

            _suppressMetadataNotifications = true;
            try
            {
                foreach (var ev in snapshot.MetadataEvents)
                {
                    ApplyMetadataEvent(ev);
                }
            }
            finally
            {
                _suppressMetadataNotifications = false;
            }

            SyncUsagePropertiesFromTracker();
            NotifyTodoStateChanged();

            _rawJson.LoadLines(snapshot.TailRawLines, snapshot.TotalRawLines);
            OnPropertyChanged(nameof(HasRawJsonEntries));
            OnPropertyChanged(nameof(RawJsonCountText));
            OnPropertyChanged(nameof(RawJsonButtonLabel));
            ApplyHistoricalSubagentSnapshots(snapshot.HistoricalSubagents);
            GitBranch = branch;
            _hasLoadedTranscript = true;
            NotifyTasksChanged();
            ConversationUpdated?.Invoke();
        }
        finally
        {
            _isLoadingTranscript = false;
        }
    }

    public void LoadTranscriptFromDisk(string? projectsDirOverride = null)
    {
        if (string.IsNullOrWhiteSpace(SessionId))
        {
            _hasLoadedTranscript = true;
            return;
        }

        var path = PlatformPaths.FindTranscriptPath(WorkingDirectory, SessionId, projectsDirOverride);
        if (path is null)
        {
            _hasLoadedTranscript = true;
            return;
        }

        _isLoadingTranscript = true;
        try
        {
            LoadTranscriptFromPath(path);
            LoadHistoricalSubagentsFromDisk(path);
            RefreshGitBranch();
            _hasLoadedTranscript = true;
        }
        finally
        {
            _isLoadingTranscript = false;
        }
    }

    public void LoadTranscriptFromPath(string transcriptPath)
    {
        if (!File.Exists(transcriptPath))
        {
            return;
        }

        _hasLoadedTranscript = true;

        BackgroundTasks.Clear();
        _toolMetaById.Clear();
        _subagentPromptByToolUseId.Clear();
        _subagentParentByToolUseId.Clear();
        _permissions.ClearBlocked();
        OnPropertyChanged(nameof(HasBlockedPermissions));
        OnPropertyChanged(nameof(PermissionsButtonLabel));
        BlockedPermissionsChanged?.Invoke();
        _rawJson.Clear();
        _todoTracker.Clear();
        IsTodoPanelDismissed = false;
        NotifyTodoStateChanged();
        _usageTracker.Reset(ModelName);
        SyncUsagePropertiesFromTracker();
        var snapshot = TranscriptLoader.ParseFileOffThread(transcriptPath, RawJsonBuffer.MaxEntries);
        _builder = snapshot.Builder;
        Items.ReplaceAll(snapshot.Items);

        _suppressMetadataNotifications = true;
        try
        {
            foreach (var ev in snapshot.MetadataEvents)
            {
                ApplyMetadataEvent(ev);
            }
        }
        finally
        {
            _suppressMetadataNotifications = false;
        }

        SyncUsagePropertiesFromTracker();
        NotifyTodoStateChanged();
        _rawJson.LoadLines(snapshot.TailRawLines, snapshot.TotalRawLines);

        OnPropertyChanged(nameof(HasRawJsonEntries));
        OnPropertyChanged(nameof(RawJsonCountText));
        OnPropertyChanged(nameof(RawJsonButtonLabel));
        NotifyTasksChanged();
        ConversationUpdated?.Invoke();
    }

    private void ApplyMetadataEvent(ClaudeEvent ev)
    {
        switch (ev)
        {
            case SessionInitEvent initEv:
                if (!string.IsNullOrWhiteSpace(initEv.Model) && !IsSyntheticModel(initEv.Model))
                {
                    ModelName = initEv.Model;
                    ContextWindowTokens = _usageTracker.ApplyModelContextWindow(initEv.Model, FormatShortModel);
                }

                if (!string.IsNullOrWhiteSpace(initEv.PermissionMode) &&
                    string.IsNullOrWhiteSpace(Record.PermissionMode))
                {
                    PermissionMode = initEv.PermissionMode;
                }
                break;

            case UsageUpdateEvent usageEv:
                if (!string.IsNullOrWhiteSpace(usageEv.ParentToolUseId))
                {
                    FindSubagent(usageEv.ParentToolUseId)?.ApplyUsageUpdate(usageEv);
                }
                else
                {
                    ApplyUsageUpdate(usageEv);
                }
                break;

            case CompactBoundaryEvent compactEv:
                if (!string.IsNullOrWhiteSpace(compactEv.ParentToolUseId))
                {
                    FindSubagent(compactEv.ParentToolUseId)?.ApplyCompactBoundary(compactEv);
                }
                else
                {
                    ApplyCompactBoundaryStats(compactEv);
                }
                break;

            case ToolUseEvent toolEv:
                _toolMetaById[toolEv.Entry.ToolUseId] = (toolEv.Entry.ToolName, toolEv.Entry.Target);
                if (toolEv.Entry.Category == ToolCategory.Subagent &&
                    !IsSubagentDismissed(toolEv.Entry.ToolUseId, null))
                {
                    if (!string.IsNullOrWhiteSpace(toolEv.Entry.SubagentPrompt))
                    {
                        _subagentPromptByToolUseId[toolEv.Entry.ToolUseId] = (toolEv.Entry.SubagentPrompt, toolEv.Timestamp);
                    }

                    if (!string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId))
                    {
                        _subagentParentByToolUseId[toolEv.Entry.ToolUseId] = toolEv.Entry.ParentToolUseId;
                    }
                }
                break;

            case TodoListReplacedEvent todoEv:
                if (!string.IsNullOrWhiteSpace(todoEv.ParentToolUseId))
                {
                    FindSubagent(todoEv.ParentToolUseId)?.ApplyTodoEvent(todoEv);
                }
                else
                {
                    _todoTracker.ApplyReplaced(todoEv.Todos);
                    IsTodoPanelDismissed = false;
                    if (!_suppressMetadataNotifications)
                    {
                        NotifyTodoStateChanged();
                    }
                }
                break;

            case TaskItemCreatedEvent createTaskEv:
                if (!string.IsNullOrWhiteSpace(createTaskEv.ParentToolUseId))
                {
                    FindSubagent(createTaskEv.ParentToolUseId)?.ApplyTodoEvent(createTaskEv);
                }
                else
                {
                    _todoTracker.ApplyTaskCreated(createTaskEv.ToolUseId, createTaskEv.Subject, createTaskEv.ActiveForm);
                    IsTodoPanelDismissed = false;
                    if (!_suppressMetadataNotifications)
                    {
                        NotifyTodoStateChanged();
                    }
                }
                break;

            case TaskItemUpdatedEvent updateTaskEv:
                if (!string.IsNullOrWhiteSpace(updateTaskEv.ParentToolUseId))
                {
                    FindSubagent(updateTaskEv.ParentToolUseId)?.ApplyTodoEvent(updateTaskEv);
                }
                else if (_todoTracker.ApplyTaskUpdated(updateTaskEv.TaskId, updateTaskEv.Status, updateTaskEv.Subject, updateTaskEv.ActiveForm) &&
                         !_suppressMetadataNotifications)
                {
                    NotifyTodoStateChanged();
                }
                break;

            case ToolResultEvent resEv:
                if (!string.IsNullOrWhiteSpace(resEv.ParentToolUseId))
                {
                    FindSubagent(resEv.ParentToolUseId)?.ApplyTodoEvent(resEv);
                }
                else if (_todoTracker.ApplyTaskCreateResult(resEv.ToolUseId, resEv.FullText ?? resEv.Preview) &&
                         !_suppressMetadataNotifications)
                {
                    NotifyTodoStateChanged();
                }

                if (resEv.IsError && ClaudePermissionsService.LooksLikePermissionError(resEv.Preview))
                {
                    var hasMeta = _toolMetaById.TryGetValue(resEv.ToolUseId, out var meta);
                    RecordBlockedPermission(
                        hasMeta ? meta.ToolName : "Tool",
                        hasMeta ? meta.Target : string.Empty,
                        resEv.Preview ?? string.Empty,
                        resEv.ToolUseId,
                        DateTimeOffset.UtcNow);
                }

                var isSubagentToolResult = _toolMetaById.TryGetValue(resEv.ToolUseId, out var resultToolMeta) &&
                    ClaudeProtocol.ClassifyTool(resultToolMeta.ToolName) == ToolCategory.Subagent;
                if (!isSubagentToolResult &&
                    (!string.IsNullOrWhiteSpace(resEv.BackgroundTaskId) || !string.IsNullOrWhiteSpace(resEv.BackgroundOutputFile)))
                {
                    var task = GetOrCreateBackgroundTask(
                        resEv.BackgroundTaskId ?? resEv.ToolUseId,
                        resEv.ToolUseId,
                        "local_bash",
                        string.Empty,
                        null,
                        resEv.BackgroundOutputFile,
                        DateTimeOffset.UtcNow);
                    task.Status = "completed";
                }
                break;

            case PermissionDenialsEvent denialsEv:
                foreach (var denial in denialsEv.Denials)
                {
                    RecordBlockedPermission(
                        denial.ToolName,
                        denial.Target,
                        denial.Reason,
                        denial.ToolUseId,
                        denialsEv.Timestamp);
                }
                break;

            case SubagentUpdatedEvent updatedEv:
                var existing = FindBackgroundTask(updatedEv.TaskId) ?? FindBackgroundTask(updatedEv.ToolUseId);
                if (existing is not null)
                {
                    existing.Status = updatedEv.Status;
                    if (!string.IsNullOrWhiteSpace(updatedEv.Summary))
                    {
                        existing.Summary = updatedEv.Summary;
                    }

                    if (!string.IsNullOrWhiteSpace(updatedEv.OutputFile))
                    {
                        existing.OutputFile = updatedEv.OutputFile;
                    }
                }
                break;
        }
    }

    private void DetachPreviousProcess()
    {
        if (_process is null)
        {
            return;
        }

        _process.EventReceived -= HandleClaudeEvent;
        _process.RawLineReceived -= HandleRawJsonLine;
        _process.Exited -= HandleProcessExited;
        _process.Detach();
        _process = null;
    }

    public async Task EnsureProcessStartedAsync(
        string claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null)
    {
        if (_process is { IsRunning: true })
        {
            return;
        }

        if (!Directory.Exists(WorkingDirectory))
        {
            throw new DirectoryNotFoundException($"Directory not found: {WorkingDirectory}");
        }

        await _processStartLock.WaitAsync();
        try
        {
            if (_process is { IsRunning: true })
            {
                return;
            }

            DetachPreviousProcess();
            _autoRemoteControlPreference = autoRemoteControl;
            _stoppingIntentional = false;
            var proc = new ClaudeAgentProcess(_getHostClient?.Invoke(), Id);
            proc.EventReceived += HandleClaudeEvent;
            proc.RawLineReceived += HandleRawJsonLine;
            proc.Exited += HandleProcessExited;
            _process = proc;

            var effectiveMode = !string.IsNullOrWhiteSpace(Record.PermissionMode)
                ? Record.PermissionMode
                : defaultPermissionMode;
            var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);

            await proc.StartAsync(claudePath, WorkingDirectory, SessionId, disableHooks, false, effectiveMode, mergedEnv, enableChrome, Record.Model, Record.EffortLevel, additionalDirectories: Record.AdditionalDirectories);
            OnPropertyChanged(nameof(IsProcessRunning));
        }
        finally
        {
            _processStartLock.Release();
        }
    }

    public async Task StartForkedProcessAsync(
        string claudePath,
        string sourceSessionId,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null)
    {
        if (_process is { IsRunning: true })
        {
            return;
        }

        if (!Directory.Exists(WorkingDirectory))
        {
            throw new DirectoryNotFoundException($"Directory not found: {WorkingDirectory}");
        }

        await _processStartLock.WaitAsync();
        try
        {
            if (_process is { IsRunning: true })
            {
                return;
            }

            DetachPreviousProcess();
            _autoRemoteControlPreference = autoRemoteControl;
            _stoppingIntentional = false;
            var proc = new ClaudeAgentProcess(_getHostClient?.Invoke(), Id);
            proc.EventReceived += HandleClaudeEvent;
            proc.RawLineReceived += HandleRawJsonLine;
            proc.Exited += HandleProcessExited;
            _process = proc;

            var effectiveMode = !string.IsNullOrWhiteSpace(Record.PermissionMode)
                ? Record.PermissionMode
                : defaultPermissionMode;
            var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);

            await proc.StartAsync(claudePath, WorkingDirectory, sourceSessionId, disableHooks, true, effectiveMode, mergedEnv, enableChrome, Record.Model, Record.EffortLevel, additionalDirectories: Record.AdditionalDirectories);
            OnPropertyChanged(nameof(IsProcessRunning));
        }
        finally
        {
            _processStartLock.Release();
        }
    }

    public async Task SetPermissionModeAsync(string mode)
    {
        var normalized = string.IsNullOrWhiteSpace(mode) ? null : mode.Trim();
        PermissionMode = normalized;
        Record.PermissionMode = normalized;
        SyncRecord();

        if (_process is { IsRunning: true } && normalized is not null)
        {
            try
            {
                await _process.SendSetPermissionModeAsync(normalized);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }
    }

    public async Task SetModelAsync(string modelValue, string? resolvedModel = null)
    {
        if (string.IsNullOrWhiteSpace(modelValue))
        {
            return;
        }

        var cleanValue = modelValue.Trim();
        var isDefault = string.Equals(cleanValue, "default", StringComparison.OrdinalIgnoreCase);
        Record.Model = isDefault ? null : cleanValue;
        ModelName = !string.IsNullOrWhiteSpace(resolvedModel)
            ? resolvedModel
            : (isDefault ? null : cleanValue);

        if (!string.IsNullOrWhiteSpace(ModelName))
        {
            ContextWindowTokens = _usageTracker.OnManualModelChanged(ModelName);
        }

        SyncRecord();

        if (_process is { IsRunning: true })
        {
            _pendingExpectedResolvedModel = !isDefault && !string.IsNullOrWhiteSpace(resolvedModel)
                ? resolvedModel.Trim()
                : null;
            try
            {
                await _process.SendSetModelAsync(cleanValue);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }
        else
        {
            _pendingExpectedResolvedModel = null;
        }
    }

    public async Task SetEffortLevelAsync(string effortLevel)
    {
        var normalized = NormalizeEffortLevel(effortLevel);
        if (normalized is null)
        {
            return;
        }

        Record.EffortLevel = normalized;
        EffortLevel = normalized;
        SyncRecord();

        if (_process is { IsRunning: true })
        {
            if (Status == AgentStatus.Working ||
                HasAnyUnresolvedPermission() ||
                PendingQuestion is { IsResolved: false })
            {
                _queuedSilentEffortLevel = normalized;
                return;
            }

            await SendSilentEffortSafeAsync(normalized);
        }
    }

    private async Task SendSilentEffortSafeAsync(string normalized)
    {
        if (_process is not { IsRunning: true })
        {
            return;
        }

        _pendingSilentEffortTurns++;
        try
        {
            await _process.SendSilentEffortAsync(normalized);
        }
        catch (Exception ex)
        {
            _pendingSilentEffortTurns = Math.Max(0, _pendingSilentEffortTurns - 1);
            ErrorMessage = ex.Message;
        }
    }

    public async Task RestartProcessAsync(
        string? claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null)
    {
        await StopProcessAsync();
        if (!string.IsNullOrWhiteSpace(claudePath) && !string.IsNullOrWhiteSpace(SessionId))
        {
            await EnsureProcessStartedAsync(claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl);
        }
    }

    public async Task SetRemoteControlAsync(
        bool enabled,
        string? claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool announceUrl = false)
    {
        if (enabled && IsBedrock)
        {
            ErrorMessage = "Remote Control is not available on Bedrock sessions";
            return;
        }

        if (enabled)
        {
            if (string.IsNullOrWhiteSpace(claudePath))
            {
                ErrorMessage = "claude CLI not found on PATH";
                return;
            }

            _announceNextRemoteUrl = announceUrl;
            ErrorMessage = null;

            if (IsRemoteControlConnected)
            {
                if (announceUrl && !string.IsNullOrWhiteSpace(RemoteControlUrl))
                {
                    _announceNextRemoteUrl = false;
                    Items.Add(new UserMessageItem
                    {
                        Text = $"remote control connected: {RemoteControlUrl}",
                        IsSystemNotice = true,
                        Timestamp = DateTimeOffset.UtcNow
                    });
                    ConversationUpdated?.Invoke();
                }

                return;
            }

            IsRemoteControlConnecting = true;
            try
            {
                await EnsureProcessStartedAsync(claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl: false);
                if (_process is { IsRunning: true })
                {
                    await _process.SendRemoteControlAsync(true);
                }
            }
            catch (Exception ex)
            {
                IsRemoteControlConnecting = false;
                _announceNextRemoteUrl = false;
                ErrorMessage = ex.Message;
            }

            return;
        }

        _announceNextRemoteUrl = false;
        if (_process is { IsRunning: true })
        {
            try
            {
                await _process.SendRemoteControlAsync(false);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }

        IsRemoteControlConnected = false;
        IsRemoteControlConnecting = false;
        RemoteControlUrl = null;
        if (announceUrl)
        {
            Items.Add(new UserMessageItem
            {
                Text = "remote control disconnected",
                IsSystemNotice = true,
                Timestamp = DateTimeOffset.UtcNow
            });
            ConversationUpdated?.Invoke();
        }
    }

    private bool IsSubagentDismissed(string? toolUseId, string? taskId)
    {
        return (!string.IsNullOrWhiteSpace(toolUseId) && _dismissedSubagentIds.Contains(toolUseId)) ||
               (!string.IsNullOrWhiteSpace(taskId) && _dismissedSubagentIds.Contains(taskId));
    }

    private void RecordDismissedSubagentKeys(SubagentViewModel subagent)
    {
        var changed = false;
        if (!string.IsNullOrWhiteSpace(subagent.ToolUseId) && _dismissedSubagentIds.Add(subagent.ToolUseId))
        {
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(subagent.TaskId) && _dismissedSubagentIds.Add(subagent.TaskId))
        {
            changed = true;
        }

        if (!string.IsNullOrWhiteSpace(subagent.TranscriptFilePath))
        {
            var fileName = Path.GetFileNameWithoutExtension(subagent.TranscriptFilePath);
            var derivedTaskId = fileName.StartsWith("agent-", StringComparison.Ordinal) ? fileName[6..] : fileName;
            if (!string.IsNullOrWhiteSpace(derivedTaskId) && _dismissedSubagentIds.Add(derivedTaskId))
            {
                changed = true;
            }
        }

        if (changed)
        {
            Record.DismissedSubagentIds = _dismissedSubagentIds.Count > 0
                ? _dismissedSubagentIds.OrderBy(x => x, StringComparer.Ordinal).ToList()
                : null;
        }

        if (!string.IsNullOrWhiteSpace(subagent.ToolUseId))
        {
            _restoredExpandedSubagentIds.Remove(subagent.ToolUseId);
        }

        if (!string.IsNullOrWhiteSpace(subagent.TaskId))
        {
            _restoredExpandedSubagentIds.Remove(subagent.TaskId);
        }

        if (Record.ExpandedSubagentIds is { Count: > 0 } expanded)
        {
            expanded.RemoveAll(id =>
                (!string.IsNullOrWhiteSpace(subagent.ToolUseId) && string.Equals(id, subagent.ToolUseId, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(subagent.TaskId) && string.Equals(id, subagent.TaskId, StringComparison.Ordinal)));
            Record.ExpandedSubagentIds = expanded.Count > 0 ? expanded : null;
        }
    }

    public void MergeDismissedSubagentIds(IEnumerable<string>? ids)
    {
        if (ids is null)
        {
            return;
        }

        var changed = false;
        foreach (var id in ids)
        {
            if (!string.IsNullOrWhiteSpace(id) && _dismissedSubagentIds.Add(id))
            {
                changed = true;
            }
        }

        if (changed)
        {
            Record.DismissedSubagentIds = _dismissedSubagentIds.OrderBy(x => x, StringComparer.Ordinal).ToList();
        }
    }

    public void RemoveSubagent(SubagentViewModel subagent)
    {
        RecordDismissedSubagentKeys(subagent);

        foreach (var child in Subagents)
        {
            if (ReferenceEquals(child, subagent) || string.IsNullOrWhiteSpace(child.ParentSubagentId))
            {
                continue;
            }

            if ((!string.IsNullOrWhiteSpace(subagent.ToolUseId) &&
                 string.Equals(child.ParentSubagentId, subagent.ToolUseId, StringComparison.Ordinal)) ||
                (!string.IsNullOrWhiteSpace(subagent.TaskId) &&
                 string.Equals(child.ParentSubagentId, subagent.TaskId, StringComparison.Ordinal)))
            {
                child.ParentSubagentId = subagent.ParentSubagentId;
            }
        }

        if (Subagents.Remove(subagent))
        {
            subagent.PropertyChanged -= OnSubagentPropertyChanged;
            ClearSubagentPrompts(subagent);
            if (Subagents.Count == 0)
            {
                IsSubagentsExpanded = false;
            }

            NotifySubagentsSummaryChanged();
            _onChanged(this);
        }
    }

    public bool RemoveBackgroundTask(BackgroundTaskViewModel task)
    {
        if (!BackgroundTasks.Remove(task))
        {
            return false;
        }

        NotifyTasksChanged();
        return true;
    }

    public int ClearCompletedBackgroundTasks()
    {
        var removed = 0;
        for (var i = BackgroundTasks.Count - 1; i >= 0; i--)
        {
            if (!BackgroundTasks[i].IsRunning)
            {
                BackgroundTasks.RemoveAt(i);
                removed++;
            }
        }

        if (removed > 0)
        {
            NotifyTasksChanged();
        }

        return removed;
    }

    public void CleanupChildrenOnDelete()
    {
        var tempRoot = Path.GetFullPath(Path.GetTempPath());
        var outputPaths = BackgroundTasks
            .Select(t => t.OutputFile)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Cast<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        foreach (var path in outputPaths)
        {
            try
            {
                var full = Path.GetFullPath(path);
                if (full.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
                {
                    File.Delete(full);
                }
            }
            catch
            {
            }
        }

        BackgroundTasks.Clear();
        VisibleBackgroundTasks.Clear();
        Subagents.Clear();
        VisibleSubagents.Clear();
        FlatVisibleSubagents.Clear();
        ActiveFlatSubagents.Clear();
        CompletedFlatSubagents.Clear();
        ShowCompletedTasks = false;
        ShowCompletedSubagents = false;
        IsSubagentsExpanded = false;
        _restoreExpandedWhenSubagentsAppear = false;
        Record.ExpandedSubagentIds = null;
        NotifyTasksChanged();
        NotifySubagentsSummaryChanged();
    }

    private bool HasActiveSubagent => Subagents.Any(s => s.Status != AgentStatus.Done);

    public async Task SendMessageAsync(
        string text,
        string? claudePath,
        bool disableHooks = true,
        string? defaultPermissionMode = null,
        IReadOnlyDictionary<string, string>? globalEnvironment = null,
        bool enableChrome = true,
        bool? autoRemoteControl = null,
        bool sendImmediately = false,
        string? slashDescription = null)
    {
        var trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        _lastClaudePath = claudePath;
        _lastDisableHooks = disableHooks;
        _lastDefaultPermissionMode = defaultPermissionMode;
        _lastGlobalEnvironment = globalEnvironment;
        _lastEnableChrome = enableChrome;
        _lastAutoRemoteControl = autoRemoteControl;

        if (Status == AgentStatus.Working)
        {
            var queued = new QueuedMessageItem
            {
                Id = Guid.NewGuid().ToString("N")[..10],
                Text = trimmed,
                SlashDescription = slashDescription,
                SendNowCallback = SendQueuedNowAsync,
                RemoveCallback = RemoveQueuedMessage,
                BeginEditCallback = BeginEditQueuedMessage,
                SaveEditCallback = SaveQueuedMessageEditAsync,
                CancelEditCallback = CancelQueuedMessageEdit
            };

            if (sendImmediately)
            {
                if (HasActiveSubagent && _process is { IsRunning: true } && !IsClearSlashCommand(trimmed))
                {
                    await SteerMessageWhileWorkingAsync(trimmed, slashDescription);
                    return;
                }

                QueuedMessages.Insert(0, queued);
                NotifyQueueChanged();
                _sendNextQueuedOnTurnEnd = true;
                await InterruptAsync(recoverIfNoProcess: false);
            }
            else
            {
                QueuedMessages.Add(queued);
                NotifyQueueChanged();
            }

            return;
        }

        await DispatchMessageDirectAsync(trimmed, claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl, slashDescription);
    }

    public async Task SendQueuedNowAsync(QueuedMessageItem item)
    {
        var idx = QueuedMessages.IndexOf(item);
        if (idx < 0)
        {
            return;
        }

        ApplyActiveQueuedEditIfValid(item);
        _deferredAutoDequeue = false;

        if (Status == AgentStatus.Working)
        {
            if (HasActiveSubagent && _process is { IsRunning: true } && !IsClearSlashCommand(item.Text))
            {
                QueuedMessages.RemoveAt(idx);
                NotifyQueueChanged();
                await SteerMessageWhileWorkingAsync(item.Text, item.SlashDescription);
                return;
            }

            if (idx > 0)
            {
                QueuedMessages.Move(idx, 0);
            }

            _sendNextQueuedOnTurnEnd = true;
            await InterruptAsync(recoverIfNoProcess: false);
            return;
        }

        QueuedMessages.RemoveAt(idx);
        NotifyQueueChanged();
        await DispatchMessageDirectAsync(
            item.Text,
            _lastClaudePath,
            _lastDisableHooks,
            _lastDefaultPermissionMode,
            _lastGlobalEnvironment,
            _lastEnableChrome,
            _lastAutoRemoteControl,
            item.SlashDescription);
    }

    public void BeginEditQueuedMessage(QueuedMessageItem item)
    {
        if (!QueuedMessages.Contains(item))
        {
            return;
        }

        foreach (var existing in QueuedMessages)
        {
            if (!ReferenceEquals(existing, item) && existing.IsEditing)
            {
                if (ReferenceEquals(existing, QueuedMessages.FirstOrDefault()))
                {
                    _deferredAutoDequeue = false;
                }
                existing.EditText = existing.Text;
                existing.IsEditing = false;
            }
        }

        item.EditText = item.Text;
        item.IsEditing = true;
        NotifyQueueChanged();
    }

    public async Task SaveQueuedMessageEditAsync(QueuedMessageItem item)
    {
        if (!QueuedMessages.Contains(item))
        {
            return;
        }

        var trimmed = (item.EditText ?? string.Empty).Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        if (!string.Equals(trimmed, item.Text, StringComparison.Ordinal))
        {
            item.Text = trimmed;
            item.SlashDescription = null;
        }

        item.IsEditing = false;
        NotifyQueueChanged();
        await TryFlushDeferredQueueAsync();
    }

    public void CancelQueuedMessageEdit(QueuedMessageItem item)
    {
        if (!QueuedMessages.Contains(item))
        {
            return;
        }

        item.EditText = item.Text;
        item.IsEditing = false;
        _deferredAutoDequeue = false;
        NotifyQueueChanged();
    }

    public bool CancelAnyActiveQueuedEdit()
    {
        var editing = QueuedMessages.FirstOrDefault(q => q.IsEditing);
        if (editing is null)
        {
            return false;
        }

        CancelQueuedMessageEdit(editing);
        return true;
    }

    public void RemoveQueuedMessage(QueuedMessageItem item)
    {
        if (QueuedMessages.Remove(item))
        {
            item.IsEditing = false;
            if (QueuedMessages.Count == 0)
            {
                _deferredAutoDequeue = false;
            }

            NotifyQueueChanged();
            if (_deferredAutoDequeue &&
                Status == AgentStatus.Done &&
                QueuedMessages.Count > 0 &&
                !QueuedMessages[0].IsEditing)
            {
                _ = TryFlushDeferredQueueAsync();
            }
        }
    }

    private static void ApplyActiveQueuedEditIfValid(QueuedMessageItem item)
    {
        if (!item.IsEditing)
        {
            return;
        }

        var trimmed = (item.EditText ?? string.Empty).Trim();
        if (!string.IsNullOrEmpty(trimmed) && !string.Equals(trimmed, item.Text, StringComparison.Ordinal))
        {
            item.Text = trimmed;
            item.SlashDescription = null;
        }

        item.IsEditing = false;
    }

    private async Task TryFlushDeferredQueueAsync()
    {
        if (!_deferredAutoDequeue || Status != AgentStatus.Done || QueuedMessages.Count == 0 || QueuedMessages[0].IsEditing)
        {
            return;
        }

        _deferredAutoDequeue = false;
        var next = QueuedMessages[0];
        QueuedMessages.RemoveAt(0);
        NotifyQueueChanged();
        await DispatchMessageDirectAsync(
            next.Text,
            _lastClaudePath,
            _lastDisableHooks,
            _lastDefaultPermissionMode,
            _lastGlobalEnvironment,
            _lastEnableChrome,
            _lastAutoRemoteControl,
            next.SlashDescription);
    }

    private void NotifyQueueChanged()
    {
        OnPropertyChanged(nameof(HasQueuedMessages));
        OnPropertyChanged(nameof(QueuedHeaderText));
        OnPropertyChanged(nameof(QueuedSubheaderText));
    }

    public static bool TryParseBangCommand(string text, out string command)
    {
        command = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!trimmed.StartsWith('!'))
        {
            return false;
        }

        var rest = trimmed[1..].Trim();
        if (string.IsNullOrEmpty(rest))
        {
            return false;
        }

        command = rest;
        return true;
    }

    public async Task RunLocalShellCommandAsync(string command, IReadOnlyDictionary<string, string>? globalEnvironment)
    {
        var item = new LocalShellCommandItem
        {
            Command = command,
            WorkingDirectory = WorkingDirectory,
            IsRunning = true,
            IsExpanded = true,
            Timestamp = DateTimeOffset.UtcNow
        };

        Items.Add(item);
        ConversationUpdated?.Invoke();

        var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);
        var handle = LocalShellRunner.StartStreaming(
            command,
            WorkingDirectory,
            mergedEnv,
            trackCwd: false,
            closeStdinImmediately: true,
            line => _dispatch(() =>
            {
                var next = string.IsNullOrEmpty(item.Output)
                    ? line
                    : string.Concat(item.Output, Environment.NewLine, line);
                if (next.Length > MaxLocalShellOutputChars)
                {
                    var sliceStart = next.Length - MaxLocalShellOutputChars;
                    var nl = next.IndexOf('\n', sliceStart);
                    next = nl >= 0 && nl + 1 < next.Length ? next[(nl + 1)..] : next[sliceStart..];
                }

                item.Output = next;
                ConversationUpdated?.Invoke();
            }));

        item.StopCallback = handle.Stop;
        _activeLocalShells.Add(handle);
        OnPropertyChanged(nameof(HasRunningLocalShell));

        ShellRunResult result;
        try
        {
            result = await handle.Completion;
        }
        finally
        {
            handle.Dispose();
        }

        _dispatch(() =>
        {
            _activeLocalShells.Remove(handle);
            OnPropertyChanged(nameof(HasRunningLocalShell));
            item.StopCallback = null;
            item.IsCancelled = result.WasCancelled;
            item.ExitCode = result.ExitCode;
            item.IsRunning = false;
            ConversationUpdated?.Invoke();
        });
    }

    public void StopRunningLocalShells()
    {
        if (_activeLocalShells.Count == 0)
        {
            return;
        }

        foreach (var handle in _activeLocalShells.ToList())
        {
            handle.Stop();
        }
    }

    public SlashCommandItem AddLocalSlashCommandResult(
        string commandName,
        string arguments,
        string description,
        string output,
        bool isError = false,
        string? statusLabel = null)
    {
        var item = new SlashCommandItem
        {
            CommandName = commandName.StartsWith('/') ? commandName : $"/{commandName}",
            Arguments = arguments,
            Description = description,
            Output = output,
            IsRunning = false,
            IsError = isError,
            StatusLabel = statusLabel ?? (isError ? "failed" : "done"),
            IsExpanded = true,
            Timestamp = DateTimeOffset.UtcNow
        };
        Items.Add(item);
        ConversationUpdated?.Invoke();
        return item;
    }

    public async Task<SlashCommandItem> RunLocalClaudeCliAsync(
        string commandName,
        string arguments,
        string description,
        IReadOnlyList<string> cliArgs,
        string claudePath,
        IReadOnlyDictionary<string, string>? globalEnvironment,
        Func<string, int, string>? formatFinalOutput = null)
    {
        var item = new SlashCommandItem
        {
            CommandName = commandName.StartsWith('/') ? commandName : $"/{commandName}",
            Arguments = arguments,
            Description = description,
            Output = string.Empty,
            IsRunning = true,
            StatusLabel = "running...",
            IsExpanded = true,
            Timestamp = DateTimeOffset.UtcNow
        };
        Items.Add(item);
        ConversationUpdated?.Invoke();

        var effectiveWorkDir = !string.IsNullOrWhiteSpace(WorkingDirectory) && Directory.Exists(WorkingDirectory)
            ? WorkingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var psi = new ProcessStartInfo
        {
            FileName = claudePath,
            WorkingDirectory = effectiveWorkDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in cliArgs)
        {
            psi.ArgumentList.Add(arg);
        }

        HostedClaudeSession.SanitizeChildEnvironment(psi.Environment);
        var mergedEnv = EnvVarParser.Merge(globalEnvironment, Record.Environment);
        if (mergedEnv is not null)
        {
            foreach (var (key, value) in mergedEnv)
            {
                if (!string.IsNullOrWhiteSpace(key) &&
                    !string.Equals(key, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    psi.Environment[key] = value;
                }
            }
        }

        psi.Environment.Remove("ANTHROPIC_API_KEY");
        psi.Environment["NO_COLOR"] = "1";
        psi.Environment["TERM"] = "dumb";

        var combinedBuilder = new StringBuilder();
        var exitCode = -1;
        try
        {
            using var process = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start claude CLI.");
            try
            {
                process.StandardInput.Close();
            }
            catch
            {
            }

            void AppendLine(string raw)
            {
                var clean = LocalShellRunner.StripAnsi(raw);
                lock (combinedBuilder)
                {
                    if (combinedBuilder.Length > 0)
                    {
                        combinedBuilder.AppendLine();
                    }

                    combinedBuilder.Append(clean);
                    if (combinedBuilder.Length > MaxLocalShellOutputChars)
                    {
                        combinedBuilder.Remove(0, combinedBuilder.Length - MaxLocalShellOutputChars);
                    }
                }

                _dispatch(() =>
                {
                    var next = string.IsNullOrEmpty(item.Output)
                        ? clean
                        : string.Concat(item.Output, Environment.NewLine, clean);
                    if (next.Length > MaxLocalShellOutputChars)
                    {
                        var sliceStart = next.Length - MaxLocalShellOutputChars;
                        var nl = next.IndexOf('\n', sliceStart);
                        next = nl >= 0 && nl + 1 < next.Length ? next[(nl + 1)..] : next[sliceStart..];
                    }

                    item.Output = next;
                    ConversationUpdated?.Invoke();
                });
            }

            var stdoutTask = Task.Run(async () =>
            {
                while (await process.StandardOutput.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    AppendLine(line);
                }
            });
            var stderrTask = Task.Run(async () =>
            {
                while (await process.StandardError.ReadLineAsync().ConfigureAwait(false) is { } line)
                {
                    AppendLine(line);
                }
            });

            await Task.WhenAll(stdoutTask, stderrTask, process.WaitForExitAsync()).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (Exception ex)
        {
            var errText = ex.Message;
            _dispatch(() =>
            {
                item.Output = string.IsNullOrWhiteSpace(item.Output)
                    ? errText
                    : $"{item.Output}{Environment.NewLine}{errText}";
                item.IsRunning = false;
                item.IsError = true;
                item.StatusLabel = "failed";
                ConversationUpdated?.Invoke();
            });
            return item;
        }

        string rawFinal;
        lock (combinedBuilder)
        {
            rawFinal = combinedBuilder.ToString().Trim();
        }

        var finalOutput = formatFinalOutput is not null ? formatFinalOutput(rawFinal, exitCode) : rawFinal;
        _dispatch(() =>
        {
            item.Output = finalOutput;
            item.IsRunning = false;
            item.IsError = exitCode != 0;
            item.StatusLabel = exitCode == 0 ? "done" : $"exit {exitCode}";
            ConversationUpdated?.Invoke();
        });
        return item;
    }

    public string BuildConversationMarkdownExport()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# {Name}");
        sb.AppendLine();
        sb.AppendLine($"- Directory: `{WorkingDirectory}`");
        if (!string.IsNullOrWhiteSpace(SessionId))
        {
            sb.AppendLine($"- Session: `{SessionId}`");
        }

        if (!string.IsNullOrWhiteSpace(ModelName))
        {
            sb.AppendLine($"- Model: `{ModelName}`");
        }

        sb.AppendLine($"- Exported: {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine();

        foreach (var item in Items)
        {
            switch (item)
            {
                case UserMessageItem userMsg:
                    sb.AppendLine(userMsg.IsSystemNotice ? "### Notice" : "### User");
                    sb.AppendLine();
                    sb.AppendLine(userMsg.Text);
                    sb.AppendLine();
                    break;
                case AssistantMessageItem assistantMsg:
                    sb.AppendLine("### Assistant");
                    sb.AppendLine();
                    sb.AppendLine(assistantMsg.Markdown);
                    sb.AppendLine();
                    break;
                case ToolActivityGroupItem toolGroup:
                    sb.AppendLine($"_{toolGroup.SummaryLine.TrimStart('\u25b8', '\u25be', ' ')}_");
                    sb.AppendLine();
                    break;
                case SlashCommandItem slashItem:
                    sb.AppendLine($"### `{slashItem.CommandLine}`");
                    sb.AppendLine();
                    if (!string.IsNullOrWhiteSpace(slashItem.Output))
                    {
                        sb.AppendLine("```");
                        sb.AppendLine(slashItem.Output.TrimEnd());
                        sb.AppendLine("```");
                        sb.AppendLine();
                    }
                    break;
                case LocalShellCommandItem shellItem:
                    sb.AppendLine($"### `! {shellItem.Command}`");
                    sb.AppendLine();
                    if (!string.IsNullOrWhiteSpace(shellItem.Output))
                    {
                        sb.AppendLine("```");
                        sb.AppendLine(shellItem.Output.TrimEnd());
                        sb.AppendLine("```");
                        sb.AppendLine();
                    }
                    break;
            }
        }

        return sb.ToString();
    }

    public static bool TryParseSlashCommand(string text, out string commandName, out string arguments)
    {
        commandName = string.Empty;
        arguments = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!trimmed.StartsWith('/'))
        {
            return false;
        }

        var splitIdx = -1;
        for (var i = 1; i < trimmed.Length; i++)
        {
            if (char.IsWhiteSpace(trimmed[i]))
            {
                splitIdx = i;
                break;
            }
        }

        var token = splitIdx >= 0 ? trimmed[..splitIdx] : trimmed;
        if (token.Length < 2 || !char.IsLetter(token[1]))
        {
            return false;
        }

        for (var i = 1; i < token.Length; i++)
        {
            var c = token[i];
            if (!(char.IsLetterOrDigit(c) || c is '-' or '_' or ':' or '.'))
            {
                return false;
            }
        }

        commandName = token;
        arguments = splitIdx >= 0 ? trimmed[(splitIdx + 1)..].Trim() : string.Empty;
        return true;
    }

    public static bool IsClearSlashCommand(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        return string.Equals(trimmed, "/clear", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("/clear ", StringComparison.OrdinalIgnoreCase);
    }

    private void ResetConversationForClear(bool clearAllBackgroundTasks)
    {
        CancelInterruptAckGrace();
        _pendingSilentEffortTurns = 0;
        _queuedSilentEffortLevel = null;
        _pendingExpectedResolvedModel = null;
        _parentWasWorkingBeforePrompt = false;
        StopRunningLocalShells();
        _activeSlashCommandItem = null;
        _activeSlashItemIndex = -1;
        ActiveSlashCommand = null;
        IsCompacting = false;
        ScrollState.Reset();
        Items.Clear();
        _builder.Reset();
        _toolMetaById.Clear();
        _subagentPromptByToolUseId.Clear();
        _subagentParentByToolUseId.Clear();
        _permissions.ClearBlocked();
        OnPropertyChanged(nameof(HasBlockedPermissions));
        OnPropertyChanged(nameof(PermissionsButtonLabel));
        BlockedPermissionsChanged?.Invoke();
        _rawJson.Clear();
        _todoTracker.Clear();
        IsTodoPanelDismissed = false;
        NotifyTodoStateChanged();
        OnPropertyChanged(nameof(HasRawJsonEntries));
        OnPropertyChanged(nameof(RawJsonCountText));
        OnPropertyChanged(nameof(RawJsonButtonLabel));
        Subagents.Clear();
        VisibleSubagents.Clear();
        FlatVisibleSubagents.Clear();
        ActiveFlatSubagents.Clear();
        CompletedFlatSubagents.Clear();
        NotifySubagentsSummaryChanged();
        if (clearAllBackgroundTasks)
        {
            BackgroundTasks.Clear();
            VisibleBackgroundTasks.Clear();
            NotifyTasksChanged();
        }
        else
        {
            ClearCompletedBackgroundTasks();
        }

        _permissions.ClearAllPending();
        PendingPermission?.CancelAutoApprove();
        PendingPermission = null;
        PendingQuestion = null;
        _usageTracker.Reset(ModelName);
        SyncUsagePropertiesFromTracker();
        ErrorMessage = null;
        SessionId = null;
        ConversationUpdated?.Invoke();
    }

    private async Task SteerMessageWhileWorkingAsync(string trimmed, string? slashDescription = null)
    {
        if (_process is not { IsRunning: true })
        {
            return;
        }

        CancelInterruptAckGrace();
        ErrorMessage = null;
        if (TryParseSlashCommand(trimmed, out var slashCmd, out var slashArgs))
        {
            var isCompact = string.Equals(slashCmd, "/compact", StringComparison.OrdinalIgnoreCase);
            var slashItem = new SlashCommandItem
            {
                CommandName = slashCmd,
                Arguments = slashArgs,
                Description = slashDescription ?? string.Empty,
                IsRunning = true,
                StatusLabel = isCompact ? "compacting..." : "running...",
                Timestamp = DateTimeOffset.UtcNow
            };
            Items.Add(slashItem);
            _activeSlashCommandItem = slashItem;
            _activeSlashItemIndex = Items.Count - 1;
            ActiveSlashCommand = slashCmd;
            IsCompacting = isCompact;
        }
        else
        {
            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
            ActiveSlashCommand = null;
            _builder.CompletePendingTurn(Items);
            Items.Add(new UserMessageItem
            {
                Text = trimmed,
                Timestamp = DateTimeOffset.UtcNow
            });
        }

        ConversationUpdated?.Invoke();
        IsViewed = false;
        SyncRecord();

        try
        {
            await _process.SendUserMessageAsync(trimmed);
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Status = AgentStatus.NeedsYou;
            IsCompacting = false;
            ActiveSlashCommand = null;
            if (_activeSlashCommandItem is { IsRunning: true } activeSlash)
            {
                activeSlash.IsRunning = false;
                activeSlash.IsError = true;
                activeSlash.StatusLabel = "failed";
            }

            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
            SyncRecord();
        }
    }

    private async Task DispatchMessageDirectAsync(
        string trimmed,
        string? claudePath,
        bool disableHooks,
        string? defaultPermissionMode,
        IReadOnlyDictionary<string, string>? globalEnvironment,
        bool enableChrome,
        bool? autoRemoteControl,
        string? slashDescription = null)
    {
        _deferredAutoDequeue = false;
        if (!_hasLoadedTranscript)
        {
            await EnsureTranscriptLoadedAsync();
        }

        if (IsClearSlashCommand(trimmed))
        {
            CancelInterruptAckGrace();
            IsInExternalTerminal = false;
            var wasRunning = _process is { IsRunning: true };
            ResetConversationForClear(clearAllBackgroundTasks: !wasRunning);
            if (!wasRunning)
            {
                Status = AgentStatus.Done;
                IsViewed = IsSelected;
                SyncRecord();
                return;
            }

            Status = AgentStatus.Working;
            IsViewed = false;
            SyncRecord();
            try
            {
                await _process!.SendUserMessageAsync(trimmed);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(claudePath))
        {
            ErrorMessage = "claude CLI not found on PATH";
            Status = AgentStatus.NeedsYou;
            SyncRecord();
            return;
        }

        if (IsInExternalTerminal)
        {
            IsInExternalTerminal = false;
            LoadTranscriptFromDisk();
        }

        CancelInterruptAckGrace();
        ErrorMessage = null;
        if (TryParseSlashCommand(trimmed, out var slashCmd, out var slashArgs))
        {
            var isCompact = string.Equals(slashCmd, "/compact", StringComparison.OrdinalIgnoreCase);
            var slashItem = new SlashCommandItem
            {
                CommandName = slashCmd,
                Arguments = slashArgs,
                Description = slashDescription ?? string.Empty,
                IsRunning = true,
                StatusLabel = isCompact ? "compacting..." : "running...",
                Timestamp = DateTimeOffset.UtcNow
            };
            Items.Add(slashItem);
            _activeSlashCommandItem = slashItem;
            _activeSlashItemIndex = Items.Count - 1;
            ActiveSlashCommand = slashCmd;
            IsCompacting = isCompact;
        }
        else
        {
            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
            ActiveSlashCommand = null;
            _builder.CompletePendingTurn(Items);
            Items.Add(new UserMessageItem
            {
                Text = trimmed,
                Timestamp = DateTimeOffset.UtcNow
            });
        }

        ConversationUpdated?.Invoke();

        Status = AgentStatus.Working;
        IsViewed = false;
        SyncRecord();

        try
        {
            await EnsureProcessStartedAsync(claudePath, disableHooks, defaultPermissionMode, globalEnvironment, enableChrome, autoRemoteControl);
            if (_process is not null)
            {
                await _process.SendUserMessageAsync(trimmed);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Status = AgentStatus.NeedsYou;
            IsCompacting = false;
            ActiveSlashCommand = null;
            if (_activeSlashCommandItem is { IsRunning: true } activeSlash)
            {
                activeSlash.IsRunning = false;
                activeSlash.IsError = true;
                activeSlash.StatusLabel = "failed";
            }

            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
            SyncRecord();
        }
    }

    public void CancelPendingAutoApprove()
    {
        _permissions.CancelAllAutoApprove();
        PendingPermission?.CancelAutoApprove();
    }

    private bool HasAnyUnresolvedPermission() => _permissions.HasAnyUnresolved();

    private void SyncPendingPermissionSlot()
    {
        _permissions.PruneResolved();
        if (PendingPermission is null || PendingPermission.IsResolved || !_permissions.Pending.Contains(PendingPermission))
        {
            PendingPermission = _permissions.FirstUnresolved();
        }
    }

    private bool ShouldKeepPermissionOnTurnEnd(PermissionPromptItem prompt)
    {
        if (prompt.IsResolved || string.IsNullOrWhiteSpace(prompt.ParentToolUseId))
        {
            return false;
        }

        if (IsSubagentDismissed(prompt.ParentToolUseId, prompt.ParentToolUseId))
        {
            return false;
        }

        var sub = FindSubagent(prompt.ParentToolUseId);
        if (sub is null)
        {
            return !_isReplayingHostBuffer;
        }

        return sub.IsBackground && sub.Status != AgentStatus.Done;
    }

    private void CancelParentTurnAutoApproveAndPrune()
    {
        _permissions.PruneParentTurnAndCancelAutoApprove(ShouldKeepPermissionOnTurnEnd);

        if (PendingPermission is not null && !ShouldKeepPermissionOnTurnEnd(PendingPermission))
        {
            PendingPermission.CancelAutoApprove();
            PendingPermission = null;
        }

        SyncPendingPermissionSlot();
    }

    private bool ShouldKeepQuestionOnTurnEnd(AskUserQuestionPromptItem question)
    {
        if (question.IsResolved || string.IsNullOrWhiteSpace(question.ParentToolUseId))
        {
            return false;
        }

        if (IsSubagentDismissed(question.ParentToolUseId, question.ParentToolUseId))
        {
            return false;
        }

        var sub = FindSubagent(question.ParentToolUseId);
        if (sub is null)
        {
            return !_isReplayingHostBuffer;
        }

        return sub.IsBackground && sub.Status != AgentStatus.Done;
    }

    private void ClearSubagentPrompts(SubagentViewModel sub)
    {
        ClearSubagentPendingPermissions(sub.ToolUseId);
        if (!string.Equals(sub.TaskId, sub.ToolUseId, StringComparison.Ordinal))
        {
            ClearSubagentPendingPermissions(sub.TaskId);
        }

        sub.HasPendingQuestion = false;
        if (PendingQuestion is { IsResolved: false } q &&
            !string.IsNullOrWhiteSpace(q.ParentToolUseId) &&
            (string.Equals(q.ParentToolUseId, sub.ToolUseId, StringComparison.Ordinal) ||
             (!string.IsNullOrWhiteSpace(sub.TaskId) && string.Equals(q.ParentToolUseId, sub.TaskId, StringComparison.Ordinal))))
        {
            q.IsResolved = true;
            q.ResolutionSummary = "cancelled";
            PendingQuestion = null;
        }

        if (Status == AgentStatus.NeedsYou &&
            string.IsNullOrWhiteSpace(ErrorMessage) &&
            !HasAnyUnresolvedPermission() &&
            PendingQuestion is not { IsResolved: false })
        {
            Status = _process is { IsRunning: true } && _parentWasWorkingBeforePrompt
                ? AgentStatus.Working
                : AgentStatus.Done;
            if (Status != AgentStatus.Working)
            {
                _parentWasWorkingBeforePrompt = false;
            }

            if (!_isReplayingHostBuffer)
            {
                SyncRecord();
            }
        }
    }

    private void ClearSubagentPendingPermissions(string? subagentKey)
    {
        if (string.IsNullOrWhiteSpace(subagentKey))
        {
            return;
        }

        _permissions.ClearForSubagent(subagentKey);
        SyncPendingPermissionSlot();
    }

    private bool SubagentHasUnresolvedPermission(SubagentViewModel sub) =>
        _permissions.HasUnresolvedForSubagent(sub.ToolUseId, sub.TaskId);

}
