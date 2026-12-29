using System.Diagnostics;
using System.Text;
using AiManager.Host;
using AiManager.Models;

namespace AiManager.Services;

public sealed class ClaudeAgentProcess : IAsyncDisposable
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly object _stderrLock = new();
    private readonly object _attachReplayLock = new();
    private readonly List<string> _recentStderr = [];
    private readonly Queue<string> _attachReplayQueue = new();
    private readonly AgentHostClient? _hostClient;
    private readonly string? _agentId;
    private Process? _process;
    private CancellationTokenSource? _cts;
    private Task? _stdoutTask;
    private Task? _stderrTask;
    private bool _isHostedRunning;
    private bool _isHostedSubscribed;
    private bool _isReplayingAttach;
    private bool _detached;
    private int _disposed;

    public ClaudeAgentProcess(AgentHostClient? hostClient = null, string? agentId = null)
    {
        _hostClient = hostClient;
        _agentId = agentId;
    }

    public bool IsRunning => _hostClient is not null ? _isHostedRunning : _process is { HasExited: false };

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
        string? model = null,
        string? effortLevel = null,
        bool noSessionPersistence = false,
        string? appendSystemPrompt = null,
        string? tools = null,
        string? allowedTools = null,
        IReadOnlyList<string>? additionalDirectories = null)
    {
        if (IsRunning)
        {
            return;
        }

        if (_hostClient is { IsConnected: true } && !string.IsNullOrWhiteSpace(_agentId))
        {
            SubscribeHostEvents();
            _detached = false;
            var args = new HostStartSessionArgs
            {
                AgentId = _agentId,
                ClaudePath = claudePath,
                WorkingDirectory = workingDirectory,
                ResumeSessionId = resumeSessionId,
                DisableHooks = disableHooks,
                ForkSession = forkSession,
                PermissionMode = permissionMode,
                ExtraEnvironment = extraEnvironment is { Count: > 0 }
                    ? new Dictionary<string, string>(extraEnvironment, StringComparer.Ordinal)
                    : null,
                EnableChrome = enableChrome,
                Model = model,
                EffortLevel = effortLevel,
                AdditionalDirectories = additionalDirectories is { Count: > 0 }
                    ? additionalDirectories.Where(d => !string.IsNullOrWhiteSpace(d)).Select(d => d.Trim()).ToList()
                    : null
            };
            try
            {
                var payload = await _hostClient.StartSessionAsync(args).ConfigureAwait(false);
                _isHostedRunning = payload.IsRunning;
            }
            catch
            {
                UnsubscribeHostEvents();
                throw;
            }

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
        psi.ArgumentList.Add("--include-partial-messages");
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

        if (!string.IsNullOrWhiteSpace(effortLevel))
        {
            var normalizedEffort = effortLevel.Trim().ToLowerInvariant();
            if (normalizedEffort is not ("auto" or "default"))
            {
                psi.ArgumentList.Add("--effort");
                psi.ArgumentList.Add(normalizedEffort);
            }
        }

        psi.ArgumentList.Add("--forward-subagent-text");

        if (disableHooks)
        {
            psi.ArgumentList.Add("--settings");
            psi.ArgumentList.Add("""{"disableAllHooks":true,"terminalProgressBarEnabled":false}""");
        }

        if (additionalDirectories is { Count: > 0 })
        {
            foreach (var dir in additionalDirectories)
            {
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    psi.ArgumentList.Add("--add-dir");
                    psi.ArgumentList.Add(dir.Trim());
                }
            }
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

        if (noSessionPersistence)
        {
            psi.ArgumentList.Add("--no-session-persistence");
        }

        if (!string.IsNullOrWhiteSpace(appendSystemPrompt))
        {
            psi.ArgumentList.Add("--append-system-prompt");
            psi.ArgumentList.Add(appendSystemPrompt);
        }

        if (tools is not null)
        {
            psi.ArgumentList.Add("--tools");
            psi.ArgumentList.Add(tools);
        }

        if (!string.IsNullOrWhiteSpace(allowedTools))
        {
            psi.ArgumentList.Add("--allowedTools");
            psi.ArgumentList.Add(allowedTools);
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

        try
        {
            var initRequestId = $"init_{Guid.NewGuid():N}";
            await SendLineAsync(ClaudeProtocol.BuildInitializeRequest(initRequestId)).ConfigureAwait(false);
        }
        catch
        {
            await StopAsync().ConfigureAwait(false);
            throw;
        }
    }

    public void Attach(HostAttachPayload payload, bool replayBufferedLines = true)
    {
        if (_hostClient is null || string.IsNullOrWhiteSpace(_agentId))
        {
            return;
        }

        _detached = false;
        if (replayBufferedLines)
        {
            lock (_attachReplayLock)
            {
                _attachReplayQueue.Clear();
                _isReplayingAttach = true;
            }
        }

        SubscribeHostEvents();
        _isHostedRunning = payload.IsRunning;

        if (!string.IsNullOrWhiteSpace(payload.RecentStderr))
        {
            lock (_stderrLock)
            {
                _recentStderr.Clear();
                foreach (var errLine in payload.RecentStderr.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
                {
                    _recentStderr.Add(errLine);
                }
            }
        }

        if (!replayBufferedLines)
        {
            return;
        }

        try
        {
            foreach (var line in payload.BufferedLines)
            {
                DispatchRawLine(line);
            }
        }
        finally
        {
            while (true)
            {
                string? queued = null;
                lock (_attachReplayLock)
                {
                    if (_attachReplayQueue.Count > 0)
                    {
                        queued = _attachReplayQueue.Dequeue();
                    }
                    else
                    {
                        _isReplayingAttach = false;
                    }
                }

                if (queued is null)
                {
                    break;
                }

                DispatchRawLine(queued);
            }
        }
    }

    public void Detach()
    {
        _detached = true;
        _isHostedRunning = false;
        UnsubscribeHostEvents();
    }

    public Task SendUserMessageAsync(string text)
    {
        return SendLineAsync(ClaudeProtocol.BuildUserMessage(text), userMessageText: text);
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

    public Task SendSilentEffortAsync(string effortLevel)
    {
        var payload = ClaudeProtocol.BuildUserMessage($"/effort {effortLevel.Trim().ToLowerInvariant()}");
        return SendLineAsync(payload);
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
        return SendLineAsync(payload, resolvedRequestId: prompt.RequestId);
    }

    public Task SendPermissionDenyAsync(PermissionPromptItem prompt, string reason = "User denied permission")
    {
        var payload = ClaudeProtocol.BuildPermissionDenyResponse(prompt.RequestId, reason);
        return SendLineAsync(payload, resolvedRequestId: prompt.RequestId);
    }

    public Task SendAskUserQuestionResponseAsync(
        AskUserQuestionPromptItem prompt,
        IReadOnlyDictionary<string, string> answers)
    {
        var payload = ClaudeProtocol.BuildAskUserQuestionAllowResponse(
            prompt.RequestId,
            prompt.RawInput,
            answers);
        return SendLineAsync(payload, resolvedRequestId: prompt.RequestId);
    }

    public Task SendAskUserQuestionCancelAsync(
        AskUserQuestionPromptItem prompt,
        string reason = "User cancelled the question prompt")
    {
        var payload = ClaudeProtocol.BuildPermissionDenyResponse(prompt.RequestId, reason);
        return SendLineAsync(payload, resolvedRequestId: prompt.RequestId);
    }

    public async Task StopAsync()
    {
        if (_hostClient is not null)
        {
            UnsubscribeHostEvents();
            var wasRunning = _isHostedRunning;
            _isHostedRunning = false;
            if (wasRunning && _hostClient.IsConnected && !string.IsNullOrWhiteSpace(_agentId))
            {
                try
                {
                    await _hostClient.StopSessionAsync(_agentId).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            return;
        }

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

        if (!_detached)
        {
            await StopAsync().ConfigureAwait(false);
        }
        else
        {
            UnsubscribeHostEvents();
        }

        _writeLock.Dispose();
    }

    private async Task SendLineAsync(
        string json,
        string? userMessageText = null,
        string? resolvedRequestId = null)
    {
        if (_hostClient is not null)
        {
            if (!_isHostedRunning || !_hostClient.IsConnected || string.IsNullOrWhiteSpace(_agentId))
            {
                throw new InvalidOperationException("Claude hosted process is not running.");
            }

            await _hostClient.SendLineAsync(_agentId, json, userMessageText, resolvedRequestId).ConfigureAwait(false);
            return;
        }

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
        HostedClaudeSession.SanitizeChildEnvironment(environment);
    }

    private void SubscribeHostEvents()
    {
        if (_hostClient is null || _isHostedSubscribed)
        {
            return;
        }

        _hostClient.RawLineReceived += OnHostRawLine;
        _hostClient.SessionExited += OnHostSessionExited;
        _hostClient.HostShuttingDown += OnHostClosed;
        _hostClient.Disconnected += OnHostClosed;
        _isHostedSubscribed = true;
    }

    private void UnsubscribeHostEvents()
    {
        if (_hostClient is null || !_isHostedSubscribed)
        {
            return;
        }

        _hostClient.RawLineReceived -= OnHostRawLine;
        _hostClient.SessionExited -= OnHostSessionExited;
        _hostClient.HostShuttingDown -= OnHostClosed;
        _hostClient.Disconnected -= OnHostClosed;
        _isHostedSubscribed = false;
    }

    private void OnHostRawLine(string agentId, string line)
    {
        if (!string.Equals(agentId, _agentId, StringComparison.Ordinal))
        {
            return;
        }

        lock (_attachReplayLock)
        {
            if (_isReplayingAttach)
            {
                _attachReplayQueue.Enqueue(line);
                return;
            }
        }

        DispatchRawLine(line);
    }

    private void DispatchRawLine(string line)
    {
        RawLineReceived?.Invoke(line);
        var events = ClaudeProtocol.ParseStreamLine(line);
        foreach (var ev in events)
        {
            EventReceived?.Invoke(ev);
        }
    }

    private void OnHostSessionExited(string agentId, int exitCode, string? stderr)
    {
        if (!string.Equals(agentId, _agentId, StringComparison.Ordinal))
        {
            return;
        }

        _isHostedRunning = false;
        UnsubscribeHostEvents();
        Exited?.Invoke(exitCode, stderr);
    }

    private void OnHostClosed()
    {
        _isHostedRunning = false;
        UnsubscribeHostEvents();
    }
}
