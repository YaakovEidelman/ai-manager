using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiManager.Models;

namespace AiManager.Services;

public sealed class ClaudeSessionCatalog
{
    private const int HeadPeekBytes = 32 * 1024;
    private const int TailPeekBytes = 24 * 1024;
    private const int MaxHeadLines = 48;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase
    };

    private readonly object _ioLock = new();
    private readonly string _claudeRootDir;
    private readonly string _claudeProjectsDir;
    private readonly string _archiveDir;
    private readonly string _metaFilePath;
    private readonly string _cacheFilePath;

    public ClaudeSessionCatalog(
        string? claudeRootDir = null,
        string? archiveDir = null,
        string? metaFilePath = null,
        string? cacheFilePath = null)
    {
        _claudeRootDir = claudeRootDir ?? PlatformPaths.GetClaudeRootDirectory();
        _claudeProjectsDir = Path.Combine(_claudeRootDir, "projects");
        _archiveDir = archiveDir ?? PlatformPaths.GetArchiveDirectory();
        _metaFilePath = metaFilePath ?? PlatformPaths.GetSessionsMetaFilePath();
        _cacheFilePath = cacheFilePath ?? PlatformPaths.GetSessionCacheFilePath();
    }

    public Task<List<DiscoveredSession>> ScanAllSessionsAsync(CancellationToken ct = default)
    {
        return Task.Run(() => ScanAllSessions(ct), ct);
    }

    public List<DiscoveredSession> ScanAllSessions(CancellationToken ct = default)
    {
        Dictionary<string, SessionCacheEntry> cacheByPath;
        Dictionary<string, SessionMetadata> metaById;
        lock (_ioLock)
        {
            cacheByPath = LoadCacheMap();
            metaById = LoadMetadataMap();
        }

        var nextCache = new Dictionary<string, SessionCacheEntry>(StringComparer.OrdinalIgnoreCase);
        var results = new List<DiscoveredSession>();
        var cacheChanged = false;

        void ScanRoot(string rootDir, bool isArchived)
        {
            if (!Directory.Exists(rootDir))
            {
                return;
            }

            IEnumerable<string> projectDirs;
            try
            {
                projectDirs = Directory.EnumerateDirectories(rootDir);
            }
            catch
            {
                return;
            }

            foreach (var projDir in projectDirs)
            {
                ct.ThrowIfCancellationRequested();
                var projFolderName = Path.GetFileName(projDir);
                IEnumerable<string> files;
                try
                {
                    files = Directory.EnumerateFiles(projDir, "*.jsonl", SearchOption.TopDirectoryOnly);
                }
                catch
                {
                    continue;
                }

                foreach (var filePath in files)
                {
                    ct.ThrowIfCancellationRequested();
                    var sessionId = Path.GetFileNameWithoutExtension(filePath);
                    if (string.IsNullOrWhiteSpace(sessionId))
                    {
                        continue;
                    }

                    FileInfo fi;
                    try
                    {
                        fi = new FileInfo(filePath);
                        if (!fi.Exists)
                        {
                            continue;
                        }
                    }
                    catch
                    {
                        continue;
                    }

                    var ticks = fi.LastWriteTimeUtc.Ticks;
                    if (!cacheByPath.TryGetValue(filePath, out var cached) ||
                        cached.FileSizeBytes != fi.Length ||
                        cached.LastWriteTimeUtcTicks != ticks)
                    {
                        cached = PeekSessionFile(filePath, sessionId, projFolderName, fi);
                        cacheChanged = true;
                    }

                    nextCache[filePath] = cached;

                    metaById.TryGetValue(sessionId, out var meta);
                    var archivedFlag = isArchived || (meta?.IsArchived ?? false);

                    results.Add(new DiscoveredSession
                    {
                        SessionId = sessionId,
                        FilePath = filePath,
                        ProjectFolderName = meta?.OriginalProjectFolderName ?? projFolderName,
                        WorkingDirectory = cached.WorkingDirectory,
                        GitBranch = cached.GitBranch,
                        FileSizeBytes = cached.FileSizeBytes,
                        CreatedAtUtc = cached.CreatedAtUtc,
                        ModifiedAtUtc = cached.ModifiedAtUtc,
                        FirstPrompt = cached.FirstPrompt,
                        LastPrompt = cached.LastPrompt,
                        CustomTitle = cached.CustomTitle,
                        BridgeSessionId = cached.BridgeSessionId ?? meta?.BridgeSessionId,
                        UserName = meta?.Name,
                        UserDescription = meta?.Description,
                        IsArchived = archivedFlag,
                        ArchivedAtUtc = archivedFlag ? meta?.ArchivedAtUtc : null
                    });
                }
            }
        }

        ScanRoot(_claudeProjectsDir, isArchived: false);
        ScanRoot(_archiveDir, isArchived: true);

        if (cacheChanged || nextCache.Count != cacheByPath.Count)
        {
            lock (_ioLock)
            {
                SaveJsonAtomic(_cacheFilePath, nextCache.Values.ToList());
            }
        }

        results.Sort((a, b) => b.ModifiedAtUtc.CompareTo(a.ModifiedAtUtc));
        return results;
    }

    public void SaveSessionMetadata(string sessionId, string? name, string? description)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return;
        }

        lock (_ioLock)
        {
            var metaById = LoadMetadataMap();
            if (!metaById.TryGetValue(sessionId, out var meta))
            {
                meta = new SessionMetadata { SessionId = sessionId };
                metaById[sessionId] = meta;
            }

            meta.Name = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
            meta.Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();

            if (meta.Name is null && meta.Description is null && !meta.IsArchived)
            {
                metaById.Remove(sessionId);
            }

            SaveJsonAtomic(_metaFilePath, metaById.Values.ToList());
        }
    }

    public DiscoveredSession ArchiveSession(DiscoveredSession session)
    {
        if (session.IsArchived)
        {
            return session;
        }

        var sourceFile = session.FilePath;
        var projectFolder = session.ProjectFolderName;
        var targetDir = Path.Combine(_archiveDir, projectFolder);
        Directory.CreateDirectory(targetDir);

        var targetFile = Path.Combine(targetDir, $"{session.SessionId}.jsonl");
        if (File.Exists(sourceFile))
        {
            MoveFileSafe(sourceFile, targetFile);
        }

        var sourceProjectDir = Path.GetDirectoryName(sourceFile);
        if (!string.IsNullOrWhiteSpace(sourceProjectDir))
        {
            var companionSrc = Path.Combine(sourceProjectDir, session.SessionId);
            var companionDst = Path.Combine(targetDir, session.SessionId);
            if (Directory.Exists(companionSrc))
            {
                MoveDirectorySafe(companionSrc, companionDst);
            }
        }

        var now = DateTimeOffset.UtcNow;
        lock (_ioLock)
        {
            var metaById = LoadMetadataMap();
            if (!metaById.TryGetValue(session.SessionId, out var meta))
            {
                meta = new SessionMetadata { SessionId = session.SessionId };
                metaById[session.SessionId] = meta;
            }

            meta.IsArchived = true;
            meta.ArchivedAtUtc = now;
            meta.OriginalProjectFolderName = projectFolder;
            if (!string.IsNullOrWhiteSpace(session.BridgeSessionId))
            {
                meta.BridgeSessionId = session.BridgeSessionId;
            }

            SaveJsonAtomic(_metaFilePath, metaById.Values.ToList());

            var cacheByPath = LoadCacheMap();
            if (cacheByPath.Remove(sourceFile, out var cached))
            {
                cached.FilePath = targetFile;
                cacheByPath[targetFile] = cached;
                SaveJsonAtomic(_cacheFilePath, cacheByPath.Values.ToList());
            }
        }

        return new DiscoveredSession
        {
            SessionId = session.SessionId,
            FilePath = targetFile,
            ProjectFolderName = projectFolder,
            WorkingDirectory = session.WorkingDirectory,
            GitBranch = session.GitBranch,
            FileSizeBytes = session.FileSizeBytes,
            CreatedAtUtc = session.CreatedAtUtc,
            ModifiedAtUtc = session.ModifiedAtUtc,
            FirstPrompt = session.FirstPrompt,
            LastPrompt = session.LastPrompt,
            CustomTitle = session.CustomTitle,
            BridgeSessionId = session.BridgeSessionId,
            UserName = session.UserName,
            UserDescription = session.UserDescription,
            IsArchived = true,
            ArchivedAtUtc = now
        };
    }

    public DiscoveredSession UnarchiveSession(DiscoveredSession session)
    {
        if (!session.IsArchived)
        {
            return session;
        }

        var sourceFile = session.FilePath;
        var projectFolder = session.ProjectFolderName;
        var targetDir = Path.Combine(_claudeProjectsDir, projectFolder);
        Directory.CreateDirectory(targetDir);

        var targetFile = Path.Combine(targetDir, $"{session.SessionId}.jsonl");
        if (File.Exists(sourceFile))
        {
            MoveFileSafe(sourceFile, targetFile);
        }

        var sourceArchiveProjDir = Path.GetDirectoryName(sourceFile);
        if (!string.IsNullOrWhiteSpace(sourceArchiveProjDir))
        {
            var companionSrc = Path.Combine(sourceArchiveProjDir, session.SessionId);
            var companionDst = Path.Combine(targetDir, session.SessionId);
            if (Directory.Exists(companionSrc))
            {
                MoveDirectorySafe(companionSrc, companionDst);
            }
        }

        lock (_ioLock)
        {
            var metaById = LoadMetadataMap();
            if (metaById.TryGetValue(session.SessionId, out var meta))
            {
                meta.IsArchived = false;
                meta.ArchivedAtUtc = null;
                if (meta.Name is null && meta.Description is null)
                {
                    metaById.Remove(session.SessionId);
                }

                SaveJsonAtomic(_metaFilePath, metaById.Values.ToList());
            }

            var cacheByPath = LoadCacheMap();
            if (cacheByPath.Remove(sourceFile, out var cached))
            {
                cached.FilePath = targetFile;
                cacheByPath[targetFile] = cached;
                SaveJsonAtomic(_cacheFilePath, cacheByPath.Values.ToList());
            }
        }

        return new DiscoveredSession
        {
            SessionId = session.SessionId,
            FilePath = targetFile,
            ProjectFolderName = projectFolder,
            WorkingDirectory = session.WorkingDirectory,
            GitBranch = session.GitBranch,
            FileSizeBytes = session.FileSizeBytes,
            CreatedAtUtc = session.CreatedAtUtc,
            ModifiedAtUtc = session.ModifiedAtUtc,
            FirstPrompt = session.FirstPrompt,
            LastPrompt = session.LastPrompt,
            CustomTitle = session.CustomTitle,
            BridgeSessionId = session.BridgeSessionId,
            UserName = session.UserName,
            UserDescription = session.UserDescription,
            IsArchived = false,
            ArchivedAtUtc = null
        };
    }

    public DeleteSessionResult DeleteSession(DiscoveredSession session)
    {
        return DeleteSessions([session])[0];
    }

    public List<DeleteSessionResult> DeleteSessions(IReadOnlyList<DiscoveredSession> sessions)
    {
        var results = new List<DeleteSessionResult>(sessions.Count);
        if (sessions.Count == 0)
        {
            return results;
        }

        foreach (var session in sessions)
        {
            var deleted = DeleteSessionFiles(session);
            results.Add(new DeleteSessionResult(deleted, session.BridgeSessionId));
        }

        lock (_ioLock)
        {
            var metaById = LoadMetadataMap();
            var metaChanged = false;
            foreach (var session in sessions)
            {
                if (metaById.Remove(session.SessionId))
                {
                    metaChanged = true;
                }
            }

            if (metaChanged)
            {
                SaveJsonAtomic(_metaFilePath, metaById.Values.ToList());
            }

            var cacheByPath = LoadCacheMap();
            var cacheChanged = false;
            foreach (var session in sessions)
            {
                if (cacheByPath.Remove(session.FilePath))
                {
                    cacheChanged = true;
                }
            }

            if (cacheChanged)
            {
                SaveJsonAtomic(_cacheFilePath, cacheByPath.Values.ToList());
            }
        }

        return results;
    }

    private bool DeleteSessionFiles(DiscoveredSession session)
    {
        var deleted = false;
        if (File.Exists(session.FilePath))
        {
            File.Delete(session.FilePath);
            deleted = true;
        }

        var parentDir = Path.GetDirectoryName(session.FilePath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            var companionDir = Path.Combine(parentDir, session.SessionId);
            if (Directory.Exists(companionDir))
            {
                Directory.Delete(companionDir, recursive: true);
                deleted = true;
            }

            RemoveFromSessionsIndex(Path.Combine(parentDir, "sessions-index.json"), session.SessionId);
        }

        var activeProjIndex = Path.Combine(_claudeProjectsDir, session.ProjectFolderName, "sessions-index.json");
        RemoveFromSessionsIndex(activeProjIndex, session.SessionId);

        var fileHistoryDir = Path.Combine(_claudeRootDir, "file-history", session.SessionId);
        if (Directory.Exists(fileHistoryDir))
        {
            Directory.Delete(fileHistoryDir, recursive: true);
        }

        var sessionEnvDir = Path.Combine(_claudeRootDir, "session-env", session.SessionId);
        if (Directory.Exists(sessionEnvDir))
        {
            Directory.Delete(sessionEnvDir, recursive: true);
        }

        var debugFile = Path.Combine(_claudeRootDir, "debug", $"{session.SessionId}.txt");
        if (File.Exists(debugFile))
        {
            File.Delete(debugFile);
        }

        return deleted;
    }

    public DiscoveredSession? FindSessionById(string sessionId, string? workingDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        string? filePath = null;
        var isArchived = false;

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            var expected = Path.Combine(
                _claudeProjectsDir,
                PlatformPaths.EncodeClaudeProjectPath(workingDirectory),
                $"{sessionId}.jsonl");
            if (File.Exists(expected))
            {
                filePath = expected;
            }
            else
            {
                var expectedArchived = Path.Combine(
                    _archiveDir,
                    PlatformPaths.EncodeClaudeProjectPath(workingDirectory),
                    $"{sessionId}.jsonl");
                if (File.Exists(expectedArchived))
                {
                    filePath = expectedArchived;
                    isArchived = true;
                }
            }
        }

        if (filePath is null)
        {
            filePath = FindFileInRoot(_claudeProjectsDir, $"{sessionId}.jsonl");
            if (filePath is null)
            {
                filePath = FindFileInRoot(_archiveDir, $"{sessionId}.jsonl");
                if (filePath is not null)
                {
                    isArchived = true;
                }
            }
        }

        if (filePath is null)
        {
            return null;
        }

        var fi = new FileInfo(filePath);
        var projFolderName = Path.GetFileName(Path.GetDirectoryName(filePath) ?? string.Empty);
        var cached = PeekSessionFile(filePath, sessionId, projFolderName, fi);
        Dictionary<string, SessionMetadata> metaById;
        lock (_ioLock)
        {
            metaById = LoadMetadataMap();
        }

        metaById.TryGetValue(sessionId, out var meta);
        return new DiscoveredSession
        {
            SessionId = sessionId,
            FilePath = filePath,
            ProjectFolderName = meta?.OriginalProjectFolderName ?? projFolderName,
            WorkingDirectory = cached.WorkingDirectory,
            GitBranch = cached.GitBranch,
            FileSizeBytes = cached.FileSizeBytes,
            CreatedAtUtc = cached.CreatedAtUtc,
            ModifiedAtUtc = cached.ModifiedAtUtc,
            FirstPrompt = cached.FirstPrompt,
            LastPrompt = cached.LastPrompt,
            CustomTitle = cached.CustomTitle,
            BridgeSessionId = cached.BridgeSessionId ?? meta?.BridgeSessionId,
            UserName = meta?.Name,
            UserDescription = meta?.Description,
            IsArchived = isArchived || (meta?.IsArchived ?? false),
            ArchivedAtUtc = isArchived ? meta?.ArchivedAtUtc : null
        };
    }

    public bool ArchiveSessionById(string sessionId, string? workingDirectory = null)
    {
        var session = FindSessionById(sessionId, workingDirectory);
        if (session is null)
        {
            return false;
        }

        ArchiveSession(session);
        return true;
    }

    public DeleteSessionResult? DeleteSessionById(string sessionId, string? workingDirectory = null)
    {
        var session = FindSessionById(sessionId, workingDirectory);
        if (session is null)
        {
            return null;
        }

        return DeleteSession(session);
    }

    private static string? FindFileInRoot(string rootDir, string fileName)
    {
        if (!Directory.Exists(rootDir))
        {
            return null;
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(rootDir))
            {
                var candidate = Path.Combine(dir, fileName);
                if (File.Exists(candidate))
                {
                    return candidate;
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static SessionCacheEntry PeekSessionFile(
        string filePath,
        string sessionId,
        string projectFolderName,
        FileInfo fi)
    {
        string? cwd = null;
        string? gitBranch = null;
        string? firstPrompt = null;
        string? lastPrompt = null;
        string? customTitle = null;
        string? bridgeSessionId = null;
        DateTimeOffset? createdAt = null;

        try
        {
            using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var length = stream.Length;

            var headCount = (int)Math.Min(HeadPeekBytes, length);
            if (headCount > 0)
            {
                var headBuf = new byte[headCount];
                var read = ReadExactOrLess(stream, headBuf);
                var headText = Encoding.UTF8.GetString(headBuf, 0, read);
                var headLines = headText.Split('\n');
                var limit = Math.Min(MaxHeadLines, length > read ? headLines.Length - 1 : headLines.Length);
                for (var i = 0; i < limit; i++)
                {
                    ParsePeekLine(
                        headLines[i],
                        isTail: false,
                        ref cwd,
                        ref gitBranch,
                        ref firstPrompt,
                        ref lastPrompt,
                        ref customTitle,
                        ref bridgeSessionId,
                        ref createdAt);
                }
            }

            if (length > HeadPeekBytes)
            {
                var seekPos = Math.Max(0, length - TailPeekBytes);
                stream.Seek(seekPos, SeekOrigin.Begin);
                var tailCount = (int)(length - seekPos);
                var tailBuf = new byte[tailCount];
                var read = ReadExactOrLess(stream, tailBuf);
                var tailText = Encoding.UTF8.GetString(tailBuf, 0, read);
                var startIdx = 0;
                if (seekPos > 0)
                {
                    var nl = tailText.IndexOf('\n');
                    startIdx = nl >= 0 ? nl + 1 : tailText.Length;
                }

                if (startIdx < tailText.Length)
                {
                    var tailLines = tailText[startIdx..].Split('\n');
                    for (var i = 0; i < tailLines.Length; i++)
                    {
                        ParsePeekLine(
                            tailLines[i],
                            isTail: true,
                            ref cwd,
                            ref gitBranch,
                            ref firstPrompt,
                            ref lastPrompt,
                            ref customTitle,
                            ref bridgeSessionId,
                            ref createdAt);
                    }
                }
            }
        }
        catch
        {
        }

        var modifiedUtc = new DateTimeOffset(fi.LastWriteTimeUtc, TimeSpan.Zero);
        var createdUtc = createdAt ?? new DateTimeOffset(fi.CreationTimeUtc, TimeSpan.Zero);
        if (createdUtc > modifiedUtc)
        {
            createdUtc = modifiedUtc;
        }

        return new SessionCacheEntry
        {
            FilePath = filePath,
            FileSizeBytes = fi.Length,
            LastWriteTimeUtcTicks = fi.LastWriteTimeUtc.Ticks,
            SessionId = sessionId,
            ProjectFolderName = projectFolderName,
            WorkingDirectory = cwd,
            GitBranch = gitBranch,
            FirstPrompt = firstPrompt,
            LastPrompt = lastPrompt,
            CustomTitle = customTitle,
            BridgeSessionId = bridgeSessionId,
            CreatedAtUtc = createdUtc,
            ModifiedAtUtc = modifiedUtc
        };
    }

    private static void ParsePeekLine(
        string line,
        bool isTail,
        ref string? cwd,
        ref string? gitBranch,
        ref string? firstPrompt,
        ref string? lastPrompt,
        ref string? customTitle,
        ref string? bridgeSessionId,
        ref DateTimeOffset? createdAt)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (createdAt is null && !isTail && TryGetString(root, "timestamp", out var tsStr) &&
                DateTimeOffset.TryParse(tsStr, out var ts))
            {
                createdAt = ts.ToUniversalTime();
            }

            if (TryGetString(root, "cwd", out var lineCwd) && !string.IsNullOrWhiteSpace(lineCwd))
            {
                if (isTail || cwd is null)
                {
                    cwd = lineCwd;
                }
            }

            if (TryGetString(root, "gitBranch", out var branch) && !string.IsNullOrWhiteSpace(branch))
            {
                if (gitBranch is null || (isTail && !string.Equals(branch, "HEAD", StringComparison.Ordinal)))
                {
                    gitBranch = branch;
                }
            }

            if (!TryGetString(root, "type", out var type))
            {
                return;
            }

            switch (type)
            {
                case "custom-title":
                    if (TryGetString(root, "customTitle", out var ctTitle) || TryGetString(root, "title", out ctTitle))
                    {
                        if (!string.IsNullOrWhiteSpace(ctTitle))
                        {
                            customTitle = NormalizeSnippet(ctTitle, 120);
                        }
                    }
                    break;

                case "agent-name":
                    if (customTitle is null &&
                        (TryGetString(root, "agentName", out var agentName) || TryGetString(root, "name", out agentName)) &&
                        !string.IsNullOrWhiteSpace(agentName))
                    {
                        customTitle = NormalizeSnippet(agentName, 120);
                    }
                    break;

                case "summary":
                    if (customTitle is null && TryGetString(root, "summary", out var summary) &&
                        !string.IsNullOrWhiteSpace(summary))
                    {
                        customTitle = NormalizeSnippet(summary, 120);
                    }
                    break;

                case "last-prompt":
                    if (TryGetString(root, "lastPrompt", out var lp) && !string.IsNullOrWhiteSpace(lp))
                    {
                        lastPrompt = NormalizeSnippet(lp, 160);
                    }
                    break;

                case "bridge-session":
                    if (TryGetString(root, "bridgeSessionId", out var bsid) && !string.IsNullOrWhiteSpace(bsid))
                    {
                        bridgeSessionId = bsid;
                    }
                    break;

                case "user":
                    if (!isTail && firstPrompt is null && !GetBool(root, "isMeta") && !GetBool(root, "isSynthetic") &&
                        !TryGetString(root, "parent_tool_use_id", out _))
                    {
                        var extracted = ExtractUserPromptText(root);
                        if (!string.IsNullOrWhiteSpace(extracted))
                        {
                            firstPrompt = NormalizeSnippet(extracted, 160);
                        }
                    }
                    break;
            }
        }
        catch
        {
        }
    }

    private static string? ExtractUserPromptText(JsonElement root)
    {
        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        if (!msg.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            var raw = content.GetString();
            return IsCleanHumanPrompt(raw) ? raw : null;
        }

        if (content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    TryGetString(item, "type", out var t) && t == "text" &&
                    TryGetString(item, "text", out var txt) &&
                    IsCleanHumanPrompt(txt))
                {
                    return txt;
                }
            }
        }

        return null;
    }

    private static bool IsCleanHumanPrompt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        return !trimmed.StartsWith("<system-reminder>", StringComparison.Ordinal)
            && !trimmed.StartsWith("<ide_opened_file>", StringComparison.Ordinal)
            && !trimmed.StartsWith("<ide_selection>", StringComparison.Ordinal)
            && !trimmed.StartsWith("<local-command-", StringComparison.Ordinal)
            && !trimmed.StartsWith("<command-name>", StringComparison.Ordinal)
            && !trimmed.StartsWith("Base directory for this skill:", StringComparison.OrdinalIgnoreCase)
            && trimmed != "[Request interrupted by user]";
    }

    private static string NormalizeSnippet(string text, int maxLen)
    {
        var single = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        while (single.Contains("  ", StringComparison.Ordinal))
        {
            single = single.Replace("  ", " ", StringComparison.Ordinal);
        }

        return single.Length <= maxLen ? single : single[..(maxLen - 1)] + "\u2026";
    }

    private static int ReadExactOrLess(Stream stream, byte[] buffer)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = stream.Read(buffer, total, buffer.Length - total);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private Dictionary<string, SessionMetadata> LoadMetadataMap()
    {
        var list = LoadJson<List<SessionMetadata>>(_metaFilePath) ?? [];
        var map = new Dictionary<string, SessionMetadata>(StringComparer.Ordinal);
        foreach (var item in list)
        {
            if (!string.IsNullOrWhiteSpace(item.SessionId))
            {
                map[item.SessionId] = item;
            }
        }

        return map;
    }

    private Dictionary<string, SessionCacheEntry> LoadCacheMap()
    {
        var list = LoadJson<List<SessionCacheEntry>>(_cacheFilePath) ?? [];
        var map = new Dictionary<string, SessionCacheEntry>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in list)
        {
            if (!string.IsNullOrWhiteSpace(item.FilePath))
            {
                map[item.FilePath] = item;
            }
        }

        return map;
    }

    private static void RemoveFromSessionsIndex(string indexPath, string sessionId)
    {
        if (!File.Exists(indexPath))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(indexPath);
            var node = JsonNode.Parse(json);
            if (node is JsonObject obj && obj["entries"] is JsonArray entries)
            {
                var changed = false;
                for (var i = entries.Count - 1; i >= 0; i--)
                {
                    if (entries[i] is JsonObject entry &&
                        string.Equals(entry["sessionId"]?.GetValue<string>(), sessionId, StringComparison.Ordinal))
                    {
                        entries.RemoveAt(i);
                        changed = true;
                    }
                }

                if (changed)
                {
                    var tmp = $"{indexPath}.{Guid.NewGuid():N}.tmp";
                    File.WriteAllText(tmp, node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    File.Move(tmp, indexPath, overwrite: true);
                }
            }
        }
        catch
        {
        }
    }

    private static void MoveFileSafe(string sourceFile, string targetFile)
    {
        var dir = Path.GetDirectoryName(targetFile);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        File.Move(sourceFile, targetFile, overwrite: true);
    }

    private static void MoveDirectorySafe(string sourceDir, string targetDir)
    {
        if (Directory.Exists(targetDir))
        {
            Directory.Delete(targetDir, recursive: true);
        }

        try
        {
            Directory.Move(sourceDir, targetDir);
        }
        catch (IOException)
        {
            CopyDirectoryRecursive(sourceDir, targetDir);
            Directory.Delete(sourceDir, recursive: true);
        }
    }

    private static void CopyDirectoryRecursive(string sourceDir, string targetDir)
    {
        Directory.CreateDirectory(targetDir);
        foreach (var file in Directory.EnumerateFiles(sourceDir))
        {
            File.Copy(file, Path.Combine(targetDir, Path.GetFileName(file)), overwrite: true);
        }

        foreach (var dir in Directory.EnumerateDirectories(sourceDir))
        {
            CopyDirectoryRecursive(dir, Path.Combine(targetDir, Path.GetFileName(dir)));
        }
    }

    private static T? LoadJson<T>(string path)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            catch (JsonException)
            {
                try
                {
                    if (File.Exists(path) && new FileInfo(path).Length > 0)
                    {
                        File.Copy(path, $"{path}.corrupt", overwrite: true);
                    }
                }
                catch
                {
                }

                return default;
            }
            catch
            {
                return default;
            }
        }

        return default;
    }

    private static void SaveJsonAtomic<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = $"{path}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmp, JsonSerializer.Serialize(value, JsonOptions));
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    File.Move(tmp, path, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(20 * (attempt + 1));
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmp))
                {
                    File.Delete(tmp);
                }
            }
            catch
            {
            }
        }
    }

    private static bool TryGetString(JsonElement obj, string name, out string value)
    {
        if (obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String)
        {
            value = prop.GetString() ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool GetBool(JsonElement obj, string name)
    {
        return obj.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.True;
    }
}
