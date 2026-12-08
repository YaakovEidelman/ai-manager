using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class PlatformPathsTests
{
    [Fact]
    public void LinuxConfigAndDataUseXdgOverrides()
    {
        var env = new Dictionary<string, string?>
        {
            ["XDG_CONFIG_HOME"] = "/custom/config",
            ["XDG_DATA_HOME"] = "/custom/data"
        };

        var cfg = PlatformPaths.GetConfigDirectory(false, k => env.GetValueOrDefault(k), "/home/alice", null);
        var data = PlatformPaths.GetDataDirectory(false, k => env.GetValueOrDefault(k), "/home/alice", null);

        Assert.Equal(Path.Combine("/custom/config", "ai-manager"), cfg);
        Assert.Equal(Path.Combine("/custom/data", "ai-manager"), data);
    }

    [Fact]
    public void LinuxConfigAndDataFallbackToDefaults()
    {
        var cfg = PlatformPaths.GetConfigDirectory(false, _ => null, "/home/alice", null);
        var data = PlatformPaths.GetDataDirectory(false, _ => null, "/home/alice", null);

        Assert.Equal(Path.Combine("/home/alice", ".config", "ai-manager"), cfg);
        Assert.Equal(Path.Combine("/home/alice", ".local", "share", "ai-manager"), data);
    }

    [Fact]
    public void WindowsUsesAppData()
    {
        var cfg = PlatformPaths.GetConfigDirectory(true, _ => null, @"C:\Users\alice", @"C:\Users\alice\AppData\Roaming");
        var data = PlatformPaths.GetDataDirectory(true, _ => null, @"C:\Users\alice", @"C:\Users\alice\AppData\Roaming");

        Assert.Equal(Path.Combine(@"C:\Users\alice\AppData\Roaming", "ai-manager"), cfg);
        Assert.Equal(Path.Combine(@"C:\Users\alice\AppData\Roaming", "ai-manager"), data);
    }

    [Fact]
    public void EncodesClaudeProjectPathsCrossPlatform()
    {
        Assert.Equal("-home-alice-repos-ai-manager", PlatformPaths.EncodeClaudeProjectPath("/home/alice/repos/ai-manager"));
        Assert.Equal("C--Users-alice-repos-ai-manager", PlatformPaths.EncodeClaudeProjectPath(@"C:\Users\alice\repos\ai-manager\"));
    }

    [Fact]
    public void FindsClaudeExecutableAcrossPlatforms()
    {
        var existing = new HashSet<string>(StringComparer.Ordinal)
        {
            Path.Combine("/usr/local/bin", "claude")
        };

        var linuxPath = ClaudeLocator.FindClaudeExecutable(
            configuredPath: null,
            isWindows: false,
            getEnv: k => k == "PATH" ? "/usr/bin:/usr/local/bin" : null,
            userProfile: "/home/alice",
            fileExists: p => existing.Contains(p),
            isUnixExecutable: _ => true);

        Assert.Equal(Path.Combine("/usr/local/bin", "claude"), linuxPath);
    }
}
