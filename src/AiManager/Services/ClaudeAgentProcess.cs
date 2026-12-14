using System.Diagnostics;
using System.Text;
using AiManager.Models;

namespace AiManager.Services;

public sealed class ClaudeAgentProcess : IAsyncDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _stderrLock = new();
    private readonly List<string> _recentStderr = [];
    private Process? _process;
    private CancellationTokenSource? _cts;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private int _disposed;

    public bool IsRunning => _process is { HasExited: false };

    public event Action<ClaudeEvent>? EventReceived;
    public event Action<string>? RawLineReceived;
    public event Action<int, string?>? Exited;

    public string? RecentStderrText
    {
        get
        {
            lock (_stderrLock)
            {
                return _recentStderr.Count == 0 ? null : string.Join(Environment.NewLine, _recentStderr);
            }
        }
    }

    public async Task StartAsync(
        string claudePath,
        string workingDirectory,
        string? resumeSessionId,
        bool disableHooks = true,
        bool forkSession = false,
        string? permissionMode = null,
        IReadOnlyDictionary<string, string>? extraEnvironment = null,
        bool enableChrome = true,
        string? model = null)
    {
        if (IsRunning)
        {
            return;
        }

        var psi = new ProcessStartInfo
        {
            FileName = claudePath,
            WorkingDirectory = workingDirectory,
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

        psi.ArgumentList.Add("-p");
        psi.ArgumentList.Add("--input-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--output-format");
        psi.ArgumentList.Add("stream-json");
        psi.ArgumentList.Add("--verbose");
        psi.ArgumentList.Add("--permission-prompt-tool");
        psi.ArgumentList.Add("stdio");
        psi.ArgumentList.Add(enableChrome ? "--chrome" : "--no-chrome");
        if (!string.IsNullOrWhiteSpace(permissionMode))
        {
            var normalizedMode = string.Equals(permissionMode, "default", StringComparison.OrdinalIgnoreCase)
                ? "manual"
                : permissionMode.Trim();
            psi.ArgumentList.Add("--permission-mode");
            psi.ArgumentList.Add(normalizedMode);
        }

        if (!string.IsNullOrWhiteSpace(model) &&
            !string.Equals(model.Trim(), "default", StringComparison.OrdinalIgnoreCase))
        {
            psi.ArgumentList.Add("--model");
            psi.ArgumentList.Add(model.Trim());
        }

        psi.ArgumentList.Add("--forward-subagent-text");

        if (disableHooks)
        {
            psi.ArgumentList.Add("--settings");
            psi.ArgumentList.Add("""{"disableAllHooks":true,"terminalProgressBarEnabled":false}""");
        }

        if (!string.IsNullOrWhiteSpace(resumeSessionId))
        {
            psi.ArgumentList.Add("--resume");
            psi.ArgumentList.Add(resumeSessionId);
            if (forkSession)
            {
                psi.ArgumentList.Add("--fork-session");
            }
        }

        SanitizeChildEnvironment(psi.Environment);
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

        var initRequestId = $"init_{Guid.NewGuid():N}";
        await SendLineAsync(ClaudeProtocol.BuildInitializeRequest(initRequestId)).ConfigureAwait(false);
    }

    public Task SendUserMessageAsync(string text)
    {
        return SendLineAsync(ClaudeProtocol.BuildUserMessage(text));
    }

    public Task SendInterruptAsync()
    {
        var reqId = $"int_{Guid.NewGuid():N}";
        return SendLineAsync(ClaudeProtocol.BuildInterruptRequest(reqId));
    }

    public Task SendStopTaskAsync(string taskId)
    {
        var reqId = $"stop_{Guid.NewGuid():N}";
        return SendLineAsync(ClaudeProtocol.BuildStopTaskRequest(reqId, taskId));
    }

    public Task SendSetPermissionModeAsync(string mode)
    {
        var reqId = $"pm_{Guid.NewGuid():N}";
        var cliMode = string.Equals(mode, "default", StringComparison.OrdinalIgnoreCase)
            ? "manual"
            : mode.Trim();
        return SendLineAsync(ClaudeProtocol.BuildSetPermissionModeRequest(reqId, cliMode));
    }

    public Task SendSetModelAsync(string model)
    {
        var reqId = $"mdl_{Guid.NewGuid():N}";
        return SendLineAsync(ClaudeProtocol.BuildSetModelRequest(reqId, model.Trim()));
    }

    public Task SendRemoteControlAsync(bool enabled)
    {
        var reqId = enabled ? $"rc_on_{Guid.NewGuid():N}" : $"rc_off_{Guid.NewGuid():N}";
        return SendLineAsync(ClaudeProtocol.BuildRemoteControlRequest(reqId, enabled));
    }

    public Task SendPermissionAllowAsync(PermissionPromptItem prompt, bool always)
    {
        var payload = ClaudeProtocol.BuildPermissionAllowResponse(
            prompt.RequestId,
            prompt.ToolName,
            prompt.RawInput,
            always,
            prompt.PermissionSuggestions);
        return SendLineAsync(payload);
    }

    public Task SendPermissionDenyAsync(PermissionPromptItem prompt, string reason = "User denied permission")
    {
        var payload = ClaudeProtocol.BuildPermissionDenyResponse(prompt.RequestId, reason);
        return SendLineAsync(payload);
    }

    public Task SendAskUserQuestionResponseAsync(
        AskUserQuestionPromptItem prompt,
        IReadOnlyDictionary<string, string> answers)
    {
        var payload = ClaudeProtocol.BuildAskUserQuestionAllowResponse(
            prompt.RequestId,
            prompt.RawInput,
            answers);
        return SendLineAsync(payload);
    }

    public Task SendAskUserQuestionCancelAsync(
        AskUserQuestionPromptItem prompt,
        string reason = "User cancelled the question prompt")
    {
        var payload = ClaudeProtocol.BuildPermissionDenyResponse(prompt.RequestId, reason);
        return SendLineAsync(payload);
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
                try
                {
                    process.StandardInput.Close();
                }
                catch
                {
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

    private async Task SendLineAsync(string json)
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

                RawLineReceived?.Invoke(line);

                var events = ClaudeProtocol.ParseStreamLine(line);
                foreach (var ev in events)
                {
                    EventReceived?.Invoke(ev);
                }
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

            var code = process.HasExited ? process.ExitCode : -1;
            Exited?.Invoke(code, RecentStderrText);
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

                lock (_stderrLock)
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
