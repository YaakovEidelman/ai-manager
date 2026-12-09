using System.Diagnostics;

namespace AiManager.Services;

public sealed record TerminalLaunchSpec(
    string FileName,
    IReadOnlyList<string> Arguments,
    string WorkingDirectory);

public static class TerminalLauncher
{
    public static readonly string[] LinuxTerminalOrder =
    [
        "kitty",
        "alacritty",
        "wezterm",
        "foot",
        "ghostty",
        "gnome-terminal",
        "konsole",
        "xterm",
        "x-terminal-emulator"
    ];

    public static TerminalLaunchSpec? BuildLaunchSpec(
        string workingDirectory,
        string? sessionId,
        string claudePath,
        string? configuredTerminal = null,
        bool? isWindows = null,
        Func<string, string?>? getEnv = null,
        Func<string, string?>? resolveExecutable = null,
        bool enableChrome = false)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var resolve = resolveExecutable ?? (name => FindOnPath(name, win, env));

        var claudeArgs = new List<string> { claudePath };
        if (enableChrome)
        {
            claudeArgs.Add("--chrome");
        }

        if (!string.IsNullOrWhiteSpace(sessionId))
        {
            claudeArgs.Add("--resume");
            claudeArgs.Add(sessionId);
        }

        if (win)
        {
            var wtArgs = new List<string> { "-d", workingDirectory };
            wtArgs.AddRange(claudeArgs);
            var wtExe = resolve("wt.exe") ?? "wt.exe";
            return new TerminalLaunchSpec(wtExe, wtArgs, workingDirectory);
        }

        string? selectedTerminal = null;
        if (!string.IsNullOrWhiteSpace(configuredTerminal))
        {
            selectedTerminal = resolve(configuredTerminal.Trim()) ?? configuredTerminal.Trim();
        }
        else
        {
            var envTerminal = env("TERMINAL");
            if (!string.IsNullOrWhiteSpace(envTerminal))
            {
                selectedTerminal = resolve(envTerminal.Trim()) ?? envTerminal.Trim();
            }
        }

        if (selectedTerminal is null)
        {
            foreach (var candidate in LinuxTerminalOrder)
            {
                var found = resolve(candidate);
                if (!string.IsNullOrWhiteSpace(found))
                {
                    selectedTerminal = found;
                    break;
                }
            }
        }

        if (string.IsNullOrWhiteSpace(selectedTerminal))
        {
            return null;
        }

        var terminalName = Path.GetFileName(selectedTerminal).ToLowerInvariant();
        var args = BuildLinuxTerminalArgs(terminalName, workingDirectory, claudeArgs);
        return new TerminalLaunchSpec(selectedTerminal, args, workingDirectory);
    }

    public static Process? Start(TerminalLaunchSpec spec, IReadOnlyDictionary<string, string>? extraEnvironment = null)
    {
        var psi = new ProcessStartInfo
        {
            FileName = spec.FileName,
            WorkingDirectory = spec.WorkingDirectory,
            UseShellExecute = false
        };

        foreach (var arg in spec.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }

        if (extraEnvironment is not null)
        {
            foreach (var (k, v) in extraEnvironment)
            {
                if (!string.IsNullOrWhiteSpace(k) &&
                    !string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    psi.Environment[k] = v;
                }
            }
        }

        var keys = psi.Environment.Keys
            .Where(k => string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var key in keys)
        {
            psi.Environment.Remove(key);
        }

        return Process.Start(psi);
    }

    private static List<string> BuildLinuxTerminalArgs(string terminalName, string workingDirectory, List<string> claudeArgs)
    {
        var args = new List<string>();
        switch (terminalName)
        {
            case "kitty":
                args.Add("--directory");
                args.Add(workingDirectory);
                args.Add("--");
                args.AddRange(claudeArgs);
                break;

            case "alacritty":
                args.Add("--working-directory");
                args.Add(workingDirectory);
                args.Add("-e");
                args.AddRange(claudeArgs);
                break;

            case "wezterm":
                args.Add("start");
                args.Add("--cwd");
                args.Add(workingDirectory);
                args.Add("--");
                args.AddRange(claudeArgs);
                break;

            case "foot":
                args.Add($"--working-directory={workingDirectory}");
                args.AddRange(claudeArgs);
                break;

            case "ghostty":
                args.Add($"--working-directory={workingDirectory}");
                args.Add("-e");
                args.AddRange(claudeArgs);
                break;

            case "gnome-terminal":
                args.Add("--wait");
                args.Add($"--working-directory={workingDirectory}");
                args.Add("--");
                args.AddRange(claudeArgs);
                break;

            case "konsole":
                args.Add("--workdir");
                args.Add(workingDirectory);
                args.Add("-e");
                args.AddRange(claudeArgs);
                break;

            case "xterm":
            case "x-terminal-emulator":
            default:
                args.Add("-e");
                args.AddRange(claudeArgs);
                break;
        }

        return args;
    }

    private static string? FindOnPath(string name, bool win, Func<string, string?> env)
    {
        if (Path.IsPathRooted(name))
        {
            return File.Exists(name) ? name : null;
        }

        var pathEnv = env("PATH");
        if (string.IsNullOrWhiteSpace(pathEnv))
        {
            return null;
        }

        var sep = win ? ';' : ':';
        foreach (var rawDir in pathEnv.Split(sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var dir = rawDir.Trim('"');
            if (string.IsNullOrWhiteSpace(dir))
            {
                continue;
            }

            var candidate = Path.Combine(dir, name);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
