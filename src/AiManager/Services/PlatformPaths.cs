namespace AiManager.Services;

public static class PlatformPaths
{
    public static string GetConfigDirectory(
        bool? isWindows = null,
        Func<string, string?>? getEnv = null,
        string? userProfile = null,
        string? appData = null)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var home = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (win)
        {
            var roaming = appData ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(roaming))
            {
                roaming = Path.Combine(home, "AppData", "Roaming");
            }

            return Path.Combine(roaming, "ai-manager");
        }

        var xdgConfig = env("XDG_CONFIG_HOME");
        var baseDir = !string.IsNullOrWhiteSpace(xdgConfig)
            ? xdgConfig
            : Path.Combine(home, ".config");
        return Path.Combine(baseDir, "ai-manager");
    }

    public static string GetDataDirectory(
        bool? isWindows = null,
        Func<string, string?>? getEnv = null,
        string? userProfile = null,
        string? appData = null)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var home = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        if (win)
        {
            var roaming = appData ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            if (string.IsNullOrWhiteSpace(roaming))
            {
                roaming = Path.Combine(home, "AppData", "Roaming");
            }

            return Path.Combine(roaming, "ai-manager");
        }

        var xdgData = env("XDG_DATA_HOME");
        var baseDir = !string.IsNullOrWhiteSpace(xdgData)
            ? xdgData
            : Path.Combine(home, ".local", "share");
        return Path.Combine(baseDir, "ai-manager");
    }

    public static string GetAgentsFilePath() => Path.Combine(GetConfigDirectory(), "agents.json");

    public static string GetConfigFilePath() => Path.Combine(GetConfigDirectory(), "config.json");

    public static string GetSessionsMetaFilePath() => Path.Combine(GetConfigDirectory(), "sessions-meta.json");

    public static string GetSessionCacheFilePath() => Path.Combine(GetDataDirectory(), "session-index-cache.json");

    public static string GetSlashCommandsCacheFilePath() => Path.Combine(GetDataDirectory(), "slash-commands-cache.json");

    public static string GetModelsCacheFilePath() => Path.Combine(GetDataDirectory(), "models-cache.json");

    public static string GetWhisperModelsDirectory() => Path.Combine(GetDataDirectory(), "whisper-models");

    public static string GetArchiveDirectory() => Path.Combine(GetDataDirectory(), "archive");

    public static string GetClaudeRootDirectory(string? userProfile = null)
    {
        var home = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Path.Combine(home, ".claude");
    }

    public static string GetClaudeProjectsDirectory(string? userProfile = null)
    {
        return Path.Combine(GetClaudeRootDirectory(userProfile), "projects");
    }

    public static string EncodeClaudeProjectPath(string workingDirectory)
    {
        var normalized = workingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(normalized))
        {
            normalized = workingDirectory;
        }

        var chars = new char[normalized.Length];
        for (var i = 0; i < normalized.Length; i++)
        {
            var c = normalized[i];
            var isAsciiAlphaNum = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z') || (c >= '0' && c <= '9') || c == '-';
            chars[i] = isAsciiAlphaNum ? c : '-';
        }

        return new string(chars);
    }

    public static string? FindTranscriptPath(string workingDirectory, string sessionId, string? claudeProjectsDir = null)
    {
        if (string.IsNullOrWhiteSpace(sessionId))
        {
            return null;
        }

        var projectsDir = claudeProjectsDir ?? GetClaudeProjectsDirectory();
        if (!Directory.Exists(projectsDir))
        {
            return null;
        }

        var fileName = $"{sessionId}.jsonl";
        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            var expected = Path.Combine(projectsDir, EncodeClaudeProjectPath(workingDirectory), fileName);
            if (File.Exists(expected))
            {
                return expected;
            }
        }

        try
        {
            foreach (var dir in Directory.EnumerateDirectories(projectsDir))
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

    public static string ExpandHome(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return path;
        }

        var trimmed = path.Trim();
        if (trimmed == "~")
        {
            return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        }

        if (trimmed.StartsWith("~/", StringComparison.Ordinal) || trimmed.StartsWith("~\\", StringComparison.Ordinal))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var rest = trimmed[2..].Replace('/', Path.DirectorySeparatorChar).Replace('\\', Path.DirectorySeparatorChar);
            return Path.Combine(home, rest);
        }

        return trimmed;
    }
}
