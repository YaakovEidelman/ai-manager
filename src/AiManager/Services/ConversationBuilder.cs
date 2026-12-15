using System.Collections.ObjectModel;
using AiManager.Models;

namespace AiManager.Services;

public sealed class ConversationBuilder
{
    private readonly bool _acceptSubagentEvents;
    private readonly HashSet<string> _seenUuids = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ToolCallEntry> _toolEntriesById = new(StringComparer.Ordinal);

    public ConversationBuilder(bool acceptSubagentEvents = false)
    {
        _acceptSubagentEvents = acceptSubagentEvents;
    }

    public void Reset()
    {
        _seenUuids.Clear();
        _toolEntriesById.Clear();
    }

    public void Apply(ObservableCollection<ConversationItem> items, ClaudeEvent ev)
    {
        switch (ev)
        {
            case UserTextEvent userEv:
                if (!_seenUuids.Add(userEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && userEv.ParentToolUseId is not null)
                {
                    return;
                }

                var isNotice = userEv.Text.Trim() == "[Request interrupted by user]";
                items.Add(new UserMessageItem
                {
                    Text = userEv.Text,
                    IsSystemNotice = isNotice,
                    ParentToolUseId = userEv.ParentToolUseId,
                    Timestamp = userEv.Timestamp
                });
                break;

            case SkillPromptEvent skillEv:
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

            case AssistantTextEvent textEv:
                if (!_seenUuids.Add(textEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && textEv.ParentToolUseId is not null)
                {
                    return;
                }

                if (items.Count > 0 && items[^1] is AssistantMessageItem lastAssistant)
                {
                    lastAssistant.Markdown = string.IsNullOrWhiteSpace(lastAssistant.Markdown)
                        ? textEv.Text
                        : $"{lastAssistant.Markdown}\n\n{textEv.Text}";
                }
                else
                {
                    items.Add(new AssistantMessageItem
                    {
                        Markdown = textEv.Text,
                        ParentToolUseId = textEv.ParentToolUseId,
                        Timestamp = textEv.Timestamp
                    });
                }
                break;

            case AssistantAttachmentEvent attEv:
                if (!_seenUuids.Add(attEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && attEv.ParentToolUseId is not null)
                {
                    return;
                }

                items.Add(new AssistantAttachmentItem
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
                });
                break;

            case ToolUseEvent toolEv:
                if (!_seenUuids.Add(toolEv.Uuid))
                {
                    return;
                }

                ToolActivityGroupItem group;
                if (items.Count > 0 && items[^1] is ToolActivityGroupItem existingGroup)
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
                items.Add(permEv.Prompt);
                break;

            case AskUserQuestionEvent questionEv:
                items.Add(questionEv.Prompt);
                break;

            case LocalShellCommandEvent bashCmdEv:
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
                if (!_seenUuids.Add(compactEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && compactEv.ParentToolUseId is not null)
                {
                    return;
                }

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
                if (!_seenUuids.Add(summaryEv.Uuid))
                {
                    return;
                }

                if (!_acceptSubagentEvents && summaryEv.ParentToolUseId is not null)
                {
                    return;
                }

                if (items.Count > 0 && items[^1] is CompactSummaryItem existingCompact && !existingCompact.HasSummaryContent)
                {
                    existingCompact.SummaryContent = summaryEv.SummaryContent;
                }
                else
                {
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
        }
    }
}
