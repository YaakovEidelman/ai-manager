using System.Text;
using System.Text.Json;
using AiManager.Models;
using AiManager.ViewModels;

namespace AiManager.Services;

public static class ChatSearchService
{
    public const int MaxResults = 200;
    public const int MaxMatchesPerConversation = 25;
    private const int MaxPreviewChars = 64 * 1024;
    private const int MaxScanLineLength = 2 * 1024 * 1024;

    public static List<ChatSearchResultItem> SearchOpenAgents(
        IEnumerable<AgentViewModel> agents,
        string query,
        AgentViewModel? restrictToAgent = null)
    {
        var terms = SplitQueryTerms(query);
        if (terms.Length == 0)
        {
            return [];
        }

        var results = new List<(int Priority, DateTimeOffset SortTime, ChatSearchResultItem Item)>();
        var list = restrictToAgent is not null ? [restrictToAgent] : agents.ToList();

        foreach (var agent in list)
        {
            var agentCount = 0;
            var isRestricted = ReferenceEquals(agent, restrictToAgent);
            var priority = isRestricted ? 0 : 1;

            var headerText = BuildCombinedMetadataText(agent.Name, agent.Description, agent.WorkingDirectory);
            if (ContainsAllTerms(headerText, terms))
            {
                agentCount++;
                results.Add((priority, agent.Record.UpdatedAtUtc, CreateResult(
                    id: $"agent-meta:{agent.Id}",
                    chatTitle: agent.HeaderName,
                    subagentName: null,
                    workingDirectory: agent.WorkingDirectory,
                    folderShortName: agent.FolderShortName,
                    sourceLabel: "chat",
                    isAccent: false,
                    isMarkdown: false,
                    fullText: headerText,
                    firstTerm: terms[0],
                    timestamp: agent.Record.UpdatedAtUtc,
                    agent: agent,
                    subagent: null,
                    targetItem: null)));
            }

            if (!string.IsNullOrWhiteSpace(agent.Notes) && ContainsAllTerms(agent.Notes, terms))
            {
                agentCount++;
                results.Add((priority, agent.Record.UpdatedAtUtc, CreateResult(
                    id: $"agent-notes:{agent.Id}",
                    chatTitle: agent.HeaderName,
                    subagentName: null,
                    workingDirectory: agent.WorkingDirectory,
                    folderShortName: agent.FolderShortName,
                    sourceLabel: "notes",
                    isAccent: false,
                    isMarkdown: false,
                    fullText: agent.Notes,
                    firstTerm: terms[0],
                    timestamp: agent.Record.UpdatedAtUtc,
                    agent: agent,
                    subagent: null,
                    targetItem: null)));
            }

            SearchConversationItems(
                agent.Items,
                agent,
                subagent: null,
                terms,
                priority,
                ref agentCount,
                results);

            foreach (var sub in agent.Subagents)
            {
                if (agentCount >= MaxMatchesPerConversation)
                {
                    break;
                }

                var subMeta = BuildCombinedMetadataText(sub.Name, sub.SubagentType, sub.InitialPrompt);
                if (!string.IsNullOrWhiteSpace(subMeta) && ContainsAllTerms(subMeta, terms))
                {
                    agentCount++;
                    results.Add((priority, agent.Record.UpdatedAtUtc, CreateResult(
                        id: $"sub-meta:{agent.Id}:{sub.ToolUseId}",
                        chatTitle: agent.HeaderName,
                        subagentName: sub.HeaderName,
                        workingDirectory: agent.WorkingDirectory,
                        folderShortName: agent.FolderShortName,
                        sourceLabel: "subagent",
                        isAccent: false,
                        isMarkdown: false,
                        fullText: subMeta,
                        firstTerm: terms[0],
                        timestamp: agent.Record.UpdatedAtUtc,
                        agent: agent,
                        subagent: sub,
                        targetItem: sub.Items.FirstOrDefault())));
                }

                SearchConversationItems(
                    sub.Items,
                    agent,
                    sub,
                    terms,
                    priority,
                    ref agentCount,
                    results);
            }
        }

        return results
            .OrderBy(r => r.Priority)
            .ThenByDescending(r => r.SortTime)
            .Take(MaxResults)
            .Select(r => r.Item)
            .ToList();
    }

    public static Task<List<ChatSearchResultItem>> SearchHistorySessionsAsync(
        IReadOnlyList<DiscoveredSession> sessions,
        ISet<string> excludeSessionIds,
        string query,
        int maxResults,
        CancellationToken ct)
    {
        var terms = SplitQueryTerms(query);
        if (terms.Length == 0 || maxResults <= 0)
        {
            return Task.FromResult(new List<ChatSearchResultItem>());
        }

        return Task.Run(() =>
        {
            var results = new List<ChatSearchResultItem>();
            foreach (var session in sessions)
            {
                ct.ThrowIfCancellationRequested();
                if (results.Count >= maxResults)
                {
                    break;
                }

                if (!string.IsNullOrWhiteSpace(session.SessionId) && excludeSessionIds.Contains(session.SessionId))
                {
                    continue;
                }

                var title = ResolveSessionTitle(session);
                var folderShort = ResolveFolderShortName(session.WorkingDirectory, session.ProjectFolderName);
                var metaText = BuildCombinedMetadataText(title, session.UserDescription, session.WorkingDirectory, session.FirstPrompt, session.LastPrompt);

                if (!string.IsNullOrWhiteSpace(metaText) && ContainsAllTerms(metaText, terms))
                {
                    results.Add(new ChatSearchResultItem
                    {
                        Id = $"hist-meta:{session.SessionId}:{session.FilePath}",
                        ChatTitle = title,
                        WorkingDirectory = session.WorkingDirectory,
                        FolderShortName = folderShort,
                        SourceLabel = session.IsArchived ? "archived" : "history",
                        IsAccentBadge = false,
                        IsMarkdownContent = false,
                        Snippet = BuildSnippet(metaText, terms[0]),
                        FullText = TruncatePreview(metaText),
                        Timestamp = session.ModifiedAtUtc,
                        HistorySession = session
                    });
                    continue;
                }

                if (string.IsNullOrWhiteSpace(session.FilePath) || !File.Exists(session.FilePath))
                {
                    continue;
                }

                var matchText = ScanTranscriptForFirstMatch(session.FilePath, terms, ct, out var isMarkdown);
                if (!string.IsNullOrWhiteSpace(matchText))
                {
                    results.Add(new ChatSearchResultItem
                    {
                        Id = $"hist-line:{session.SessionId}:{session.FilePath}",
                        ChatTitle = title,
                        WorkingDirectory = session.WorkingDirectory,
                        FolderShortName = folderShort,
                        SourceLabel = session.IsArchived ? "archived" : "history",
                        IsAccentBadge = false,
                        IsMarkdownContent = isMarkdown,
                        Snippet = BuildSnippet(matchText, terms[0]),
                        FullText = TruncatePreview(matchText),
                        Timestamp = session.ModifiedAtUtc,
                        HistorySession = session
                    });
                }
            }

            return results;
        }, ct);
    }

    public static string BuildSnippet(string text, string firstTerm, int radius = 75)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var flat = CollapseWhitespace(text);
        if (flat.Length <= radius * 2)
        {
            return flat;
        }

        var idx = string.IsNullOrEmpty(firstTerm)
            ? 0
            : flat.IndexOf(firstTerm, StringComparison.OrdinalIgnoreCase);

        if (idx < 0)
        {
            idx = 0;
        }

        var start = Math.Max(0, idx - radius / 2);
        var length = Math.Min(flat.Length - start, radius * 2);
        var slice = flat.Substring(start, length);

        if (start > 0)
        {
            slice = "\u2026" + slice.TrimStart();
        }

        if (start + length < flat.Length)
        {
            slice = slice.TrimEnd() + "\u2026";
        }

        return slice;
    }

    private static void SearchConversationItems(
        IList<ConversationItem> items,
        AgentViewModel agent,
        SubagentViewModel? subagent,
        string[] terms,
        int priority,
        ref int matchCount,
        List<(int Priority, DateTimeOffset SortTime, ChatSearchResultItem Item)> results)
    {
        for (var i = items.Count - 1; i >= 0; i--)
        {
            if (matchCount >= MaxMatchesPerConversation)
            {
                break;
            }

            var item = items[i];
            if (!TryExtractSearchableContent(item, out var text, out var sourceLabel, out var isAccent, out var isMarkdown))
            {
                continue;
            }

            if (!ContainsAllTerms(text, terms))
            {
                continue;
            }

            matchCount++;
            results.Add((priority, item.Timestamp, CreateResult(
                id: $"item:{agent.Id}:{subagent?.ToolUseId ?? "main"}:{i}",
                chatTitle: agent.HeaderName,
                subagentName: subagent?.HeaderName,
                workingDirectory: agent.WorkingDirectory,
                folderShortName: agent.FolderShortName,
                sourceLabel: sourceLabel,
                isAccent: isAccent,
                isMarkdown: isMarkdown,
                fullText: text,
                firstTerm: terms[0],
                timestamp: item.Timestamp,
                agent: agent,
                subagent: subagent,
                targetItem: item)));
        }
    }

    private static bool TryExtractSearchableContent(
        ConversationItem item,
        out string text,
        out string sourceLabel,
        out bool isAccent,
        out bool isMarkdown)
    {
        text = string.Empty;
        sourceLabel = string.Empty;
        isAccent = false;
        isMarkdown = false;

        switch (item)
        {
            case UserMessageItem userMsg when !userMsg.IsSystemNotice:
                text = userMsg.Text;
                sourceLabel = "you";
                isAccent = true;
                return !string.IsNullOrWhiteSpace(text);

            case AssistantMessageItem assistantMsg:
                text = assistantMsg.Markdown;
                sourceLabel = "claude";
                isAccent = true;
                isMarkdown = true;
                return !string.IsNullOrWhiteSpace(text);

            case ToolActivityGroupItem group:
                var sbTool = new StringBuilder();
                foreach (var entry in group.Entries)
                {
                    sbTool.Append(entry.ToolName);
                    if (!string.IsNullOrWhiteSpace(entry.FilePath))
                    {
                        sbTool.Append(' ').Append(entry.FilePath);
                    }
                    else if (!string.IsNullOrWhiteSpace(entry.Target))
                    {
                        sbTool.Append(' ').Append(entry.Target);
                    }

                    if (!string.IsNullOrWhiteSpace(entry.SubagentPrompt))
                    {
                        sbTool.AppendLine().Append(entry.SubagentPrompt);
                    }

                    if (!string.IsNullOrWhiteSpace(entry.ResultPreview))
                    {
                        sbTool.AppendLine().Append(entry.ResultPreview);
                    }

                    sbTool.AppendLine();
                }

                text = sbTool.ToString().Trim();
                sourceLabel = "tool";
                return !string.IsNullOrWhiteSpace(text);

            case LocalShellCommandItem shell:
                text = string.IsNullOrWhiteSpace(shell.Output)
                    ? $"! {shell.Command}"
                    : $"! {shell.Command}\n\n{shell.Output}";
                sourceLabel = "shell";
                return true;

            case SlashCommandItem slash:
                text = string.IsNullOrWhiteSpace(slash.Output)
                    ? slash.CommandLine
                    : $"{slash.CommandLine}\n\n{slash.Output}";
                sourceLabel = "slash";
                return !string.IsNullOrWhiteSpace(text);

            case CompactSummaryItem summary:
                text = summary.SummaryContent;
                sourceLabel = "summary";
                isMarkdown = true;
                return !string.IsNullOrWhiteSpace(text);

            case SkillPromptItem skill:
                text = $"{skill.SkillName}\n\n{skill.Content}";
                sourceLabel = "skill";
                return !string.IsNullOrWhiteSpace(text);

            case AssistantAttachmentItem att when !att.IsThinking:
                text = string.Join('\n', new[] { att.Title, att.Url, att.TextContent }.Where(s => !string.IsNullOrWhiteSpace(s)));
                sourceLabel = "attachment";
                return !string.IsNullOrWhiteSpace(text);

            default:
                return false;
        }
    }

    private static string? ScanTranscriptForFirstMatch(
        string filePath,
        string[] terms,
        CancellationToken ct,
        out bool isMarkdown)
    {
        isMarkdown = false;
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                ct.ThrowIfCancellationRequested();
                if (line.Length > MaxScanLineLength || !ContainsAllTerms(line, terms))
                {
                    continue;
                }

                if (TryExtractReadableTranscriptText(line, out var readable, out var isAssistant) &&
                    ContainsAllTerms(readable, terms))
                {
                    isMarkdown = isAssistant;
                    return readable;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
        }

        return null;
    }

    private static bool TryExtractReadableTranscriptText(string jsonLine, out string text, out bool isAssistant)
    {
        text = string.Empty;
        isAssistant = false;
        try
        {
            using var doc = JsonDocument.Parse(jsonLine);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var type = root.TryGetProperty("type", out var typeEl) && typeEl.ValueKind == JsonValueKind.String
                ? typeEl.GetString()
                : null;

            isAssistant = string.Equals(type, "assistant", StringComparison.OrdinalIgnoreCase);

            if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            if (!msg.TryGetProperty("content", out var content))
            {
                return false;
            }

            if (content.ValueKind == JsonValueKind.String)
            {
                text = content.GetString() ?? string.Empty;
                return !string.IsNullOrWhiteSpace(text);
            }

            if (content.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            var sb = new StringBuilder();
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var blockType = block.TryGetProperty("type", out var bt) && bt.ValueKind == JsonValueKind.String
                    ? bt.GetString()
                    : null;

                if (string.Equals(blockType, "text", StringComparison.Ordinal))
                {
                    if (block.TryGetProperty("text", out var txt) && txt.ValueKind == JsonValueKind.String)
                    {
                        if (sb.Length > 0)
                        {
                            sb.AppendLine();
                        }

                        sb.Append(txt.GetString());
                    }
                }
                else if (string.Equals(blockType, "tool_use", StringComparison.Ordinal))
                {
                    var name = block.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                        ? nEl.GetString()
                        : null;
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        if (sb.Length > 0)
                        {
                            sb.AppendLine();
                        }

                        sb.Append(name);
                        if (block.TryGetProperty("input", out var inputEl))
                        {
                            sb.Append(' ').Append(inputEl.ToString());
                        }
                    }
                }
            }

            text = sb.ToString().Trim();
            return !string.IsNullOrWhiteSpace(text);
        }
        catch
        {
            return false;
        }
    }

    private static ChatSearchResultItem CreateResult(
        string id,
        string chatTitle,
        string? subagentName,
        string? workingDirectory,
        string folderShortName,
        string sourceLabel,
        bool isAccent,
        bool isMarkdown,
        string fullText,
        string firstTerm,
        DateTimeOffset? timestamp,
        AgentViewModel? agent,
        SubagentViewModel? subagent,
        ConversationItem? targetItem) =>
        new()
        {
            Id = id,
            ChatTitle = chatTitle,
            SubagentName = subagentName,
            WorkingDirectory = workingDirectory,
            FolderShortName = folderShortName,
            SourceLabel = sourceLabel,
            IsAccentBadge = isAccent,
            IsMarkdownContent = isMarkdown,
            Snippet = BuildSnippet(fullText, firstTerm),
            FullText = TruncatePreview(fullText),
            Timestamp = timestamp,
            Agent = agent,
            Subagent = subagent,
            TargetItem = targetItem
        };

    private static string[] SplitQueryTerms(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
        {
            return [];
        }

        return query.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    }

    private static bool ContainsAllTerms(string text, string[] terms)
    {
        if (string.IsNullOrEmpty(text) || terms.Length == 0)
        {
            return false;
        }

        for (var i = 0; i < terms.Length; i++)
        {
            if (text.IndexOf(terms[i], StringComparison.OrdinalIgnoreCase) < 0)
            {
                return false;
            }
        }

        return true;
    }

    private static string BuildCombinedMetadataText(params string?[] parts)
    {
        var nonEmpty = new List<string>();
        foreach (var part in parts)
        {
            if (!string.IsNullOrWhiteSpace(part))
            {
                nonEmpty.Add(part.Trim());
            }
        }

        return string.Join(" \u00b7 ", nonEmpty);
    }

    private static string ResolveSessionTitle(DiscoveredSession session)
    {
        if (!string.IsNullOrWhiteSpace(session.UserName))
        {
            return session.UserName.Trim();
        }

        if (!string.IsNullOrWhiteSpace(session.CustomTitle))
        {
            return session.CustomTitle.Trim();
        }

        if (!string.IsNullOrWhiteSpace(session.FirstPrompt))
        {
            var firstLine = CollapseWhitespace(session.FirstPrompt);
            return firstLine.Length > 60 ? firstLine[..60] + "\u2026" : firstLine;
        }

        return session.SessionId.Length > 12 ? session.SessionId[..12] : session.SessionId;
    }

    private static string ResolveFolderShortName(string? workingDirectory, string? projectFolderName)
    {
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            var trimmed = workingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var name = Path.GetFileName(trimmed);
            if (!string.IsNullOrWhiteSpace(name))
            {
                return name;
            }
        }

        return projectFolderName ?? string.Empty;
    }

    private static string CollapseWhitespace(string input)
    {
        var sb = new StringBuilder(Math.Min(input.Length, 512));
        var prevSpace = false;
        for (var i = 0; i < input.Length; i++)
        {
            var c = input[i];
            if (char.IsWhiteSpace(c))
            {
                if (!prevSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                }

                prevSpace = true;
            }
            else
            {
                sb.Append(c);
                prevSpace = false;
            }
        }

        return sb.ToString().Trim();
    }

    private static string TruncatePreview(string text) =>
        text.Length > MaxPreviewChars ? text[..MaxPreviewChars] : text;
}
