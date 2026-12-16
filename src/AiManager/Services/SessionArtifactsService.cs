using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiManager.Models;
using AiManager.ViewModels;

namespace AiManager.Services;

public static partial class SessionArtifactsService
{
    private const int MaxFilePreviewBytes = 512 * 1024;
    private const int BinaryCheckByteCount = 4096;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly HashSet<string> MarkdownExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".md", ".mdx", ".markdown"
    };

    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".ico"
    };

    private static readonly HashSet<string> HtmlExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".html", ".htm", ".svg"
    };

    private static readonly HashSet<string> DataExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".json", ".yaml", ".yml", ".toml", ".xml", ".csv", ".tsv"
    };

    private static readonly HashSet<string> CodeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cs", ".axaml", ".xaml", ".ts", ".tsx", ".js", ".jsx", ".mjs", ".cjs",
        ".py", ".go", ".rs", ".java", ".kt", ".rb", ".php", ".c", ".cc", ".cpp",
        ".h", ".hpp", ".css", ".scss", ".less", ".sql", ".sh", ".bash", ".zsh",
        ".ps1", ".psm1", ".bat", ".cmd", ".csproj", ".sln", ".props", ".targets",
        ".fs", ".swift", ".dart", ".lua", ".r", ".vue", ".svelte"
    };

    [GeneratedRegex(@"file://[^\s)\]>""'`]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex FileUriRegex();

    [GeneratedRegex(@"!\[[^\]]*\]\(([^)\r\n]+)\)", RegexOptions.CultureInvariant)]
    private static partial Regex MarkdownImageRegex();

    public static List<SessionArtifactItem> CollectArtifacts(
        AgentViewModel agent,
        string? claudeRootOverride = null,
        string? claudeProjectsDirOverride = null)
    {
        ArgumentNullException.ThrowIfNull(agent);

        var subagentStreams = agent.Subagents
            .Select(sub => (SubagentName: sub.HeaderName, Items: (IEnumerable<ConversationItem>)sub.Items))
            .ToList();

        return CollectArtifacts(
            agent.WorkingDirectory,
            agent.SessionId,
            agent.Items,
            subagentStreams,
            claudeRootOverride,
            claudeProjectsDirOverride);
    }

    public static List<SessionArtifactItem> CollectArtifacts(
        string? workingDirectory,
        string? sessionId,
        IEnumerable<ConversationItem> mainItems,
        IEnumerable<(string SubagentName, IEnumerable<ConversationItem> Items)>? subagentStreams = null,
        string? claudeRootOverride = null,
        string? claudeProjectsDirOverride = null)
    {
        var claudeRoot = !string.IsNullOrWhiteSpace(claudeRootOverride)
            ? Path.GetFullPath(claudeRootOverride)
            : PlatformPaths.GetClaudeRootDirectory();
        var plansDir = Path.Combine(claudeRoot, "plans");
        var projectsDir = !string.IsNullOrWhiteSpace(claudeProjectsDirOverride)
            ? Path.GetFullPath(claudeProjectsDirOverride)
            : PlatformPaths.GetClaudeProjectsDirectory();

        var normalizedWorkDir = TryNormalizeDirectory(workingDirectory);
        var seenFilePaths = new HashSet<string>(PathComparer);
        var trackedFiles = new Dictionary<string, TrackedFileRecord>(PathComparer);
        var items = new List<(int BucketOrder, int Sequence, SessionArtifactItem Artifact)>();
        var sequence = 0;

        var inlinePlans = CollectTranscriptPlans(
            normalizedWorkDir,
            sessionId,
            plansDir,
            projectsDir,
            seenFilePaths,
            items,
            ref sequence);

        var streams = new List<(string? SubagentName, IEnumerable<ConversationItem> Items)>
        {
            (null, mainItems)
        };
        if (subagentStreams is not null)
        {
            foreach (var sub in subagentStreams)
            {
                streams.Add((sub.SubagentName, sub.Items));
            }
        }

        foreach (var (subagentName, streamItems) in streams)
        {
            foreach (var convItem in streamItems)
            {
                if (convItem is ToolActivityGroupItem group)
                {
                    foreach (var entry in group.Entries)
                    {
                        if (entry.Category != ToolCategory.Edit || string.IsNullOrWhiteSpace(entry.FilePath))
                        {
                            continue;
                        }

                        var resolved = ResolvePath(entry.FilePath, normalizedWorkDir);
                        if (string.IsNullOrWhiteSpace(resolved))
                        {
                            continue;
                        }

                        var isWrite = string.Equals(entry.ToolName, "Write", StringComparison.OrdinalIgnoreCase);
                        sequence++;
                        if (!trackedFiles.TryGetValue(resolved, out var rec))
                        {
                            rec = new TrackedFileRecord
                            {
                                FullPath = resolved,
                                WasCreated = isWrite,
                                SubagentName = subagentName,
                                WrittenContent = entry.WrittenContent,
                                Sequence = sequence
                            };
                            trackedFiles[resolved] = rec;
                        }
                        else
                        {
                            if (isWrite)
                            {
                                rec.WasCreated = true;
                            }

                            if (!string.IsNullOrEmpty(entry.WrittenContent))
                            {
                                rec.WrittenContent = entry.WrittenContent;
                            }

                            if (subagentName is not null)
                            {
                                rec.SubagentName = subagentName;
                            }

                            rec.Sequence = sequence;
                        }
                    }
                }
            }
        }

        foreach (var rec in trackedFiles.Values)
        {
            if (seenFilePaths.Contains(rec.FullPath))
            {
                continue;
            }

            seenFilePaths.Add(rec.FullPath);
            var artifact = BuildFileArtifact(rec, normalizedWorkDir, plansDir);
            items.Add((GetBucketOrder(artifact.Kind), rec.Sequence, artifact));
        }

        foreach (var (subagentName, streamItems) in streams)
        {
            foreach (var convItem in streamItems)
            {
                if (convItem is AssistantAttachmentItem att && !att.IsThinking)
                {
                    sequence++;
                    var artifact = BuildAttachmentArtifact(att, subagentName, sequence);
                    items.Add((GetBucketOrder(artifact.Kind), sequence, artifact));
                }
            }
        }

        foreach (var (_, streamItems) in streams)
        {
            foreach (var convItem in streamItems)
            {
                if (convItem is AssistantMessageItem msg && !string.IsNullOrWhiteSpace(msg.Markdown))
                {
                    CollectLinkedFilesFromMarkdown(
                        msg.Markdown,
                        normalizedWorkDir,
                        plansDir,
                        seenFilePaths,
                        items,
                        ref sequence);
                }
            }
        }

        foreach (var planContent in inlinePlans)
        {
            if (items.Any(x => x.Artifact.Kind == ArtifactKind.Plan && x.Artifact.ExistsOnDisk))
            {
                break;
            }

            sequence++;
            var lineCount = CountLines(planContent);
            var title = ExtractPlanTitle(planContent) ?? "session plan";
            var artifact = new SessionArtifactItem
            {
                Id = $"inline-plan:{sequence}",
                Title = title,
                Kind = ArtifactKind.Plan,
                CategoryLabel = "plan",
                SourceLabel = "claude plan",
                FilePath = null,
                DisplayPath = "session transcript",
                Content = planContent,
                ExistsOnDisk = false,
                LineCount = lineCount,
                IsAccentBadge = true
            };
            items.Add((0, sequence, artifact));
        }

        return items
            .OrderBy(x => x.BucketOrder)
            .ThenByDescending(x => x.Sequence)
            .Select(x => x.Artifact)
            .ToList();
    }

    private static List<string> CollectTranscriptPlans(
        string? normalizedWorkDir,
        string? sessionId,
        string plansDir,
        string projectsDir,
        HashSet<string> seenFilePaths,
        List<(int BucketOrder, int Sequence, SessionArtifactItem Artifact)> items,
        ref int sequence)
    {
        var inlinePlans = new List<string>();
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return inlinePlans;
        }

        var transcriptPath = PlatformPaths.FindTranscriptPath(normalizedWorkDir ?? string.Empty, sessionId, projectsDir);
        if (string.IsNullOrWhiteSpace(transcriptPath) || !File.Exists(transcriptPath))
        {
            return inlinePlans;
        }

        var foundSlugs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenInlinePlans = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            using var fs = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Encoding.UTF8);
            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                if (!line.Contains("\"slug\"", StringComparison.Ordinal) &&
                    !line.Contains("\"planContent\"", StringComparison.Ordinal) &&
                    !line.Contains("ExitPlanMode", StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    var root = doc.RootElement;
                    if (root.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    if (root.TryGetProperty("slug", out var slugEl) && slugEl.ValueKind == JsonValueKind.String)
                    {
                        var slug = slugEl.GetString()?.Trim();
                        if (!string.IsNullOrWhiteSpace(slug))
                        {
                            foundSlugs.Add(slug);
                        }
                    }

                    if (root.TryGetProperty("planContent", out var planEl) && planEl.ValueKind == JsonValueKind.String)
                    {
                        var plan = planEl.GetString();
                        if (!string.IsNullOrWhiteSpace(plan) && seenInlinePlans.Add(plan))
                        {
                            inlinePlans.Add(plan);
                        }
                    }

                    ExtractExitPlanModeFromElement(root, seenInlinePlans, inlinePlans);
                }
                catch
                {
                }
            }
        }
        catch
        {
        }

        foreach (var slug in foundSlugs)
        {
            var safeSlug = Path.GetFileName(slug);
            if (string.IsNullOrWhiteSpace(safeSlug))
            {
                continue;
            }

            var planPath = Path.Combine(plansDir, $"{safeSlug}.md");
            if (!File.Exists(planPath))
            {
                continue;
            }

            var fullPlanPath = Path.GetFullPath(planPath);
            if (!seenFilePaths.Add(fullPlanPath))
            {
                continue;
            }

            sequence++;
            var artifact = BuildDiskFileArtifact(
                fullPlanPath,
                ArtifactKind.Plan,
                "claude plan",
                normalizedWorkDir,
                plansDir,
                fallbackContent: null);
            items.Add((0, sequence, artifact));
        }

        return inlinePlans;
    }

    private static void ExtractExitPlanModeFromElement(
        JsonElement root,
        HashSet<string> seenInlinePlans,
        List<string> inlinePlans)
    {
        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            if (!block.TryGetProperty("type", out var typeEl) ||
                typeEl.ValueKind != JsonValueKind.String ||
                !string.Equals(typeEl.GetString(), "tool_use", StringComparison.Ordinal))
            {
                continue;
            }

            if (!block.TryGetProperty("name", out var nameEl) ||
                nameEl.ValueKind != JsonValueKind.String ||
                !string.Equals(nameEl.GetString(), "ExitPlanMode", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (block.TryGetProperty("input", out var inputEl) &&
                inputEl.ValueKind == JsonValueKind.Object &&
                inputEl.TryGetProperty("plan", out var planEl) &&
                planEl.ValueKind == JsonValueKind.String)
            {
                var plan = planEl.GetString();
                if (!string.IsNullOrWhiteSpace(plan) && seenInlinePlans.Add(plan))
                {
                    inlinePlans.Add(plan);
                }
            }
        }
    }

    private static SessionArtifactItem BuildFileArtifact(
        TrackedFileRecord rec,
        string? normalizedWorkDir,
        string plansDir)
    {
        var kind = ClassifyFileKind(rec.FullPath, plansDir);
        var actionLabel = rec.WasCreated ? "created" : "edited";
        var sourceLabel = kind == ArtifactKind.Plan
            ? "claude plan"
            : !string.IsNullOrWhiteSpace(rec.SubagentName)
                ? $"{rec.SubagentName} · {actionLabel}"
                : actionLabel;

        return BuildDiskFileArtifact(
            rec.FullPath,
            kind,
            sourceLabel,
            normalizedWorkDir,
            plansDir,
            rec.WrittenContent);
    }

    private static SessionArtifactItem BuildDiskFileArtifact(
        string fullPath,
        ArtifactKind kind,
        string sourceLabel,
        string? normalizedWorkDir,
        string plansDir,
        string? fallbackContent)
    {
        var title = Path.GetFileName(fullPath);
        if (string.IsNullOrWhiteSpace(title))
        {
            title = fullPath;
        }

        var displayPath = FormatDisplayPath(fullPath, normalizedWorkDir, plansDir);
        var categoryLabel = GetCategoryLabel(kind);
        var isAccent = kind is ArtifactKind.Plan or ArtifactKind.Markdown or ArtifactKind.Image;

        if (File.Exists(fullPath))
        {
            try
            {
                var info = new FileInfo(fullPath);
                var sizeBytes = info.Length;
                var updatedUtc = new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero);

                if (kind == ArtifactKind.Image)
                {
                    return new SessionArtifactItem
                    {
                        Id = $"file:{fullPath}",
                        Title = title,
                        Kind = kind,
                        CategoryLabel = categoryLabel,
                        SourceLabel = sourceLabel,
                        FilePath = fullPath,
                        DisplayPath = displayPath,
                        MediaType = InferImageMediaType(fullPath),
                        ExistsOnDisk = true,
                        FileSizeBytes = sizeBytes,
                        IsAccentBadge = isAccent,
                        LastUpdatedUtc = updatedUtc
                    };
                }

                var (content, isTruncated, isBinary) = ReadFilePreview(fullPath, sizeBytes);
                if (kind == ArtifactKind.Plan && !isBinary)
                {
                    var planHeading = ExtractPlanTitle(content);
                    if (!string.IsNullOrWhiteSpace(planHeading))
                    {
                        title = planHeading;
                    }
                }

                return new SessionArtifactItem
                {
                    Id = $"file:{fullPath}",
                    Title = title,
                    Kind = kind,
                    CategoryLabel = categoryLabel,
                    SourceLabel = sourceLabel,
                    FilePath = fullPath,
                    DisplayPath = displayPath,
                    Content = content,
                    IsTruncated = isTruncated,
                    IsBinary = isBinary,
                    ExistsOnDisk = true,
                    FileSizeBytes = sizeBytes,
                    LineCount = isBinary ? 0 : CountLines(content),
                    IsAccentBadge = isAccent,
                    LastUpdatedUtc = updatedUtc
                };
            }
            catch
            {
            }
        }

        var hasFallback = !string.IsNullOrWhiteSpace(fallbackContent);
        var snapshotSource = hasFallback ? $"{sourceLabel} · snapshot" : sourceLabel;
        return new SessionArtifactItem
        {
            Id = $"file:{fullPath}",
            Title = title,
            Kind = kind,
            CategoryLabel = categoryLabel,
            SourceLabel = snapshotSource,
            FilePath = fullPath,
            DisplayPath = displayPath,
            Content = fallbackContent ?? string.Empty,
            ExistsOnDisk = false,
            FileSizeBytes = hasFallback ? Encoding.UTF8.GetByteCount(fallbackContent!) : null,
            LineCount = hasFallback ? CountLines(fallbackContent!) : 0,
            IsAccentBadge = isAccent
        };
    }

    private static SessionArtifactItem BuildAttachmentArtifact(
        AssistantAttachmentItem att,
        string? subagentName,
        int sequence)
    {
        var kind = att.IsImage
            ? ArtifactKind.Image
            : att.IsMarkdownBody
                ? ArtifactKind.Markdown
                : ArtifactKind.Attachment;

        var sourceLabel = string.IsNullOrWhiteSpace(subagentName)
            ? "attachment"
            : $"{subagentName} · attachment";

        var displayPath = !string.IsNullOrWhiteSpace(att.Url)
            ? att.Url
            : "conversation attachment";

        var content = att.TextContent ?? string.Empty;
        long? approxBytes = null;
        if (!string.IsNullOrEmpty(att.Base64Data))
        {
            approxBytes = (att.Base64Data.Length * 3L) / 4L;
        }
        else if (!string.IsNullOrEmpty(content))
        {
            approxBytes = Encoding.UTF8.GetByteCount(content);
        }

        return new SessionArtifactItem
        {
            Id = $"att:{sequence}:{att.Title}",
            Title = string.IsNullOrWhiteSpace(att.Title) ? "attachment" : att.Title,
            Kind = kind,
            CategoryLabel = GetCategoryLabel(kind),
            SourceLabel = sourceLabel,
            FilePath = null,
            DisplayPath = displayPath,
            MediaType = att.MediaType,
            Base64Data = att.Base64Data,
            Url = att.Url,
            Content = content,
            ExistsOnDisk = false,
            FileSizeBytes = approxBytes,
            LineCount = string.IsNullOrEmpty(content) ? 0 : CountLines(content),
            IsAccentBadge = kind is ArtifactKind.Image or ArtifactKind.Markdown
        };
    }

    private static void CollectLinkedFilesFromMarkdown(
        string markdown,
        string? normalizedWorkDir,
        string plansDir,
        HashSet<string> seenFilePaths,
        List<(int BucketOrder, int Sequence, SessionArtifactItem Artifact)> items,
        ref int sequence)
    {
        foreach (Match match in FileUriRegex().Matches(markdown))
        {
            var rawUri = match.Value.TrimEnd('.', ',', ';', ':', ')', ']', '"', '\'');
            if (!TryExtractFileUriPath(rawUri, out var localPath))
            {
                continue;
            }

            TryAddLinkedFile(localPath, normalizedWorkDir, plansDir, seenFilePaths, items, ref sequence);
        }

        foreach (Match match in MarkdownImageRegex().Matches(markdown))
        {
            var target = match.Groups[1].Value.Trim().Trim('<', '>');
            if (string.IsNullOrWhiteSpace(target) ||
                target.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                target.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string? localPath;
            if (target.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            {
                if (!TryExtractFileUriPath(target, out localPath))
                {
                    continue;
                }
            }
            else
            {
                localPath = ResolvePath(target, normalizedWorkDir);
            }

            if (!string.IsNullOrWhiteSpace(localPath))
            {
                TryAddLinkedFile(localPath, normalizedWorkDir, plansDir, seenFilePaths, items, ref sequence);
            }
        }
    }

    private static void TryAddLinkedFile(
        string localPath,
        string? normalizedWorkDir,
        string plansDir,
        HashSet<string> seenFilePaths,
        List<(int BucketOrder, int Sequence, SessionArtifactItem Artifact)> items,
        ref int sequence)
    {
        try
        {
            var fullPath = Path.GetFullPath(localPath);
            if (!File.Exists(fullPath) || !seenFilePaths.Add(fullPath))
            {
                return;
            }

            sequence++;
            var kind = ClassifyFileKind(fullPath, plansDir);
            var sourceLabel = kind == ArtifactKind.Plan ? "claude plan" : "linked in chat";
            var artifact = BuildDiskFileArtifact(fullPath, kind, sourceLabel, normalizedWorkDir, plansDir, null);
            items.Add((GetBucketOrder(artifact.Kind), sequence, artifact));
        }
        catch
        {
        }
    }

    private static bool TryExtractFileUriPath(string rawUri, out string localPath)
    {
        localPath = string.Empty;
        var hashIdx = rawUri.IndexOf('#');
        var cleanUri = hashIdx >= 0 ? rawUri[..hashIdx] : rawUri;
        if (!Uri.TryCreate(cleanUri, UriKind.Absolute, out var uri) || !uri.IsFile)
        {
            return false;
        }

        localPath = uri.LocalPath;
        return !string.IsNullOrWhiteSpace(localPath);
    }

    private static (string Content, bool IsTruncated, bool IsBinary) ReadFilePreview(string fullPath, long fileLength)
    {
        using var fs = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var toRead = (int)Math.Min(fileLength, MaxFilePreviewBytes);
        var buffer = new byte[toRead];
        var totalRead = 0;
        while (totalRead < toRead)
        {
            var n = fs.Read(buffer, totalRead, toRead - totalRead);
            if (n == 0)
            {
                break;
            }

            totalRead += n;
        }

        var checkLen = Math.Min(totalRead, BinaryCheckByteCount);
        for (var i = 0; i < checkLen; i++)
        {
            if (buffer[i] == 0)
            {
                return (string.Empty, false, true);
            }
        }

        var text = Encoding.UTF8.GetString(buffer, 0, totalRead);
        var isTruncated = fileLength > MaxFilePreviewBytes;
        return (text, isTruncated, false);
    }

    private static ArtifactKind ClassifyFileKind(string fullPath, string plansDir)
    {
        if (IsInsideDirectory(fullPath, plansDir))
        {
            return ArtifactKind.Plan;
        }

        var ext = Path.GetExtension(fullPath);
        if (MarkdownExtensions.Contains(ext))
        {
            return ArtifactKind.Markdown;
        }

        if (ImageExtensions.Contains(ext))
        {
            return ArtifactKind.Image;
        }

        if (HtmlExtensions.Contains(ext))
        {
            return ArtifactKind.Html;
        }

        if (DataExtensions.Contains(ext))
        {
            return ArtifactKind.Data;
        }

        if (CodeExtensions.Contains(ext))
        {
            return ArtifactKind.Code;
        }

        return ArtifactKind.File;
    }

    private static string GetCategoryLabel(ArtifactKind kind) => kind switch
    {
        ArtifactKind.Plan => "plan",
        ArtifactKind.Markdown => "markdown",
        ArtifactKind.Image => "image",
        ArtifactKind.Html => "html",
        ArtifactKind.Code => "code",
        ArtifactKind.Data => "data",
        ArtifactKind.Attachment => "attachment",
        _ => "file"
    };

    private static int GetBucketOrder(ArtifactKind kind) => kind switch
    {
        ArtifactKind.Plan => 0,
        ArtifactKind.Markdown or ArtifactKind.Image or ArtifactKind.Attachment => 1,
        _ => 2
    };

    private static string FormatDisplayPath(string fullPath, string? normalizedWorkDir, string plansDir)
    {
        if (!string.IsNullOrWhiteSpace(normalizedWorkDir) && IsInsideDirectory(fullPath, normalizedWorkDir))
        {
            var rel = Path.GetRelativePath(normalizedWorkDir, fullPath).Replace('\\', '/');
            if (!string.IsNullOrWhiteSpace(rel) && !rel.StartsWith("..", StringComparison.Ordinal))
            {
                return rel;
            }
        }

        if (IsInsideDirectory(fullPath, plansDir))
        {
            var rel = Path.GetRelativePath(plansDir, fullPath).Replace('\\', '/');
            return $"~/.claude/plans/{rel}";
        }

        return PromptInspectorService.FormatDisplayPath(fullPath);
    }

    private static bool IsInsideDirectory(string filePath, string directoryPath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(directoryPath))
        {
            return false;
        }

        try
        {
            var fullFile = Path.GetFullPath(filePath);
            var fullDir = Path.GetFullPath(directoryPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return fullFile.StartsWith(fullDir + Path.DirectorySeparatorChar, PathComparison) ||
                   fullFile.StartsWith(fullDir + Path.AltDirectorySeparatorChar, PathComparison);
        }
        catch
        {
            return false;
        }
    }

    private static string? TryNormalizeDirectory(string? dir)
    {
        if (string.IsNullOrWhiteSpace(dir))
        {
            return null;
        }

        try
        {
            return Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }
        catch
        {
            return dir;
        }
    }

    private static string? ResolvePath(string rawPath, string? normalizedWorkDir)
    {
        try
        {
            var expanded = rawPath.Trim();
            if (expanded.StartsWith("~/", StringComparison.Ordinal) ||
                expanded.StartsWith("~\\", StringComparison.Ordinal))
            {
                var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                expanded = Path.Combine(home, expanded[2..]);
            }

            if (Path.IsPathRooted(expanded))
            {
                return Path.GetFullPath(expanded);
            }

            if (!string.IsNullOrWhiteSpace(normalizedWorkDir))
            {
                return Path.GetFullPath(Path.Combine(normalizedWorkDir, expanded));
            }

            return null;
        }
        catch
        {
            return null;
        }
    }

    private static string? ExtractPlanTitle(string content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var lines = content.Split('\n', 12);
        foreach (var raw in lines)
        {
            var trimmed = raw.Trim();
            if (trimmed.StartsWith('#'))
            {
                var heading = trimmed.TrimStart('#', ' ', '\t').Trim();
                if (!string.IsNullOrWhiteSpace(heading))
                {
                    return heading;
                }
            }
        }

        return null;
    }

    private static string InferImageMediaType(string fullPath) => Path.GetExtension(fullPath).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" or ".jpeg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        ".bmp" => "image/bmp",
        ".ico" => "image/x-icon",
        _ => "image"
    };

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        var count = 1;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                count++;
            }
        }

        return count;
    }

    private sealed class TrackedFileRecord
    {
        public required string FullPath { get; init; }
        public bool WasCreated { get; set; }
        public string? SubagentName { get; set; }
        public string? WrittenContent { get; set; }
        public int Sequence { get; set; }
    }
}
