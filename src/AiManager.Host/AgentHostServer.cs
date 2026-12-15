using System.Collections.Concurrent;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace AiManager.Host;

public sealed class AgentHostServer : IAsyncDisposable
{
    private sealed class ClientConnection : IAsyncDisposable
    {
        private readonly Socket _socket;
        private readonly StreamWriter _writer;
        private readonly SemaphoreSlim _writeLock = new(1, 1);

        public ClientConnection(Socket socket)
        {
            _socket = socket;
            Id = Guid.NewGuid().ToString("N");
            Stream = new NetworkStream(socket, ownsSocket: true);
            _writer = new StreamWriter(Stream, new UTF8Encoding(false)) { AutoFlush = true };
        }

        public string Id { get; }
        public NetworkStream Stream { get; }
        public string? ReportedClientId { get; set; }

        public async Task SendAsync(HostMessage message)
        {
            var json = JsonSerializer.Serialize(message, HostProtocol.JsonOptions);
            await _writeLock.WaitAsync().ConfigureAwait(false);
            try
            {
                await _writer.WriteLineAsync(json).ConfigureAwait(false);
            }
            finally
            {
                _writeLock.Release();
            }
        }

        public async ValueTask DisposeAsync()
        {
            try
            {
                _writer.Dispose();
            }
            catch
            {
            }

            try
            {
                Stream.Dispose();
            }
            catch
            {
            }

            try
            {
                _socket.Dispose();
            }
            catch
            {
            }

            _writeLock.Dispose();
            await Task.CompletedTask;
        }
    }

    private readonly string _socketPath;
    private readonly ConcurrentDictionary<string, HostedClaudeSession> _sessions = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ClientConnection> _clients = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly TaskCompletionSource _shutdownTcs = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private Socket? _listener;
    private CancellationTokenSource? _cts;
    private Task? _acceptTask;
    private int _stopping;
    private int _disposed;

    public AgentHostServer(string socketPath)
    {
        _socketPath = socketPath;
    }

    public string SocketPath => _socketPath;
    public Task ShutdownTask => _shutdownTcs.Task;
    public int ActiveSessionCount => _sessions.Values.Count(s => s.IsRunning);

    public async Task StartAsync()
    {
        if (_listener is not null)
        {
            return;
        }

        var parentDir = Path.GetDirectoryName(_socketPath);
        if (!string.IsNullOrWhiteSpace(parentDir))
        {
            Directory.CreateDirectory(parentDir);
        }

        if (File.Exists(_socketPath))
        {
            if (await IsSocketAliveAsync(_socketPath).ConfigureAwait(false))
            {
                throw new InvalidOperationException("Host already running");
            }

            try
            {
                File.Delete(_socketPath);
            }
            catch
            {
            }
        }

        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        listener.Bind(new UnixDomainSocketEndPoint(_socketPath));
        listener.Listen(32);

        if (!OperatingSystem.IsWindows())
        {
            try
            {
                File.SetUnixFileMode(_socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
            }
        }

        _listener = listener;
        _cts = new CancellationTokenSource();
        _acceptTask = Task.Run(() => AcceptLoopAsync(listener, _cts.Token));
    }

    public async Task StopAsync()
    {
        if (Interlocked.Exchange(ref _stopping, 1) != 0)
        {
            await _shutdownTcs.Task.ConfigureAwait(false);
            return;
        }

        try
        {
            await BroadcastAsync(new HostMessage
            {
                Kind = "event",
                EventType = "host_shutting_down",
                HostPid = Environment.ProcessId,
                ProtocolVersion = HostProtocol.ProtocolVersion,
                ActiveSessionCount = 0
            }, excludeConnectionId: null).ConfigureAwait(false);
        }
        catch
        {
        }

        try
        {
            _cts?.Cancel();
        }
        catch
        {
        }

        try
        {
            _listener?.Dispose();
        }
        catch
        {
        }

        _listener = null;

        if (_acceptTask is not null)
        {
            try
            {
                await _acceptTask.ConfigureAwait(false);
            }
            catch
            {
            }
        }

        var stopTasks = _sessions.Values.Select(async s =>
        {
            try
            {
                s.RawLineReceived -= OnSessionRawLine;
                s.Exited -= OnSessionExited;
                await s.StopAsync().ConfigureAwait(false);
                await s.DisposeAsync().ConfigureAwait(false);
            }
            catch
            {
            }
        }).ToList();
        await Task.WhenAll(stopTasks).ConfigureAwait(false);
        _sessions.Clear();

        var clientDisposeTasks = _clients.Values.Select(async c => await c.DisposeAsync().ConfigureAwait(false)).ToList();
        await Task.WhenAll(clientDisposeTasks).ConfigureAwait(false);
        _clients.Clear();

        try
        {
            if (File.Exists(_socketPath))
            {
                File.Delete(_socketPath);
            }
        }
        catch
        {
        }

        _cts?.Dispose();
        _cts = null;
        _shutdownTcs.TrySetResult();
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await StopAsync().ConfigureAwait(false);
        _lifecycleLock.Dispose();
    }

    private async Task AcceptLoopAsync(Socket listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            Socket clientSocket;
            try
            {
                clientSocket = await listener.AcceptAsync(ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }

                await Task.Delay(50, ct).ConfigureAwait(false);
                continue;
            }

            var conn = new ClientConnection(clientSocket);
            _clients[conn.Id] = conn;
            _ = Task.Run(() => HandleClientLoopAsync(conn, ct), CancellationToken.None);
        }
    }

    private async Task HandleClientLoopAsync(ClientConnection conn, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(conn.Stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
            while (!ct.IsCancellationRequested)
            {
                var line = await reader.ReadLineAsync(ct).ConfigureAwait(false);
                if (line is null)
                {
                    break;
                }

                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                HostRequest? req;
                try
                {
                    req = JsonSerializer.Deserialize<HostRequest>(line, HostProtocol.JsonOptions);
                }
                catch
                {
                    continue;
                }

                if (req is null)
                {
                    continue;
                }

                if (!string.IsNullOrWhiteSpace(req.ClientId))
                {
                    conn.ReportedClientId = req.ClientId;
                }

                var response = await DispatchRequestAsync(conn, req).ConfigureAwait(false);
                await conn.SendAsync(response).ConfigureAwait(false);

                if (string.Equals(req.Action, "shutdown_host", StringComparison.Ordinal))
                {
                    _ = Task.Run(StopAsync);
                    break;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
        finally
        {
            _clients.TryRemove(conn.Id, out _);
            await conn.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<HostMessage> DispatchRequestAsync(ClientConnection conn, HostRequest req)
    {
        try
        {
            switch (req.Action)
            {
                case "ping":
                    return MakeOk(req.RequestId);

                case "list_sessions":
                    return MakeOk(req.RequestId, msg =>
                    {
                        msg.Sessions = _sessions.Values.Select(s => s.GetSummary()).ToList();
                    });

                case "start_session":
                {
                    var args = req.StartArgs;
                    if (args is null || string.IsNullOrWhiteSpace(args.AgentId))
                    {
                        return MakeError(req.RequestId, "Missing agentId.");
                    }

                    HostedClaudeSession session;
                    bool alreadyRunning;
                    await _lifecycleLock.WaitAsync().ConfigureAwait(false);
                    try
                    {
                        if (_sessions.TryGetValue(args.AgentId, out var existing) && existing.IsRunning)
                        {
                            session = existing;
                            alreadyRunning = true;
                        }
                        else
                        {
                            if (existing is not null)
                            {
                                existing.RawLineReceived -= OnSessionRawLine;
                                existing.Exited -= OnSessionExited;
                                await existing.DisposeAsync().ConfigureAwait(false);
                            }

                            session = new HostedClaudeSession(args.AgentId, args.WorkingDirectory);
                            session.RawLineReceived += OnSessionRawLine;
                            session.Exited += OnSessionExited;
                            _sessions[args.AgentId] = session;
                            alreadyRunning = false;
                            await session.StartAsync(args).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        _lifecycleLock.Release();
                    }

                    if (!alreadyRunning)
                    {
                        _ = BroadcastAsync(new HostMessage
                        {
                            Kind = "event",
                            EventType = "session_started",
                            AgentId = session.AgentId,
                            SourceClientId = conn.ReportedClientId ?? conn.Id,
                            HostPid = Environment.ProcessId,
                            ProtocolVersion = HostProtocol.ProtocolVersion,
                            ActiveSessionCount = ActiveSessionCount
                        }, excludeConnectionId: null);
                    }

                    return MakeOk(req.RequestId, msg =>
                    {
                        msg.AgentId = session.AgentId;
                        msg.Attach = session.GetAttachPayload();
                    });
                }

                case "attach_session":
                {
                    if (string.IsNullOrWhiteSpace(req.AgentId) ||
                        !_sessions.TryGetValue(req.AgentId, out var session))
                    {
                        return MakeError(req.RequestId, "Session not found.");
                    }

                    return MakeOk(req.RequestId, msg =>
                    {
                        msg.AgentId = session.AgentId;
                        msg.Attach = session.GetAttachPayload();
                    });
                }

                case "send_line":
                {
                    if (string.IsNullOrWhiteSpace(req.AgentId) ||
                        string.IsNullOrEmpty(req.Line) ||
                        !_sessions.TryGetValue(req.AgentId, out var session))
                    {
                        return MakeError(req.RequestId, "Session not found.");
                    }

                    var stdinEvent = await session.SendLineAsync(
                        req.Line,
                        req.UserMessageText,
                        req.ResolvedRequestId).ConfigureAwait(false);

                    if (stdinEvent is not null)
                    {
                        _ = BroadcastAsync(new HostMessage
                        {
                            Kind = "event",
                            EventType = "stdin_event",
                            AgentId = session.AgentId,
                            SourceClientId = conn.ReportedClientId ?? conn.Id,
                            StdinEvent = stdinEvent,
                            HostPid = Environment.ProcessId,
                            ProtocolVersion = HostProtocol.ProtocolVersion,
                            ActiveSessionCount = ActiveSessionCount
                        }, excludeConnectionId: conn.Id);
                    }

                    return MakeOk(req.RequestId);
                }

                case "stop_session":
                {
                    if (string.IsNullOrWhiteSpace(req.AgentId) ||
                        !_sessions.TryRemove(req.AgentId, out var session))
                    {
                        return MakeOk(req.RequestId);
                    }

                    session.RawLineReceived -= OnSessionRawLine;
                    session.Exited -= OnSessionExited;
                    await session.StopAsync().ConfigureAwait(false);
                    var summary = session.GetSummary();
                    await session.DisposeAsync().ConfigureAwait(false);

                    _ = BroadcastAsync(new HostMessage
                    {
                        Kind = "event",
                        EventType = "session_exited",
                        AgentId = req.AgentId,
                        ExitCode = summary.ExitCode ?? 0,
                        HostPid = Environment.ProcessId,
                        ProtocolVersion = HostProtocol.ProtocolVersion,
                        ActiveSessionCount = ActiveSessionCount
                    }, excludeConnectionId: null);

                    return MakeOk(req.RequestId);
                }

                case "notify_agents_changed":
                    _ = BroadcastAsync(new HostMessage
                    {
                        Kind = "event",
                        EventType = "agents_changed",
                        SourceClientId = conn.ReportedClientId ?? conn.Id,
                        HostPid = Environment.ProcessId,
                        ProtocolVersion = HostProtocol.ProtocolVersion,
                        ActiveSessionCount = ActiveSessionCount
                    }, excludeConnectionId: conn.Id);
                    return MakeOk(req.RequestId);

                case "shutdown_host":
                    return MakeOk(req.RequestId);

                default:
                    return MakeError(req.RequestId, $"Unknown action: {req.Action}");
            }
        }
        catch (Exception ex)
        {
            return MakeError(req.RequestId, ex.Message);
        }
    }

    private HostMessage MakeOk(string requestId, Action<HostMessage>? configure = null)
    {
        var msg = new HostMessage
        {
            Kind = "response",
            RequestId = requestId,
            Ok = true,
            HostPid = Environment.ProcessId,
            ProtocolVersion = HostProtocol.ProtocolVersion,
            ActiveSessionCount = ActiveSessionCount
        };
        configure?.Invoke(msg);
        return msg;
    }

    private HostMessage MakeError(string requestId, string error)
    {
        return new HostMessage
        {
            Kind = "response",
            RequestId = requestId,
            Ok = false,
            Error = error,
            HostPid = Environment.ProcessId,
            ProtocolVersion = HostProtocol.ProtocolVersion,
            ActiveSessionCount = ActiveSessionCount
        };
    }

    private void OnSessionRawLine(string agentId, string line)
    {
        _ = BroadcastAsync(new HostMessage
        {
            Kind = "event",
            EventType = "raw_line",
            AgentId = agentId,
            Line = line,
            HostPid = Environment.ProcessId,
            ProtocolVersion = HostProtocol.ProtocolVersion,
            ActiveSessionCount = ActiveSessionCount
        }, excludeConnectionId: null);
    }

    private void OnSessionExited(string agentId, int exitCode, string? stderr)
    {
        _ = BroadcastAsync(new HostMessage
        {
            Kind = "event",
            EventType = "session_exited",
            AgentId = agentId,
            ExitCode = exitCode,
            Stderr = stderr,
            HostPid = Environment.ProcessId,
            ProtocolVersion = HostProtocol.ProtocolVersion,
            ActiveSessionCount = ActiveSessionCount
        }, excludeConnectionId: null);
    }

    private async Task BroadcastAsync(HostMessage message, string? excludeConnectionId)
    {
        foreach (var (id, conn) in _clients)
        {
            if (excludeConnectionId is not null && string.Equals(id, excludeConnectionId, StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                await conn.SendAsync(message).ConfigureAwait(false);
            }
            catch
            {
            }
        }
    }

    private static async Task<bool> IsSocketAliveAsync(string socketPath)
    {
        try
        {
            using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            using var cts = new CancellationTokenSource(200);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(socketPath), cts.Token).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
