using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiManager.Models;

namespace AiManager.Services;

public static partial class PromptInspectorService
{
    private const long MaxFileBytes = 256 * 1024;
    private const int MaxSubdirDirectories = 600;
    private const int MaxSubdirMatches = 50;
    private const int MaxImportDepth = 4;

    private static readonly StringComparer PathComparer = OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase
        : StringComparer.Ordinal;

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private static readonly HashSet<string> IgnoredSubdirs = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        ".claude",
        "node_modules",
        "bin",
        "obj",
        "dist",
        "build",
        "target",
        ".venv",
        "venv",
        "__pycache__",
        ".vs",
        ".idea",
        "publish"
    };

    private static readonly string[] SecretKeyParts =
    [
        "KEY",
        "TOKEN",
        "SECRET",
        "PASSWORD",
        "CREDENTIAL",
        "AUTH"
    ];

    [GeneratedRegex(@"(?:^|[\s(\[""',])@([^\s)\]""',;<>`]+)", RegexOptions.CultureInvariant)]
    private static partial Regex ImportTokenRegex();

    public static List<PromptSourceItem> CollectSources(
        string? workingDirectory,
        string? sessionId = null,
        string? modelName = null,
        string? permissionMode = null,
        bool isBedrock = false,
        string? bedrockRegion = null,
        IReadOnlyDictionary<string, string>? mergedEnvironment = null,
        string? sessionNotes = null,
        string? claudeRootOverride = null,
        string? managedPolicyRootOverride = null,
        string? claudeProjectsDirOverride = null)
    {
        var items = new List<PromptSourceItem>();
        var seenFiles = new HashSet<string>(PathComparer);
        var claudeRoot = !string.IsNullOrWhiteSpace(claudeRootOverride)
            ? Path.GetFullPath(claudeRootOverride)
            : PlatformPaths.GetClaudeRootDirectory();
        var projectsDir = !string.IsNullOrWhiteSpace(claudeProjectsDirOverride)
            ? Path.GetFullPath(claudeProjectsDirOverride)
            : PlatformPaths.GetClaudeProjectsDirectory();

        CollectManagedPolicySources(items, seenFiles, managedPolicyRootOverride);
        CollectUserGlobalSources(items, seenFiles, claudeRoot);

        string? normalizedWorkDir = null;
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            try
            {
                normalizedWorkDir = Path.GetFullPath(workingDirectory);
            }
            catch
            {
                normalizedWorkDir = workingDirectory;
            }
        }

        if (!string.IsNullOrWhiteSpace(normalizedWorkDir) && Directory.Exists(normalizedWorkDir))
        {
            CollectDirectoryChainSources(items, seenFiles, normalizedWorkDir);
            CollectSubdirOnDemandSources(items, seenFiles, normalizedWorkDir);
        }

        CollectAutoMemorySources(items, seenFiles, normalizedWorkDir, projectsDir);
        CollectTranscriptPromptSnapshot(items, normalizedWorkDir, sessionId, projectsDir);
        CollectRuntimeSummary(items, normalizedWorkDir, sessionId, modelName, permissionMode, isBedrock, bedrockRegion, mergedEnvironment);

        if (!string.IsNullOrWhiteSpace(sessionNotes))
        {
            items.Add(CreateItem(
                title: "ai-manager notes",
                scope: "scratchpad",
                loadBehavior: "personal only · not sent to claude",
                filePath: null,
                displayPath: "ai-manager agents.json",
                content: sessionNotes,
                indentDepth: 0,
                isAccentScope: false));
        }

        var numbered = new List<PromptSourceItem>(items.Count);
        for (var i = 0; i < items.Count; i++)
        {
            var src = items[i];
            numbered.Add(new PromptSourceItem
            {
                Order = i + 1,
                Title = src.Title,
                Scope = src.Scope,
                LoadBehavior = src.LoadBehavior,
                FilePath = src.FilePath,
                DisplayPath = src.DisplayPath,
                Content = src.Content,
                LineCount = src.LineCount,
                EstimatedTokens = src.EstimatedTokens,
                IndentDepth = src.IndentDepth,
                IsAccentScope = src.IsAccentScope
            });
        }

        return numbered;
    }

    public static string FormatDisplayPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (!string.IsNullOrWhiteSpace(home))
        {
            var normalizedHome = home.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (string.Equals(path, normalizedHome, PathComparison))
            {
                return "~";
            }

            if (path.StartsWith(normalizedHome + Path.DirectorySeparatorChar, PathComparison) ||
                path.StartsWith(normalizedHome + Path.AltDirectorySeparatorChar, PathComparison))
            {
                var rel = path[(normalizedHome.Length + 1)..].Replace('\\', '/');
                return $"~/{rel}";
            }
        }

        return path.Replace('\\', '/');
    }

    private static void CollectManagedPolicySources(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string? managedPolicyRootOverride)
    {
        var policyDir = !string.IsNullOrWhiteSpace(managedPolicyRootOverride)
            ? managedPolicyRootOverride
            : GetDefaultManagedPolicyDir();

        if (string.IsNullOrWhiteSpace(policyDir) || !Directory.Exists(policyDir))
        {
            return;
        }

        var claudeMd = Path.Combine(policyDir, "CLAUDE.md");
        TryAddFileWithImports(
            items,
            seenFiles,
            claudeMd,
            title: "managed CLAUDE.md",
            scope: "managed policy",
            loadBehavior: "always loaded",
            indentDepth: 0,
            isAccentScope: true,
            importScope: "managed @import");

        var rulesDir = Path.Combine(policyDir, "rules");
        CollectRulesDirectory(items, seenFiles, rulesDir, "managed rule", isAccentScope: true);
    }

    private static string GetDefaultManagedPolicyDir()
    {
        if (OperatingSystem.IsWindows())
        {
            var programFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            return Path.Combine(programFiles, "ClaudeCode");
        }

        if (OperatingSystem.IsMacOS())
        {
            return "/Library/Application Support/ClaudeCode";
        }

        return "/etc/claude-code";
    }

    private static void CollectUserGlobalSources(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string claudeRoot)
    {
        if (!Directory.Exists(claudeRoot))
        {
            return;
        }

        var userClaudeMd = Path.Combine(claudeRoot, "CLAUDE.md");
        TryAddFileWithImports(
            items,
            seenFiles,
            userClaudeMd,
            title: "CLAUDE.md",
            scope: "user global",
            loadBehavior: "always loaded",
            indentDepth: 0,
            isAccentScope: false,
            importScope: "user @import");

        var userRulesDir = Path.Combine(claudeRoot, "rules");
        CollectRulesDirectory(items, seenFiles, userRulesDir, "user rule", isAccentScope: false);
    }

    private static void CollectDirectoryChainSources(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string workingDirectory)
    {
        var chain = new List<string>();
        try
        {
            var current = new DirectoryInfo(workingDirectory);
            while (current is not null)
            {
                chain.Add(current.FullName);
                current = current.Parent;
            }
        }
        catch
        {
            chain.Add(workingDirectory);
        }

        chain.Reverse();
        var userHome = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            .TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        for (var i = 0; i < chain.Count; i++)
        {
            var dir = chain[i];
            var normalizedDir = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var isUserHome = !string.IsNullOrEmpty(userHome) && string.Equals(normalizedDir, userHome, PathComparison);
            var isProjectRoot = i == chain.Count - 1;
            var dirName = Path.GetFileName(normalizedDir);
            if (string.IsNullOrEmpty(dirName))
            {
                dirName = dir;
            }

            if (!isProjectRoot)
            {
                TryAddFileWithImports(
                    items,
                    seenFiles,
                    Path.Combine(dir, "CLAUDE.md"),
                    title: $"{dirName}/CLAUDE.md",
                    scope: "ancestor",
                    loadBehavior: "always loaded",
                    indentDepth: 0,
                    isAccentScope: false,
                    importScope: "ancestor @import");

                if (!isUserHome)
                {
                    TryAddFileWithImports(
                        items,
                        seenFiles,
                        Path.Combine(dir, ".claude", "CLAUDE.md"),
                        title: $"{dirName}/.claude/CLAUDE.md",
                        scope: "ancestor",
                        loadBehavior: "always loaded",
                        indentDepth: 0,
                        isAccentScope: false,
                        importScope: "ancestor @import");
                }

                continue;
            }

            TryAddFileWithImports(
                items,
                seenFiles,
                Path.Combine(dir, "CLAUDE.md"),
                title: "CLAUDE.md",
                scope: "project",
                loadBehavior: "always loaded",
                indentDepth: 0,
                isAccentScope: true,
                importScope: "project @import");

            TryAddFileWithImports(
                items,
                seenFiles,
                Path.Combine(dir, ".claude", "CLAUDE.md"),
                title: ".claude/CLAUDE.md",
                scope: "project",
                loadBehavior: "always loaded",
                indentDepth: 0,
                isAccentScope: true,
                importScope: "project @import");

            TryAddFileWithImports(
                items,
                seenFiles,
                Path.Combine(dir, "CLAUDE.local.md"),
                title: "CLAUDE.local.md",
                scope: "project local",
                loadBehavior: "always loaded (gitignored)",
                indentDepth: 0,
                isAccentScope: true,
                importScope: "project @import");

            CollectRulesDirectory(
                items,
                seenFiles,
                Path.Combine(dir, ".claude", "rules"),
                scope: "project rule",
                isAccentScope: true);
        }
    }

    private static void CollectRulesDirectory(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string rulesDir,
        string scope,
        bool isAccentScope)
    {
        if (!Directory.Exists(rulesDir))
        {
            return;
        }

        List<string> ruleFiles;
        try
        {
            ruleFiles = Directory
                .EnumerateFiles(rulesDir, "*.md", SearchOption.AllDirectories)
                .OrderBy(p => Path.GetRelativePath(rulesDir, p).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        catch
        {
            return;
        }

        foreach (var file in ruleFiles)
        {
            var rel = Path.GetRelativePath(rulesDir, file).Replace('\\', '/');
            var content = TryReadTextSafe(file);
            if (content is null)
            {
                continue;
            }

            var pathGlobs = TryExtractFrontmatterPaths(content);
            var loadBehavior = string.IsNullOrWhiteSpace(pathGlobs)
                ? "always loaded"
                : $"when matching {pathGlobs}";

            TryAddFileWithImports(
                items,
                seenFiles,
                file,
                title: $"rules/{rel}",
                scope: scope,
                loadBehavior: loadBehavior,
                indentDepth: 0,
                isAccentScope: isAccentScope,
                importScope: $"{scope} @import",
                preloadedContent: content);
        }
    }

    private static void CollectSubdirOnDemandSources(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string workingDirectory)
    {
        var matches = new List<string>();
        var queue = new Queue<string>();
        queue.Enqueue(workingDirectory);
        var visited = 0;

        while (queue.Count > 0 && visited < MaxSubdirDirectories && matches.Count < MaxSubdirMatches)
        {
            var current = queue.Dequeue();
            visited++;

            IEnumerable<string> subdirs;
            try
            {
                subdirs = Directory.EnumerateDirectories(current).OrderBy(d => d, StringComparer.OrdinalIgnoreCase);
            }
            catch
            {
                continue;
            }

            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (IgnoredSubdirs.Contains(name))
                {
                    continue;
                }

                var claudeMd = Path.Combine(sub, "CLAUDE.md");
                if (File.Exists(claudeMd))
                {
                    matches.Add(claudeMd);
                }

                var localMd = Path.Combine(sub, "CLAUDE.local.md");
                if (File.Exists(localMd))
                {
                    matches.Add(localMd);
                }

                if (matches.Count >= MaxSubdirMatches)
                {
                    break;
                }

                queue.Enqueue(sub);
            }
        }

        foreach (var match in matches.OrderBy(p => Path.GetRelativePath(workingDirectory, p).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase))
        {
            var rel = Path.GetRelativePath(workingDirectory, match).Replace('\\', '/');
            TryAddFileWithImports(
                items,
                seenFiles,
                match,
                title: rel,
                scope: "subdir on-demand",
                loadBehavior: "loaded when reading files here",
                indentDepth: 0,
                isAccentScope: false,
                importScope: "subdir @import");
        }
    }

    private static void CollectAutoMemorySources(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string? workingDirectory,
        string projectsDir)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(projectsDir))
        {
            return;
        }

        var candidateDirs = new List<string> { workingDirectory };
        var mainRepoRoot = TryResolveWorktreeMainRoot(workingDirectory);
        if (!string.IsNullOrWhiteSpace(mainRepoRoot) && !string.Equals(mainRepoRoot, workingDirectory, PathComparison))
        {
            candidateDirs.Add(mainRepoRoot);
        }

        var visitedMemoryDirs = new HashSet<string>(PathComparer);
        foreach (var dir in candidateDirs)
        {
            var encoded = PlatformPaths.EncodeClaudeProjectPath(dir);
            var memoryDir = Path.Combine(projectsDir, encoded, "memory");
            if (!Directory.Exists(memoryDir) || !visitedMemoryDirs.Add(memoryDir))
            {
                continue;
            }

            var indexPath = Path.Combine(memoryDir, "MEMORY.md");
            var isWorktreeParent = !string.Equals(dir, workingDirectory, PathComparison);
            var indexScope = isWorktreeParent ? "auto-memory (main repo)" : "auto-memory";
            TryAddSingleFile(
                items,
                seenFiles,
                indexPath,
                title: "MEMORY.md",
                scope: indexScope,
                loadBehavior: "always loaded (first 200 lines)",
                indentDepth: 0,
                isAccentScope: true);

            List<string> topicFiles;
            try
            {
                topicFiles = Directory
                    .EnumerateFiles(memoryDir, "*.md", SearchOption.AllDirectories)
                    .Where(p => !string.Equals(Path.GetFileName(p), "MEMORY.md", StringComparison.OrdinalIgnoreCase))
                    .OrderBy(p => Path.GetRelativePath(memoryDir, p).Replace('\\', '/'), StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch
            {
                continue;
            }

            foreach (var topic in topicFiles)
            {
                var rel = Path.GetRelativePath(memoryDir, topic).Replace('\\', '/');
                TryAddSingleFile(
                    items,
                    seenFiles,
                    topic,
                    title: rel,
                    scope: isWorktreeParent ? "auto-memory topic (main repo)" : "auto-memory topic",
                    loadBehavior: "read on-demand by claude",
                    indentDepth: 1,
                    isAccentScope: false);
            }
        }
    }

    private static string? TryResolveWorktreeMainRoot(string workingDirectory)
    {
        try
        {
            var current = new DirectoryInfo(workingDirectory);
            while (current is not null)
            {
                var dotGitFile = Path.Combine(current.FullName, ".git");
                if (File.Exists(dotGitFile))
                {
                    var text = TryReadTextSafe(dotGitFile)?.Trim();
                    if (!string.IsNullOrWhiteSpace(text) &&
                        text.StartsWith("gitdir:", StringComparison.OrdinalIgnoreCase))
                    {
                        var rawGitDir = text[7..].Trim();
                        var resolvedGitDir = Path.IsPathRooted(rawGitDir)
                            ? rawGitDir
                            : Path.GetFullPath(Path.Combine(current.FullName, rawGitDir));

                        var commonDirFile = Path.Combine(resolvedGitDir, "commondir");
                        if (File.Exists(commonDirFile))
                        {
                            var relCommon = TryReadTextSafe(commonDirFile)?.Trim();
                            if (!string.IsNullOrWhiteSpace(relCommon))
                            {
                                var commonDir = Path.GetFullPath(Path.Combine(resolvedGitDir, relCommon));
                                return Directory.GetParent(commonDir)?.FullName;
                            }
                        }

                        var marker = $"{Path.DirectorySeparatorChar}.git{Path.DirectorySeparatorChar}worktrees{Path.DirectorySeparatorChar}";
                        var normalized = resolvedGitDir.Replace('/', Path.DirectorySeparatorChar);
                        var idx = normalized.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                        if (idx > 0)
                        {
                            return normalized[..idx];
                        }
                    }

                    return null;
                }

                if (Directory.Exists(dotGitFile))
                {
                    return null;
                }

                current = current.Parent;
            }
        }
        catch
        {
        }

        return null;
    }

    private static void CollectTranscriptPromptSnapshot(
        List<PromptSourceItem> items,
        string? workingDirectory,
        string? sessionId,
        string projectsDir)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        var transcriptPath = PlatformPaths.FindTranscriptPath(workingDirectory ?? string.Empty, sessionId, projectsDir);
        if (string.IsNullOrWhiteSpace(transcriptPath) || !File.Exists(transcriptPath))
        {
            return;
        }

        string? lastSnapshotLine = null;
        try
        {
            using var stream = new FileStream(transcriptPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.Contains("\"prompt_snapshot\"", StringComparison.Ordinal))
                {
                    lastSnapshotLine = line;
                }
            }
        }
        catch
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(lastSnapshotLine))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(lastSnapshotLine);
            var root = doc.RootElement;
            JsonElement payload = root;
            if (root.TryGetProperty("attachment", out var att) && att.ValueKind == JsonValueKind.Object)
            {
                payload = att;
            }

            if (!payload.TryGetProperty("systemPrompt", out var systemPromptEl))
            {
                return;
            }

            string snapshotText;
            if (systemPromptEl.ValueKind == JsonValueKind.Array)
            {
                var sections = new List<string>();
                foreach (var element in systemPromptEl.EnumerateArray())
                {
                    if (element.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var piece = element.GetString();
                    if (string.IsNullOrWhiteSpace(piece))
                    {
                        continue;
                    }

                    sections.Add(string.Equals(piece.Trim(), "__SYSTEM_PROMPT_DYNAMIC_BOUNDARY__", StringComparison.Ordinal)
                        ? "--- dynamic system prompt boundary ---"
                        : piece.TrimEnd());
                }

                snapshotText = string.Join("\n\n", sections);
            }
            else if (systemPromptEl.ValueKind == JsonValueKind.String)
            {
                snapshotText = systemPromptEl.GetString() ?? string.Empty;
            }
            else
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(snapshotText))
            {
                return;
            }

            items.Add(CreateItem(
                title: "system prompt (snapshot)",
                scope: "claude runtime",
                loadBehavior: "captured from last turn",
                filePath: transcriptPath,
                displayPath: FormatDisplayPath(transcriptPath),
                content: snapshotText,
                indentDepth: 0,
                isAccentScope: false));
        }
        catch
        {
        }
    }

    private static void CollectRuntimeSummary(
        List<PromptSourceItem> items,
        string? workingDirectory,
        string? sessionId,
        string? modelName,
        string? permissionMode,
        bool isBedrock,
        string? bedrockRegion,
        IReadOnlyDictionary<string, string>? mergedEnvironment)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Working Directory: {workingDirectory ?? "(none)"}");
        sb.AppendLine($"Session ID: {(string.IsNullOrWhiteSpace(sessionId) ? "(not started yet)" : sessionId)}");
        sb.AppendLine($"Model: {(string.IsNullOrWhiteSpace(modelName) ? "(default)" : modelName)}");
        sb.AppendLine($"Permission Mode: {(string.IsNullOrWhiteSpace(permissionMode) ? "default" : permissionMode)}");
        sb.AppendLine(isBedrock
            ? $"Provider: AWS Bedrock ({(string.IsNullOrWhiteSpace(bedrockRegion) ? "default region" : bedrockRegion)})"
            : "Provider: Anthropic Subscription");

        if (mergedEnvironment is { Count: > 0 })
        {
            sb.AppendLine();
            sb.AppendLine("Environment Overrides:");
            foreach (var (key, value) in mergedEnvironment.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                var displayValue = ShouldMaskEnvKey(key) ? "***" : value;
                sb.AppendLine($"  {key}={displayValue}");
            }
        }

        items.Add(CreateItem(
            title: "session runtime",
            scope: "runtime config",
            loadBehavior: "sent via cli flags & env",
            filePath: null,
            displayPath: "session flags & env",
            content: sb.ToString().TrimEnd(),
            indentDepth: 0,
            isAccentScope: false));
    }

    private static bool ShouldMaskEnvKey(string key)
    {
        foreach (var part in SecretKeyParts)
        {
            if (key.Contains(part, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static void TryAddFileWithImports(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string filePath,
        string title,
        string scope,
        string loadBehavior,
        int indentDepth,
        bool isAccentScope,
        string importScope,
        string? preloadedContent = null)
    {
        string normalized;
        try
        {
            normalized = Path.GetFullPath(filePath);
        }
        catch
        {
            return;
        }

        if (!File.Exists(normalized) || !seenFiles.Add(normalized))
        {
            return;
        }

        var content = preloadedContent ?? TryReadTextSafe(normalized);
        if (content is null)
        {
            return;
        }

        items.Add(CreateItem(
            title: title,
            scope: scope,
            loadBehavior: loadBehavior,
            filePath: normalized,
            displayPath: FormatDisplayPath(normalized),
            content: content,
            indentDepth: indentDepth,
            isAccentScope: isAccentScope));

        var cycleStack = new HashSet<string>(PathComparer) { normalized };
        CollectImportsRecursive(items, seenFiles, cycleStack, normalized, content, indentDepth + 1, importScope);
    }

    private static void TryAddSingleFile(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        string filePath,
        string title,
        string scope,
        string loadBehavior,
        int indentDepth,
        bool isAccentScope)
    {
        string normalized;
        try
        {
            normalized = Path.GetFullPath(filePath);
        }
        catch
        {
            return;
        }

        if (!File.Exists(normalized) || !seenFiles.Add(normalized))
        {
            return;
        }

        var content = TryReadTextSafe(normalized);
        if (content is null)
        {
            return;
        }

        items.Add(CreateItem(
            title: title,
            scope: scope,
            loadBehavior: loadBehavior,
            filePath: normalized,
            displayPath: FormatDisplayPath(normalized),
            content: content,
            indentDepth: indentDepth,
            isAccentScope: isAccentScope));
    }

    private static void CollectImportsRecursive(
        List<PromptSourceItem> items,
        HashSet<string> seenFiles,
        HashSet<string> cycleStack,
        string sourceFilePath,
        string content,
        int depth,
        string importScope)
    {
        if (depth > MaxImportDepth)
        {
            return;
        }

        var baseDir = Path.GetDirectoryName(sourceFilePath);
        if (string.IsNullOrWhiteSpace(baseDir))
        {
            return;
        }

        foreach (var rawRef in ExtractImportPaths(content))
        {
            var resolved = ResolveImportPath(baseDir, rawRef);
            if (resolved is null || cycleStack.Contains(resolved.Value.FullPath) || !seenFiles.Add(resolved.Value.FullPath))
            {
                continue;
            }

            var childContent = TryReadTextSafe(resolved.Value.FullPath);
            if (childContent is null)
            {
                continue;
            }

            items.Add(CreateItem(
                title: $"@{resolved.Value.DisplayRef}",
                scope: importScope,
                loadBehavior: "imported via @path",
                filePath: resolved.Value.FullPath,
                displayPath: FormatDisplayPath(resolved.Value.FullPath),
                content: childContent,
                indentDepth: depth,
                isAccentScope: false));

            cycleStack.Add(resolved.Value.FullPath);
            CollectImportsRecursive(items, seenFiles, cycleStack, resolved.Value.FullPath, childContent, depth + 1, importScope);
            cycleStack.Remove(resolved.Value.FullPath);
        }
    }

    private static IEnumerable<string> ExtractImportPaths(string content)
    {
        var results = new List<string>();
        var inFence = false;
        var lines = content.Replace("\r\n", "\n").Split('\n');
        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.TrimStart();
            if (trimmed.StartsWith("```", StringComparison.Ordinal))
            {
                inFence = !inFence;
                continue;
            }

            if (inFence || string.IsNullOrWhiteSpace(rawLine))
            {
                continue;
            }

            foreach (Match match in ImportTokenRegex().Matches(rawLine))
            {
                if (match.Groups.Count > 1)
                {
                    var candidate = match.Groups[1].Value;
                    if (!string.IsNullOrWhiteSpace(candidate))
                    {
                        results.Add(candidate);
                    }
                }
            }
        }

        return results;
    }

    private static (string FullPath, string DisplayRef)? ResolveImportPath(string baseDir, string rawRef)
    {
        var candidates = new List<string>();
        var trimmedPunct = rawRef.TrimEnd('.', ':');
        if (!string.IsNullOrWhiteSpace(trimmedPunct) && !string.Equals(trimmedPunct, rawRef, StringComparison.Ordinal))
        {
            candidates.Add(trimmedPunct);
        }

        candidates.Add(rawRef);

        foreach (var candidate in candidates)
        {
            try
            {
                var expanded = PlatformPaths.ExpandHome(candidate)
                    .Replace('/', Path.DirectorySeparatorChar)
                    .Replace('\\', Path.DirectorySeparatorChar);
                var full = Path.IsPathRooted(expanded)
                    ? Path.GetFullPath(expanded)
                    : Path.GetFullPath(Path.Combine(baseDir, expanded));

                if (File.Exists(full))
                {
                    return (full, candidate);
                }
            }
            catch
            {
            }
        }

        return null;
    }

    private static string? TryExtractFrontmatterPaths(string content)
    {
        var normalized = content.Replace("\r\n", "\n");
        if (!normalized.StartsWith("---\n", StringComparison.Ordinal))
        {
            return null;
        }

        var endIdx = normalized.IndexOf("\n---", 4, StringComparison.Ordinal);
        if (endIdx < 0)
        {
            return null;
        }

        var frontmatter = normalized[4..endIdx];
        var lines = frontmatter.Split('\n');
        var paths = new List<string>();
        var inPathsList = false;

        foreach (var rawLine in lines)
        {
            var trimmed = rawLine.Trim();
            if (string.IsNullOrEmpty(trimmed) || trimmed.StartsWith('#'))
            {
                continue;
            }

            if (inPathsList)
            {
                if (trimmed.StartsWith("- ", StringComparison.Ordinal))
                {
                    var val = UnquoteYaml(trimmed[2..].Trim());
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        paths.Add(val);
                    }

                    continue;
                }

                inPathsList = false;
            }

            if (trimmed.StartsWith("paths:", StringComparison.OrdinalIgnoreCase) ||
                trimmed.StartsWith("globs:", StringComparison.OrdinalIgnoreCase))
            {
                var colonIdx = trimmed.IndexOf(':');
                var rest = colonIdx >= 0 ? trimmed[(colonIdx + 1)..].Trim() : string.Empty;
                if (string.IsNullOrEmpty(rest))
                {
                    inPathsList = true;
                }
                else if (rest.StartsWith('[') && rest.EndsWith(']'))
                {
                    var inner = rest[1..^1];
                    foreach (var part in inner.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        var val = UnquoteYaml(part);
                        if (!string.IsNullOrWhiteSpace(val))
                        {
                            paths.Add(val);
                        }
                    }
                }
                else
                {
                    var val = UnquoteYaml(rest);
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        paths.Add(val);
                    }
                }
            }
        }

        return paths.Count > 0 ? string.Join(", ", paths) : null;
    }

    private static string UnquoteYaml(string raw)
    {
        if (raw.Length >= 2 &&
            ((raw.StartsWith('"') && raw.EndsWith('"')) ||
             (raw.StartsWith('\'') && raw.EndsWith('\''))))
        {
            return raw[1..^1];
        }

        return raw;
    }

    private static string? TryReadTextSafe(string path)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxFileBytes)
            {
                return null;
            }

            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch
        {
            return null;
        }
    }

    private static PromptSourceItem CreateItem(
        string title,
        string scope,
        string loadBehavior,
        string? filePath,
        string displayPath,
        string content,
        int indentDepth,
        bool isAccentScope)
    {
        var normalized = content.Replace("\r\n", "\n");
        var lineCount = string.IsNullOrEmpty(normalized) ? 0 : normalized.Split('\n').Length;
        var estimatedTokens = string.IsNullOrEmpty(normalized) ? 0 : Math.Max(1, (normalized.Length + 3) / 4);

        return new PromptSourceItem
        {
            Order = 0,
            Title = title,
            Scope = scope,
            LoadBehavior = loadBehavior,
            FilePath = filePath,
            DisplayPath = displayPath,
            Content = content,
            LineCount = lineCount,
            EstimatedTokens = estimatedTokens,
            IndentDepth = indentDepth,
            IsAccentScope = isAccentScope
        };
    }
}
