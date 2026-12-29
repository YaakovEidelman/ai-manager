using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace AiManager.Host;

public sealed class HostedClaudeSession : IAsyncDisposable
{
    public const int MaxBufferedLines = 4000;
    public const int MaxBufferedEvents = 4000;

    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _bufferLock = new();
    private readonly List<string> _bufferedLines = [];
    private readonly List<string> _recentStderr = [];
    private readonly List<HostBufferedStdinEvent> _sentEvents = [];
    private Process? _process;
    private CancellationTokenSource? _cts;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private int _disposed;
    private int? _exitCode;

    public HostedClaudeSession(string agentId, string workingDirectory)
    {
        AgentId = agentId;
        WorkingDirectory = workingDirectory;
        LastActivityUtc = DateTimeOffset.UtcNow;
    }

    public string AgentId { get; }
    public string WorkingDirectory { get; }
    public string? ClaudeSessionId { get; private set; }
    public DateTimeOffset LastActivityUtc { get; private set; }
    public bool IsRunning => _process is { HasExited: false };

    public event Action<string, string>? RawLineReceived;
    public event Action<string, int, string?>? Exited;

    public string? RecentStderrText
    {
        get
        {
            lock (_bufferLock)
            {
                return _recentStderr.Count == 0 ? null : string.Join(Environment.NewLine, _recentStderr);
            }
        }
    }

    public async Task StartAsync(HostStartSessionArgs args)
    {
        if (IsRunning)
        {
            return;
        }

        _exitCode = null;
        ClaudeSessionId = args.ForkSession ? null : args.ResumeSessionId;
        LastActivityUtc = DateTimeOffset.UtcNow;

        var psi = new ProcessStartInfo
        {
            FileName = args.ClaudePath,
            WorkingDirectory = args.WorkingDirectory,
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

        var isCustomRawCommand = args.RawCommandArgs is { Count: > 0 };
        foreach (var arg in isCustomRawCommand ? args.RawCommandArgs! : BuildClaudeArguments(args))
        {
            psi.ArgumentList.Add(arg);
        }

        SanitizeChildEnvironment(psi.Environment);
        if (args.ExtraEnvironment is not null)
        {
            foreach (var (k, v) in args.ExtraEnvironment)
            {
                if (!string.IsNullOrWhiteSpace(k) &&
                    !string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    psi.Environment[k] = v;
                }
            }
        }

        psi.Environment.Remove("ANTHROPIC_API_KEY");

        var process = new Process
        {
            StartInfo = psi,
            EnableRaisingEvents = true
        };

        var started = await Task.Run(() => process.Start()).ConfigureAwait(false);
        if (!started)
        {
            throw new InvalidOperationException("Failed to start claude process.");
        }

        _process = process;
        _cts = new CancellationTokenSource();
        _stdoutTask = Task.Run(() => ReadStdoutLoopAsync(process, _cts.Token));
        _stderrTask = Task.Run(() => ReadStderrLoopAsync(process, _cts.Token));

        try
        {
            if (!isCustomRawCommand)
            {
                var initPayload = JsonSerializer.Serialize(new
                {
                    type = "control_request",
                    request_id = $"init_{Guid.NewGuid():N}",
                    request = new { subtype = "initialize" }
                });
                await SendLineAsync(initPayload, null, null).ConfigureAwait(false);
            }
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    public static List<string> BuildClaudeArguments(HostStartSessionArgs args)
    {
        List<string> result = [];
        result.Add("-p");
        result.Add("--input-format");
        result.Add("stream-json");
        result.Add("--output-format");
        result.Add("stream-json");
        result.Add("--verbose");
        result.Add("--include-partial-messages");
        result.Add("--permission-prompt-tool");
        result.Add("stdio");
        result.Add(args.EnableChrome ? "--chrome" : "--no-chrome");
        if (!string.IsNullOrWhiteSpace(args.PermissionMode))
        {
            var normalizedMode = string.Equals(args.PermissionMode, "default", StringComparison.OrdinalIgnoreCase)
                ? "manual"
                : args.PermissionMode.Trim();
            result.Add("--permission-mode");
            result.Add(normalizedMode);
        }

        if (!string.IsNullOrWhiteSpace(args.Model) &&
            !string.Equals(args.Model.Trim(), "default", StringComparison.OrdinalIgnoreCase))
        {
            result.Add("--model");
            result.Add(args.Model.Trim());
        }

        if (!string.IsNullOrWhiteSpace(args.EffortLevel))
        {
            var normalizedEffort = args.EffortLevel.Trim().ToLowerInvariant();
            if (normalizedEffort is not ("auto" or "default"))
            {
                result.Add("--effort");
                result.Add(normalizedEffort);
            }
        }

        result.Add("--forward-subagent-text");

        if (args.DisableHooks)
        {
            result.Add("--settings");
            result.Add("""{"disableAllHooks":true,"terminalProgressBarEnabled":false}""");
        }

        if (args.AdditionalDirectories is { Count: > 0 })
        {
            foreach (var dir in args.AdditionalDirectories)
            {
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    result.Add("--add-dir");
                    result.Add(dir.Trim());
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(args.ResumeSessionId))
        {
            result.Add("--resume");
            result.Add(args.ResumeSessionId);
            if (args.ForkSession)
            {
                result.Add("--fork-session");
            }
        }

        return result;
    }

    public async Task<HostBufferedStdinEvent?> SendLineAsync(
        string json,
        string? userMessageText,
        string? resolvedRequestId)
    {
        var process = _process;
        if (process is null || process.HasExited)
        {
            throw new InvalidOperationException("Claude process is not running.");
        }

        await _writeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            await process.StandardInput.WriteLineAsync(json).ConfigureAwait(false);
            await process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }

        LastActivityUtc = DateTimeOffset.UtcNow;

        HostBufferedStdinEvent? recorded = null;
        if (!string.IsNullOrEmpty(userMessageText) || !string.IsNullOrEmpty(resolvedRequestId))
        {
            recorded = new HostBufferedStdinEvent
            {
                Kind = !string.IsNullOrEmpty(userMessageText) ? "user" : "control_response",
                UserMessageText = userMessageText,
                ResolvedRequestId = resolvedRequestId,
                TimestampUtc = LastActivityUtc
            };
            lock (_bufferLock)
            {
                var isDuplicateResolution =
                    string.IsNullOrEmpty(userMessageText) &&
                    !string.IsNullOrEmpty(resolvedRequestId) &&
                    _sentEvents.Any(e => string.Equals(e.ResolvedRequestId, resolvedRequestId, StringComparison.Ordinal));
                if (!isDuplicateResolution)
                {
                    _sentEvents.Add(recorded);
                    if (_sentEvents.Count > MaxBufferedEvents)
                    {
                        _sentEvents.RemoveAt(0);
                    }
                }
            }
        }

        return recorded;
    }

    public HostSessionSummary GetSummary()
    {
        lock (_bufferLock)
        {
            return new HostSessionSummary
            {
                AgentId = AgentId,
                ClaudeSessionId = ClaudeSessionId,
                WorkingDirectory = WorkingDirectory,
                IsRunning = IsRunning,
                ExitCode = _exitCode,
                BufferedLineCount = _bufferedLines.Count,
                LastActivityUtc = LastActivityUtc
            };
        }
    }

    public HostAttachPayload GetAttachPayload()
    {
        lock (_bufferLock)
        {
            return new HostAttachPayload
            {
                AgentId = AgentId,
                ClaudeSessionId = ClaudeSessionId,
                IsRunning = IsRunning,
                ExitCode = _exitCode,
                RecentStderr = _recentStderr.Count == 0 ? null : string.Join(Environment.NewLine, _recentStderr),
                BufferedLines = [.. _bufferedLines],
                BufferedStdinEvents = [.. _sentEvents]
            };
        }
    }

    public async Task StopAsync()
    {
        var process = _process;
        if (process is null)
        {
            return;
        }

        _process = null;

        try
        {
            if (!process.HasExited)
            {
                await _writeLock.WaitAsync().ConfigureAwait(false);
                try
                {
                    process.StandardInput.Close();
                }
                catch
                {
                }
                finally
                {
                    _writeLock.Release();
                }

                using var exitCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                try
                {
                    await process.WaitForExitAsync(exitCts.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                }

                if (!process.HasExited)
                {
                    try
                    {
                        process.Kill(entireProcessTree: true);
                        using var killCts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        await process.WaitForExitAsync(killCts.Token).ConfigureAwait(false);
                    }
                    catch
                    {
                    }
                }
            }

            if (process.HasExited)
            {
                _exitCode = process.ExitCode;
            }
        }
        finally
        {
            try
            {
                _cts?.Cancel();
            }
            catch
            {
            }

            if (_stdoutTask is not null)
            {
                try { await _stdoutTask.ConfigureAwait(false); } catch { }
            }

            if (_stderrTask is not null)
            {
                try { await _stderrTask.ConfigureAwait(false); } catch { }
            }

            _cts?.Dispose();
            _cts = null;
            process.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _writeLock.Dispose();
    }

    private async Task ReadStdoutLoopAsync(Process process, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                LastActivityUtc = DateTimeOffset.UtcNow;
                TryCaptureSessionId(line);

                if (!IsStreamEventLine(line))
                {
                    lock (_bufferLock)
                    {
                        _bufferedLines.Add(line);
                        if (_bufferedLines.Count > MaxBufferedLines)
                        {
                            _bufferedLines.RemoveAt(0);
                        }
                    }
                }

                RawLineReceived?.Invoke(AgentId, line);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }

        if (_process == process && !ct.IsCancellationRequested)
        {
            try
            {
                await process.WaitForExitAsync(ct).ConfigureAwait(false);
            }
            catch
            {
            }

            if (_stderrTask is { IsCompleted: false } stderrTask)
            {
                try
                {
                    await stderrTask.WaitAsync(TimeSpan.FromMilliseconds(500), ct).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            var code = process.HasExited ? process.ExitCode : -1;
            _exitCode = code;
            Exited?.Invoke(AgentId, code, RecentStderrText);
        }
    }

    private async Task ReadStderrLoopAsync(Process process, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var line = await process.StandardError.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                lock (_bufferLock)
                {
                    _recentStderr.Add(line);
                    if (_recentStderr.Count > 20)
                    {
                        _recentStderr.RemoveAt(0);
                    }
                }
            }
        }
        catch
        {
        }
    }

    public static bool IsStreamEventLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains("\"stream_event\"", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("type", out var t) &&
                   t.ValueKind == JsonValueKind.String &&
                   string.Equals(t.GetString(), "stream_event", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private void TryCaptureSessionId(string line)
    {
        if (!line.Contains("\"session_id\"", StringComparison.Ordinal))
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("session_id", out var prop) &&
                prop.ValueKind == JsonValueKind.String)
            {
                var sid = prop.GetString();
                if (!string.IsNullOrWhiteSpace(sid))
                {
                    ClaudeSessionId = sid;
                }
            }
        }
        catch
        {
        }
    }

    private static readonly HashSet<string> StrippedEnvKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "ANTHROPIC_API_KEY",
        "OSC7577_TOKEN",
        "WT_SESSION",
        "WT_PROFILE_ID",
        "TERM",
        "TERM_PROGRAM",
        "TERM_PROGRAM_VERSION",
        "COLORTERM",
        "TMUX",
        "TMUX_PANE",
        "STY",
        "VTE_VERSION",
        "WINDOWID",
        "TERMINAL_EMULATOR"
    };

    private static readonly string[] StrippedEnvPrefixes =
    [
        "REX_",
        "HERDR_",
        "KITTY_",
        "WEZTERM_",
        "ALACRITTY_",
        "GHOSTTY_",
        "KONSOLE_",
        "CONEMU",
        "ITERM_"
    ];

    public static void SanitizeChildEnvironment(IDictionary<string, string?> environment)
    {
        var toRemove = new List<string>();
        foreach (var key in environment.Keys)
        {
            if (StrippedEnvKeys.Contains(key) ||
                StrippedEnvPrefixes.Any(prefix => key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            {
                toRemove.Add(key);
            }
        }

        foreach (var key in toRemove)
        {
            environment.Remove(key);
        }

        environment["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"] = "1";
        environment["NO_COLOR"] = "1";
    }
}
