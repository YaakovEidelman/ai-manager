using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia.Input;
using System.Collections.ObjectModel;
using Xunit;

namespace AiManager.Tests;

public sealed class LocalShellAndTerminalTests
{
    [Fact]
    public void TryParseBangCommand_ExtractsCommandAndRejectsEmptyOrNormalMessages()
    {
        Assert.True(AgentViewModel.TryParseBangCommand("!git status", out var cmd1));
        Assert.Equal("git status", cmd1);

        Assert.True(AgentViewModel.TryParseBangCommand("   !   echo hello   ", out var cmd2));
        Assert.Equal("echo hello", cmd2);

        Assert.False(AgentViewModel.TryParseBangCommand("!", out _));
        Assert.False(AgentViewModel.TryParseBangCommand("!   ", out _));
        Assert.False(AgentViewModel.TryParseBangCommand("hello !world", out _));
        Assert.False(AgentViewModel.TryParseBangCommand("   ", out _));
    }

    [Fact]
    public void StripAnsi_RemovesEscapeAndOscSequences()
    {
        var raw = "\x1B[32mhello\x1B[0m \x1B]0;title\x07world\x1B[1;31m!\x1B[m";
        Assert.Equal("hello world!", LocalShellRunner.StripAnsi(raw));
    }

    [Fact]
    public void BuildShellStartInfo_HandlesLinuxAndWindowsShellsAndStripsApiKey()
    {
        var tempDir = Directory.GetCurrentDirectory();
        var env = new Dictionary<string, string>
        {
            ["FOO"] = "bar",
            ["ANTHROPIC_API_KEY"] = "secret-must-go"
        };

        var linuxBash = LocalShellRunner.BuildShellStartInfo(
            "ls -la",
            tempDir,
            env,
            trackCwd: true,
            cwdMarker: "__MARK__",
            isWindows: false,
            getEnv: k => k == "SHELL" ? "/bin/bash" : null,
            fileExists: p => p == "/bin/bash");

        Assert.Equal("/bin/bash", linuxBash.FileName);
        Assert.Equal("-c", linuxBash.ArgumentList[0]);
        Assert.Contains("__MARK__", linuxBash.ArgumentList[1]);
        Assert.Equal("bar", linuxBash.Environment["FOO"]);
        Assert.False(linuxBash.Environment.ContainsKey("ANTHROPIC_API_KEY"));

        var linuxFish = LocalShellRunner.BuildShellStartInfo(
            "pwd",
            tempDir,
            env,
            trackCwd: true,
            cwdMarker: "__MARK__",
            isWindows: false,
            getEnv: k => k == "SHELL" ? "/usr/bin/fish" : null,
            fileExists: p => p == "/usr/bin/fish");

        Assert.Equal("/usr/bin/fish", linuxFish.FileName);
        Assert.Contains("set __aimgr_ec $status", linuxFish.ArgumentList[1]);

        var linuxFallback = LocalShellRunner.BuildShellStartInfo(
            "echo ok",
            tempDir,
            isWindows: false,
            getEnv: _ => null,
            fileExists: _ => false);

        Assert.Equal("/bin/sh", linuxFallback.FileName);

        var winPwsh = LocalShellRunner.BuildShellStartInfo(
            "Get-Date",
            tempDir,
            env,
            isWindows: true,
            findOnPath: n => n == "pwsh.exe" ? "C:\\Program Files\\PowerShell\\7\\pwsh.exe" : null);

        Assert.EndsWith("pwsh.exe", winPwsh.FileName);
        Assert.Contains("-EncodedCommand", winPwsh.ArgumentList);
        Assert.False(winPwsh.Environment.ContainsKey("ANTHROPIC_API_KEY"));

        var winCmd = LocalShellRunner.BuildShellStartInfo(
            "dir",
            tempDir,
            trackCwd: true,
            cwdMarker: "__MARK__",
            isWindows: true,
            findOnPath: _ => null);

        Assert.Equal("cmd.exe", winCmd.FileName);
        Assert.Equal("/d", winCmd.ArgumentList[0]);
        Assert.Equal("/v:on", winCmd.ArgumentList[1]);
        Assert.Equal("/c", winCmd.ArgumentList[2]);
        Assert.Contains("__MARK__%CD%", winCmd.ArgumentList[3]);
        Assert.Contains("__aimgr_ec=!ERRORLEVEL!", winCmd.ArgumentList[3]);
    }

    [Fact]
    public void TryResolveStandaloneCd_ResolvesRelativePreviousAndRejectsCompoundCommands()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-cd-{Guid.NewGuid():N}");
        var sub = Path.Combine(root, "sub");
        Directory.CreateDirectory(sub);

        try
        {
            Assert.True(LocalShellRunner.TryResolveStandaloneCd("cd sub", root, null, out var nextDir, out var err));
            Assert.Null(err);
            Assert.Equal(Path.GetFullPath(sub), nextDir);

            Assert.True(LocalShellRunner.TryResolveStandaloneCd("cd -", sub, root, out var backDir, out var backErr));
            Assert.Null(backErr);
            Assert.Equal(root, backDir);

            Assert.True(LocalShellRunner.TryResolveStandaloneCd("cd missing-dir", root, null, out var missingNext, out var missingErr));
            Assert.Null(missingNext);
            Assert.NotNull(missingErr);

            Assert.False(LocalShellRunner.TryResolveStandaloneCd("cd sub && pwd", root, null, out _, out _));
            Assert.False(LocalShellRunner.TryResolveStandaloneCd("echo hello", root, null, out _, out _));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task AgentViewModel_RunLocalShellCommandAsync_CapturesOutputAndExitCode()
    {
        var workDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-bang-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        try
        {
            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "bang-1",
                    Name = "shell-agent",
                    WorkingDirectory = workDir
                },
                _ => { },
                _ => { },
                action => action());

            await agent.RunLocalShellCommandAsync("echo hello-from-bang", null);

            var item = Assert.IsType<LocalShellCommandItem>(Assert.Single(agent.Items));
            Assert.Equal("echo hello-from-bang", item.Command);
            Assert.Contains("hello-from-bang", item.Output);
            Assert.False(item.IsRunning);
            Assert.Equal(0, item.ExitCode);
            Assert.False(item.IsError);
            Assert.Equal("✓", item.StatusGlyph);
            Assert.False(agent.HasRunningLocalShell);

            await agent.RunLocalShellCommandAsync("exit 7", null);
            var failItem = Assert.IsType<LocalShellCommandItem>(agent.Items[1]);
            Assert.False(failItem.IsRunning);
            Assert.True(failItem.IsError);
            Assert.Equal(7, failItem.ExitCode);
            Assert.Equal("×", failItem.StatusGlyph);
        }
        finally
        {
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, recursive: true);
            }
        }
    }

    [Fact]
    public void BuiltInTerminalViewModel_TogglesResizesAndClearsScreen()
    {
        var workDir = Path.Combine(Path.GetTempPath(), $"ai-mgr-term-{Guid.NewGuid():N}");
        Directory.CreateDirectory(workDir);

        try
        {
            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "term-1",
                    Name = "term-agent",
                    WorkingDirectory = workDir
                },
                _ => { },
                _ => { },
                action => action());

            Assert.False(agent.IsTerminalOpen);
            agent.ToggleTerminal();
            Assert.True(agent.IsTerminalOpen);

            agent.Terminal.Buffer.FeedText("hello screen");
            Assert.Contains("hello screen", agent.Terminal.Buffer.GetPlainText());

            agent.Terminal.Resize(90, 28);
            var snap = agent.Terminal.Buffer.CreateSnapshot(0);
            Assert.Equal(90, snap.Cols);
            Assert.Equal(28, snap.Rows);

            agent.Terminal.Clear();
            Assert.Equal(string.Empty, agent.Terminal.Buffer.GetPlainText());
        }
        finally
        {
            if (Directory.Exists(workDir))
            {
                Directory.Delete(workDir, recursive: true);
            }
        }
    }

    [Fact]
    public void ClaudeProtocol_ParsesBashInputAndStdoutTagsIntoLocalShellItem()
    {
        var builder = new ConversationBuilder();
        var items = new ObservableCollection<ConversationItem>();

        var cmdLine = """{"type":"user","uuid":"u-bash-1","message":{"role":"user","content":"<bash-input>git status</bash-input>"}}""";
        var outLine = """{"type":"user","uuid":"u-bash-2","message":{"role":"user","content":"<bash-stdout>nothing to commit</bash-stdout><bash-stderr></bash-stderr>"}}""";

        foreach (var ev in ClaudeProtocol.ParseStreamLine(cmdLine))
        {
            builder.Apply(items, ev);
        }

        foreach (var ev in ClaudeProtocol.ParseStreamLine(outLine))
        {
            builder.Apply(items, ev);
        }

        var shellItem = Assert.IsType<LocalShellCommandItem>(Assert.Single(items));
        Assert.Equal("git status", shellItem.Command);
        Assert.Equal("nothing to commit", shellItem.Output);
        Assert.False(shellItem.IsRunning);
        Assert.Equal(0, shellItem.ExitCode);
    }

    [Fact]
    public void KeybindRegistry_BindsCtrlBacktickToToggleTerminal()
    {
        var registry = new KeybindRegistry();

        Assert.Equal("Ctrl+`", registry.GetDisplayShortcut(AppAction.ToggleTerminal));
        Assert.True(registry.TryMatch(Key.OemTilde, KeyModifiers.Control, KeybindScope.Global, out var action));
        Assert.Equal(AppAction.ToggleTerminal, action);
    }
}
