using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AiManager.Services;

public sealed record ShellRunResult(int ExitCode, bool WasCancelled, string? UpdatedDirectory);

public sealed class RunningShellHandle : IDisposable
{
    private readonly Process? _process;
    private readonly SemaphoreSlim _stdinLock = new(1, 1);
    private int _cancelled;
    private int _disposed;

    public RunningShellHandle(Process? process, Task<ShellRunResult> completion)
    {
        _process = process;
        Completion = completion;
    }

    public Task<ShellRunResult> Completion { get; }
    public bool WasCancelled => Volatile.Read(ref _cancelled) != 0;

    public void MarkCancelled()
    {
        Interlocked.Exchange(ref _cancelled, 1);
    }

    public async Task SendInputLineAsync(string line)
    {
        if (_process is null || Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        await _stdinLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_process.HasExited)
            {
                return;
            }

            await _process.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            _stdinLock.Release();
        }
    }

    public void Stop()
    {
        Interlocked.Exchange(ref _cancelled, 1);
        if (_process is null)
        {
            return;
        }

        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _process?.Dispose();
        _stdinLock.Dispose();
    }
}

public static partial class LocalShellRunner
{
    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(?:\x07|\x1B\\)", RegexOptions.CultureInvariant)]
    private static partial Regex AnsiRegex();

    public static string StripAnsi(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        return AnsiRegex().Replace(text, string.Empty);
    }

    public static string GetShellDisplayName(
        bool? isWindows = null,
        Func<string, string?>? getEnv = null,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? findOnPath = null)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var exists = fileExists ?? File.Exists;
        var resolve = findOnPath ?? (name => FindExecutableOnPath(name, win, env, exists));

        if (win)
        {
            if (resolve("pwsh.exe") is not null)
            {
                return "pwsh";
            }

            if (resolve("powershell.exe") is not null)
            {
                return "powershell";
            }

            return "cmd";
        }

        var shellEnv = env("SHELL");
        if (!string.IsNullOrWhiteSpace(shellEnv) && exists(shellEnv))
        {
            var baseName = Path.GetFileName(shellEnv.Trim());
            if (!string.IsNullOrWhiteSpace(baseName))
            {
                return baseName;
            }
        }

        return "sh";
    }

    public static ProcessStartInfo BuildShellStartInfo(
        string command,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment = null,
        bool trackCwd = false,
        string? cwdMarker = null,
        bool? isWindows = null,
        Func<string, string?>? getEnv = null,
        Func<string, bool>? fileExists = null,
        Func<string, string?>? findOnPath = null)
    {
        var win = isWindows ?? OperatingSystem.IsWindows();
        var env = getEnv ?? Environment.GetEnvironmentVariable;
        var exists = fileExists ?? File.Exists;
        var resolve = findOnPath ?? (name => FindExecutableOnPath(name, win, env, exists));

        var effectiveWorkDir = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        var psi = new ProcessStartInfo
        {
            WorkingDirectory = effectiveWorkDir,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (win)
        {
            var pwsh = resolve("pwsh.exe");
            var powershell = pwsh ?? resolve("powershell.exe");
            if (powershell is not null)
            {
                psi.FileName = powershell;
                var script = trackCwd && !string.IsNullOrEmpty(cwdMarker)
                    ? $"$ErrorActionPreference='Continue'\n& {{\n{command}\n}}\n$__aimgr_ec = if ($null -ne $LASTEXITCODE) {{ $LASTEXITCODE }} elseif ($?) {{ 0 }} else {{ 1 }}\nWrite-Output (\"{cwdMarker}\" + (Get-Location).Path)\nexit $__aimgr_ec"
                    : command;
                var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
                psi.ArgumentList.Add("-NoProfile");
                psi.ArgumentList.Add("-NonInteractive");
                psi.ArgumentList.Add("-EncodedCommand");
                psi.ArgumentList.Add(encoded);
            }
            else
            {
                psi.FileName = resolve("cmd.exe") ?? "cmd.exe";
                psi.ArgumentList.Add("/d");
                if (trackCwd && !string.IsNullOrEmpty(cwdMarker))
                {
                    psi.ArgumentList.Add("/v:on");
                    psi.ArgumentList.Add("/c");
                    psi.ArgumentList.Add($"({command}) & set __aimgr_ec=!ERRORLEVEL! & echo {cwdMarker}%CD% & exit /b !__aimgr_ec!");
                }
                else
                {
                    psi.ArgumentList.Add("/c");
                    psi.ArgumentList.Add(command);
                }
            }
        }
        else
        {
            var shellEnv = env("SHELL");
            var shellPath = !string.IsNullOrWhiteSpace(shellEnv) && exists(shellEnv)
                ? shellEnv.Trim()
                : "/bin/sh";
            var shellName = Path.GetFileName(shellPath);

            psi.FileName = shellPath;
            psi.ArgumentList.Add("-c");
            if (trackCwd && !string.IsNullOrEmpty(cwdMarker))
            {
                var wrapped = string.Equals(shellName, "fish", StringComparison.OrdinalIgnoreCase)
                    ? $"{command}\nset __aimgr_ec $status\nprintf '{cwdMarker}%s\\n' \"$PWD\"\nexit $__aimgr_ec"
                    : $"{{ {command}\n}}; __aimgr_ec=$?; printf '{cwdMarker}%s\\n' \"$PWD\"; exit $__aimgr_ec";
                psi.ArgumentList.Add(wrapped);
            }
            else
            {
                psi.ArgumentList.Add(command);
            }
        }

        psi.Environment.Remove("ANTHROPIC_API_KEY");
        if (environment is not null)
        {
            foreach (var (key, value) in environment)
            {
                if (!string.IsNullOrWhiteSpace(key) &&
                    !string.Equals(key, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    psi.Environment[key] = value;
                }
            }
        }

        if (!psi.Environment.ContainsKey("TERM"))
        {
            psi.Environment["TERM"] = "dumb";
        }

        if (!psi.Environment.ContainsKey("NO_COLOR"))
        {
            psi.Environment["NO_COLOR"] = "1";
        }

        return psi;
    }

    public static bool TryResolveStandaloneCd(
        string command,
        string currentDirectory,
        string? previousDirectory,
        out string? nextDirectory,
        out string? errorMessage)
    {
        nextDirectory = null;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(command))
        {
            return false;
        }

        if (command.Contains(';') ||
            command.Contains('&') ||
            command.Contains("&&", StringComparison.Ordinal) ||
            command.Contains("||", StringComparison.Ordinal) ||
            command.Contains("$(", StringComparison.Ordinal) ||
            command.Contains('`') ||
            command.Contains('$') ||
            command.Contains('%') ||
            command.Contains('|') ||
            command.Contains('\n') ||
            command.Contains('\r') ||
            command.Contains('>') ||
            command.Contains('<'))
        {
            return false;
        }

        var trimmed = command.Trim();
        if (string.Equals(trimmed, "cd", StringComparison.OrdinalIgnoreCase))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (Directory.Exists(home))
            {
                nextDirectory = home;
            }
            else
            {
                errorMessage = $"cd: no such directory: {home}";
            }

            return true;
        }

        if (trimmed.Length < 3 ||
            !trimmed.StartsWith("cd", StringComparison.OrdinalIgnoreCase) ||
            !char.IsWhiteSpace(trimmed[2]))
        {
            return false;
        }

        var arg = trimmed[2..].Trim();
        if (OperatingSystem.IsWindows() &&
            arg.StartsWith("/d", StringComparison.OrdinalIgnoreCase) &&
            arg.Length > 2 &&
            char.IsWhiteSpace(arg[2]))
        {
            arg = arg[2..].Trim();
        }

        if (arg.Length >= 2 &&
            ((arg.StartsWith('"') && arg.EndsWith('"')) ||
             (arg.StartsWith('\'') && arg.EndsWith('\''))))
        {
            arg = arg[1..^1];
        }

        if (string.IsNullOrWhiteSpace(arg))
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            nextDirectory = home;
            return true;
        }

        string candidate;
        if (arg == "-")
        {
            candidate = !string.IsNullOrWhiteSpace(previousDirectory) ? previousDirectory : currentDirectory;
        }
        else if (arg == "~" || arg.StartsWith("~/", StringComparison.Ordinal) || arg.StartsWith("~\\", StringComparison.Ordinal))
        {
            candidate = PlatformPaths.ExpandHome(arg);
        }
        else
        {
            try
            {
                candidate = Path.IsPathRooted(arg)
                    ? Path.GetFullPath(arg)
                    : Path.GetFullPath(Path.Combine(currentDirectory, arg));
            }
            catch
            {
                errorMessage = $"cd: invalid path: {arg}";
                return true;
            }
        }

        if (Directory.Exists(candidate))
        {
            nextDirectory = candidate;
        }
        else
        {
            errorMessage = $"cd: no such directory: {arg}";
        }

        return true;
    }

    public static RunningShellHandle StartStreaming(
        string command,
        string workingDirectory,
        IReadOnlyDictionary<string, string>? environment,
        bool trackCwd,
        bool closeStdinImmediately,
        Action<string> onOutputLine)
    {
        var cwdMarker = trackCwd ? $"__AIMGR_CWD_{Guid.NewGuid():N}__" : null;
        Process? process = null;
        RunningShellHandle? handle = null;

        try
        {
            var psi = BuildShellStartInfo(command, workingDirectory, environment, trackCwd, cwdMarker);
            process = Process.Start(psi);
        }
        catch (Exception ex)
        {
            onOutputLine($"failed to start shell: {ex.Message}");
            return new RunningShellHandle(null, Task.FromResult(new ShellRunResult(1, false, null)));
        }

        if (process is null)
        {
            onOutputLine("failed to start shell process");
            return new RunningShellHandle(null, Task.FromResult(new ShellRunResult(1, false, null)));
        }

        if (closeStdinImmediately)
        {
            try
            {
                process.StandardInput.Close();
            }
            catch
            {
            }
        }

        var tcs = new TaskCompletionSource<ShellRunResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        handle = new RunningShellHandle(process, tcs.Task);

        _ = Task.Run(async () =>
        {
            string? updatedDir = null;
            var dirLock = new object();

            async Task DrainReaderAsync(StreamReader reader)
            {
                try
                {
                    while (await reader.ReadLineAsync().ConfigureAwait(false) is { } rawLine)
                    {
                        var clean = StripAnsi(rawLine);
                        var markerIdx = cwdMarker is not null
                            ? clean.IndexOf(cwdMarker, StringComparison.Ordinal)
                            : -1;

                        if (markerIdx >= 0)
                        {
                            if (markerIdx > 0)
                            {
                                onOutputLine(clean[..markerIdx]);
                            }

                            var candidateDir = clean[(markerIdx + cwdMarker!.Length)..].Trim();
                            if (!string.IsNullOrWhiteSpace(candidateDir) && Directory.Exists(candidateDir))
                            {
                                lock (dirLock)
                                {
                                    updatedDir = candidateDir;
                                }
                            }

                            continue;
                        }

                        onOutputLine(clean);
                    }
                }
                catch
                {
                }
            }

            try
            {
                var stdoutTask = DrainReaderAsync(process.StandardOutput);
                var stderrTask = DrainReaderAsync(process.StandardError);
                await process.WaitForExitAsync().ConfigureAwait(false);
                await Task.WhenAll(stdoutTask, stderrTask).ConfigureAwait(false);
                tcs.TrySetResult(new ShellRunResult(process.ExitCode, handle.WasCancelled, updatedDir));
            }
            catch (Exception ex)
            {
                onOutputLine(ex.Message);
                tcs.TrySetResult(new ShellRunResult(1, handle.WasCancelled, updatedDir));
            }
        });

        return handle;
    }

    private static string? FindExecutableOnPath(
        string name,
        bool win,
        Func<string, string?> env,
        Func<string, bool> exists)
    {
        if (Path.IsPathRooted(name))
        {
            return exists(name) ? name : null;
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
            if (exists(candidate))
            {
                return candidate;
            }
        }

        return null;
    }
}
