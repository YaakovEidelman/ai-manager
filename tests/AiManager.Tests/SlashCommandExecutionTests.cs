using System.Text.Json;
using AiManager.Host;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SlashCommandExecutionTests
{
    private static (MainViewModel Vm, AgentViewModel Agent, string Root, string WorkDir, string FakeClaude) CreateFixture()
    {
        var root = Path.Combine(Path.GetTempPath(), $"aim-slash-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var workDir = Path.Combine(root, "repo");
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(workDir);

        var fakeClaude = Path.Combine(root, OperatingSystem.IsWindows() ? "claude.exe" : "claude");
        File.WriteAllText(fakeClaude, string.Empty);

        var store = new AgentStore(
            Path.Combine(root, "agents.json"),
            Path.Combine(root, "config.json"),
            Path.Combine(root, "slash.json"),
            Path.Combine(root, "models.json"));
        store.SaveConfig(new AppConfig { ClaudePath = fakeClaude, PermissionMode = "auto" });
        store.SaveAgents(
        [
            new AgentRecord
            {
                Id = "ag1",
                Name = "Slash Tester",
                WorkingDirectory = workDir,
                Status = AgentStatus.Done
            }
        ]);

        var catalog = new ClaudeSessionCatalog(
            claudeRoot,
            Path.Combine(root, "archive"),
            Path.Combine(root, "meta.json"),
            Path.Combine(root, "cache.json"));

        var vm = new MainViewModel(store, catalog, userProfileOverride: root);
        var agent = Assert.Single(vm.DoneAgents);
        vm.SelectAgent(agent);
        return (vm, agent, root, workDir, fakeClaude);
    }

    private static void Cleanup(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, true);
        }
    }

    [Fact]
    public void ClaudeProtocol_ParsesUnavailableHeadlessAsSlashCommandOutputEvent()
    {
        var line = """{"type":"assistant","uuid":"u1","session_id":"s1","timestamp":"2026-12-29T16:18:49.323Z","local_command_outcome":{"kind":"unavailable_headless"},"local_command_source":"<local-command-stdout>/login isn't available in this environment.</local-command-stdout>","message":{"model":"<synthetic>","role":"assistant","content":[{"type":"text","text":"/login isn't available in this environment."}]}}""";

        var events = ClaudeProtocol.ParseStreamLine(line);
        var output = Assert.IsType<SlashCommandOutputEvent>(Assert.Single(events));
        Assert.True(output.IsError);
        Assert.Contains("/login isn't available in this environment.", output.Output);
        Assert.Contains("Ctrl+T", output.Output);
        Assert.DoesNotContain(events, e => e is AssistantTextEvent);
    }

    [Fact]
    public void SplitCommandArguments_And_BuildTerminalClaudeCommand_HandleQuotesAndShells()
    {
        var parts = MainViewModel.SplitCommandArguments("""add my-server "C:\Program Files\Srv\srv.exe" --flag 'a b'""");
        Assert.Equal(["add", "my-server", @"C:\Program Files\Srv\srv.exe", "--flag", "a b"], parts);

        Assert.Equal(
            "& 'C:\\Users\\a''b\\claude.exe' auth login --sso",
            MainViewModel.BuildTerminalClaudeCommand("C:\\Users\\a'b\\claude.exe", "auth login --sso", "pwsh"));
        Assert.Equal(
            "\"C:\\bin\\claude.exe\" auth logout",
            MainViewModel.BuildTerminalClaudeCommand("C:\\bin\\claude.exe", "auth logout", "cmd.exe"));
        Assert.Equal(
            "'/home/user/bin/cl'\\''aude' mcp login srv",
            MainViewModel.BuildTerminalClaudeCommand("/home/user/bin/cl'aude", "mcp login srv", "bash"));
    }

    [Fact]
    public void HostedClaudeSession_BuildClaudeArguments_EmitsAddDirEntries()
    {
        var args = HostedClaudeSession.BuildClaudeArguments(new HostStartSessionArgs
        {
            AgentId = "a1",
            ClaudePath = "claude",
            WorkingDirectory = Environment.CurrentDirectory,
            AdditionalDirectories = ["/extra/one", "  ", "/extra/two"]
        });

        Assert.Equal(
            ["--add-dir", "/extra/one", "--add-dir", "/extra/two"],
            args.SkipWhile(a => a != "--add-dir").Take(4).ToList());
    }

    [Fact]
    public async Task LocalSlashCommands_OpenUiViewsAndSwitchModesAndModels()
    {
        var (vm, agent, root, _, _) = CreateFixture();
        try
        {
            var openedModelSwitcher = false;
            var openedEffortSwitcher = false;
            vm.OpenModelSwitcherRequested += () => openedModelSwitcher = true;
            vm.OpenEffortSwitcherRequested += () => openedEffortSwitcher = true;

            vm.InputText = "/permissions";
            await vm.SendInputAsync();
            Assert.True(vm.IsPermissionsModalOpen);

            vm.InputText = "/memory";
            await vm.SendInputAsync();
            Assert.True(vm.IsPromptModalOpen);

            vm.InputText = "/diff";
            await vm.SendInputAsync();
            Assert.True(vm.GitDiff.IsOpen);

            vm.InputText = "/tasks";
            await vm.SendInputAsync();
            var emptyTasks = Assert.IsType<SlashCommandItem>(agent.Items.Last());
            Assert.Equal("/tasks", emptyTasks.CommandName);
            Assert.Contains("No background shells", emptyTasks.Output);

            agent.BackgroundTasks.Add(new BackgroundTaskViewModel("t1", "tu1", "local_bash", "server", "npm start", null, DateTimeOffset.UtcNow, null));
            vm.InputText = "/bashes";
            await vm.SendInputAsync();
            Assert.True(vm.IsShellsModalOpen);

            vm.InputText = "/resume alpha";
            await vm.SendInputAsync();
            Assert.True(vm.IsSessionsManagerOpen);
            Assert.Equal("alpha", vm.SessionsManager.SearchQuery);

            vm.InputText = "/keybindings";
            await vm.SendInputAsync();
            Assert.True(vm.IsShortcutsModalOpen);

            vm.InputText = "/shortcuts edit";
            await vm.SendInputAsync();
            Assert.True(vm.IsSettingsOpen);
            Assert.Equal("shortcuts", vm.ActiveSettingsSection);

            vm.InputText = "/settings environment";
            await vm.SendInputAsync();
            Assert.True(vm.IsSettingsOpen);
            Assert.Equal("environment", vm.ActiveSettingsSection);

            vm.InputText = "/theme";
            await vm.SendInputAsync();
            Assert.True(vm.IsSettingsOpen);
            Assert.Equal("appearance", vm.ActiveSettingsSection);

            vm.InputText = "/plan";
            await vm.SendInputAsync();
            Assert.Equal("plan", agent.PermissionMode);

            vm.InputText = "/plan off";
            await vm.SendInputAsync();
            Assert.Equal("auto", agent.PermissionMode);

            vm.InputText = "/mode manual";
            await vm.SendInputAsync();
            Assert.Equal("manual", agent.PermissionMode);

            vm.InputText = "/model";
            await vm.SendInputAsync();
            Assert.True(openedModelSwitcher);

            vm.InputText = "/model sonnet";
            await vm.SendInputAsync();
            Assert.Contains("sonnet", agent.ModelName ?? string.Empty, StringComparison.OrdinalIgnoreCase);

            vm.InputText = "/effort";
            await vm.SendInputAsync();
            Assert.True(openedEffortSwitcher);

            vm.InputText = "/effort high";
            await vm.SendInputAsync();
            Assert.Equal("high", agent.EffortLevel);

            vm.InputText = "/rename Renamed Chat";
            await vm.SendInputAsync();
            Assert.Equal("Renamed Chat", agent.Name);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task LocalSlashCommands_CopyExportChromeFocusAddDirHooksSandboxAndHelp()
    {
        var (vm, agent, root, workDir, _) = CreateFixture();
        try
        {
            var clipboardItems = new List<string>();
            vm.CopyToClipboardRequested += text => clipboardItems.Add(text);

            agent.Items.Add(new UserMessageItem { Text = "Hello", Timestamp = DateTimeOffset.UtcNow });
            agent.Items.Add(new AssistantMessageItem { Markdown = "World reply", Timestamp = DateTimeOffset.UtcNow });

            vm.InputText = "/copy";
            await vm.SendInputAsync();
            Assert.Contains("World reply", clipboardItems);

            vm.InputText = "/export chat-out.md";
            await vm.SendInputAsync();
            var exportFile = Path.Combine(workDir, "chat-out.md");
            Assert.True(File.Exists(exportFile));
            var exported = await File.ReadAllTextAsync(exportFile);
            Assert.Contains("Hello", exported);
            Assert.Contains("World reply", exported);

            vm.InputText = "/chrome off";
            await vm.SendInputAsync();
            Assert.False(vm.SettingsEnableChrome);

            vm.InputText = "/chrome on";
            await vm.SendInputAsync();
            Assert.True(vm.SettingsEnableChrome);

            vm.InputText = "/focus";
            await vm.SendInputAsync();
            Assert.False(vm.IsSidebarOpen);

            vm.InputText = "/focus off";
            await vm.SendInputAsync();
            Assert.True(vm.IsSidebarOpen);

            var extraDir = Path.Combine(root, "extra dir");
            Directory.CreateDirectory(extraDir);
            vm.InputText = $"/add-dir \"{extraDir}\"";
            await vm.SendInputAsync();
            Assert.Contains(Path.GetFullPath(extraDir), agent.Record.AdditionalDirectories ?? []);

            vm.InputText = "/add-dir";
            await vm.SendInputAsync();
            var listItem = Assert.IsType<SlashCommandItem>(agent.Items.Last());
            Assert.Contains(Path.GetFullPath(extraDir), listItem.Output);

            vm.InputText = $"/add-dir remove \"{extraDir}\"";
            await vm.SendInputAsync();
            Assert.Null(agent.Record.AdditionalDirectories);

            vm.InputText = "/hooks on";
            await vm.SendInputAsync();
            Assert.Contains("enabled", Assert.IsType<SlashCommandItem>(agent.Items.Last()).Output);

            vm.InputText = "/hooks off";
            await vm.SendInputAsync();
            Assert.Contains("disabled", Assert.IsType<SlashCommandItem>(agent.Items.Last()).Output);

            var projectClaudeDir = Path.Combine(workDir, ".claude");
            Directory.CreateDirectory(projectClaudeDir);
            await File.WriteAllTextAsync(Path.Combine(projectClaudeDir, "settings.json"), """{"hooks":{"PreToolUse":[]}}""");
            vm.InputText = "/hooks";
            await vm.SendInputAsync();
            Assert.Contains("PreToolUse", Assert.IsType<SlashCommandItem>(agent.Items.Last()).Output);

            vm.InputText = "/sandbox on";
            await vm.SendInputAsync();
            var userSettingsPath = Path.Combine(root, ".claude", "settings.json");
            Assert.True(File.Exists(userSettingsPath));
            using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(userSettingsPath)))
            {
                Assert.True(doc.RootElement.GetProperty("sandbox").GetProperty("enabled").GetBoolean());
            }

            vm.InputText = "/sandbox off";
            await vm.SendInputAsync();
            using (var doc = JsonDocument.Parse(await File.ReadAllTextAsync(userSettingsPath)))
            {
                Assert.False(doc.RootElement.GetProperty("sandbox").GetProperty("enabled").GetBoolean());
            }

            vm.InputText = "/help";
            await vm.SendInputAsync();
            Assert.Contains("/login", Assert.IsType<SlashCommandItem>(agent.Items.Last()).Output);

            vm.InputText = "/exit";
            await vm.SendInputAsync();
            Assert.Contains("stopped", Assert.IsType<SlashCommandItem>(agent.Items.Last()).Output, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task LocalSlashCommands_LaunchTerminalAndOpenBrowserUrlsAndAppearInPopup()
    {
        var (vm, _, root, _, _) = CreateFixture();
        try
        {
            var terminalCmds = new List<string>();
            var openedUrls = new List<string>();
            vm.LaunchBuiltInTerminalCommandAction = (_, cmd) => terminalCmds.Add(cmd);
            vm.ExternalUrlLauncher = url =>
            {
                openedUrls.Add(url);
                return true;
            };

            vm.InputText = "/login --sso";
            await vm.SendInputAsync();
            vm.InputText = "/logout";
            await vm.SendInputAsync();
            vm.InputText = "/mcp login github";
            await vm.SendInputAsync();
            vm.InputText = "/install-github-app";
            await vm.SendInputAsync();

            Assert.Contains(terminalCmds, c => c.Contains("auth login --sso", StringComparison.Ordinal));
            Assert.Contains(terminalCmds, c => c.Contains("auth logout", StringComparison.Ordinal));
            Assert.Contains(terminalCmds, c => c.Contains("mcp login github", StringComparison.Ordinal));
            Assert.Equal(4, terminalCmds.Count);

            vm.InputText = "/privacy-settings";
            await vm.SendInputAsync();
            vm.InputText = "/rate-limit-options";
            await vm.SendInputAsync();
            vm.InputText = "/bug";
            await vm.SendInputAsync();
            vm.InputText = "/feedback";
            await vm.SendInputAsync();

            Assert.Contains(MainViewModel.ClaudePrivacySettingsUrl, openedUrls);
            Assert.Contains(MainViewModel.ClaudeUsageSettingsUrl, openedUrls);
            Assert.Equal(2, openedUrls.Count(u => u == MainViewModel.ClaudeBugReportUrl));

            foreach (var name in new[] { "login", "status", "permissions", "diff", "export", "add-dir", "plugin" })
            {
                vm.InputText = "/" + name;
                Assert.True(vm.IsSlashPopupOpen);
                Assert.Contains(vm.FilteredSlashCommands, c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));
            }
        }
        finally
        {
            Cleanup(root);
        }
    }
}
