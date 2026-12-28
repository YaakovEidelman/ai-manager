using System.Collections.Concurrent;
using System.Text.Json;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class AgentHostTests
{
    private static (string Exe, List<string> Args) BuildPersistentEchoCommand()
    {
        if (OperatingSystem.IsWindows())
        {
            return (
                "powershell.exe",
                [
                    "-NoLogo",
                    "-NoProfile",
                    "-Command",
                    "[Console]::WriteLine('{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"mock-sess-1\",\"cwd\":\".\"}'); while(($l=[Console]::In.ReadLine()) -ne $null){ if($l){ [Console]::WriteLine($l) } }"
                ]);
        }

        return (
            "/bin/sh",
            [
                "-c",
                "printf '%s\\n' '{\"type\":\"system\",\"subtype\":\"init\",\"session_id\":\"mock-sess-1\",\"cwd\":\".\"}'; while IFS= read -r l; do [ -n \"$l\" ] && printf '%s\\n' \"$l\"; done"
            ]);
    }

    [Fact]
    public void HostPaths_ResolvesPlatformDefaultsAndExecutable()
    {
        var winSocket = HostPaths.GetDefaultSocketPath(
            isWindows: true,
            getEnv: k => k == "LOCALAPPDATA" ? @"C:\Users\alice\AppData\Local" : null,
            userProfile: @"C:\Users\alice");
        Assert.Equal(@"C:\Users\alice\AppData\Local\ai-manager\host.sock", winSocket);

        var tempRuntime = Path.Combine(Path.GetTempPath(), $"aim-rt-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRuntime);
        try
        {
            var linuxRuntimeSocket = HostPaths.GetDefaultSocketPath(
                isWindows: false,
                getEnv: k => k == "XDG_RUNTIME_DIR" ? tempRuntime : null,
                userProfile: "/home/alice");
            Assert.Equal(Path.Combine(tempRuntime, "ai-manager-host.sock"), linuxRuntimeSocket);
        }
        finally
        {
            Directory.Delete(tempRuntime, recursive: true);
        }

        var linuxFallbackSocket = HostPaths.GetDefaultSocketPath(
            isWindows: false,
            getEnv: k => k == "XDG_DATA_HOME" ? "/home/alice/.local/share-custom" : null,
            userProfile: "/home/alice");
        Assert.Equal(Path.Combine("/home/alice/.local/share-custom", "ai-manager", "host.sock"), linuxFallbackSocket);

        var fakeBinDir = Path.Combine(Path.GetTempPath(), $"aim-hostbin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(fakeBinDir);
        try
        {
            var exeName = OperatingSystem.IsWindows() ? "ai-manager-host.exe" : "ai-manager-host";
            var fakeExe = Path.Combine(fakeBinDir, exeName);
            File.WriteAllText(fakeExe, string.Empty);

            var resolved = HostPaths.ResolveHostExecutablePath(
                baseDirectory: fakeBinDir,
                isWindows: OperatingSystem.IsWindows());
            Assert.Equal(fakeExe, resolved);
        }
        finally
        {
            Directory.Delete(fakeBinDir, recursive: true);
        }
    }

    [Fact]
    public async Task AgentHostServer_SupportsMultiClientAttachReplaySurvivesDisconnectAndShutsDownCleanly()
    {
        var socketPath = Path.Combine(Path.GetTempPath(), $"aim-{Guid.NewGuid().ToString("N")[..8]}.sock");
        var workDir = Path.Combine(Path.GetTempPath(), $"aim-wd-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(workDir);

        await using var server = new AgentHostServer(socketPath);
        await using var client1 = new AgentHostClient();
        await using var client2 = new AgentHostClient();

        try
        {
            await server.StartAsync();
            Assert.True(await client1.ConnectOrStartAsync(socketPath, autoStartHost: false));
            Assert.True(await client1.PingAsync());
            Assert.Empty(await client1.ListSessionsAsync());

            var client1Lines = new ConcurrentQueue<string>();
            var client1LineSignal = new SemaphoreSlim(0);
            client1.RawLineReceived += (agentId, line) =>
            {
                if (agentId == "agent-1")
                {
                    client1Lines.Enqueue(line);
                    client1LineSignal.Release();
                }
            };

            var (cmdExe, cmdArgs) = BuildPersistentEchoCommand();
            var startAttach = await client1.StartSessionAsync(new HostStartSessionArgs
            {
                AgentId = "agent-1",
                ClaudePath = cmdExe,
                WorkingDirectory = workDir,
                RawCommandArgs = cmdArgs
            });
            Assert.True(startAttach.IsRunning);

            await WaitForLineAsync(client1LineSignal, client1Lines, line => line.Contains("mock-sess-1", StringComparison.Ordinal));

            var msg1 = JsonSerializer.Serialize(new { type = "assistant", uuid = "u1", message = new { role = "assistant", content = new[] { new { type = "text", text = "hello-one" } } } });
            await client1.SendLineAsync("agent-1", msg1, userMessageText: "prompt one");
            await WaitForLineAsync(client1LineSignal, client1Lines, line => line.Contains("hello-one", StringComparison.Ordinal));

            Assert.True(await client2.ConnectOrStartAsync(socketPath, autoStartHost: false));
            var listFrom2 = await client2.ListSessionsAsync();
            var summary = Assert.Single(listFrom2);
            Assert.Equal("agent-1", summary.AgentId);
            Assert.Equal("mock-sess-1", summary.ClaudeSessionId);
            Assert.True(summary.IsRunning);

            var attach2 = await client2.AttachSessionAsync("agent-1");
            Assert.NotNull(attach2);
            Assert.True(attach2!.IsRunning);
            Assert.Contains(attach2.BufferedLines, l => l.Contains("hello-one", StringComparison.Ordinal));
            Assert.Contains(attach2.BufferedStdinEvents, e => e.Kind == "user" && e.UserMessageText == "prompt one");

            var client2Lines = new ConcurrentQueue<string>();
            var client2LineSignal = new SemaphoreSlim(0);
            var client2AgentsChanged = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
            var client2HostShutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            client2.RawLineReceived += (agentId, line) =>
            {
                if (agentId == "agent-1")
                {
                    client2Lines.Enqueue(line);
                    client2LineSignal.Release();
                }
            };
            client2.AgentsChanged += src => client2AgentsChanged.TrySetResult(src);
            client2.HostShuttingDown += () => client2HostShutdown.TrySetResult();

            await client1.NotifyAgentsChangedAsync();
            var changedSrc = await client2AgentsChanged.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(client1.ClientId, changedSrc);

            await client1.DisconnectAsync();

            var listAfterDisconnect = await client2.ListSessionsAsync();
            Assert.True(Assert.Single(listAfterDisconnect).IsRunning);

            var msg2 = JsonSerializer.Serialize(new { type = "assistant", uuid = "u2", message = new { role = "assistant", content = new[] { new { type = "text", text = "hello-after-disconnect" } } } });
            await client2.SendLineAsync("agent-1", msg2, userMessageText: "prompt two");
            await WaitForLineAsync(client2LineSignal, client2Lines, line => line.Contains("hello-after-disconnect", StringComparison.Ordinal));

            await using var observerClient = new AgentHostClient();
            Assert.True(await observerClient.ConnectOrStartAsync(socketPath, autoStartHost: false));
            var observerHostShutdown = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            observerClient.HostShuttingDown += () => observerHostShutdown.TrySetResult();

            await client2.ShutdownHostAsync();
            await observerHostShutdown.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await server.ShutdownTask.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(File.Exists(socketPath));
        }
        finally
        {
            await server.StopAsync();
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }

            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MainViewModel_ReattachesToHostedSessionOnSecondWindowAndShutdownHostEndsSession()
    {
        var socketPath = Path.Combine(Path.GetTempPath(), $"aim-vm-{Guid.NewGuid().ToString("N")[..8]}.sock");
        var root = Path.Combine(Path.GetTempPath(), $"aim-vmroot-{Guid.NewGuid().ToString("N")[..8]}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);

        await using var server = new AgentHostServer(socketPath);
        await using var starterClient = new AgentHostClient();

        try
        {
            await server.StartAsync();

            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            store.SaveAgents(
            [
                new AgentRecord
                {
                    Id = "hosted-1",
                    Name = "hosted-chat",
                    WorkingDirectory = workDir,
                    Status = AgentStatus.Done,
                    UpdatedAtUtc = DateTimeOffset.UtcNow
                }
            ]);

            Assert.True(await starterClient.ConnectOrStartAsync(socketPath, autoStartHost: false));
            var starterLines = new ConcurrentQueue<string>();
            var starterLineSignal = new SemaphoreSlim(0);
            starterClient.RawLineReceived += (agentId, line) =>
            {
                if (agentId == "hosted-1")
                {
                    starterLines.Enqueue(line);
                    starterLineSignal.Release();
                }
            };

            var (cmdExe, cmdArgs) = BuildPersistentEchoCommand();
            await starterClient.StartSessionAsync(new HostStartSessionArgs
            {
                AgentId = "hosted-1",
                ClaudePath = cmdExe,
                WorkingDirectory = workDir,
                RawCommandArgs = cmdArgs
            });

            var replyLine = JsonSerializer.Serialize(new
            {
                type = "assistant",
                uuid = "a-live-1",
                message = new { role = "assistant", content = new[] { new { type = "text", text = "Recovered from background host" } } }
            });
            await starterClient.SendLineAsync("hosted-1", replyLine, userMessageText: "Run check");
            await WaitForLineAsync(starterLineSignal, starterLines, line => line.Contains("Recovered from background host", StringComparison.Ordinal));

            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm1 = new MainViewModel(store, catalog);
            await vm1.InitializeHostAsync(socketPath, autoStartHost: false);

            Assert.True(vm1.IsHostConnected);
            Assert.True(vm1.CanStopHost);
            Assert.Equal(1, vm1.HostActiveSessionCount);
            Assert.Equal("host on \u00b7 1 live", vm1.HostStatusText);

            var reattached1 = Assert.Single(vm1.WorkingAgents);
            Assert.Equal("hosted-1", reattached1.Id);
            Assert.True(reattached1.IsProcessRunning);
            Assert.Contains(reattached1.Items.OfType<UserMessageItem>(), u => u.Text == "Run check");
            Assert.Contains(reattached1.Items.OfType<AssistantMessageItem>(), a => a.Markdown.Contains("Recovered from background host"));

            await vm1.DisconnectWindowAsync();
            Assert.False(vm1.IsHostConnected);
            Assert.True(Assert.Single(await starterClient.ListSessionsAsync()).IsRunning);

            var vm2 = new MainViewModel(store, catalog);
            var exitedCalled = false;
            vm2.RequestAppExit += () => exitedCalled = true;
            await vm2.InitializeHostAsync(socketPath, autoStartHost: false);

            var reattached2 = Assert.Single(vm2.WorkingAgents);
            Assert.True(reattached2.IsProcessRunning);

            await vm2.ShutdownHostAndQuitAsync();
            Assert.True(exitedCalled);
            Assert.False(vm2.IsHostConnected);
            await server.ShutdownTask.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            await server.StopAsync();
            if (File.Exists(socketPath))
            {
                File.Delete(socketPath);
            }

            await Task.Delay(50);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AttachToHostSession_PreservesViewedStateAndSkipsSlashCommandsOnReplay()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"aim-reattach-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var transcriptPath = Path.Combine(tempRoot, "sess-1.jsonl");
            var t0 = DateTimeOffset.UtcNow.AddMinutes(-5);
            var t1 = t0.AddSeconds(10);
            var t2 = t0.AddSeconds(20);
            var t3 = t0.AddSeconds(30);

            var lines = new[]
            {
                JsonSerializer.Serialize(new { type = "user", uuid = "u-2", timestamp = t1, message = new { role = "user", content = "hello" } }),
                JsonSerializer.Serialize(new { type = "assistant", uuid = "a-2", timestamp = t2, message = new { role = "assistant", content = new[] { new { type = "text", text = "hi there" } } } }),
                JsonSerializer.Serialize(new { type = "user", uuid = "u-compact", timestamp = t2.AddSeconds(5), message = new { role = "user", content = "<command-name>/compact</command-name>" } }),
                JsonSerializer.Serialize(new { type = "system", subtype = "compact_boundary", uuid = "cb-1", timestamp = t3 }),
                JsonSerializer.Serialize(new { type = "user", uuid = "cs-1", isCompactSummary = true, timestamp = t3, message = new { role = "user", content = "This session is being continued from a previous conversation that ran out of context. Summary here." } })
            };
            File.WriteAllLines(transcriptPath, lines);

            var record = new AgentRecord
            {
                Id = "a-viewed",
                Name = "viewed",
                WorkingDirectory = tempRoot,
                SessionId = "sess-1",
                Status = AgentStatus.Done,
                IsViewed = true,
                UpdatedAtUtc = t3.AddSeconds(5)
            };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());
            agent.LoadTranscriptFromPath(transcriptPath);
            agent.IsSelected = false;

            var turnResultLine = JsonSerializer.Serialize(new
            {
                type = "result",
                subtype = "success",
                is_error = false,
                session_id = "sess-1",
                terminal_reason = "end_turn"
            });

            var payload = new HostAttachPayload
            {
                AgentId = "a-viewed",
                ClaudeSessionId = "sess-1",
                IsRunning = true,
                BufferedLines = [lines[0], lines[1], lines[3], lines[4], turnResultLine],
                BufferedStdinEvents =
                [
                    new HostBufferedStdinEvent { Kind = "user", UserMessageText = "old pre-clear", TimestampUtc = t0 },
                    new HostBufferedStdinEvent { Kind = "user", UserMessageText = "/clear", TimestampUtc = t0.AddSeconds(5) },
                    new HostBufferedStdinEvent { Kind = "user", UserMessageText = "hello", TimestampUtc = t1 },
                    new HostBufferedStdinEvent { Kind = "user", UserMessageText = "/compact", TimestampUtc = t2.AddSeconds(5) }
                ]
            };

            await using var hostClient = new AgentHostClient();
            agent.AttachToHostSession(hostClient, payload);

            Assert.Equal(AgentStatus.Done, agent.Status);
            Assert.True(agent.IsViewed);
            Assert.True(agent.Record.IsViewed);
            Assert.DoesNotContain(agent.Items.OfType<UserMessageItem>(), m => m.Text.Contains("/compact", StringComparison.Ordinal));
            Assert.DoesNotContain(agent.Items.OfType<UserMessageItem>(), m => m.Text.Contains("old pre-clear", StringComparison.Ordinal));
            Assert.IsType<CompactSummaryItem>(agent.Items[^1]);

            var unfinishedRecord = new AgentRecord
            {
                Id = "a-was-working",
                Name = "working-before",
                WorkingDirectory = tempRoot,
                SessionId = "sess-1",
                Status = AgentStatus.Working,
                IsViewed = false,
                UpdatedAtUtc = t1
            };
            var unfinishedAgent = new AgentViewModel(unfinishedRecord, _ => { }, _ => { }, a => a());
            unfinishedAgent.LoadTranscriptFromPath(transcriptPath);
            unfinishedAgent.IsSelected = false;

            unfinishedAgent.AttachToHostSession(hostClient, payload);
            Assert.Equal(AgentStatus.Done, unfinishedAgent.Status);
            Assert.False(unfinishedAgent.IsViewed);

            var inflightRecord = new AgentRecord
            {
                Id = "a-inflight",
                Name = "inflight",
                WorkingDirectory = tempRoot,
                SessionId = "sess-1",
                Status = AgentStatus.Done,
                IsViewed = true,
                UpdatedAtUtc = t3.AddSeconds(5)
            };
            var inflightAgent = new AgentViewModel(inflightRecord, _ => { }, _ => { }, a => a());
            inflightAgent.LoadTranscriptFromPath(transcriptPath);
            inflightAgent.IsSelected = false;

            var tNew = t3.AddSeconds(10);
            var inflightPayload = new HostAttachPayload
            {
                AgentId = "a-inflight",
                ClaudeSessionId = "sess-1",
                IsRunning = true,
                BufferedLines = [lines[0], lines[1]],
                BufferedStdinEvents =
                [
                    new HostBufferedStdinEvent { Kind = "user", UserMessageText = "hello", TimestampUtc = t1 },
                    new HostBufferedStdinEvent { Kind = "user", UserMessageText = "brand new prompt", TimestampUtc = tNew }
                ]
            };

            inflightAgent.AttachToHostSession(hostClient, inflightPayload);
            Assert.Equal(AgentStatus.Working, inflightAgent.Status);
            Assert.False(inflightAgent.IsViewed);
            var lastUser = Assert.IsType<UserMessageItem>(inflightAgent.Items[^1]);
            Assert.Equal("brand new prompt", lastUser.Text);
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void ApplyRemoteStdinEvent_HandlesSlashCommandsAndClearCleanly()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-rem", Name = "remote", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            a => a());

        agent.ApplyRemoteStdinEvent(new HostBufferedStdinEvent
        {
            Kind = "user",
            UserMessageText = "first message",
            TimestampUtc = DateTimeOffset.UtcNow
        });
        Assert.IsType<UserMessageItem>(agent.Items[^1]);
        Assert.Equal(AgentStatus.Working, agent.Status);

        agent.ApplyRemoteStdinEvent(new HostBufferedStdinEvent
        {
            Kind = "user",
            UserMessageText = "/compact focus on code",
            TimestampUtc = DateTimeOffset.UtcNow
        });
        var slashItem = Assert.IsType<SlashCommandItem>(agent.Items[^1]);
        Assert.Equal("/compact", slashItem.CommandName);
        Assert.Equal("focus on code", slashItem.Arguments);
        Assert.DoesNotContain(agent.Items.OfType<UserMessageItem>(), m => m.Text.Contains("/compact", StringComparison.Ordinal));

        agent.ApplyRemoteStdinEvent(new HostBufferedStdinEvent
        {
            Kind = "user",
            UserMessageText = "/clear",
            TimestampUtc = DateTimeOffset.UtcNow
        });
        Assert.Empty(agent.Items);
    }

    [Fact]
    public void ClaudeProtocol_ParseStreamLine_ParsesInterruptControlResponses()
    {
        var okNoInner = """{"type":"control_response","response":{"subtype":"success","request_id":"int_abc123"}}""";
        var okEmptyInner = """{"type":"control_response","response":{"subtype":"success","request_id":"int_def456","response":{}}}""";
        var errResp = """{"type":"control_response","response":{"subtype":"error","request_id":"int_err789","error":"no active turn"}}""";

        var ev1 = Assert.Single(ClaudeProtocol.ParseStreamLine(okNoInner).OfType<InterruptAcknowledgedEvent>());
        Assert.Equal("int_abc123", ev1.RequestId);
        Assert.False(ev1.IsError);

        var ev2 = Assert.Single(ClaudeProtocol.ParseStreamLine(okEmptyInner).OfType<InterruptAcknowledgedEvent>());
        Assert.Equal("int_def456", ev2.RequestId);
        Assert.False(ev2.IsError);

        var ev3 = Assert.Single(ClaudeProtocol.ParseStreamLine(errResp).OfType<InterruptAcknowledgedEvent>());
        Assert.Equal("int_err789", ev3.RequestId);
        Assert.True(ev3.IsError);
        Assert.Equal("no active turn", ev3.ErrorMessage);
    }

    [Fact]
    public async Task AttachToHostSession_IgnoresBackgroundSubagentActivityAfterParentTurnResultAndKeepsParentActivity()
    {
        var now = DateTimeOffset.UtcNow;
        var parentResult = JsonSerializer.Serialize(new
        {
            type = "result",
            subtype = "success",
            is_error = false,
            session_id = "sess-bg",
            terminal_reason = "end_turn"
        });
        var subToolUse = JsonSerializer.Serialize(new
        {
            type = "assistant",
            uuid = "sub-tool-1",
            parent_tool_use_id = "toolu_sub_1",
            timestamp = now,
            message = new
            {
                role = "assistant",
                content = new[] { new { type = "tool_use", id = "toolu_bg_1", name = "Bash", input = new { command = "echo hi" } } }
            }
        });
        var subText = JsonSerializer.Serialize(new
        {
            type = "assistant",
            uuid = "sub-text-1",
            parent_tool_use_id = "toolu_sub_1",
            timestamp = now.AddSeconds(1),
            message = new
            {
                role = "assistant",
                content = new[] { new { type = "text", text = "subagent finished work" } }
            }
        });

        await using var hostClient = new AgentHostClient();

        var bgAgent = new AgentViewModel(new AgentRecord
        {
            Id = "a-bg",
            Name = "Migrations",
            WorkingDirectory = Environment.CurrentDirectory,
            SessionId = "sess-bg",
            Status = AgentStatus.Working
        }, _ => { }, _ => { }, a => a());

        bgAgent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-bg",
            ClaudeSessionId = "sess-bg",
            IsRunning = true,
            BufferedLines = [parentResult, subToolUse, subText],
            BufferedStdinEvents = []
        });

        Assert.Equal(AgentStatus.Done, bgAgent.Status);

        var parentToolUse = JsonSerializer.Serialize(new
        {
            type = "assistant",
            uuid = "parent-tool-1",
            timestamp = now.AddSeconds(2),
            message = new
            {
                role = "assistant",
                content = new[] { new { type = "tool_use", id = "toolu_parent_1", name = "Read", input = new { file_path = "a.cs" } } }
            }
        });

        var activeAgent = new AgentViewModel(new AgentRecord
        {
            Id = "a-active",
            Name = "Active",
            WorkingDirectory = Environment.CurrentDirectory,
            SessionId = "sess-active",
            Status = AgentStatus.Done
        }, _ => { }, _ => { }, a => a());

        activeAgent.AttachToHostSession(hostClient, new HostAttachPayload
        {
            AgentId = "a-active",
            ClaudeSessionId = "sess-active",
            IsRunning = true,
            BufferedLines = [parentResult, parentToolUse],
            BufferedStdinEvents = []
        });

        Assert.Equal(AgentStatus.Working, activeAgent.Status);
    }

    [Fact]
    public async Task InterruptAsync_RecoversWhenIdleAckArrivesOrProcessNotRunning()
    {
        var idleAgent = new AgentViewModel(new AgentRecord
        {
            Id = "a-idle-int",
            Name = "idle-int",
            WorkingDirectory = Environment.CurrentDirectory
        }, _ => { }, _ => { }, a => a())
        {
            InterruptAckGraceDelay = TimeSpan.FromMilliseconds(20),
            Status = AgentStatus.Working
        };

        await idleAgent.InterruptAsync();
        Assert.Equal(AgentStatus.Done, idleAgent.Status);

        idleAgent.Status = AgentStatus.Working;
        await idleAgent.SendMessageAsync("follow up", null, sendImmediately: true);
        Assert.Single(idleAgent.QueuedMessages);
        idleAgent.ApplyStreamEventForTesting(new InterruptAcknowledgedEvent("int_0", false));
        await Task.Delay(80);
        Assert.Empty(idleAgent.QueuedMessages);
        Assert.Equal(AgentStatus.NeedsYou, idleAgent.Status);
        Assert.Equal("claude CLI not found on PATH", idleAgent.ErrorMessage);

        idleAgent.Status = AgentStatus.Working;
        idleAgent.DetachProcess(resetWorkingStatus: true);
        Assert.Equal(AgentStatus.Done, idleAgent.Status);

        idleAgent.Status = AgentStatus.Working;
        idleAgent.ApplyStreamEventForTesting(new InterruptAcknowledgedEvent("int_1", false));
        await Task.Delay(80);
        Assert.Equal(AgentStatus.Done, idleAgent.Status);

        idleAgent.Status = AgentStatus.Working;
        idleAgent.InterruptAckGraceDelay = TimeSpan.FromMilliseconds(80);
        idleAgent.ApplyStreamEventForTesting(new InterruptAcknowledgedEvent("int_2", false));
        idleAgent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "error", "aborted_streaming", null));
        Assert.Equal(AgentStatus.Done, idleAgent.Status);
        await Task.Delay(120);
        Assert.Equal(AgentStatus.Done, idleAgent.Status);
    }

    [Fact]
    public async Task SendNow_WithActiveSubagent_SteersDirectlyWithoutSendingInterrupt()
    {
        var socketPath = Path.Combine(Path.GetTempPath(), $"aim-steer-{Guid.NewGuid().ToString("N")[..8]}.sock");
        var workDir = Path.Combine(Path.GetTempPath(), $"aim-steer-wd-{Guid.NewGuid().ToString("N")[..8]}");
        Directory.CreateDirectory(workDir);

        await using var server = new AgentHostServer(socketPath);
        await using var client = new AgentHostClient();

        try
        {
            await server.StartAsync();
            Assert.True(await client.ConnectOrStartAsync(socketPath, autoStartHost: false));

            var received = new ConcurrentQueue<string>();
            var signal = new SemaphoreSlim(0);
            client.RawLineReceived += (agentId, line) =>
            {
                if (agentId == "a-steer")
                {
                    received.Enqueue(line);
                    signal.Release();
                }
            };

            var (cmdExe, cmdArgs) = BuildPersistentEchoCommand();
            var attach = await client.StartSessionAsync(new HostStartSessionArgs
            {
                AgentId = "a-steer",
                ClaudePath = cmdExe,
                WorkingDirectory = workDir,
                RawCommandArgs = cmdArgs
            });
            Assert.True(attach.IsRunning);

            var allEchoed = new ConcurrentQueue<string>();
            client.RawLineReceived += (agentId, line) =>
            {
                if (agentId == "a-steer")
                {
                    allEchoed.Enqueue(line);
                }
            };

            var agent = new AgentViewModel(new AgentRecord
            {
                Id = "a-steer",
                Name = "steer",
                WorkingDirectory = workDir
            }, _ => { }, _ => { }, a => a());
            agent.AttachToHostSession(client, attach);

            await WaitForLineAsync(signal, received, line => line.Contains("mock-sess-1", StringComparison.Ordinal));

            agent.Status = AgentStatus.Working;
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task-fg", "toolu_fg", "fg worker", "Explore", "do fg", 1, false, DateTimeOffset.UtcNow));
            agent.ApplyStreamEventForTesting(new SubagentStartedEvent("task-bg", "toolu_bg", "bg worker", "Explore", "do bg", 1, true, DateTimeOffset.UtcNow));

            await agent.SendMessageAsync("later", "/nonexistent/claude");
            Assert.Single(agent.QueuedMessages);

            await agent.SendMessageAsync("urgent steer", "/nonexistent/claude", sendImmediately: true);
            await WaitForLineAsync(signal, received, line => line.Contains("\"urgent steer\"", StringComparison.Ordinal));

            var queuedSteer = Assert.Single(agent.QueuedMessages);
            Assert.Equal("later", queuedSteer.Text);

            await agent.SendMessageAsync("queued steer", "/nonexistent/claude");
            Assert.Equal(2, agent.QueuedMessages.Count);
            await agent.SendQueuedNowAsync(agent.QueuedMessages[1]);
            await WaitForLineAsync(signal, received, line => line.Contains("\"queued steer\"", StringComparison.Ordinal));

            await Task.Delay(100);
            Assert.DoesNotContain(allEchoed, line => line.Contains("\"subtype\":\"interrupt\"", StringComparison.Ordinal));
            Assert.Single(agent.QueuedMessages);
            Assert.Equal("later", agent.QueuedMessages[0].Text);
            Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "urgent steer");
            Assert.Contains(agent.Items.OfType<UserMessageItem>(), m => m.Text == "queued steer");
            Assert.All(agent.Subagents, s => Assert.Equal(AgentStatus.Working, s.Status));

            agent.DetachProcess();
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(workDir))
            {
                try { Directory.Delete(workDir, true); } catch { }
            }

            if (File.Exists(socketPath))
            {
                try { File.Delete(socketPath); } catch { }
            }
        }
    }

    private static async Task WaitForLineAsync(
        SemaphoreSlim signal,
        ConcurrentQueue<string> queue,
        Func<string, bool> predicate)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(8);
        while (DateTimeOffset.UtcNow < deadline)
        {
            while (queue.TryDequeue(out var line))
            {
                if (predicate(line))
                {
                    return;
                }
            }

            var remaining = deadline - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                break;
            }

            await signal.WaitAsync(remaining);
        }

        throw new TimeoutException("Timed out waiting for expected output line from hosted session.");
    }
}
