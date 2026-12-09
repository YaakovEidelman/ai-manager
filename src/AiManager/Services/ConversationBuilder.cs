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
        }
    }
}
