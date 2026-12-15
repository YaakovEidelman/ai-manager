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
