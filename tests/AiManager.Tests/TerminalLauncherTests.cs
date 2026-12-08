using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class TerminalLauncherTests
{
    [Fact]
    public void LinuxUsesConfigTerminalFirst()
    {
        var spec = TerminalLauncher.BuildLaunchSpec(
            "/home/alice/repo",
            "sess-1",
            "/usr/local/bin/claude",
            configuredTerminal: "kitty",
            isWindows: false,
            getEnv: _ => "alacritty",
            resolveExecutable: name => $"/usr/bin/{name}");

        Assert.NotNull(spec);
        Assert.Equal("/usr/bin/kitty", spec!.FileName);
        Assert.Equal(["--directory", "/home/alice/repo", "--", "/usr/local/bin/claude", "--resume", "sess-1"], spec.Arguments);
    }

    [Fact]
    public void LinuxFallsBackToEnvAndOrderedDetection()
    {
        var envSpec = TerminalLauncher.BuildLaunchSpec(
            "/home/alice/repo",
            "sess-1",
            "claude",
            configuredTerminal: null,
            isWindows: false,
            getEnv: k => k == "TERMINAL" ? "alacritty" : null,
            resolveExecutable: name => name == "alacritty" ? "/usr/bin/alacritty" : null);

        Assert.NotNull(envSpec);
        Assert.Equal("/usr/bin/alacritty", envSpec!.FileName);
        Assert.Equal(["--working-directory", "/home/alice/repo", "-e", "claude", "--resume", "sess-1"], envSpec.Arguments);

        var fallbackSpec = TerminalLauncher.BuildLaunchSpec(
            "/home/alice/repo",
            null,
            "claude",
            configuredTerminal: null,
            isWindows: false,
            getEnv: _ => null,
            resolveExecutable: name => name is "wezterm" or "xterm" ? $"/usr/bin/{name}" : null);

        Assert.NotNull(fallbackSpec);
        Assert.Equal("/usr/bin/wezterm", fallbackSpec!.FileName);
        Assert.Equal(["start", "--cwd", "/home/alice/repo", "--", "claude"], fallbackSpec.Arguments);
    }

    [Fact]
    public void WindowsUsesWtWithWorkingDirectory()
    {
        var spec = TerminalLauncher.BuildLaunchSpec(
            @"C:\repo",
            "sess-9",
            @"C:\bin\claude.exe",
            isWindows: true,
            resolveExecutable: _ => "wt.exe");

        Assert.NotNull(spec);
        Assert.Equal("wt.exe", spec!.FileName);
        Assert.Equal(["-d", @"C:\repo", @"C:\bin\claude.exe", "--resume", "sess-9"], spec.Arguments);
    }
}
