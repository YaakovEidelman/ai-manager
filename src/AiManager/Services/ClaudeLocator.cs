namespace AiManager.Services;

public static class ClaudeLocator
{
    public static string? FindClaudeExecutable(
        string? configuredPath = null,
        bool? isWindows = null,
        Func<string, string?>? getEnv = null,
        string? userProfile = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? isUnixExecutable = null)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var home = userProfile ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var exists = fileExists ?? File.Exists;
        var execCheck = isUnixExecutable ?? DefaultUnixExecutableCheck;

        if (!string.IsNullOrWhiteSpace(configuredPath) && exists(configuredPath))
        {
            return configuredPath;
        }

        var names = GetCandidateFileNames(win, env);
        var pathEnv = env("PATH");
        if (!string.IsNullOrWhiteSpace(pathEnv))
        {
            var separator = win ? ';' : ':';
            foreach (var rawDir in pathEnv.Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var dir = rawDir.Trim('"');
                if (string.IsNullOrWhiteSpace(dir))
                {
                    continue;
                }

                foreach (var name in names)
                {
                    var candidate = Path.Combine(dir, name);
                    if (exists(candidate) && (win || execCheck(candidate)))
                    {
                        return candidate;
                    }
                }
            }
        }

        foreach (var fallback in GetFallbackPaths(win, home))
        {
            if (exists(fallback) && (win || execCheck(fallback)))
            {
                return fallback;
            }
        }

        return null;
    }

    private static List<string> GetCandidateFileNames(bool win, Func<string, string?> env)
    {
        if (!win)
        {
            return ["claude"];
        }

        var list = new List<string> { "claude.exe" };
        var pathExt = env("PATHEXT");
        if (!string.IsNullOrWhiteSpace(pathExt))
        {
            foreach (var ext in pathExt.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var normalized = ext.StartsWith('.') ? ext.ToLowerInvariant() : "." + ext.ToLowerInvariant();
                var candidate = "claude" + normalized;
                if (!list.Contains(candidate, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(candidate);
                }
            }
        }

        if (!list.Contains("claude.cmd", StringComparer.OrdinalIgnoreCase))
        {
            list.Add("claude.cmd");
        }

        list.Add("claude");
        return list;
    }

    private static IEnumerable<string> GetFallbackPaths(bool win, string home)
    {
        if (win)
        {
            yield return Path.Combine(home, ".local", "bin", "claude.exe");
            yield break;
        }

        yield return Path.Combine(home, ".local", "bin", "claude");
        yield return "/usr/local/bin/claude";
        yield return "/usr/bin/claude";
    }

    private static bool DefaultUnixExecutableCheck(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            return true;
        }

        try
        {
            var mode = File.GetUnixFileMode(path);
            return (mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute)) != 0;
        }
        catch
        {
            return false;
        }
    }
}
