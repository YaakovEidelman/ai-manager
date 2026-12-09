using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class ChromeSkillsAndLinksTests
{
    [Fact]
    public void ParseStreamLine_SystemInit_ExtractsSkillsAndSlashCommands()
    {
        var json = """
        {"type":"system","subtype":"init","session_id":"s1","cwd":"/tmp/app","skills":["create-pr","/claude-in-chrome"],"slash_commands":["compact","review"]}
        """;

        var events = ClaudeProtocol.ParseStreamLine(json);
        var ctrl = Assert.Single(events.OfType<InitControlResponseEvent>());
        Assert.Contains(ctrl.Commands, c => c.Name == "create-pr");
        Assert.Contains(ctrl.Commands, c => c.Name == "claude-in-chrome");
        Assert.Contains(ctrl.Commands, c => c.Name == "compact");
        Assert.Contains(ctrl.Commands, c => c.Name == "review");
    }

    [Fact]
    public void SkillDiscovery_FindsNestedSyncedSkillsCommandsAndSkipsTrash()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-skills-{Guid.NewGuid():N}");
        var projectDir = Path.Combine(tempDir, "repo");
        try
        {
            var directSkill = Path.Combine(tempDir, ".claude", "skills", "create-pr");
            var syncedSkill = Path.Combine(tempDir, ".claude", "skills", "synced", "bucket-1", "deep-research");
            var trashSkill = Path.Combine(tempDir, ".claude", "skills", ".trash", "old-skill");
            var userCmdSub = Path.Combine(tempDir, ".claude", "commands", "git");
            var agentSkill = Path.Combine(tempDir, ".agents", "skills", "rex");
            var projCmdDir = Path.Combine(projectDir, ".claude", "commands");

            Directory.CreateDirectory(directSkill);
            Directory.CreateDirectory(syncedSkill);
            Directory.CreateDirectory(trashSkill);
            Directory.CreateDirectory(userCmdSub);
            Directory.CreateDirectory(agentSkill);
            Directory.CreateDirectory(projCmdDir);

            File.WriteAllText(Path.Combine(directSkill, "SKILL.md"), """
            ---
            name: create-pr
            description: >
              Create a GitHub PR
              from current branch
            argument-hint: "[title]"
            ---
            body
            """);

            File.WriteAllText(Path.Combine(syncedSkill, "SKILL.md"), """
            ---
            name: deep-research
            description: "Run thorough research"
            ---
            """);

            File.WriteAllText(Path.Combine(trashSkill, "SKILL.md"), """
            ---
            name: old-skill
            description: should be ignored
            ---
            """);

            File.WriteAllText(Path.Combine(userCmdSub, "sync.md"), """
            ---
            description: Sync git branches
            ---
            """);

            File.WriteAllText(Path.Combine(agentSkill, "SKILL.md"), """
            ---
            name: rex
            description: Control Rex tabs
            ---
            """);

            File.WriteAllText(Path.Combine(projCmdDir, "deploy.md"), """
            ---
            description: Deploy this service
            ---
            """);

            var userSkills = SkillDiscoveryService.DiscoverUserSkills(tempDir);
            Assert.Contains(userSkills, s => s.Name == "create-pr" && s.Description == "Create a GitHub PR from current branch" && s.ArgumentHint == "[title]");
            Assert.Contains(userSkills, s => s.Name == "deep-research" && s.Description == "Run thorough research");
            Assert.Contains(userSkills, s => s.Name == "git:sync" && s.Description == "Sync git branches");
            Assert.Contains(userSkills, s => s.Name == "rex" && s.Description == "Control Rex tabs");
            Assert.DoesNotContain(userSkills, s => s.Name == "old-skill");

            var projectSkills = SkillDiscoveryService.DiscoverProjectSkills(projectDir);
            Assert.Contains(projectSkills, s => s.Name == "deploy" && s.Description == "Deploy this service");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AgentStore_RoundTripsEnableChromeAndSlashCommandsCache()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(
                Path.Combine(tempDir, "agents.json"),
                Path.Combine(tempDir, "config.json"),
                Path.Combine(tempDir, "slash-cache.json"));

            store.SaveConfig(new AppConfig { EnableChrome = false });
            var loadedConfig = store.LoadConfig();
            Assert.False(loadedConfig.EnableChrome);

            var cached = new List<SlashCommandInfo>
            {
                new("claude-in-chrome", "Chrome automation", string.Empty),
                new("create-pr", "Create PR", "[branch]")
            };
            store.SaveCachedSlashCommands(cached);

            var loadedSlash = store.LoadCachedSlashCommands();
            Assert.Equal(2, loadedSlash.Count);
            Assert.Equal("claude-in-chrome", loadedSlash[0].Name);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void TerminalLauncher_IncludesChromeFlagWhenEnabled()
    {
        var withChrome = TerminalLauncher.BuildLaunchSpec(
            "/tmp/repo",
            "sess-1",
            "claude",
            isWindows: true,
            resolveExecutable: _ => "wt.exe",
            enableChrome: true);

        Assert.NotNull(withChrome);
        Assert.Contains("--chrome", withChrome!.Arguments);

        var withoutChrome = TerminalLauncher.BuildLaunchSpec(
            "/tmp/repo",
            "sess-1",
            "claude",
            isWindows: true,
            resolveExecutable: _ => "wt.exe",
            enableChrome: false);

        Assert.NotNull(withoutChrome);
        Assert.DoesNotContain("--chrome", withoutChrome!.Arguments);
    }

    [Fact]
    public void InlineLinkParser_ParsesMarkdownPlainAndIgnoresCode()
    {
        var md = InlineLinkParser.ParseMarkdownInlines(
            "Check [docs](https://en.wikipedia.org/wiki/C_(programming_language)), or https://example.com/a. And `https://ignored.test` plus **bold**!");

        Assert.Contains(md, s => s.Kind == InlineSegmentKind.Link && s.Text == "docs" && s.Target == "https://en.wikipedia.org/wiki/C_(programming_language)");
        Assert.Contains(md, s => s.Kind == InlineSegmentKind.Link && s.Text == "https://example.com/a" && s.Target == "https://example.com/a");
        Assert.Contains(md, s => s.Kind == InlineSegmentKind.Code && s.Text == "https://ignored.test");
        Assert.Contains(md, s => s.Kind == InlineSegmentKind.Bold && s.Text == "bold");

        var plain = InlineLinkParser.ParsePlainTextLinks("Open (www.example.com/page) or mailto:me@example.com!");
        Assert.Contains(plain, s => s.Kind == InlineSegmentKind.Link && s.Text == "www.example.com/page");
        Assert.Contains(plain, s => s.Kind == InlineSegmentKind.Link && s.Text == "mailto:me@example.com");
    }

    [Fact]
    public void LinkLauncher_TryResolveTarget_ValidatesSchemesAndLocalPaths()
    {
        Assert.True(LinkLauncher.TryResolveTarget("https://example.com/x", null, out var u1));
        Assert.Equal("https://example.com/x", u1);

        Assert.True(LinkLauncher.TryResolveTarget("www.example.com", null, out var u2));
        Assert.Equal("https://www.example.com/", u2);

        Assert.True(LinkLauncher.TryResolveTarget("mailto:user@example.com", null, out _));
        Assert.True(LinkLauncher.TryResolveTarget("file:///tmp/test.txt", null, out _));

        Assert.False(LinkLauncher.TryResolveTarget("javascript:alert(1)", null, out _));
        Assert.False(LinkLauncher.TryResolveTarget("data:text/html,hi", null, out _));

        var tempFile = Path.GetTempFileName();
        try
        {
            var dir = Path.GetDirectoryName(tempFile)!;
            var name = Path.GetFileName(tempFile);
            Assert.True(LinkLauncher.TryResolveTarget($"{name}#L10-L20", dir, out var resolvedPath));
            Assert.Equal(Path.GetFullPath(tempFile), resolvedPath);
        }
        finally
        {
            File.Delete(tempFile);
        }
    }
}
