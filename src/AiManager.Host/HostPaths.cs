namespace AiManager.Host;

public static class HostPaths
{
    public static string GetDefaultSocketPath(
        bool? isWindows = null,
        Func<string, string?>? getEnv = null,
        string? userProfile = null,
        string? localAppData = null)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var home = string.IsNullOrWhiteSpace(userProfile)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userProfile;

        if (win)
        {
            var local = localAppData;
            if (string.IsNullOrWhiteSpace(local))
            {
                local = env("LOCALAPPDATA");
            }

            if (string.IsNullOrWhiteSpace(local))
            {
                local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }

            if (string.IsNullOrWhiteSpace(local))
            {
                local = Path.Combine(home, "AppData", "Local");
            }

            return Path.Combine(local, "ai-manager", "host.sock");
        }

        var runtimeDir = env("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(runtimeDir) && Directory.Exists(runtimeDir))
        {
            return Path.Combine(runtimeDir, "ai-manager-host.sock");
        }

        var xdgData = env("XDG_DATA_HOME");
        var dataBase = !string.IsNullOrWhiteSpace(xdgData)
            ? xdgData
            : Path.Combine(home, ".local", "share");
        return Path.Combine(dataBase, "ai-manager", "host.sock");
    }

    public static string? ResolveHostExecutablePath(
        string? baseDirectory = null,
        bool? isWindows = null,
        Func<string, string?>? getEnv = null)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var exeName = win ? "ai-manager-host.exe" : "ai-manager-host";

        var candidateRoots = new List<string>();
        if (!string.IsNullOrWhiteSpace(baseDirectory))
        {
            candidateRoots.Add(baseDirectory);
        }
        else
        {
            var processDir = Path.GetDirectoryName(Environment.ProcessPath);
            if (!string.IsNullOrWhiteSpace(processDir))
            {
                candidateRoots.Add(processDir);
            }

            if (!string.IsNullOrWhiteSpace(AppContext.BaseDirectory) &&
                !string.Equals(AppContext.BaseDirectory, processDir, StringComparison.OrdinalIgnoreCase))
            {
                candidateRoots.Add(AppContext.BaseDirectory);
            }
        }

        foreach (var root in candidateRoots)
        {
            var direct = Path.Combine(root, exeName);
            if (File.Exists(direct))
            {
                return direct;
            }
        }

        foreach (var root in candidateRoots)
        {
            var current = new DirectoryInfo(root);
            for (var i = 0; i < 6 && current is not null; i++)
            {
                var hostBinRoot = Path.Combine(current.FullName, "src", "AiManager.Host", "bin");
                if (Directory.Exists(hostBinRoot))
                {
                    string[] configs = ["Release", "Debug"];
                    foreach (var cfg in configs)
                    {
                        var candidate = Path.Combine(hostBinRoot, cfg, "net10.0", exeName);
                        if (File.Exists(candidate))
                        {
                            return candidate;
                        }
                    }
                }

                current = current.Parent;
            }
        }

        var pathVar = env("PATH");
        if (!string.IsNullOrWhiteSpace(pathVar))
        {
            foreach (var dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var trimmed = dir.Trim();
                if (string.IsNullOrEmpty(trimmed))
                {
                    continue;
                }

                try
                {
                    var candidate = Path.Combine(trimmed, exeName);
                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
                catch
                {
                }
            }
        }

        return null;
    }
}
