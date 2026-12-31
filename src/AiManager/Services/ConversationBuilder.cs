using System.Collections.ObjectModel;
using System.Text;
using AiManager.Models;

namespace AiManager.Services;

public sealed class ConversationBuilder
{
    private readonly bool _acceptSubagentEvents;
    private readonly HashSet<string> _seenUuids = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenRequestIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ToolCallEntry> _toolEntriesById = new(StringComparer.Ordinal);
    private readonly List<string> _unmatchedStreamedTexts = [];
    private AssistantMessageItem? _streamingItem;
    private string _streamingBaseMarkdown = string.Empty;
    private sealed class StreamingBlock
    {
        public StreamingBlock(int blockIndex, StringBuilder buffer)
        {
            BlockIndex = blockIndex;
            Buffer = buffer;
        }

        public int BlockIndex { get; }
        public StringBuilder Buffer { get; }
        public bool IsFinalized { get; set; }
    }

    private readonly List<StreamingBlock> _streamingBlocks = [];
    private ConversationItem? _activeTurnFirstItem;
    private bool _activeTurnHasResponse;
    private DateTimeOffset _activeTurnLastResponseTs;
    private ResponseTimestampItem? _trailingTranscriptTimestamp;
    private ConversationItem? _trailingTranscriptAnchorItem;
    private DateTimeOffset _trailingTranscriptLastResponseTs;

    public ConversationBuilder(bool acceptSubagentEvents = false)
    {
        _acceptSubagentEvents = acceptSubagentEvents;
    }

    public bool EnableLiveReveal { get; set; }

    public bool HasSeenEvent(ClaudeEvent ev)
    {
        return ev switch
        {
            UserTextEvent u => _seenUuids.Contains(u.Uuid),
            AssistantTextEvent a => _seenUuids.Contains(a.Uuid),
            AssistantAttachmentEvent att => _seenUuids.Contains(att.Uuid),
            SkillPromptEvent s => _seenUuids.Contains(s.Uuid),
            LocalShellCommandEvent cmd => _seenUuids.Contains(cmd.Uuid),
            LocalShellOutputEvent o => _seenUuids.Contains(o.Uuid),
            CompactBoundaryEvent cb => _seenUuids.Contains(cb.Uuid),
            CompactSummaryEvent cs => _seenUuids.Contains(cs.Uuid),
            SlashCommandOutputEvent so => _seenUuids.Contains(so.Uuid),
            SystemNoticeEvent sn => _seenUuids.Contains(sn.Uuid),
            ToolUseEvent t => _seenUuids.Contains(t.Uuid) ||
                (!string.IsNullOrWhiteSpace(t.Entry.ToolUseId) && _toolEntriesById.ContainsKey(t.Entry.ToolUseId)),
            _ => false
        };
    }

    public void Reset()
    {
        _seenUuids.Clear();
        _seenRequestIds.Clear();
        _toolEntriesById.Clear();
        _unmatchedStreamedTexts.Clear();
        _activeTurnFirstItem = null;
        _activeTurnHasResponse = false;
        _activeTurnLastResponseTs = default;
        _trailingTranscriptTimestamp = null;
        _trailingTranscriptAnchorItem = null;
        _trailingTranscriptLastResponseTs = default;
        FinalizeStreaming(recordUnmatched: false);
    }

    public void FinalizeStreaming(bool recordUnmatched = true)
    {
        if (recordUnmatched)
        {
            foreach (var block in _streamingBlocks)
            {
                if (block.IsFinalized)
                {
                    continue;
                }

                var trimmed = block.Buffer.ToString().Trim();
                if (trimmed.Length > 0)
                {
                    _unmatchedStreamedTexts.Add(trimmed);
                }
            }
        }

        if (_streamingItem is not null)
        {
            _streamingItem.IsStreaming = false;
            _streamingItem = null;
        }

        _streamingBaseMarkdown = string.Empty;
        _streamingBlocks.Clear();
    }

    public void CompletePendingTurn(
        ObservableCollection<ConversationItem> items,
        DateTimeOffset? overrideTimestamp = null,
        bool markAsTrailing = false)
    {
        FinalizeStreaming();

        if (_trailingTranscriptTimestamp is not null)
        {
            var existingIdx = items.IndexOf(_trailingTranscriptTimestamp);
            if (existingIdx >= 0)
            {
                if (overrideTimestamp is { } ts && ts >= _trailingTranscriptTimestamp.CompletedAt)
                {
                    _trailingTranscriptTimestamp.CompletedAt = ts;
                }

                if (!markAsTrailing)
                {
                    _trailingTranscriptTimestamp = null;
                    _trailingTranscriptAnchorItem = null;
                    _trailingTranscriptLastResponseTs = default;
                }

                return;
            }

            _trailingTranscriptTimestamp = null;
            _trailingTranscriptAnchorItem = null;
            _trailingTranscriptLastResponseTs = default;
        }

        if (!_activeTurnHasResponse || _activeTurnFirstItem is null)
        {
            _activeTurnFirstItem = null;
            _activeTurnHasResponse = false;
            _activeTurnLastResponseTs = default;
            if (!markAsTrailing)
            {
                _trailingTranscriptTimestamp = null;
                _trailingTranscriptAnchorItem = null;
                _trailingTranscriptLastResponseTs = default;
            }

            return;
        }

        var insertIdx = items.IndexOf(_activeTurnFirstItem);
        if (insertIdx < 0)
        {
            _activeTurnFirstItem = null;
            _activeTurnHasResponse = false;
            _activeTurnLastResponseTs = default;
            return;
        }

        var effectiveTs = overrideTimestamp ?? _activeTurnLastResponseTs;
        var divider = new ResponseTimestampItem
        {
            Timestamp = effectiveTs,
            CompletedAt = effectiveTs
        };
        items.Insert(insertIdx, divider);
        if (markAsTrailing)
        {
            _trailingTranscriptTimestamp = divider;
            _trailingTranscriptAnchorItem = _activeTurnFirstItem;
            _trailingTranscriptLastResponseTs = effectiveTs;
        }
        else
        {
            _trailingTranscriptTimestamp = null;
            _trailingTranscriptAnchorItem = null;
            _trailingTranscriptLastResponseTs = default;
        }

        _activeTurnFirstItem = null;
        _activeTurnHasResponse = false;
        _activeTurnLastResponseTs = default;
    }

    private void RemoveTrailingTranscriptTimestampIfPresent(ObservableCollection<ConversationItem> items)
    {
        if (_trailingTranscriptTimestamp is null)
        {
            return;
        }

        var idx = items.IndexOf(_trailingTranscriptTimestamp);
        if (idx >= 0)
        {
            items.RemoveAt(idx);
        }

        if (_trailingTranscriptAnchorItem is not null && items.Contains(_trailingTranscriptAnchorItem))
        {
            _activeTurnFirstItem = _trailingTranscriptAnchorItem;
            _activeTurnHasResponse = true;
            _activeTurnLastResponseTs = _trailingTranscriptLastResponseTs;
        }

        _trailingTranscriptTimestamp = null;
        _trailingTranscriptAnchorItem = null;
        _trailingTranscriptLastResponseTs = default;
    }

    private string ComposeStreamingMarkdown()
    {
        var sb = new StringBuilder();
        if (!string.IsNullOrWhiteSpace(_streamingBaseMarkdown))
        {
            sb.Append(_streamingBaseMarkdown);
        }

        foreach (var block in _streamingBlocks)
        {
            if (block.Buffer.Length == 0)
            {
                continue;
            }

            var blockText = block.Buffer.ToString();
            if (string.IsNullOrWhiteSpace(blockText))
            {
                continue;
            }

            if (sb.Length > 0)
            {
                sb.Append("\n\n");
            }

            sb.Append(blockText);
        }

        return sb.ToString();
    }

    public void Apply(ObservableCollection<ConversationItem> items, ClaudeEvent ev)
    {
        switch (ev)
        {
            case UserTextEvent userEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(userEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && userEv.ParentToolUseId is not null)
                {
                    return;
                }

                var isNotice = userEv.Text.Trim().StartsWith("[Request interrupted by user", StringComparison.Ordinal);
                if (!isNotice)
                {
                    _unmatchedStreamedTexts.Clear();
                    CompletePendingTurn(items);
                }

                items.Add(new UserMessageItem
                {
                    Text = userEv.Text,
                    IsSystemNotice = isNotice,
                    ParentToolUseId = userEv.ParentToolUseId,
                    Timestamp = userEv.Timestamp
                });
                break;

            case SystemNoticeEvent noticeEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(noticeEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && !string.IsNullOrWhiteSpace(noticeEv.ParentToolUseId))
                {
                    return;
                }

                var trimmedNotice = noticeEv.Text.Trim();
                if (string.IsNullOrEmpty(trimmedNotice))
                {
                    return;
                }

                if (items.Count > 0 && items[^1] is UserMessageItem { IsSystemNotice: true } prevNotice)
                {
                    var prevTrimmed = prevNotice.Text.Trim();
                    if (string.Equals(prevTrimmed, trimmedNotice, StringComparison.Ordinal) ||
                        prevTrimmed.Contains(trimmedNotice, StringComparison.Ordinal))
                    {
                        return;
                    }

                    if (trimmedNotice.Contains(prevTrimmed, StringComparison.Ordinal))
                    {
                        items[^1] = new UserMessageItem
                        {
                            Text = trimmedNotice,
                            IsSystemNotice = true,
                            ParentToolUseId = noticeEv.ParentToolUseId ?? prevNotice.ParentToolUseId,
                            Timestamp = prevNotice.Timestamp
                        };
                        return;
                    }
                }

                items.Add(new UserMessageItem
                {
                    Text = trimmedNotice,
                    IsSystemNotice = true,
                    ParentToolUseId = noticeEv.ParentToolUseId,
                    Timestamp = noticeEv.Timestamp
                });
                break;

            case SkillPromptEvent skillEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(skillEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && skillEv.ParentToolUseId is not null)
                {
                    return;
                }

                items.Add(new SkillPromptItem
                {
                    SkillName = skillEv.SkillName,
                    Content = skillEv.Content,
                    ParentToolUseId = skillEv.ParentToolUseId,
                    Timestamp = skillEv.Timestamp
                });
                break;

            case AssistantTextDeltaEvent deltaEv:
                if (!_acceptSubagentEvents && deltaEv.ParentToolUseId is not null)
                {
                    return;
                }

                if (string.IsNullOrEmpty(deltaEv.DeltaText))
                {
                    return;
                }

                if (_streamingItem is not null && (items.Count == 0 || !ReferenceEquals(items[^1], _streamingItem)))
                {
                    FinalizeStreaming();
                }

                var deltaBlockPos = -1;
                for (var i = 0; i < _streamingBlocks.Count; i++)
                {
                    if (_streamingBlocks[i].BlockIndex == deltaEv.ContentBlockIndex)
                    {
                        deltaBlockPos = i;
                        break;
                    }
                }

                if (deltaBlockPos < 0 && string.IsNullOrWhiteSpace(deltaEv.DeltaText))
                {
                    return;
                }

                RemoveTrailingTranscriptTimestampIfPresent(items);

                if (_streamingItem is null)
                {
                    if (_activeTurnFirstItem is not null && items.Count > 0 && items[^1] is AssistantMessageItem lastAssistant)
                    {
                        _streamingItem = lastAssistant;
                        _streamingBaseMarkdown = lastAssistant.Markdown;
                        if (EnableLiveReveal)
                        {
                            _streamingItem.LastUpdatedUtc = DateTimeOffset.UtcNow;
                            _streamingItem.IsLiveReveal = true;
                        }
                    }
                    else
                    {
                        _streamingItem = new AssistantMessageItem
                        {
                            Markdown = string.Empty,
                            ParentToolUseId = deltaEv.ParentToolUseId,
                            Timestamp = deltaEv.Timestamp,
                            IsLiveReveal = EnableLiveReveal,
                            RevealedLength = 0,
                            LastUpdatedUtc = DateTimeOffset.UtcNow
                        };
                        items.Add(_streamingItem);
                        _activeTurnFirstItem ??= _streamingItem;
                        _streamingBaseMarkdown = string.Empty;
                    }

                    _streamingItem.IsStreaming = true;
                }

                _activeTurnHasResponse = true;
                _activeTurnLastResponseTs = deltaEv.Timestamp;

                if (deltaBlockPos < 0)
                {
                    var buffer = new StringBuilder();
                    buffer.Append(deltaEv.DeltaText);
                    _streamingBlocks.Add(new StreamingBlock(deltaEv.ContentBlockIndex, buffer));
                }
                else
                {
                    _streamingBlocks[deltaBlockPos].Buffer.Append(deltaEv.DeltaText);
                }

                _streamingItem.LastUpdatedUtc = DateTimeOffset.UtcNow;
                _streamingItem.Markdown = ComposeStreamingMarkdown();
                if (!EnableLiveReveal)
                {
                    _streamingItem.RevealedLength = _streamingItem.Markdown.Length;
                }
                break;

            case AssistantTextEvent textEv:
                if (!_seenUuids.Add(textEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && textEv.ParentToolUseId is not null)
                {
                    return;
                }

                RemoveTrailingTranscriptTimestampIfPresent(items);

                if (_streamingItem is not null && items.Count > 0 && ReferenceEquals(items[^1], _streamingItem))
                {
                    var matchPos = -1;
                    var trimmedIncoming = textEv.Text.Trim();
                    if (trimmedIncoming.Length > 0)
                    {
                        for (var i = 0; i < _streamingBlocks.Count; i++)
                        {
                            if (_streamingBlocks[i].IsFinalized)
                            {
                                continue;
                            }

                            var blockTrimmed = _streamingBlocks[i].Buffer.ToString().Trim();
                            if (string.Equals(blockTrimmed, trimmedIncoming, StringComparison.Ordinal))
                            {
                                matchPos = i;
                                break;
                            }
                        }

                        if (matchPos < 0)
                        {
                            for (var i = 0; i < _streamingBlocks.Count; i++)
                            {
                                if (_streamingBlocks[i].IsFinalized)
                                {
                                    continue;
                                }

                                var blockTrimmed = _streamingBlocks[i].Buffer.ToString().Trim();
                                if (blockTrimmed.Length > 0 &&
                                    (trimmedIncoming.Contains(blockTrimmed, StringComparison.Ordinal) ||
                                     blockTrimmed.Contains(trimmedIncoming, StringComparison.Ordinal)))
                                {
                                    matchPos = i;
                                    break;
                                }
                            }
                        }
                    }

                    if (matchPos < 0 && textEv.ContentBlockIndex >= 0)
                    {
                        for (var i = 0; i < _streamingBlocks.Count; i++)
                        {
                            if (!_streamingBlocks[i].IsFinalized &&
                                _streamingBlocks[i].BlockIndex == textEv.ContentBlockIndex)
                            {
                                matchPos = i;
                                break;
                            }
                        }
                    }

                    if (matchPos < 0 && textEv.ContentBlockIndex < 0)
                    {
                        for (var i = 0; i < _streamingBlocks.Count; i++)
                        {
                            if (!_streamingBlocks[i].IsFinalized)
                            {
                                matchPos = i;
                                break;
                            }
                        }
                    }

                    if (matchPos >= 0)
                    {
                        _activeTurnFirstItem ??= _streamingItem;
                        _activeTurnHasResponse = true;
                        _activeTurnLastResponseTs = textEv.Timestamp;
                        var matched = _streamingBlocks[matchPos];
                        matched.Buffer.Clear();
                        matched.Buffer.Append(textEv.Text);
                        matched.IsFinalized = true;
                        _streamingItem.LastUpdatedUtc = DateTimeOffset.UtcNow;
                        _streamingItem.Markdown = ComposeStreamingMarkdown();
                        if (!EnableLiveReveal)
                        {
                            _streamingItem.RevealedLength = _streamingItem.Markdown.Length;
                        }

                        var hasPendingBlock = false;
                        for (var i = 0; i < _streamingBlocks.Count; i++)
                        {
                            if (!_streamingBlocks[i].IsFinalized)
                            {
                                hasPendingBlock = true;
                                break;
                            }
                        }

                        if (!hasPendingBlock)
                        {
                            FinalizeStreaming(recordUnmatched: false);
                        }

                        break;
                    }

                    FinalizeStreaming(recordUnmatched: true);
                }

                var trimmedText = textEv.Text.Trim();
                if (trimmedText.Length > 0 && _unmatchedStreamedTexts.Count > 0)
                {
                    var unmatchedIdx = _unmatchedStreamedTexts.FindIndex(s => string.Equals(s, trimmedText, StringComparison.Ordinal));
                    if (unmatchedIdx >= 0)
                    {
                        _unmatchedStreamedTexts.RemoveAt(unmatchedIdx);
                        break;
                    }
                }

                if (_activeTurnFirstItem is not null && items.Count > 0 && items[^1] is AssistantMessageItem lastExistingAssistant)
                {
                    _activeTurnHasResponse = true;
                    _activeTurnLastResponseTs = textEv.Timestamp;
                    if (EnableLiveReveal)
                    {
                        lastExistingAssistant.LastUpdatedUtc = DateTimeOffset.UtcNow;
                        lastExistingAssistant.IsLiveReveal = true;
                    }

                    lastExistingAssistant.Markdown = string.IsNullOrWhiteSpace(lastExistingAssistant.Markdown)
                        ? textEv.Text
                        : $"{lastExistingAssistant.Markdown}\n\n{textEv.Text}";
                    if (!EnableLiveReveal)
                    {
                        lastExistingAssistant.RevealedLength = lastExistingAssistant.Markdown.Length;
                    }
                }
                else
                {
                    var newAssistant = new AssistantMessageItem
                    {
                        Markdown = textEv.Text,
                        ParentToolUseId = textEv.ParentToolUseId,
                        Timestamp = textEv.Timestamp,
                        IsLiveReveal = EnableLiveReveal,
                        RevealedLength = EnableLiveReveal ? 0 : textEv.Text.Length,
                        LastUpdatedUtc = DateTimeOffset.UtcNow
                    };
                    items.Add(newAssistant);
                    _activeTurnFirstItem ??= newAssistant;
                    _activeTurnHasResponse = true;
                    _activeTurnLastResponseTs = textEv.Timestamp;
                }
                break;

            case AssistantAttachmentEvent attEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(attEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && attEv.ParentToolUseId is not null)
                {
                    return;
                }

                RemoveTrailingTranscriptTimestampIfPresent(items);
                var attItem = new AssistantAttachmentItem
                {
                    Kind = attEv.Kind,
                    Title = attEv.Title,
                    MediaType = attEv.MediaType,
                    Base64Data = attEv.Base64Data,
                    Url = attEv.Url,
                    TextContent = attEv.TextContent,
                    IsExpanded = string.Equals(attEv.Kind, "image", StringComparison.OrdinalIgnoreCase),
                    ParentToolUseId = attEv.ParentToolUseId,
                    Timestamp = attEv.Timestamp
                };
                items.Add(attItem);
                _activeTurnFirstItem ??= attItem;
                _activeTurnHasResponse = true;
                _activeTurnLastResponseTs = attEv.Timestamp;
                break;

            case ToolUseEvent toolEv:
                FinalizeStreaming();
                if (!_acceptSubagentEvents && !string.IsNullOrWhiteSpace(toolEv.Entry.ParentToolUseId))
                {
                    return;
                }

                if (!_seenUuids.Add(toolEv.Uuid))
                {
                    return;
                }

                if (_toolEntriesById.ContainsKey(toolEv.Entry.ToolUseId))
                {
                    return;
                }

                RemoveTrailingTranscriptTimestampIfPresent(items);
                ToolActivityGroupItem group;
                if (_activeTurnFirstItem is not null && items.Count > 0 && items[^1] is ToolActivityGroupItem existingGroup)
                {
                    group = existingGroup;
                }
                else
                {
                    group = new ToolActivityGroupItem
                    {
                        ParentToolUseId = toolEv.Entry.ParentToolUseId,
                        Timestamp = toolEv.Timestamp
                    };
                    items.Add(group);
                    _activeTurnFirstItem ??= group;
                }

                _toolEntriesById[toolEv.Entry.ToolUseId] = toolEv.Entry;
                group.AddOrUpdateEntry(toolEv.Entry);
                break;

            case ToolResultEvent resultEv:
                if (_toolEntriesById.TryGetValue(resultEv.ToolUseId, out var entry))
                {
                    entry.IsCompleted = true;
                    entry.IsError = resultEv.IsError;
                    entry.ResultPreview = resultEv.Preview;
                }
                break;

            case PermissionControlRequestEvent permEv:
                if (!string.IsNullOrWhiteSpace(permEv.Prompt.RequestId) && !_seenRequestIds.Add(permEv.Prompt.RequestId))
                {
                    return;
                }

                FinalizeStreaming();
                items.Add(permEv.Prompt);
                break;

            case AskUserQuestionEvent questionEv:
                if (!string.IsNullOrWhiteSpace(questionEv.Prompt.RequestId) && !_seenRequestIds.Add(questionEv.Prompt.RequestId))
                {
                    return;
                }

                FinalizeStreaming();
                items.Add(questionEv.Prompt);
                break;

            case LocalShellCommandEvent bashCmdEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(bashCmdEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && bashCmdEv.ParentToolUseId is not null)
                {
                    return;
                }

                items.Add(new LocalShellCommandItem
                {
                    Command = bashCmdEv.Command,
                    IsRunning = false,
                    ExitCode = 0,
                    IsExpanded = true,
                    ParentToolUseId = bashCmdEv.ParentToolUseId,
                    Timestamp = bashCmdEv.Timestamp
                });
                break;

            case LocalShellOutputEvent bashOutEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(bashOutEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && bashOutEv.ParentToolUseId is not null)
                {
                    return;
                }

                if (items.Count > 0 && items[^1] is LocalShellCommandItem lastShell)
                {
                    lastShell.Output = string.IsNullOrWhiteSpace(lastShell.Output)
                        ? bashOutEv.Output
                        : $"{lastShell.Output}\n{bashOutEv.Output}";
                    if (bashOutEv.IsError)
                    {
                        lastShell.ExitCode = 1;
                    }
                }
                else
                {
                    items.Add(new LocalShellCommandItem
                    {
                        Command = "shell",
                        Output = bashOutEv.Output,
                        IsRunning = false,
                        ExitCode = bashOutEv.IsError ? 1 : 0,
                        IsExpanded = true,
                        ParentToolUseId = bashOutEv.ParentToolUseId,
                        Timestamp = bashOutEv.Timestamp
                    });
                }
                break;

            case CompactBoundaryEvent compactEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(compactEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && compactEv.ParentToolUseId is not null)
                {
                    return;
                }

                CompletePendingTurn(items);
                items.Add(new CompactSummaryItem
                {
                    Trigger = compactEv.Trigger,
                    PreTokens = compactEv.PreTokens,
                    DurationMs = compactEv.DurationMs,
                    IsExpanded = false,
                    ParentToolUseId = compactEv.ParentToolUseId,
                    Timestamp = compactEv.Timestamp
                });
                break;

            case CompactSummaryEvent summaryEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(summaryEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && summaryEv.ParentToolUseId is not null)
                {
                    return;
                }

                var trimmedSummary = summaryEv.SummaryContent.Trim();
                if (items.OfType<CompactSummaryItem>().Any(c =>
                        c.HasSummaryContent &&
                        string.Equals(c.SummaryContent!.Trim(), trimmedSummary, StringComparison.Ordinal)))
                {
                    return;
                }

                if (items.Count > 0 && items[^1] is CompactSummaryItem existingCompact && !existingCompact.HasSummaryContent)
                {
                    existingCompact.SummaryContent = summaryEv.SummaryContent;
                }
                else
                {
                    CompletePendingTurn(items);
                    items.Add(new CompactSummaryItem
                    {
                        Trigger = "compact",
                        SummaryContent = summaryEv.SummaryContent,
                        IsExpanded = false,
                        ParentToolUseId = summaryEv.ParentToolUseId,
                        Timestamp = summaryEv.Timestamp
                    });
                }
                break;

            case SlashCommandOutputEvent slashOutEv:
                FinalizeStreaming();
                if (!_seenUuids.Add(slashOutEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && slashOutEv.ParentToolUseId is not null)
                {
                    return;
                }

                if (items.Count > 0 && items[^1] is SlashCommandItem existingSlash)
                {
                    existingSlash.Output = string.IsNullOrWhiteSpace(existingSlash.Output)
                        ? slashOutEv.Output
                        : $"{existingSlash.Output}\n{slashOutEv.Output}";
                    if (slashOutEv.IsError)
                    {
                        existingSlash.IsError = true;
                    }
                }
                else if (items.Count > 0 &&
                         items[^1] is CompactSummaryItem &&
                         string.Equals(slashOutEv.Output.Trim(), "Compacted", StringComparison.OrdinalIgnoreCase))
                {
                    return;
                }
                else if (!string.IsNullOrWhiteSpace(slashOutEv.Output))
                {
                    items.Add(new SlashCommandItem
                    {
                        CommandName = "/command",
                        Output = slashOutEv.Output,
                        IsRunning = false,
                        IsError = slashOutEv.IsError,
                        StatusLabel = slashOutEv.IsError ? "failed" : "done",
                        IsExpanded = true,
                        ParentToolUseId = slashOutEv.ParentToolUseId,
                        Timestamp = slashOutEv.Timestamp
                    });
                }
                break;

            case TurnResultEvent resEv:
                _unmatchedStreamedTexts.Clear();
                CompletePendingTurn(items, overrideTimestamp: resEv.Timestamp, markAsTrailing: false);
                break;
        }
    }
}
