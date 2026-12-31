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
    private bool MatchesCurrentTurnAssistantMessage(string? text)
    {
        var trimmed = text?.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return false;
        }

        for (var i = Items.Count - 1; i >= 0; i--)
        {
            var item = Items[i];
            if (item is UserMessageItem { IsSystemNotice: false } or SlashCommandItem or CompactSummaryItem or LocalShellCommandItem)
            {
                break;
            }

            if (item is AssistantMessageItem am)
            {
                var candidate = am.Markdown.Trim();
                if (candidate.Length > 0 &&
                    (string.Equals(candidate, trimmed, StringComparison.Ordinal) ||
                     candidate.Contains(trimmed, StringComparison.Ordinal) ||
                     trimmed.Contains(candidate, StringComparison.Ordinal)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static string FormatTurnErrorFallback(string? subtype, string? terminalReason)
    {
        var key = !string.IsNullOrWhiteSpace(subtype) ? subtype : terminalReason;
        return key switch
        {
            "error_max_turns" => "Reached max turns",
            "error_max_budget_usd" => "Reached max budget",
            "error_max_structured_output_retries" => "Structured output failed",
            _ => "Turn ended with an error"
        };
    }

    private bool ShouldSkipTerminalSubagentReplay(SubagentViewModel sub)
    {
        return _isReplayingHostBuffer &&
            _replayTerminalSubagentIds is not null &&
            !string.IsNullOrWhiteSpace(sub.TranscriptFilePath) &&
            File.Exists(sub.TranscriptFilePath) &&
            ((!string.IsNullOrWhiteSpace(sub.TaskId) && _replayTerminalSubagentIds.Contains(sub.TaskId)) ||
             (!string.IsNullOrWhiteSpace(sub.ToolUseId) && _replayTerminalSubagentIds.Contains(sub.ToolUseId)));
    }

    private void ProcessClaudeEvent(ClaudeEvent ev)
    {
        var allowLiveReveal = !_isLoadingTranscript && !_isReplayingHostBuffer;
        _builder.EnableLiveReveal = allowLiveReveal;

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

                if (!string.IsNullOrWhiteSpace(initEv.SessionId) && SessionId != initEv.SessionId)
                {
                    if (!string.IsNullOrWhiteSpace(SessionId))
                    {
                        ResetConversationForClear(clearAllBackgroundTasks: false);
                    }

                    SessionId = initEv.SessionId;
                    SyncRecord();
                }
                break;

            case PermissionModeChangedEvent modeEv:
                PermissionMode = modeEv.Mode;
                break;

            case CompactingStatusEvent compactStatusEv:
                IsCompacting = compactStatusEv.IsCompacting;
                if (compactStatusEv.IsCompacting && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }
                break;

            case CompactBoundaryEvent compactEv:
                if (!string.IsNullOrWhiteSpace(compactEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(compactEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        targetSub.ApplyEvent(compactEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }
                else
                {
                    IsCompacting = false;
                    ApplyCompactBoundaryStats(compactEv);
                    if (_activeSlashCommandItem is { IsRunning: true } activeSlash &&
                        string.Equals(activeSlash.CommandName, "/compact", StringComparison.OrdinalIgnoreCase))
                    {
                        activeSlash.IsRunning = false;
                        activeSlash.StatusLabel = "compacted";
                    }
                }

                if (!(_suppressHistoricalParentItems && string.IsNullOrWhiteSpace(compactEv.ParentToolUseId)))
                {
                    _builder.Apply(Items, compactEv);
                }
                ConversationUpdated?.Invoke();
                break;

            case CompactSummaryEvent summaryEv:
                if (!string.IsNullOrWhiteSpace(summaryEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(summaryEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        targetSub.ApplyEvent(summaryEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                if (!(_suppressHistoricalParentItems && string.IsNullOrWhiteSpace(summaryEv.ParentToolUseId)))
                {
                    _builder.Apply(Items, summaryEv);
                }
                ConversationUpdated?.Invoke();
                break;

            case SlashCommandOutputEvent slashOutEv:
                if (!string.IsNullOrWhiteSpace(slashOutEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(slashOutEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        targetSub.ApplyEvent(slashOutEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }
                else if (_suppressHistoricalParentItems)
                {
                    break;
                }
                else if (_activeSlashCommandItem is not null)
                {
                    var hasCompactAfter = _activeSlashItemIndex >= 0 &&
                        Items.Skip(_activeSlashItemIndex + 1).OfType<CompactSummaryItem>().Any();
                    if (!(hasCompactAfter && string.Equals(slashOutEv.Output.Trim(), "Compacted", StringComparison.OrdinalIgnoreCase)))
                    {
                        _activeSlashCommandItem.Output = string.IsNullOrWhiteSpace(_activeSlashCommandItem.Output)
                            ? slashOutEv.Output
                            : $"{_activeSlashCommandItem.Output}\n{slashOutEv.Output}";
                        if (slashOutEv.IsError)
                        {
                            _activeSlashCommandItem.IsError = true;
                        }
                    }
                }
                else
                {
                    _builder.Apply(Items, slashOutEv);
                }

                ConversationUpdated?.Invoke();
                break;

            case ModelChangedEvent modelEv:
                ModelName = modelEv.Model;
                ContextWindowTokens = _usageTracker.OnManualModelChanged(modelEv.Model);
                if (!_isReplayingHostBuffer && !string.IsNullOrWhiteSpace(_pendingExpectedResolvedModel))
                {
                    var expected = _pendingExpectedResolvedModel;
                    _pendingExpectedResolvedModel = null;
                    if (!string.Equals(modelEv.Model?.Trim(), expected, StringComparison.OrdinalIgnoreCase) &&
                        Status == AgentStatus.Done &&
                        !HasAnyUnresolvedPermission() &&
                        PendingQuestion is not { IsResolved: false } &&
                        !string.IsNullOrWhiteSpace(SessionId) &&
                        _onModelSwitchNeedsRestart is not null)
                    {
                        _ = _onModelSwitchNeedsRestart(this);
                    }
                }
                break;

            case ModelChangeFailedEvent failedEv:
                if (!_isReplayingHostBuffer)
                {
                    var hadExpected = !string.IsNullOrWhiteSpace(_pendingExpectedResolvedModel);
                    _pendingExpectedResolvedModel = null;
                    if (hadExpected &&
                        Status == AgentStatus.Done &&
                        !HasAnyUnresolvedPermission() &&
                        PendingQuestion is not { IsResolved: false } &&
                        !string.IsNullOrWhiteSpace(SessionId) &&
                        _onModelSwitchNeedsRestart is not null)
                    {
                        _ = _onModelSwitchNeedsRestart(this);
                    }
                    else
                    {
                        ErrorMessage = failedEv.Error;
                    }
                }
                break;

            case EffortLevelChangedEvent effortEv:
                var normalizedEffort = NormalizeEffortLevel(effortEv.EffortLevel);
                if (normalizedEffort is not null)
                {
                    EffortLevel = normalizedEffort;
                    if (!_isReplayingHostBuffer)
                    {
                        Record.EffortLevel = normalizedEffort;
                        SyncRecord();
                    }
                }
                break;

            case AvailableModelsEvent modelsEv:
                if (!_isReplayingHostBuffer && modelsEv.Models.Count > 0)
                {
                    _onAvailableModels?.Invoke(modelsEv.Models);
                }
                break;

            case InitControlResponseEvent ctrlEv:
                if (ctrlEv.Commands.Count > 0)
                {
                    _onSlashCommands(ctrlEv.Commands);
                }
                break;

            case InterruptAcknowledgedEvent:
                if (!_isReplayingHostBuffer && Status == AgentStatus.Working)
                {
                    ScheduleInterruptAckGrace();
                }
                break;

            case RemoteControlCapabilitiesEvent capEv:
                var shouldAutoEnable = _autoRemoteControlPreference ?? capEv.AutoEnable;
                if (!_isReplayingHostBuffer &&
                    capEv.Available &&
                    shouldAutoEnable &&
                    !IsBedrock &&
                    !IsRemoteControlConnected &&
                    !IsRemoteControlConnecting &&
                    _process is { IsRunning: true })
                {
                    IsRemoteControlConnecting = true;
                    _ = SendAutoRemoteControlAsync(_process);
                }
                break;

            case RemoteControlStateEvent rcEv:
                if (!string.IsNullOrWhiteSpace(rcEv.ErrorMessage))
                {
                    IsRemoteControlConnecting = false;
                    IsRemoteControlConnected = false;
                    _announceNextRemoteUrl = false;
                    ErrorMessage = rcEv.ErrorMessage;
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(rcEv.SessionUrl))
                    {
                        RemoteControlUrl = rcEv.SessionUrl;
                    }

                    if (rcEv.IsConnected == true)
                    {
                        IsRemoteControlConnecting = false;
                        IsRemoteControlConnected = true;
                        if (_announceNextRemoteUrl && !string.IsNullOrWhiteSpace(RemoteControlUrl))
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
                    }
                    else if (rcEv.IsConnected == false)
                    {
                        ResetRemoteControlState();
                    }
                    else if (rcEv.State is "connecting" or "reconnecting")
                    {
                        IsRemoteControlConnecting = true;
                    }
                }
                break;

            case SubagentStartedEvent startedEv:
                if (IsSubagentDismissed(startedEv.ToolUseId, startedEv.TaskId))
                {
                    break;
                }

                var startedSub = GetOrCreateSubagent(
                    startedEv.ToolUseId,
                    startedEv.TaskId,
                    startedEv.Description,
                    startedEv.SubagentType,
                    startedEv.SpawnDepth,
                    isLive: true,
                    parentSubagentId: startedEv.ParentToolUseId);
                if (startedEv.IsBackground)
                {
                    startedSub.IsBackground = true;
                }
                startedSub.Status = AgentStatus.Working;
                if (!ShouldSkipTerminalSubagentReplay(startedSub))
                {
                    startedSub.SetInitialPrompt(startedEv.Prompt, startedEv.Timestamp);
                }
                NotifySubagentsSummaryChanged();
                break;

            case SubagentUpdatedEvent updatedEv:
                var updatedSub = FindSubagent(updatedEv.TaskId) ?? FindSubagent(updatedEv.ToolUseId);
                if (updatedSub is not null)
                {
                    if (updatedEv.IsBackground == true)
                    {
                        updatedSub.IsBackground = true;
                    }

                    if (!string.IsNullOrWhiteSpace(updatedEv.Summary))
                    {
                        updatedSub.Summary = updatedEv.Summary;
                    }

                    if (updatedEv.Status is "completed" or "failed" or "stopped" or "killed")
                    {
                        updatedSub.CompletePendingTurn(DateTimeOffset.UtcNow);
                        updatedSub.Status = AgentStatus.Done;
                        ClearSubagentPrompts(updatedSub);
                    }

                    NotifySubagentsSummaryChanged();
                    break;
                }

                var updatedTask = FindBackgroundTask(updatedEv.TaskId) ?? FindBackgroundTask(updatedEv.ToolUseId);
                if (updatedTask is not null)
                {
                    if (!string.IsNullOrEmpty(updatedEv.Status))
                    {
                        updatedTask.Status = updatedEv.Status;
                    }
                    if (!string.IsNullOrWhiteSpace(updatedEv.Summary))
                    {
                        updatedTask.Summary = updatedEv.Summary;
                    }

                    if (!string.IsNullOrWhiteSpace(updatedEv.OutputFile))
                    {
                        updatedTask.OutputFile = updatedEv.OutputFile;
                    }

                    if (updatedTask.IsExpanded)
                    {
                        updatedTask.RefreshOutput();
                    }

                    NotifyTasksChanged();
                }
                break;

            case BackgroundTaskStartedEvent bgEv:
                var taskVm = GetOrCreateBackgroundTask(
                    bgEv.TaskId,
                    bgEv.ToolUseId,
                    bgEv.TaskType,
                    bgEv.Description,
                    bgEv.Command,
                    bgEv.OutputFile,
                    bgEv.StartedAtUtc);
                taskVm.Status = "running";
                NotifyTasksChanged();
                break;

            case BackgroundTasksChangedEvent changedEv:
                var activeIds = new HashSet<string>(StringComparer.Ordinal);
                foreach (var snap in changedEv.Tasks)
                {
                    if (string.Equals(snap.TaskType, "local_agent", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(snap.TaskType, "remote_agent", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    activeIds.Add(snap.TaskId);
                    var existingTask = GetOrCreateBackgroundTask(
                        snap.TaskId,
                        null,
                        snap.TaskType,
                        snap.Description,
                        null,
                        null,
                        snap.StartedAtUtc ?? DateTimeOffset.UtcNow);
                    existingTask.Status = "running";
                }

                foreach (var existing in BackgroundTasks)
                {
                    if (existing.IsRunning && !activeIds.Contains(existing.TaskId))
                    {
                        existing.Status = "completed";
                    }
                }

                NotifyTasksChanged();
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

            case PermissionControlRequestEvent permEv:
                if (_permissions.ContainsRequest(permEv.Prompt.RequestId))
                {
                    break;
                }

                permEv.Prompt.RespondCallback = RespondPermissionAsync;
                _builder.Apply(Items, permEv);
                if (!string.IsNullOrWhiteSpace(permEv.Prompt.ParentToolUseId))
                {
                    var permSub = FindSubagent(permEv.Prompt.ParentToolUseId);
                    if (permSub is not null)
                    {
                        permSub.Status = AgentStatus.NeedsYou;
                        permSub.ApplyEvent(permEv);
                        NotifySubagentsSummaryChanged();
                        SubagentConversationUpdated?.Invoke(permSub);
                    }
                }

                _permissions.TryAddPending(permEv.Prompt);
                PendingPermission = permEv.Prompt;
                if (string.IsNullOrWhiteSpace(permEv.Prompt.ParentToolUseId) || Status == AgentStatus.Working)
                {
                    _parentWasWorkingBeforePrompt = true;
                }
                else if (Status == AgentStatus.Done)
                {
                    _parentWasWorkingBeforePrompt = false;
                }
                Status = AgentStatus.NeedsYou;
                SyncRecord();
                ConversationUpdated?.Invoke();
                if (!_isReplayingHostBuffer && !_isLoadingTranscript && !permEv.Prompt.IsResolved)
                {
                    var (autoEnabled, delaySeconds) = _getAutoApproveSettings?.Invoke() ?? (false, 0);
                    if (autoEnabled)
                    {
                        StartAutoApprovePermission(permEv.Prompt, Math.Clamp(delaySeconds, 0, 60));
                    }

                    if (!autoEnabled || delaySeconds > 0)
                    {
                        var detail = string.IsNullOrWhiteSpace(permEv.Prompt.PromptText)
                            ? permEv.Prompt.ToolName
                            : $"{permEv.Prompt.ToolName}: {permEv.Prompt.PromptText}";
                        NotificationRequested?.Invoke(this, AgentNotificationKind.NeedsYou, detail);
                    }
                }
                break;

            case AskUserQuestionEvent questionEv:
                if (!string.IsNullOrWhiteSpace(questionEv.Prompt.RequestId) &&
                    PendingQuestion is not null &&
                    string.Equals(PendingQuestion.RequestId, questionEv.Prompt.RequestId, StringComparison.Ordinal))
                {
                    break;
                }

                questionEv.Prompt.SubmitCallback = RespondQuestionSubmitAsync;
                questionEv.Prompt.CancelCallback = RespondQuestionCancelAsync;
                _builder.Apply(Items, questionEv);
                if (!string.IsNullOrWhiteSpace(questionEv.Prompt.ParentToolUseId))
                {
                    var qSub = FindSubagent(questionEv.Prompt.ParentToolUseId);
                    if (qSub is not null)
                    {
                        qSub.HasPendingQuestion = true;
                        qSub.Status = AgentStatus.NeedsYou;
                        qSub.ApplyEvent(questionEv);
                        NotifySubagentsSummaryChanged();
                        SubagentConversationUpdated?.Invoke(qSub);
                    }
                }

                PendingQuestion = questionEv.Prompt;
                if (string.IsNullOrWhiteSpace(questionEv.Prompt.ParentToolUseId) || Status == AgentStatus.Working)
                {
                    _parentWasWorkingBeforePrompt = true;
                }
                else if (Status == AgentStatus.Done)
                {
                    _parentWasWorkingBeforePrompt = false;
                }
                Status = AgentStatus.NeedsYou;
                SyncRecord();
                ConversationUpdated?.Invoke();
                if (!_isReplayingHostBuffer && !_isLoadingTranscript && !questionEv.Prompt.IsResolved)
                {
                    var firstQuestion = questionEv.Prompt.Questions.FirstOrDefault()?.Question;
                    NotificationRequested?.Invoke(this, AgentNotificationKind.NeedsYou, firstQuestion ?? "Waiting for your answer.");
                }
                break;

            case TurnResultEvent resEv:
                if (!_isReplayingHostBuffer && _pendingSilentEffortTurns > 0)
                {
                    _pendingSilentEffortTurns--;
                    break;
                }

                CancelInterruptAckGrace();
                if (!_suppressHistoricalParentItems)
                {
                    _builder.Apply(Items, resEv);
                }
                foreach (var liveSub in Subagents)
                {
                    if (!liveSub.IsBackground && liveSub.Status != AgentStatus.Done)
                    {
                        liveSub.CompletePendingTurn(resEv.Timestamp);
                    }
                    else
                    {
                        liveSub.FinalizeStreaming();
                    }
                }

                if (!string.IsNullOrWhiteSpace(resEv.SessionId) && SessionId != resEv.SessionId)
                {
                    SessionId = resEv.SessionId;
                }

                IsCompacting = false;
                ActiveSlashCommand = null;
                if (_activeSlashCommandItem is { } activeSlashItem)
                {
                    if (activeSlashItem.IsRunning)
                    {
                        activeSlashItem.IsRunning = false;
                        activeSlashItem.IsError = resEv.IsError;
                        activeSlashItem.StatusLabel = resEv.IsError
                            ? "failed"
                            : string.Equals(activeSlashItem.CommandName, "/compact", StringComparison.OrdinalIgnoreCase)
                                ? "compacted"
                                : "done";
                    }

                    var hasAssistantReplyAfter = _activeSlashItemIndex >= 0 &&
                        Items.Skip(_activeSlashItemIndex + 1).OfType<AssistantMessageItem>().Any();
                    if (!hasAssistantReplyAfter &&
                        string.IsNullOrWhiteSpace(activeSlashItem.Output) &&
                        !string.IsNullOrWhiteSpace(resEv.ResultText))
                    {
                        activeSlashItem.Output = resEv.ResultText.Trim();
                    }

                    _activeSlashCommandItem = null;
                    _activeSlashItemIndex = -1;
                }

                CancelParentTurnAutoApproveAndPrune();
                if (PendingQuestion is { IsResolved: false } activeTurnQ && !ShouldKeepQuestionOnTurnEnd(activeTurnQ))
                {
                    PendingQuestion = null;
                }
                _parentWasWorkingBeforePrompt = false;
                foreach (var sub in Subagents)
                {
                    if (!sub.IsBackground && sub.Status != AgentStatus.Done)
                    {
                        sub.Status = AgentStatus.Done;
                    }
                }
                NotifySubagentsSummaryChanged();

                var statusBeforeResult = Status;
                var isAborted = resEv.TerminalReason is not null &&
                    resEv.TerminalReason.StartsWith("aborted_", StringComparison.OrdinalIgnoreCase);
                var resultDuplicatesAssistant = MatchesCurrentTurnAssistantMessage(resEv.ResultText);
                var isErrorSubtype = resEv.Subtype is not null &&
                    resEv.Subtype.StartsWith("error", StringComparison.OrdinalIgnoreCase);
                var hasExplicitErrorDetail = !string.IsNullOrWhiteSpace(resEv.ErrorDetail);
                var isTurnError = resEv.IsError && !isAborted &&
                    (!resultDuplicatesAssistant || hasExplicitErrorDetail || isErrorSubtype);

                if (isTurnError)
                {
                    if (hasExplicitErrorDetail)
                    {
                        ErrorMessage = resEv.ErrorDetail!.Trim();
                    }
                    else if (!resultDuplicatesAssistant && !string.IsNullOrWhiteSpace(resEv.ResultText))
                    {
                        ErrorMessage = resEv.ResultText.Trim();
                    }
                    else
                    {
                        ErrorMessage = FormatTurnErrorFallback(resEv.Subtype, resEv.TerminalReason);
                    }

                    Status = AgentStatus.NeedsYou;
                }
                else if (HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false })
                {
                    ErrorMessage = null;
                    Status = AgentStatus.NeedsYou;
                }
                else
                {
                    ErrorMessage = null;
                    Status = AgentStatus.Done;
                    if (!_isReplayingHostBuffer)
                    {
                        IsViewed = IsSelected;
                    }
                }

                if (!_isReplayingHostBuffer)
                {
                    SyncRecord();
                    if (!_isLoadingTranscript)
                    {
                        if (isTurnError)
                        {
                            NotificationRequested?.Invoke(this, AgentNotificationKind.Error, ErrorMessage);
                        }
                        else if (statusBeforeResult == AgentStatus.Working && Status == AgentStatus.Done)
                        {
                            NotificationRequested?.Invoke(this, AgentNotificationKind.Done, null);
                        }
                    }
                }

                ConversationUpdated?.Invoke();

                if (QueuedMessages.Count > 0)
                {
                    var forceSend = _sendNextQueuedOnTurnEnd;
                    _sendNextQueuedOnTurnEnd = false;
                    var shouldDequeue = forceSend || (!isTurnError && !isAborted);
                    if (shouldDequeue)
                    {
                        var next = QueuedMessages[0];
                        if (next.IsEditing && !forceSend)
                        {
                            _deferredAutoDequeue = true;
                            NotifyQueueChanged();
                        }
                        else
                        {
                            if (!_isReplayingHostBuffer &&
                                Status != AgentStatus.Working &&
                                !string.IsNullOrWhiteSpace(_queuedSilentEffortLevel) &&
                                _process is { IsRunning: true })
                            {
                                var queuedEffort = _queuedSilentEffortLevel;
                                _queuedSilentEffortLevel = null;
                                _ = SendSilentEffortSafeAsync(queuedEffort);
                            }

                            ApplyActiveQueuedEditIfValid(next);
                            _deferredAutoDequeue = false;
                            QueuedMessages.RemoveAt(0);
                            NotifyQueueChanged();
                            _ = DispatchMessageDirectAsync(
                                next.Text,
                                _lastClaudePath,
                                _lastDisableHooks,
                                _lastDefaultPermissionMode,
                                _lastGlobalEnvironment,
                                _lastEnableChrome,
                                _lastAutoRemoteControl,
                                next.SlashDescription);
                        }
                    }
                    else
                    {
                        _deferredAutoDequeue = false;
                        if (!_isReplayingHostBuffer &&
                            Status != AgentStatus.Working &&
                            !string.IsNullOrWhiteSpace(_queuedSilentEffortLevel) &&
                            _process is { IsRunning: true })
                        {
                            var queuedEffort = _queuedSilentEffortLevel;
                            _queuedSilentEffortLevel = null;
                            _ = SendSilentEffortSafeAsync(queuedEffort);
                        }
                    }
                }
                else
                {
                    _sendNextQueuedOnTurnEnd = false;
                    _deferredAutoDequeue = false;
                    if (!_isReplayingHostBuffer &&
                        Status != AgentStatus.Working &&
                        !string.IsNullOrWhiteSpace(_queuedSilentEffortLevel) &&
                        _process is { IsRunning: true })
                    {
                        var queuedEffort = _queuedSilentEffortLevel;
                        _queuedSilentEffortLevel = null;
                        _ = SendSilentEffortSafeAsync(queuedEffort);
                    }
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

            case ToolUseEvent toolEv:
                _toolMetaById[toolEv.Entry.ToolUseId] = (toolEv.Entry.ToolName, toolEv.Entry.Target);

                if (!_isReplayingHostBuffer && toolEv.Entry.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (toolEv.Entry.Category == ToolCategory.Subagent &&
                    !IsSubagentDismissed(toolEv.Entry.ToolUseId, null))
                {
                    var parentSub = !string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId)
                        ? FindSubagent(toolEv.Entry.ParentToolUseId)
                        : null;
                    var depth = parentSub is not null
                        ? parentSub.SpawnDepth + 1
                        : (!string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId) ? 2 : 1);
                    var toolSub = GetOrCreateSubagent(
                        toolEv.Entry.ToolUseId,
                        null,
                        toolEv.Entry.Target,
                        toolEv.Entry.SubagentType ?? toolEv.Entry.ToolName,
                        depth,
                        isLive: true,
                        parentSubagentId: toolEv.Entry.ParentToolUseId);
                    if (!ShouldSkipTerminalSubagentReplay(toolSub))
                    {
                        toolSub.SetInitialPrompt(toolEv.Entry.SubagentPrompt, toolEv.Timestamp);
                    }
                    if (toolEv.Entry.SubagentRunInBackground)
                    {
                        toolSub.IsBackground = true;
                    }
                }

                if (!string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId))
                {
                    var targetSub = FindSubagent(toolEv.Entry.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        if (!_isReplayingHostBuffer && targetSub.Status == AgentStatus.Done)
                        {
                            targetSub.Status = AgentStatus.Working;
                            NotifySubagentsSummaryChanged();
                        }
                        targetSub.ApplyEvent(toolEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                if (!(_suppressHistoricalParentItems && string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId)))
                {
                    _builder.Apply(Items, toolEv);
                }
                ConversationUpdated?.Invoke();
                break;

            case TodoListReplacedEvent todoEv:
                if (!string.IsNullOrWhiteSpace(todoEv.ParentToolUseId))
                {
                    var todoSub = FindSubagent(todoEv.ParentToolUseId);
                    todoSub?.ApplyTodoEvent(todoEv);
                }
                else
                {
                    _todoTracker.ApplyReplaced(todoEv.Todos);
                    IsTodoPanelDismissed = false;
                    NotifyTodoStateChanged();
                }
                break;

            case TaskItemCreatedEvent createTaskEv:
                if (!string.IsNullOrWhiteSpace(createTaskEv.ParentToolUseId))
                {
                    var createSub = FindSubagent(createTaskEv.ParentToolUseId);
                    createSub?.ApplyTodoEvent(createTaskEv);
                }
                else
                {
                    _todoTracker.ApplyTaskCreated(createTaskEv.ToolUseId, createTaskEv.Subject, createTaskEv.ActiveForm);
                    IsTodoPanelDismissed = false;
                    NotifyTodoStateChanged();
                }
                break;

            case TaskItemUpdatedEvent updateTaskEv:
                if (!string.IsNullOrWhiteSpace(updateTaskEv.ParentToolUseId))
                {
                    var updateSub = FindSubagent(updateTaskEv.ParentToolUseId);
                    updateSub?.ApplyTodoEvent(updateTaskEv);
                }
                else if (_todoTracker.ApplyTaskUpdated(updateTaskEv.TaskId, updateTaskEv.Status, updateTaskEv.Subject, updateTaskEv.ActiveForm))
                {
                    NotifyTodoStateChanged();
                }
                break;

            case ToolResultEvent toolResEv:
                if (!string.IsNullOrWhiteSpace(toolResEv.ToolUseId))
                {
                    ResolvePromptByToolUseId(toolResEv.ToolUseId);
                }

                if (!string.IsNullOrWhiteSpace(toolResEv.ParentToolUseId))
                {
                    FindSubagent(toolResEv.ParentToolUseId)?.ApplyTodoEvent(toolResEv);
                }
                else if (_todoTracker.ApplyTaskCreateResult(toolResEv.ToolUseId, toolResEv.FullText ?? toolResEv.Preview))
                {
                    NotifyTodoStateChanged();
                }

                if (toolResEv.IsError && ClaudePermissionsService.LooksLikePermissionError(toolResEv.Preview))
                {
                    var hasMeta = _toolMetaById.TryGetValue(toolResEv.ToolUseId, out var meta);
                    RecordBlockedPermission(
                        hasMeta ? meta.ToolName : "Tool",
                        hasMeta ? meta.Target : string.Empty,
                        toolResEv.Preview ?? string.Empty,
                        toolResEv.ToolUseId,
                        DateTimeOffset.UtcNow);
                }

                var finishedSub = FindSubagent(toolResEv.ToolUseId);
                if (finishedSub is not null)
                {
                    var isAsyncLaunch = !string.IsNullOrWhiteSpace(toolResEv.BackgroundTaskId)
                        || (toolResEv.Preview?.Contains("Async agent launched", StringComparison.OrdinalIgnoreCase) == true);
                    if (isAsyncLaunch)
                    {
                        finishedSub.IsBackground = true;
                    }
                    else if (!finishedSub.IsBackground)
                    {
                        finishedSub.Status = AgentStatus.Done;
                        NotifySubagentsSummaryChanged();
                    }
                }

                if (!string.IsNullOrWhiteSpace(toolResEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(toolResEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        targetSub.ApplyEvent(toolResEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }
                else if (finishedSub is null)
                {
                    if (!string.IsNullOrWhiteSpace(toolResEv.BackgroundTaskId) ||
                        !string.IsNullOrWhiteSpace(toolResEv.BackgroundOutputFile))
                    {
                        var existed = FindBackgroundTask(toolResEv.BackgroundTaskId ?? toolResEv.ToolUseId) is not null;
                        var createdTask = GetOrCreateBackgroundTask(
                            toolResEv.BackgroundTaskId ?? toolResEv.ToolUseId,
                            toolResEv.ToolUseId,
                            "local_bash",
                            string.Empty,
                            null,
                            toolResEv.BackgroundOutputFile,
                            DateTimeOffset.UtcNow);
                        if (!existed && _isReplayingHostBuffer && _suppressHistoricalParentItems)
                        {
                            createdTask.Status = "completed";
                        }
                        NotifyTasksChanged();
                    }
                }

                _builder.Apply(Items, toolResEv);
                ConversationUpdated?.Invoke();
                break;

            case UserTextEvent userEv:
                if (!string.IsNullOrWhiteSpace(userEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(userEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        targetSub.ApplyEvent(userEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                if (!(_suppressHistoricalParentItems && string.IsNullOrWhiteSpace(userEv.ParentToolUseId)))
                {
                    _builder.Apply(Items, userEv);
                }
                ConversationUpdated?.Invoke();
                break;

            case SkillPromptEvent skillEv:
                if (!string.IsNullOrWhiteSpace(skillEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(skillEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        targetSub.ApplyEvent(skillEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                if (!(_suppressHistoricalParentItems && string.IsNullOrWhiteSpace(skillEv.ParentToolUseId)))
                {
                    _builder.Apply(Items, skillEv);
                }
                ConversationUpdated?.Invoke();
                break;

            case AssistantTextDeltaEvent deltaEv:
                if (!_isReplayingHostBuffer && deltaEv.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (!string.IsNullOrWhiteSpace(deltaEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(deltaEv.ParentToolUseId);
                    if (targetSub is not null)
                    {
                        if (!_isReplayingHostBuffer && targetSub.Status == AgentStatus.Done)
                        {
                            targetSub.Status = AgentStatus.Working;
                            NotifySubagentsSummaryChanged();
                        }
                        targetSub.ApplyEvent(deltaEv, allowLiveReveal);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                _builder.Apply(Items, deltaEv);
                ConversationUpdated?.Invoke();
                break;

            case AssistantTextEvent textEv:
                if (textEv.ParentToolUseId is null &&
                    _pendingSilentEffortTurns > 0 &&
                    ClaudeProtocol.TryParseEffortLevelFromOutput(textEv.Text, out var silentEffort))
                {
                    var normSilent = NormalizeEffortLevel(silentEffort);
                    if (normSilent is not null)
                    {
                        EffortLevel = normSilent;
                    }

                    break;
                }

                if (!_isReplayingHostBuffer && textEv.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (!string.IsNullOrWhiteSpace(textEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(textEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        if (!_isReplayingHostBuffer && targetSub.Status == AgentStatus.Done)
                        {
                            targetSub.Status = AgentStatus.Working;
                            NotifySubagentsSummaryChanged();
                        }
                        targetSub.ApplyEvent(textEv, allowLiveReveal);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                if (!(_suppressHistoricalParentItems && string.IsNullOrWhiteSpace(textEv.ParentToolUseId)))
                {
                    _builder.Apply(Items, textEv);
                }
                ConversationUpdated?.Invoke();
                break;

            case AssistantAttachmentEvent attEv:
                if (!_isReplayingHostBuffer && attEv.ParentToolUseId is null && Status == AgentStatus.Done)
                {
                    Status = AgentStatus.Working;
                    IsViewed = false;
                    SyncRecord();
                }

                if (!string.IsNullOrWhiteSpace(attEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(attEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        if (!_isReplayingHostBuffer && targetSub.Status == AgentStatus.Done)
                        {
                            targetSub.Status = AgentStatus.Working;
                            NotifySubagentsSummaryChanged();
                        }
                        targetSub.ApplyEvent(attEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }

                if (!(_suppressHistoricalParentItems && string.IsNullOrWhiteSpace(attEv.ParentToolUseId)))
                {
                    _builder.Apply(Items, attEv);
                }
                ConversationUpdated?.Invoke();
                break;

            case SystemNoticeEvent noticeEv:
                if (!string.IsNullOrWhiteSpace(noticeEv.ParentToolUseId))
                {
                    var targetSub = FindSubagent(noticeEv.ParentToolUseId);
                    if (targetSub is not null && !ShouldSkipTerminalSubagentReplay(targetSub))
                    {
                        targetSub.ApplyEvent(noticeEv);
                        SubagentConversationUpdated?.Invoke(targetSub);
                    }
                }
                else
                {
                    if (!_suppressHistoricalParentItems)
                    {
                        _builder.Apply(Items, noticeEv);
                    }

                    if (!_isReplayingHostBuffer && !_isLoadingTranscript && noticeEv.StopsTurn && Status == AgentStatus.Working)
                    {
                        Status = AgentStatus.Done;
                        IsViewed = IsSelected;
                        SyncRecord();
                    }
                }

                ConversationUpdated?.Invoke();
                break;

            default:
                if (!(_suppressHistoricalParentItems && IsParentLevelEvent(ev)))
                {
                    _builder.Apply(Items, ev);
                }
                ConversationUpdated?.Invoke();
                break;
        }
    }

    public static string GetSubagentPersistenceKey(SubagentViewModel sub)
    {
        return !string.IsNullOrWhiteSpace(sub.ToolUseId) ? sub.ToolUseId : sub.TaskId;
    }

    public SubagentViewModel? FindSubagentByKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            return null;
        }

        return FindSubagent(key);
    }

    private SubagentViewModel? FindSubagent(string? id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }

        return Subagents.FirstOrDefault(s =>
            string.Equals(s.ToolUseId, id, StringComparison.Ordinal) ||
            string.Equals(s.TaskId, id, StringComparison.Ordinal));
    }

}
