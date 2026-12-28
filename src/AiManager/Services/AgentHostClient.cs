using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using AiManager.Host;

namespace AiManager.Services;

public sealed class AgentHostClient : IAsyncDisposable
{
    private readonly ConcurrentDictionary<string, TaskCompletionSource<HostMessage>> _pending = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private Socket? _socket;
    private NetworkStream? _stream;
    private StreamWriter? _writer;
    private CancellationTokenSource? _cts;
    private Task? _readTask;
    private int _disposed;

    public string ClientId { get; } = Guid.NewGuid().ToString("N");
    public string SocketPath { get; private set; } = string.Empty;
    public bool IsConnected { get; private set; }
    public int? HostPid { get; private set; }
    public int ActiveSessionCount { get; private set; }

    public event Action<string, string?>? SessionStarted;
    public event Action<string, string>? RawLineReceived;
    public event Action<string, string?, HostBufferedStdinEvent>? StdinEventReceived;
    public event Action<string, int, string?>? SessionExited;
    public event Action<string?>? AgentsChanged;
    public event Action? HostShuttingDown;
    public event Action? Disconnected;

    public async Task<bool> ConnectOrStartAsync(string? socketPathOverride = null, bool autoStartHost = true)
    {
        var socketPath = string.IsNullOrWhiteSpace(socketPathOverride)
            ? HostPaths.GetDefaultSocketPath()
            : socketPathOverride;
        SocketPath = socketPath;

        if (await TryConnectAndPingAsync(socketPath).ConfigureAwait(false))
        {
            return true;
        }

        if (!autoStartHost)
        {
            return false;
        }

        var hostExe = HostPaths.ResolveHostExecutablePath();
        if (string.IsNullOrWhiteSpace(hostExe) || !File.Exists(hostExe))
        {
            return false;
        }

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = hostExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden,
                RedirectStandardInput = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("--socket");
            psi.ArgumentList.Add(socketPath);
            using var proc = Process.Start(psi);
            if (proc is null)
            {
                return false;
            }

            try { proc.StandardInput.Close(); } catch { }
            try { proc.StandardOutput.Close(); } catch { }
            try { proc.StandardError.Close(); } catch { }
        }
        catch
        {
            return false;
        }

        for (var i = 0; i < 60; i++)
        {
            await Task.Delay(50).ConfigureAwait(false);
            if (await TryConnectAndPingAsync(socketPath).ConfigureAwait(false))
            {
                return true;
            }
        }

        return false;
    }

    public async Task<bool> PingAsync()
    {
        try
        {
            var resp = await SendRequestAsync(new HostRequest
            {
                Action = "ping"
            }, TimeSpan.FromSeconds(3)).ConfigureAwait(false);
            return resp.Ok;
        }
        catch
        {
            return false;
        }
    }

    public async Task<List<HostSessionSummary>> ListSessionsAsync()
    {
        var resp = await SendRequestAsync(new HostRequest
        {
            Action = "list_sessions"
        }, TimeSpan.FromSeconds(10)).ConfigureAwait(false);

        if (!resp.Ok)
        {
            throw new InvalidOperationException(resp.Error ?? "Failed to list hosted sessions.");
        }

        return resp.Sessions ?? [];
    }

    public async Task<HostAttachPayload> StartSessionAsync(HostStartSessionArgs args)
    {
        var resp = await SendRequestAsync(new HostRequest
        {
            Action = "start_session",
            AgentId = args.AgentId,
            StartArgs = args
        }, TimeSpan.FromSeconds(30)).ConfigureAwait(false);

        if (!resp.Ok || resp.Attach is null)
        {
            throw new InvalidOperationException(resp.Error ?? "Failed to start hosted session.");
        }

        return resp.Attach;
    }

    public async Task<HostAttachPayload?> AttachSessionAsync(string agentId)
    {
        var resp = await SendRequestAsync(new HostRequest
        {
            Action = "attach_session",
            AgentId = agentId
        }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        return resp.Ok ? resp.Attach : null;
    }

    public async Task SendLineAsync(
        string agentId,
        string line,
        string? userMessageText = null,
        string? resolvedRequestId = null)
    {
        var resp = await SendRequestAsync(new HostRequest
        {
            Action = "send_line",
            AgentId = agentId,
            Line = line,
            UserMessageText = userMessageText,
            ResolvedRequestId = resolvedRequestId
        }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        if (!resp.Ok)
        {
            throw new InvalidOperationException(resp.Error ?? "Failed to send message to hosted session.");
        }
    }

    public async Task StopSessionAsync(string agentId)
    {
        if (!IsConnected)
        {
            return;
        }

        var resp = await SendRequestAsync(new HostRequest
        {
            Action = "stop_session",
            AgentId = agentId
        }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);

        if (!resp.Ok)
        {
            throw new InvalidOperationException(resp.Error ?? "Failed to stop hosted session.");
        }
    }

    public async Task NotifyAgentsChangedAsync()
    {
        if (!IsConnected)
        {
            return;
        }

        try
        {
            await SendRequestAsync(new HostRequest
            {
                Action = "notify_agents_changed"
            }, TimeSpan.FromSeconds(5)).ConfigureAwait(false);
        }
        catch
        {
        }
    }

    public async Task ShutdownHostAsync()
    {
        if (!IsConnected)
        {
            return;
        }

        try
        {
            await SendRequestAsync(new HostRequest
            {
                Action = "shutdown_host"
            }, TimeSpan.FromSeconds(15)).ConfigureAwait(false);
        }
        catch
        {
        }

        await DisconnectAsync().ConfigureAwait(false);
    }

    public async Task DisconnectAsync()
    {
        IsConnected = false;

        try
        {
            _cts?.Cancel();
        }
        catch
        {
        }

        DisposeTransport();

        if (_readTask is not null)
        {
            try
            {
                await _readTask.ConfigureAwait(false);
            }
            catch
            {
            }

            _readTask = null;
        }

        _cts?.Dispose();
        _cts = null;
        FailAllPending("Disconnected from host.");
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await DisconnectAsync().ConfigureAwait(false);
        _writeLock.Dispose();
    }

    private async Task<bool> TryConnectAndPingAsync(string socketPath)
    {
        if (!File.Exists(socketPath))
        {
            return false;
        }

        if (_socket is not null || _readTask is not null)
        {
            await DisconnectAsync().ConfigureAwait(false);
        }

        Socket? socket = null;
        NetworkStream? stream = null;
        StreamWriter? writer = null;

        try
        {
            socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var connectCts = new CancellationTokenSource(500);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), connectCts.Token).ConfigureAwait(false);

            stream = new NetworkStream(socket, ownsSocket: true);
            writer = new StreamWriter(stream, new UTF8Encoding(false)) { AutoFlush = true };

            _socket = socket;
            _stream = stream;
            _writer = writer;
            _cts = new CancellationTokenSource();
            IsConnected = true;
            _readTask = Task.Run(() => ReadLoopAsync(stream, _cts.Token));

            if (await PingAsync().ConfigureAwait(false))
            {
                return true;
            }
        }
        catch
        {
            try { writer?.Dispose(); } catch { }
            try { stream?.Dispose(); } catch { }
            try { socket?.Dispose(); } catch { }
        }

        await DisconnectAsync().ConfigureAwait(false);
        return false;
    }

    private async Task<HostMessage> SendRequestAsync(HostRequest request, TimeSpan timeout)
    {
        var writer = _writer;
        if (!IsConnected || writer is null)
        {
            throw new InvalidOperationException("Not connected to agent host.");
        }

        request.RequestId = Guid.NewGuid().ToString("N");
        request.ClientId = ClientId;

        var tcs = new TaskCompletionSource<HostMessage>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[request.RequestId] = tcs;

        try
        {
            var json = JsonSerializer.Serialize(request, HostProtocol.JsonOptions);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await writer.WriteLineAsync(json).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }

            using var timeoutCts = new CancellationTokenSource(timeout);
            await using var reg = timeoutCts.Token.Register(() => tcs.TrySetCanceled(timeoutCts.Token));
            return await tcs.Task.ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(request.RequestId, out _);
        }
    }

    private async Task ReadLoopAsync(NetworkStream stream, CancellationToken ct)
    {
        var unexpectedDisconnect = false;
        try
        {
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    unexpectedDisconnect = !ct.IsCancellationRequested;
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                HostMessage? msg;
                try
                {
                    msg = JsonSerializer.Deserialize<HostMessage>(line, HostProtocol.JsonOptions);
                }
                catch
                {
                    continue;
                }

                if (msg is null)
                {
                    continue;
                }

                if (msg.HostPid.HasValue)
                {
                    HostPid = msg.HostPid.Value;
                }

                if (msg.ActiveSessionCount.HasValue)
                {
                    ActiveSessionCount = msg.ActiveSessionCount.Value;
                }

                if (string.Equals(msg.Kind, "response", StringComparison.Ordinal))
                {
                    if (!string.IsNullOrEmpty(msg.RequestId) &&
                        _pending.TryRemove(msg.RequestId, out var tcs))
                    {
                        tcs.TrySetResult(msg);
                    }

                    continue;
                }

                if (string.Equals(msg.Kind, "event", StringComparison.Ordinal))
                {
                    try
                    {
                        DispatchEvent(msg);
                    }
                    catch
                    {
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            unexpectedDisconnect = !ct.IsCancellationRequested;
        }

        if (unexpectedDisconnect)
        {
            IsConnected = false;
            DisposeTransport();
            FailAllPending("Host connection closed.");
            Disconnected?.Invoke();
        }
    }

    private void DispatchEvent(HostMessage msg)
    {
        switch (msg.EventType)
        {
            case "session_started":
                if (!string.IsNullOrWhiteSpace(msg.AgentId))
                {
                    SessionStarted?.Invoke(msg.AgentId, msg.SourceClientId);
                }
                break;

            case "raw_line":
                if (!string.IsNullOrWhiteSpace(msg.AgentId) && msg.Line is not null)
                {
                    RawLineReceived?.Invoke(msg.AgentId, msg.Line);
                }
                break;

            case "stdin_event":
                if (!string.IsNullOrWhiteSpace(msg.AgentId) && msg.StdinEvent is not null)
                {
                    StdinEventReceived?.Invoke(msg.AgentId, msg.SourceClientId, msg.StdinEvent);
                }
                break;

            case "session_exited":
                if (!string.IsNullOrWhiteSpace(msg.AgentId))
                {
                    SessionExited?.Invoke(msg.AgentId, msg.ExitCode ?? 0, msg.Stderr);
                }
                break;

            case "agents_changed":
                AgentsChanged?.Invoke(msg.SourceClientId);
                break;

            case "host_shutting_down":
                IsConnected = false;
                HostShuttingDown?.Invoke();
                break;
        }
    }

    private void DisposeTransport()
    {
        try { _writer?.Dispose(); } catch { }
        try { _stream?.Dispose(); } catch { }
        try { _socket?.Dispose(); } catch { }
        _writer = null;
        _stream = null;
        _socket = null;
    }

    private void FailAllPending(string reason)
    {
        foreach (var kv in _pending)
        {
            if (_pending.TryRemove(kv.Key, out var tcs))
            {
                tcs.TrySetException(new InvalidOperationException(reason));
            }
        }
    }
}
