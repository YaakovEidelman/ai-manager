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
    public Task RespondPermissionAsync(PermissionPromptItem prompt, bool allow, bool always) =>
        RespondPermissionCoreAsync(prompt, allow, always, isAutoApproved: false);

    public async Task RespondPermissionCoreAsync(PermissionPromptItem prompt, bool allow, bool always, bool isAutoApproved)
    {
        prompt.CancelAutoApprove();
        if (prompt.IsResolved)
        {
            return;
        }

        prompt.IsResolved = true;
        prompt.ResolutionText = allow
            ? (always ? "always allowed" : (isAutoApproved ? "auto-allowed" : "allowed"))
            : "denied";

        if (!allow)
        {
            var deniedTarget = ClaudeProtocol.ExtractRawToolTarget(prompt.ToolName, prompt.RawInput);
            RecordBlockedPermission(prompt.ToolName, deniedTarget, "denied by user", prompt.ToolUseId, DateTimeOffset.UtcNow);
        }

        _permissions.RemovePending(prompt);
        SyncPendingPermissionSlot();

        if (!string.IsNullOrWhiteSpace(prompt.ParentToolUseId))
        {
            var sub = FindSubagent(prompt.ParentToolUseId);
            if (sub is not null &&
                sub.Status == AgentStatus.NeedsYou &&
                !sub.HasPendingQuestion &&
                !SubagentHasUnresolvedPermission(sub))
            {
                sub.Status = AgentStatus.Working;
                NotifySubagentsSummaryChanged();
            }
        }

        var proc = _process;
        var hasRemainingPrompt = HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false };
        Status = GetStatusAfterPromptResolution();
        if (!hasRemainingPrompt && Status != AgentStatus.Working)
        {
            _parentWasWorkingBeforePrompt = false;
        }
        if (Status != AgentStatus.Done)
        {
            IsViewed = false;
        }
        SyncRecord();

        if (proc is { IsRunning: true })
        {
            try
            {
                if (allow)
                {
                    await proc.SendPermissionAllowAsync(prompt, always);
                }
                else
                {
                    await proc.SendPermissionDenyAsync(prompt);
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        }
    }

    public async Task RespondQuestionSubmitAsync(AskUserQuestionPromptItem prompt, Dictionary<string, string> answers)
    {
        if (prompt.IsResolved)
        {
            return;
        }

        prompt.IsResolved = true;
        prompt.ResolutionSummary = prompt.BuildSummaryText(cancelled: false);

        if (ReferenceEquals(PendingQuestion, prompt))
        {
            PendingQuestion = null;
        }

        ClearSubagentPendingQuestion(prompt.ParentToolUseId);

        var hasRemainingForSubmit = HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false };
        var aliveForSubmit = _process is { IsRunning: true };
        Status = GetStatusAfterPromptResolution();
        if (!hasRemainingForSubmit && Status != AgentStatus.Working)
        {
            _parentWasWorkingBeforePrompt = false;
        }
        if (Status != AgentStatus.Done)
        {
            IsViewed = false;
        }
        SyncRecord();
        ConversationUpdated?.Invoke();

        if (aliveForSubmit)
        {
            try
            {
                await _process!.SendAskUserQuestionResponseAsync(prompt, answers);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        }
    }

    public async Task RespondQuestionCancelAsync(AskUserQuestionPromptItem prompt)
    {
        if (prompt.IsResolved)
        {
            return;
        }

        prompt.IsResolved = true;
        prompt.ResolutionSummary = prompt.BuildSummaryText(cancelled: true);

        if (ReferenceEquals(PendingQuestion, prompt))
        {
            PendingQuestion = null;
        }

        ClearSubagentPendingQuestion(prompt.ParentToolUseId);

        var hasRemainingForCancel = HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false };
        var aliveForCancel = _process is { IsRunning: true };
        Status = GetStatusAfterPromptResolution();
        if (!hasRemainingForCancel && Status != AgentStatus.Working)
        {
            _parentWasWorkingBeforePrompt = false;
        }
        if (Status != AgentStatus.Done)
        {
            IsViewed = false;
        }
        SyncRecord();
        ConversationUpdated?.Invoke();

        if (aliveForCancel)
        {
            try
            {
                await _process!.SendAskUserQuestionCancelAsync(prompt);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        }
    }

    private void StartAutoApprovePermission(PermissionPromptItem prompt, int delaySeconds)
    {
        if (delaySeconds <= 0)
        {
            _ = RespondPermissionCoreAsync(prompt, allow: true, always: false, isAutoApproved: true);
            return;
        }

        var cts = new CancellationTokenSource();
        var token = cts.Token;
        prompt.AttachAutoApproveCancellation(cts);
        prompt.AutoApproveRemainingSeconds = delaySeconds;
        var tick = AutoApproveTickInterval;

        _ = Task.Run(async () =>
        {
            try
            {
                for (var remaining = delaySeconds; remaining > 0; remaining--)
                {
                    await Task.Delay(tick, token).ConfigureAwait(false);
                    if (remaining > 1)
                    {
                        var nextRemaining = remaining - 1;
                        _dispatch(() =>
                        {
                            if (!token.IsCancellationRequested && !prompt.IsResolved)
                            {
                                prompt.AutoApproveRemainingSeconds = nextRemaining;
                            }
                        });
                    }
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            _dispatch(() =>
            {
                if (!token.IsCancellationRequested && !prompt.IsResolved)
                {
                    _ = RespondPermissionCoreAsync(prompt, allow: true, always: false, isAutoApproved: true);
                }
            });
        });
    }

    private void ClearSubagentPendingQuestion(string? parentToolUseId)
    {
        if (string.IsNullOrWhiteSpace(parentToolUseId))
        {
            return;
        }

        var sub = FindSubagent(parentToolUseId);
        if (sub is not null)
        {
            sub.HasPendingQuestion = false;
            if (sub.Status == AgentStatus.NeedsYou && !SubagentHasUnresolvedPermission(sub))
            {
                sub.Status = AgentStatus.Working;
            }

            NotifySubagentsSummaryChanged();
        }
    }

    public async Task InterruptAsync(bool recoverIfNoProcess = true)
    {
        if (Status != AgentStatus.Working)
        {
            return;
        }

        if (_process is { IsRunning: true })
        {
            try
            {
                await _process.SendInterruptAsync();
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                FinishInterruptedIdleTurn();
            }
        }
        else if (_process is not null || recoverIfNoProcess)
        {
            FinishInterruptedIdleTurn();
        }
    }

    private void CancelInterruptAckGrace()
    {
        var cts = _interruptAckGraceCts;
        _interruptAckGraceCts = null;
        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }

            cts.Dispose();
        }
    }

    private void ScheduleInterruptAckGrace()
    {
        CancelInterruptAckGrace();
        var cts = new CancellationTokenSource();
        _interruptAckGraceCts = cts;
        var delay = InterruptAckGraceDelay;
        var token = cts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, token).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }

            _dispatch(() =>
            {
                if (cts.IsCancellationRequested || !ReferenceEquals(_interruptAckGraceCts, cts))
                {
                    return;
                }

                if (Status == AgentStatus.Working)
                {
                    FinishInterruptedIdleTurn();
                }
            });
        });
    }

    private void FinishInterruptedIdleTurn()
    {
        CancelInterruptAckGrace();
        _builder.FinalizeStreaming();
        foreach (var liveSub in Subagents)
        {
            liveSub.FinalizeStreaming();
        }

        IsCompacting = false;
        ActiveSlashCommand = null;
        if (_activeSlashCommandItem is { } activeSlashItem)
        {
            if (activeSlashItem.IsRunning)
            {
                activeSlashItem.IsRunning = false;
                activeSlashItem.IsError = false;
                activeSlashItem.StatusLabel = "done";
            }

            _activeSlashCommandItem = null;
            _activeSlashItemIndex = -1;
        }

        CancelParentTurnAutoApproveAndPrune();
        if (PendingQuestion is { IsResolved: false } activeQ && !ShouldKeepQuestionOnTurnEnd(activeQ))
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
        ErrorMessage = null;
        Status = HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false }
            ? AgentStatus.NeedsYou
            : AgentStatus.Done;
        IsViewed = IsSelected;
        SyncRecord();
        ConversationUpdated?.Invoke();

        if (QueuedMessages.Count > 0 && _sendNextQueuedOnTurnEnd)
        {
            _sendNextQueuedOnTurnEnd = false;
            var next = QueuedMessages[0];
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
        else
        {
            _sendNextQueuedOnTurnEnd = false;
        }
    }

    private static bool IsParentTurnActivity(ClaudeEvent ev) => ev switch
    {
        AssistantTextEvent { ParentToolUseId: null } => true,
        AssistantTextDeltaEvent { ParentToolUseId: null } => true,
        AssistantAttachmentEvent { ParentToolUseId: null } => true,
        ToolUseEvent { Entry.ParentToolUseId: null } => true,
        PermissionControlRequestEvent { Prompt.ParentToolUseId: null } => true,
        AskUserQuestionEvent { Prompt.ParentToolUseId: null } => true,
        CompactingStatusEvent { IsCompacting: true } => true,
        _ => false
    };

    public async Task StopTaskAsync(string taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return;
        }

        if (_process is { IsRunning: true })
        {
            try
            {
                await _process.SendStopTaskAsync(taskId);
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }

        var task = FindBackgroundTask(taskId);
        if (task is not null && task.IsRunning)
        {
            task.Status = "stopped";
            NotifyTasksChanged();
        }

        var sub = FindSubagent(taskId);
        if (sub is not null && sub.Status != AgentStatus.Done)
        {
            sub.Status = AgentStatus.Done;
            ClearSubagentPrompts(sub);
            NotifySubagentsSummaryChanged();
        }
    }

    public void SetActiveUserMessageIndex(int index)
    {
        var match = UserMessageDots.FirstOrDefault(d => d.Index == index);
        SetActiveUserMessage(index, match?.EndMessageIndex ?? TotalUserMessages);
    }

    public void SetActiveUserMessage(int dotIndex, int messageNumber)
    {
        foreach (var dot in UserMessageDots)
        {
            dot.IsActive = dot.Index == dotIndex;
        }

        ActiveUserMessageNumber = TotalUserMessages > 0
            ? Math.Clamp(messageNumber, 1, TotalUserMessages)
            : 0;
    }

    public async Task StopProcessAsync()
    {
        StopRunningLocalShells();
        Terminal.StopRunning();
        IsCompacting = false;
        ActiveSlashCommand = null;
        if (_activeSlashCommandItem is { IsRunning: true } activeSlash)
        {
            activeSlash.IsRunning = false;
            activeSlash.StatusLabel = "stopped";
        }

        CancelInterruptAckGrace();
        CancelPendingAutoApprove();
        _pendingSilentEffortTurns = 0;
        _queuedSilentEffortLevel = null;
        _pendingExpectedResolvedModel = null;
        _parentWasWorkingBeforePrompt = false;
        _activeSlashCommandItem = null;
        _activeSlashItemIndex = -1;

        var proc = _process;
        if (proc is null)
        {
            return;
        }

        _stoppingIntentional = true;
        _process = null;
        proc.EventReceived -= HandleClaudeEvent;
        proc.RawLineReceived -= HandleRawJsonLine;
        proc.Exited -= HandleProcessExited;
        await proc.StopAsync();
        await proc.DisposeAsync();
        MarkActiveChildrenStopped();
        ResetRemoteControlState();
        OnPropertyChanged(nameof(IsProcessRunning));
    }

    public void AttachToHostSession(AgentHostClient hostClient, HostAttachPayload payload)
    {
        CancelInterruptAckGrace();
        if (_process is not null)
        {
            _process.EventReceived -= HandleClaudeEvent;
            _process.RawLineReceived -= HandleRawJsonLine;
            _process.Exited -= HandleProcessExited;
            _process.Detach();
        }

        if (!string.IsNullOrWhiteSpace(payload.ClaudeSessionId) &&
            !string.Equals(SessionId, payload.ClaudeSessionId, StringComparison.Ordinal))
        {
            SessionId = payload.ClaudeSessionId;
            if (Items.Count == 0)
            {
                LoadTranscriptFromDisk(_deferredProjectsDirOverride);
            }
        }

        var hadLoadedTranscriptItems = Items.Count > 0;
        var wasViewed = IsViewed;
        var wasStatus = Status;
        var recordUpdatedAtUtc = Record.UpdatedAtUtc;
        var baselineReadUtc = Record.LastViewedAtUtc is { } viewedUtc && viewedUtc > recordUpdatedAtUtc
            ? viewedUtc
            : recordUpdatedAtUtc;
        var preReplaySnapshot = GetMeaningfulItemsSnapshot(Items);
        var lastLoadedTimestamp = Items.Count > 0 ? Items[^1].Timestamp : (DateTimeOffset?)null;

        _stoppingIntentional = false;
        var proc = new ClaudeAgentProcess(hostClient, Id);
        proc.EventReceived += HandleClaudeEvent;
        proc.RawLineReceived += HandleRawJsonLine;
        proc.Exited += HandleProcessExited;
        _process = proc;
        proc.Attach(payload, replayBufferedLines: false);

        var stdinStartIndex = 0;
        for (var i = 0; i < payload.BufferedStdinEvents.Count; i++)
        {
            var stdinEv = payload.BufferedStdinEvents[i];
            if (string.Equals(stdinEv.Kind, "user", StringComparison.Ordinal) &&
                IsClearSlashCommand(stdinEv.UserMessageText ?? string.Empty))
            {
                stdinStartIndex = i + 1;
            }
        }

        var bufferedUserCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        var hasNewUserStdinAfterRecord = false;
        for (var i = stdinStartIndex; i < payload.BufferedStdinEvents.Count; i++)
        {
            var stdinEv = payload.BufferedStdinEvents[i];
            if (!string.Equals(stdinEv.Kind, "user", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(stdinEv.UserMessageText))
            {
                continue;
            }

            if (stdinEv.TimestampUtc > baselineReadUtc.AddSeconds(2))
            {
                hasNewUserStdinAfterRecord = true;
            }

            if (TryParseSlashCommand(stdinEv.UserMessageText, out _, out _))
            {
                continue;
            }

            var key = stdinEv.UserMessageText.Replace("\r\n", "\n").Trim();
            bufferedUserCounts[key] = bufferedUserCounts.GetValueOrDefault(key) + 1;
        }

        var existingUserCounts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var existingUser in Items.OfType<UserMessageItem>().Where(u => !u.IsSystemNotice))
        {
            var key = existingUser.Text.Replace("\r\n", "\n").Trim();
            existingUserCounts[key] = existingUserCounts.GetValueOrDefault(key) + 1;
        }

        var appendedPendingUserMessage = false;
        for (var i = stdinStartIndex; i < payload.BufferedStdinEvents.Count; i++)
        {
            var stdinEv = payload.BufferedStdinEvents[i];
            if (!string.Equals(stdinEv.Kind, "user", StringComparison.Ordinal) ||
                string.IsNullOrWhiteSpace(stdinEv.UserMessageText) ||
                TryParseSlashCommand(stdinEv.UserMessageText, out _, out _))
            {
                continue;
            }

            var key = stdinEv.UserMessageText.Replace("\r\n", "\n").Trim();
            var needed = bufferedUserCounts.GetValueOrDefault(key);
            var have = existingUserCounts.GetValueOrDefault(key);
            if (have < needed && (lastLoadedTimestamp is null || stdinEv.TimestampUtc >= lastLoadedTimestamp.Value.AddSeconds(-2)))
            {
                Items.Add(new UserMessageItem
                {
                    Text = stdinEv.UserMessageText,
                    Timestamp = stdinEv.TimestampUtc
                });
                existingUserCounts[key] = have + 1;
                appendedPendingUserMessage = true;
            }
        }

        var resolvedIds = new HashSet<string>(
            payload.BufferedStdinEvents
                .Where(e => !string.IsNullOrWhiteSpace(e.ResolvedRequestId))
                .Select(e => e.ResolvedRequestId!),
            StringComparer.Ordinal);

        var parsedLines = new List<(string RawLine, IReadOnlyList<ClaudeEvent> Events)>(payload.BufferedLines.Count);
        var completedToolUseIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in Items.OfType<ToolActivityGroupItem>())
        {
            foreach (var entry in group.Entries)
            {
                if (entry.IsCompleted && !string.IsNullOrWhiteSpace(entry.ToolUseId))
                {
                    completedToolUseIds.Add(entry.ToolUseId);
                }
            }
        }

        var terminalSubagentIds = new HashSet<string>(StringComparer.Ordinal);
        var permissionLineIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        var lineTimestamps = new DateTimeOffset?[payload.BufferedLines.Count];
        var lastTurnResultLineIndex = -1;
        var replayStartLineIndex = 0;
        var lastDiskMatchedLineIndex = -1;
        for (var lineIdx = 0; lineIdx < payload.BufferedLines.Count; lineIdx++)
        {
            var rawLine = payload.BufferedLines[lineIdx];
            lineTimestamps[lineIdx] = ClaudeProtocol.TryExtractLineTimestamp(rawLine);
            var parsedEvents = ClaudeProtocol.ParseStreamLine(rawLine);
            parsedLines.Add((rawLine, parsedEvents));

            foreach (var parsedEv in parsedEvents)
            {
                if (hadLoadedTranscriptItems && IsParentLevelEvent(parsedEv) && _builder.HasSeenEvent(parsedEv))
                {
                    lastDiskMatchedLineIndex = lineIdx;
                }

                switch (parsedEv)
                {
                    case SessionInitEvent initEv when !string.IsNullOrWhiteSpace(payload.ClaudeSessionId) &&
                        string.Equals(initEv.SessionId, payload.ClaudeSessionId, StringComparison.Ordinal):
                        if (replayStartLineIndex == 0 && lineIdx > 0)
                        {
                            replayStartLineIndex = lineIdx;
                        }
                        break;
                    case PermissionControlRequestEvent permEv when !string.IsNullOrWhiteSpace(permEv.Prompt.RequestId):
                        permissionLineIndices[permEv.Prompt.RequestId] = lineIdx;
                        break;
                    case ToolResultEvent trEv when !string.IsNullOrWhiteSpace(trEv.ToolUseId):
                        completedToolUseIds.Add(trEv.ToolUseId);
                        break;
                    case SubagentUpdatedEvent subEv when subEv.Status is "completed" or "failed" or "stopped" or "killed":
                        if (!string.IsNullOrWhiteSpace(subEv.TaskId))
                        {
                            terminalSubagentIds.Add(subEv.TaskId);
                        }

                        if (!string.IsNullOrWhiteSpace(subEv.ToolUseId))
                        {
                            terminalSubagentIds.Add(subEv.ToolUseId);
                        }
                        break;
                    case TurnResultEvent:
                        lastTurnResultLineIndex = lineIdx;
                        break;
                }
            }
        }

        if (lastDiskMatchedLineIndex < replayStartLineIndex)
        {
            lastDiskMatchedLineIndex = -1;
        }

        _pendingSilentEffortTurns = 0;
        _queuedSilentEffortLevel = null;
        var lastActivityAfterTurnResult = false;
        var endedWithTurnResult = false;
        _isReplayingHostBuffer = true;
        _suppressItemsChanged = true;
        _replayTerminalSubagentIds = terminalSubagentIds;
        try
        {
            for (var lineIdx = replayStartLineIndex; lineIdx < parsedLines.Count; lineIdx++)
            {
                _suppressHistoricalParentItems = lastDiskMatchedLineIndex >= 0 && lineIdx <= lastDiskMatchedLineIndex;
                var (line, events) = parsedLines[lineIdx];
                RecordRawJsonLine(line);
                foreach (var ev in events)
                {
                    if (ev is AssistantTextDeltaEvent)
                    {
                        continue;
                    }

                    if (ev is PermissionControlRequestEvent permReqEv &&
                        ShouldSkipReplayedPrompt(
                            permReqEv.Prompt.RequestId,
                            permReqEv.Prompt.ToolUseId,
                            permReqEv.Prompt.ParentToolUseId,
                            lineIdx,
                            lastTurnResultLineIndex,
                            resolvedIds,
                            completedToolUseIds,
                            terminalSubagentIds))
                    {
                        continue;
                    }

                    if (ev is AskUserQuestionEvent questionReqEv &&
                        ShouldSkipReplayedPrompt(
                            questionReqEv.Prompt.RequestId,
                            questionReqEv.Prompt.ToolUseId,
                            questionReqEv.Prompt.ParentToolUseId,
                            lineIdx,
                            lastTurnResultLineIndex,
                            resolvedIds,
                            completedToolUseIds,
                            terminalSubagentIds))
                    {
                        continue;
                    }

                    ProcessClaudeEvent(ev);
                    if (ev is TurnResultEvent)
                    {
                        lastActivityAfterTurnResult = false;
                        endedWithTurnResult = true;
                    }
                    else if (IsParentTurnActivity(ev))
                    {
                        lastActivityAfterTurnResult = true;
                        endedWithTurnResult = false;
                    }
                }
            }
        }
        finally
        {
            _suppressHistoricalParentItems = false;
            _replayTerminalSubagentIds = null;
            _suppressItemsChanged = false;
            _isReplayingHostBuffer = false;
            RebuildUserMessageDots();
        }

        foreach (var reqId in resolvedIds)
        {
            ResolvePromptByRequestId(reqId);
        }

        SyncPendingPermissionSlot();

        if (payload.IsRunning && HasAnyUnresolvedPermission())
        {
            var (autoEnabled, delaySeconds) = _getAutoApproveSettings?.Invoke() ?? (false, 0);
            if (autoEnabled)
            {
                var clampedDelay = Math.Clamp(delaySeconds, 0, 60);
                foreach (var pending in _permissions.Pending.Where(p => !p.IsResolved).ToList())
                {
                    if (ShouldAutoApproveReplayedPermission(
                            pending,
                            permissionLineIndices,
                            lineTimestamps,
                            lastTurnResultLineIndex,
                            wasStatus,
                            endedWithTurnResult))
                    {
                        StartAutoApprovePermission(pending, clampedDelay);
                    }
                }
            }
        }

        if (HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false })
        {
            Status = AgentStatus.NeedsYou;
        }
        else if (payload.IsRunning &&
                 (lastActivityAfterTurnResult ||
                  appendedPendingUserMessage ||
                  (!endedWithTurnResult &&
                   payload.BufferedStdinEvents.Count > 0 &&
                   Items.LastOrDefault() is UserMessageItem { IsSystemNotice: false })))
        {
            Status = AgentStatus.Working;
        }
        else if (Status == AgentStatus.Working)
        {
            Status = AgentStatus.Done;
        }

        var postReplaySnapshot = GetMeaningfulItemsSnapshot(Items);
        var hasNewReplayItems = postReplaySnapshot.Count != preReplaySnapshot.Count ||
                                !ReferenceEquals(postReplaySnapshot.LastItem, preReplaySnapshot.LastItem) ||
                                postReplaySnapshot.LastAssistantLength != preReplaySnapshot.LastAssistantLength;

        if (Status != AgentStatus.Done)
        {
            IsViewed = false;
        }
        else if (wasViewed && wasStatus == AgentStatus.Done && !hasNewReplayItems && !hasNewUserStdinAfterRecord)
        {
            IsViewed = true;
        }
        else
        {
            IsViewed = IsSelected;
        }

        if (!string.IsNullOrWhiteSpace(payload.ClaudeSessionId) && SessionId != payload.ClaudeSessionId)
        {
            SessionId = payload.ClaudeSessionId;
        }

        var recordChanged = Record.Status != Status || Record.SessionId != SessionId || Record.IsViewed != IsViewed;
        Record.Status = Status;
        Record.SessionId = SessionId;
        Record.IsViewed = IsViewed;
        if (recordChanged)
        {
            Record.UpdatedAtUtc = DateTimeOffset.UtcNow;
            _onChanged(this);
        }

        OnPropertyChanged(nameof(IsProcessRunning));
        ConversationUpdated?.Invoke();
    }

    public void ApplyRemoteStdinEvent(HostBufferedStdinEvent ev)
    {
        if (string.Equals(ev.Kind, "user", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(ev.UserMessageText))
        {
            if (IsClearSlashCommand(ev.UserMessageText))
            {
                ResetConversationForClear(clearAllBackgroundTasks: false);
                Status = AgentStatus.Working;
                IsViewed = false;
                SyncRecord();
                ConversationUpdated?.Invoke();
                return;
            }

            if (TryParseSlashCommand(ev.UserMessageText, out var slashCmd, out var slashArgs))
            {
                var lastSlash = Items.LastOrDefault() as SlashCommandItem;
                if (lastSlash is null ||
                    !lastSlash.IsRunning ||
                    !string.Equals(lastSlash.CommandName, slashCmd, StringComparison.OrdinalIgnoreCase))
                {
                    var isCompact = string.Equals(slashCmd, "/compact", StringComparison.OrdinalIgnoreCase);
                    var slashItem = new SlashCommandItem
                    {
                        CommandName = slashCmd,
                        Arguments = slashArgs,
                        Description = string.Empty,
                        IsRunning = true,
                        StatusLabel = isCompact ? "compacting..." : "running...",
                        Timestamp = ev.TimestampUtc
                    };
                    Items.Add(slashItem);
                    _activeSlashCommandItem = slashItem;
                    _activeSlashItemIndex = Items.Count - 1;
                    ActiveSlashCommand = slashCmd;
                    IsCompacting = isCompact;
                }
            }
            else
            {
                var lastUser = Items.LastOrDefault() as UserMessageItem;
                if (lastUser is null || !string.Equals(lastUser.Text, ev.UserMessageText, StringComparison.Ordinal))
                {
                    Items.Add(new UserMessageItem
                    {
                        Text = ev.UserMessageText,
                        Timestamp = ev.TimestampUtc
                    });
                }
            }

            Status = AgentStatus.Working;
            IsViewed = false;
            SyncRecord();
            ConversationUpdated?.Invoke();
            return;
        }

        if (string.Equals(ev.Kind, "control_response", StringComparison.Ordinal) &&
            !string.IsNullOrWhiteSpace(ev.ResolvedRequestId))
        {
            ResolvePromptByRequestId(ev.ResolvedRequestId);
        }
    }

    public void DetachProcess(bool resetWorkingStatus = false)
    {
        CancelInterruptAckGrace();
        CancelPendingAutoApprove();
        _pendingSilentEffortTurns = 0;
        _queuedSilentEffortLevel = null;
        _pendingExpectedResolvedModel = null;
        StopRunningLocalShells();
        Terminal.StopRunning();

        var proc = _process;
        if (proc is not null)
        {
            _stoppingIntentional = true;
            _process = null;
            proc.EventReceived -= HandleClaudeEvent;
            proc.RawLineReceived -= HandleRawJsonLine;
            proc.Exited -= HandleProcessExited;
            proc.Detach();
            _ = proc.DisposeAsync();
            OnPropertyChanged(nameof(IsProcessRunning));
        }

        if (resetWorkingStatus && Status == AgentStatus.Working)
        {
            FinishInterruptedIdleTurn();
        }
    }

    private void ResolvePromptByRequestId(string requestId)
    {
        var resolvedPerms = _permissions.ResolveByRequestId(requestId, "resolved");
        var resolvedAny = resolvedPerms.Count > 0;
        var updatedSubagents = ResetResolvedPermissionSubagents(resolvedPerms);

        if (PendingPermission is { IsResolved: false } perm &&
            string.Equals(perm.RequestId, requestId, StringComparison.Ordinal))
        {
            perm.CancelAutoApprove();
            perm.IsResolved = true;
            perm.ResolutionText = "resolved";
            PendingPermission = null;
            resolvedAny = true;
        }

        SyncPendingPermissionSlot();

        if (PendingQuestion is { IsResolved: false } question &&
            string.Equals(question.RequestId, requestId, StringComparison.Ordinal))
        {
            question.IsResolved = true;
            question.ResolutionSummary = "submitted";
            PendingQuestion = null;
            ClearSubagentPendingQuestion(question.ParentToolUseId);
            resolvedAny = true;
        }

        foreach (var item in Items)
        {
            if (item is PermissionPromptItem p && !p.IsResolved && string.Equals(p.RequestId, requestId, StringComparison.Ordinal))
            {
                p.CancelAutoApprove();
                p.IsResolved = true;
                p.ResolutionText = "resolved";
                resolvedAny = true;
                if (TryResetSubagentStatusAfterPermission(p.ParentToolUseId))
                {
                    updatedSubagents = true;
                }
            }
            else if (item is AskUserQuestionPromptItem q && !q.IsResolved && string.Equals(q.RequestId, requestId, StringComparison.Ordinal))
            {
                q.IsResolved = true;
                q.ResolutionSummary = "submitted";
                ClearSubagentPendingQuestion(q.ParentToolUseId);
                resolvedAny = true;
            }
        }

        if (updatedSubagents)
        {
            NotifySubagentsSummaryChanged();
        }

        if (resolvedAny && !HasAnyUnresolvedPermission() && PendingQuestion is not { IsResolved: false } && Status == AgentStatus.NeedsYou)
        {
            Status = GetStatusAfterPromptResolution();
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

    private static readonly TimeSpan MaxReplayAutoApproveAge = TimeSpan.FromMinutes(2);

    private AgentStatus GetStatusAfterPromptResolution()
    {
        if (HasAnyUnresolvedPermission() || PendingQuestion is { IsResolved: false })
        {
            return AgentStatus.NeedsYou;
        }

        if (_process is { IsRunning: false } || !_parentWasWorkingBeforePrompt)
        {
            return AgentStatus.Done;
        }

        return AgentStatus.Working;
    }

    private static DateTimeOffset? TryGetEffectiveBufferedLineTimestamp(DateTimeOffset?[] lineTimestamps, int lineIdx)
    {
        if (lineIdx >= 0 && lineIdx < lineTimestamps.Length && lineTimestamps[lineIdx] is { } exact)
        {
            return exact;
        }

        for (var i = Math.Min(lineIdx - 1, lineTimestamps.Length - 1); i >= 0; i--)
        {
            if (lineTimestamps[i] is { } prev)
            {
                return prev;
            }
        }

        for (var i = Math.Max(lineIdx + 1, 0); i < lineTimestamps.Length; i++)
        {
            if (lineTimestamps[i] is { } next)
            {
                return next;
            }
        }

        return null;
    }

    private bool ShouldAutoApproveReplayedPermission(
        PermissionPromptItem pending,
        Dictionary<string, int> permissionLineIndices,
        DateTimeOffset?[] lineTimestamps,
        int lastTurnResultLineIndex,
        AgentStatus wasStatus,
        bool endedWithTurnResult)
    {
        if (wasStatus == AgentStatus.Done && endedWithTurnResult)
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(pending.RequestId) ||
            !permissionLineIndices.TryGetValue(pending.RequestId, out var promptLineIdx))
        {
            return false;
        }

        if (promptLineIdx < lastTurnResultLineIndex)
        {
            return false;
        }

        if (TryGetEffectiveBufferedLineTimestamp(lineTimestamps, promptLineIdx) is { } ts &&
            UtcNowProvider() - ts > MaxReplayAutoApproveAge)
        {
            return false;
        }

        return true;
    }

    private bool ResetResolvedPermissionSubagents(IReadOnlyList<PermissionPromptItem> resolvedPerms)
    {
        var updated = false;
        foreach (var perm in resolvedPerms)
        {
            if (TryResetSubagentStatusAfterPermission(perm.ParentToolUseId))
            {
                updated = true;
            }
        }

        return updated;
    }

    private bool TryResetSubagentStatusAfterPermission(string? parentToolUseId)
    {
        if (string.IsNullOrWhiteSpace(parentToolUseId))
        {
            return false;
        }

        var sub = FindSubagent(parentToolUseId);
        if (sub is not null &&
            sub.Status == AgentStatus.NeedsYou &&
            !sub.HasPendingQuestion &&
            !SubagentHasUnresolvedPermission(sub))
        {
            sub.Status = AgentStatus.Working;
            return true;
        }

        return false;
    }

    private bool ShouldSkipReplayedPrompt(
        string? requestId,
        string? toolUseId,
        string? parentToolUseId,
        int lineIdx,
        int lastTurnResultLineIndex,
        HashSet<string> resolvedIds,
        HashSet<string> completedToolUseIds,
        HashSet<string> terminalSubagentIds)
    {
        if (!string.IsNullOrWhiteSpace(requestId) && resolvedIds.Contains(requestId))
        {
            return true;
        }

        if (!string.IsNullOrWhiteSpace(toolUseId) && completedToolUseIds.Contains(toolUseId))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(parentToolUseId))
        {
            return lineIdx < lastTurnResultLineIndex;
        }

        return IsSubagentDismissed(parentToolUseId, parentToolUseId) || terminalSubagentIds.Contains(parentToolUseId);
    }

    private void ResolvePromptByToolUseId(string toolUseId)
    {
        if (string.IsNullOrWhiteSpace(toolUseId))
        {
            return;
        }

        var resolvedPerms = _permissions.ResolveByToolUseId(toolUseId, "resolved");
        var resolvedAny = resolvedPerms.Count > 0;
        var updatedSubagents = ResetResolvedPermissionSubagents(resolvedPerms);

        if (PendingPermission is { IsResolved: false } perm &&
            string.Equals(perm.ToolUseId, toolUseId, StringComparison.Ordinal))
        {
            perm.CancelAutoApprove();
            perm.IsResolved = true;
            perm.ResolutionText = "resolved";
            PendingPermission = null;
            resolvedAny = true;
        }

        SyncPendingPermissionSlot();

        if (PendingQuestion is { IsResolved: false } question &&
            string.Equals(question.ToolUseId, toolUseId, StringComparison.Ordinal))
        {
            question.IsResolved = true;
            question.ResolutionSummary = "submitted";
            PendingQuestion = null;
            ClearSubagentPendingQuestion(question.ParentToolUseId);
            resolvedAny = true;
        }

        foreach (var item in Items)
        {
            if (item is PermissionPromptItem p && !p.IsResolved && string.Equals(p.ToolUseId, toolUseId, StringComparison.Ordinal))
            {
                p.CancelAutoApprove();
                p.IsResolved = true;
                p.ResolutionText = "resolved";
                resolvedAny = true;
                if (TryResetSubagentStatusAfterPermission(p.ParentToolUseId))
                {
                    updatedSubagents = true;
                }
            }
            else if (item is AskUserQuestionPromptItem q && !q.IsResolved && string.Equals(q.ToolUseId, toolUseId, StringComparison.Ordinal))
            {
                q.IsResolved = true;
                q.ResolutionSummary = "submitted";
                ClearSubagentPendingQuestion(q.ParentToolUseId);
                resolvedAny = true;
            }
        }

        if (updatedSubagents)
        {
            NotifySubagentsSummaryChanged();
        }

        if (resolvedAny && !HasAnyUnresolvedPermission() && PendingQuestion is not { IsResolved: false } && Status == AgentStatus.NeedsYou)
        {
            Status = GetStatusAfterPromptResolution();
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

    public void UpdateDetails(string name, string? description, Dictionary<string, string>? environment = null)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? Name : name.Trim();
        var cleanDesc = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Name = cleanName;
        Description = cleanDesc;
        Record.Name = cleanName;
        Record.Description = cleanDesc;
        if (environment is not null)
        {
            Record.Environment = environment.Count == 0 ? null : new Dictionary<string, string>(environment, StringComparer.Ordinal);
        }

        SyncRecord();
    }

    public void SetAllToolGroupsExpanded(bool expanded)
    {
        foreach (var item in Items)
        {
            if (item is ToolActivityGroupItem group)
            {
                group.IsExpanded = expanded;
            }
            else if (item is SkillPromptItem skill)
            {
                skill.IsExpanded = expanded;
            }
            else if (item is CompactSummaryItem compact && compact.HasSummaryContent)
            {
                compact.IsExpanded = expanded;
            }
        }
    }

    public void ApplyStreamEventForTesting(ClaudeEvent ev)
    {
        ProcessClaudeEvent(ev);
    }

    public SlashCommandItem StartSlashCommandForTesting(string commandName, string arguments = "", string? description = null)
    {
        var isCompact = string.Equals(commandName, "/compact", StringComparison.OrdinalIgnoreCase);
        var item = new SlashCommandItem
        {
            CommandName = commandName,
            Arguments = arguments,
            Description = description ?? string.Empty,
            IsRunning = true,
            StatusLabel = isCompact ? "compacting..." : "running...",
            Timestamp = DateTimeOffset.UtcNow
        };
        Items.Add(item);
        _activeSlashCommandItem = item;
        _activeSlashItemIndex = Items.Count - 1;
        ActiveSlashCommand = commandName;
        IsCompacting = isCompact;
        Status = AgentStatus.Working;
        return item;
    }

    private static bool IsParentLevelEvent(ClaudeEvent ev)
    {
        return ev switch
        {
            UserTextEvent u => string.IsNullOrWhiteSpace(u.ParentToolUseId),
            AssistantTextEvent a => string.IsNullOrWhiteSpace(a.ParentToolUseId),
            AssistantAttachmentEvent att => string.IsNullOrWhiteSpace(att.ParentToolUseId),
            ToolUseEvent t => string.IsNullOrWhiteSpace(t.Entry.ParentToolUseId),
            SkillPromptEvent s => string.IsNullOrWhiteSpace(s.ParentToolUseId),
            LocalShellCommandEvent cmd => string.IsNullOrWhiteSpace(cmd.ParentToolUseId),
            LocalShellOutputEvent o => string.IsNullOrWhiteSpace(o.ParentToolUseId),
            CompactBoundaryEvent cb => string.IsNullOrWhiteSpace(cb.ParentToolUseId),
            CompactSummaryEvent cs => string.IsNullOrWhiteSpace(cs.ParentToolUseId),
            SlashCommandOutputEvent so => string.IsNullOrWhiteSpace(so.ParentToolUseId),
            SystemNoticeEvent sn => string.IsNullOrWhiteSpace(sn.ParentToolUseId),
            _ => false
        };
    }

    private void HandleClaudeEvent(ClaudeEvent ev)
    {
        _dispatch(() => ProcessClaudeEvent(ev));
    }

}
