using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia.Input;
using Xunit;

namespace AiManager.Tests;

public sealed class ShortcutsCatalogTests
{
    [Fact]
    public void BuildGroups_IncludesEveryAppActionWithMatchingConfigKey()
    {
        var registry = new KeybindRegistry();

        var groups = ShortcutsCatalogService.BuildGroups(registry);
        var allItems = groups.SelectMany(g => g.Items).ToList();

        Assert.Equal(
            ["Workspace & Navigation", "Chat & Tools", "Composer & Input", "Prompts & Modals"],
            groups.Select(g => g.Category).ToArray());

        foreach (var definition in KeybindRegistry.Definitions)
        {
            var matching = allItems.SingleOrDefault(i =>
                string.Equals(i.ConfigKey, definition.ConfigKey, StringComparison.Ordinal));

            Assert.NotNull(matching);
            Assert.Equal(registry.GetDisplayShortcut(definition.Action), matching.Keys);
        }

        Assert.Equal(KeybindRegistry.Definitions.Count, allItems.Count(i => i.HasConfigKey));
        Assert.Contains(allItems, i => !i.HasConfigKey && i.ConfigKeyLabel == "built-in");
    }

    [Fact]
    public void BuildGroups_MatchesKeybindRegistryDefaultShortcuts()
    {
        var registry = new KeybindRegistry();

        var itemsByConfigKey = ShortcutsCatalogService
            .BuildGroups(registry)
            .SelectMany(g => g.Items)
            .Where(i => i.ConfigKey is not null)
            .ToDictionary(i => i.ConfigKey!, StringComparer.Ordinal);

        Assert.Equal("Ctrl+Space", itemsByConfigKey["command_palette"].Keys);
        Assert.Equal("Ctrl+Shift+N", itemsByConfigKey["new_agent"].Keys);
        Assert.Equal("Ctrl+P", itemsByConfigKey["previous_message"].Keys);
        Assert.Equal("Ctrl+N", itemsByConfigKey["next_message"].Keys);
        Assert.Equal("Ctrl+J", itemsByConfigKey["scroll_chat_down"].Keys);
        Assert.Equal("Ctrl+K", itemsByConfigKey["scroll_chat_up"].Keys);
        Assert.Equal("Ctrl+O", itemsByConfigKey["open_sessions"].Keys);
        Assert.Equal("Ctrl+,", itemsByConfigKey["previous_agent"].Keys);
        Assert.Equal("Ctrl+.", itemsByConfigKey["next_agent"].Keys);
        Assert.Equal("Ctrl+Right", itemsByConfigKey["expand_subagents"].Keys);
        Assert.Equal("Ctrl+Left", itemsByConfigKey["collapse_subagents"].Keys);
        Assert.Equal("Shift+Tab", itemsByConfigKey["cycle_permission_mode"].Keys);
        Assert.Equal("Ctrl+`", itemsByConfigKey["toggle_terminal"].Keys);
        Assert.Equal("Esc", itemsByConfigKey["interrupt_or_cancel"].Keys);
        Assert.Equal("/", itemsByConfigKey["focus_input"].Keys);
        Assert.Equal("Enter", itemsByConfigKey["send_message"].Keys);
        Assert.Equal("Shift+Enter", itemsByConfigKey["insert_newline"].Keys);
        Assert.Equal("Ctrl+Enter", itemsByConfigKey["send_message_now"].Keys);
        Assert.Equal("r", itemsByConfigKey["refresh_modal"].Keys);
        Assert.Equal("unassigned", itemsByConfigKey["jump_next_needs_you"].DisplayKeys);
        Assert.False(itemsByConfigKey["jump_next_needs_you"].HasKeys);
        Assert.Equal("unassigned", itemsByConfigKey["open_settings"].DisplayKeys);
        Assert.Contains("switch_model", itemsByConfigKey.Keys);
        Assert.Contains("toggle_sidebar", itemsByConfigKey.Keys);
        Assert.Contains("open_shortcuts", itemsByConfigKey.Keys);
        Assert.Contains("new_group", itemsByConfigKey.Keys);
        Assert.Contains("shutdown_host_and_quit", itemsByConfigKey.Keys);
        Assert.Contains("toggle_notes", itemsByConfigKey.Keys);
        Assert.Contains("open_prompt_inspector", itemsByConfigKey.Keys);
        Assert.Contains("open_artifacts", itemsByConfigKey.Keys);
        Assert.Contains("open_search", itemsByConfigKey.Keys);
        Assert.Contains("open_raw_json", itemsByConfigKey.Keys);
        Assert.Contains("toggle_remote_control", itemsByConfigKey.Keys);
        Assert.Contains("compact_conversation", itemsByConfigKey.Keys);
        Assert.Contains("fork_agent", itemsByConfigKey.Keys);
    }

    [Fact]
    public void BuildGroups_ReflectsCustomOverridesAndUnassignedActions()
    {
        var overrides = new Dictionary<string, string>
        {
            ["command_palette"] = "Alt+P",
            ["previous_agent"] = "none",
            ["open_settings"] = "Ctrl+Alt+S",
            ["switch_model"] = "Ctrl+M"
        };
        var registry = new KeybindRegistry(overrides);

        var itemsByConfigKey = ShortcutsCatalogService
            .BuildGroups(registry)
            .SelectMany(g => g.Items)
            .Where(i => i.ConfigKey is not null)
            .ToDictionary(i => i.ConfigKey!, StringComparer.Ordinal);

        Assert.Equal("Alt+P", itemsByConfigKey["command_palette"].Keys);
        Assert.Equal("Alt+P", itemsByConfigKey["command_palette"].DisplayKeys);
        Assert.Equal(string.Empty, itemsByConfigKey["previous_agent"].Keys);
        Assert.Equal("unassigned", itemsByConfigKey["previous_agent"].DisplayKeys);
        Assert.False(itemsByConfigKey["previous_agent"].HasKeys);
        Assert.Equal("Ctrl+Alt+S", itemsByConfigKey["open_settings"].Keys);
        Assert.True(itemsByConfigKey["open_settings"].HasKeys);
        Assert.Equal("Ctrl+M", itemsByConfigKey["switch_model"].Keys);
    }

    [Fact]
    public void BuildGroups_SearchQueryFiltersAcrossFieldsAndOmitsEmptyGroups()
    {
        var registry = new KeybindRegistry();

        var byKey = ShortcutsCatalogService.BuildGroups(registry, "ctrl+`");
        Assert.Single(byKey);
        Assert.Equal("Chat & Tools", byKey[0].Category);
        Assert.Contains(byKey[0].Items, i => i.ConfigKey == "toggle_terminal");

        var byActionName = ShortcutsCatalogService.BuildGroups(registry, "Jump to Next Needs You");
        Assert.Single(byActionName);
        Assert.Equal("Workspace & Navigation", byActionName[0].Category);
        Assert.Single(byActionName[0].Items);
        Assert.Equal("jump_next_needs_you", byActionName[0].Items[0].ConfigKey);

        var byDescription = ShortcutsCatalogService.BuildGroups(registry, "line break");
        Assert.Single(byDescription);
        Assert.Equal("Composer & Input", byDescription[0].Category);
        Assert.Single(byDescription[0].Items);
        Assert.Equal("Shift+Enter", byDescription[0].Items[0].Keys);

        var byConfigKey = ShortcutsCatalogService.BuildGroups(registry, "always_allow_permission");
        Assert.Single(byConfigKey);
        Assert.Equal("Prompts & Modals", byConfigKey[0].Category);
        Assert.Single(byConfigKey[0].Items);
        Assert.Equal("always_allow_permission", byConfigKey[0].Items[0].ConfigKey);

        var byDisplayKeys = ShortcutsCatalogService.BuildGroups(registry, "unassigned");
        Assert.NotEmpty(byDisplayKeys);
        Assert.All(byDisplayKeys.SelectMany(g => g.Items), i => Assert.False(i.HasKeys));

        var noMatches = ShortcutsCatalogService.BuildGroups(registry, "nonexistent-shortcut-query-xyz");
        Assert.Empty(noMatches);
    }

    [Fact]
    public async Task MainViewModel_OpenShortcutsModal_PopulatesFiltersAndClosesCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-shortcuts-vm-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            Assert.False(vm.IsShortcutsModalOpen);
            Assert.False(vm.IsSettingsOpen);

            vm.OpenSettings();
            Assert.True(vm.IsSettingsOpen);
            Assert.True(vm.IsSettingsGeneralSection);
            Assert.False(vm.IsShortcutsModalOpen);

            vm.SelectSettingsSection("appearance");
            Assert.True(vm.IsSettingsAppearanceSection);
            vm.SelectSettingsSection("environment");
            Assert.True(vm.IsSettingsEnvironmentSection);
            vm.SelectSettingsSection("shortcuts");
            Assert.True(vm.IsSettingsShortcutsSection);
            Assert.True(vm.IsShortcutsModalOpen);
            Assert.Equal(4, vm.ShortcutGroups.Count);
            vm.CloseSettings();
            Assert.False(vm.IsSettingsOpen);

            vm.OpenShortcutsModal();
            Assert.True(vm.IsSettingsOpen);
            Assert.True(vm.IsShortcutsModalOpen);
            Assert.Equal(4, vm.ShortcutGroups.Count);
            Assert.Equal(string.Empty, vm.ShortcutsSearchText);

            vm.ShortcutsSearchText = "command_palette";
            var group = Assert.Single(vm.ShortcutGroups);
            var item = Assert.Single(group.Items);
            Assert.Equal("Ctrl+Space", item.Keys);

            vm.CloseShortcutsModal();
            Assert.False(vm.IsShortcutsModalOpen);
            Assert.False(vm.IsSettingsOpen);
            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MainViewModel_AssignClearResetAndPersistShortcuts()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-assign-keys-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            vm.OpenShortcutsModal();

            var switchModelItem = vm.ShortcutGroups.SelectMany(g => g.Items).Single(i => i.ConfigKey == "switch_model");
            vm.BeginShortcutCapture(switchModelItem);
            Assert.True(vm.IsCapturingShortcut);
            Assert.True(switchModelItem.IsCapturing);

            Assert.True(vm.AssignCapturedShortcut(Key.M, KeyModifiers.Control));
            Assert.False(vm.IsCapturingShortcut);
            Assert.Equal("Ctrl+M", vm.Keybinds.GetDisplayShortcut(AppAction.SwitchModel));
            Assert.True(vm.HasAnyCustomShortcuts);

            var toggleSidebarItem = vm.ShortcutGroups.SelectMany(g => g.Items).Single(i => i.ConfigKey == "toggle_sidebar");
            vm.BeginShortcutCapture(toggleSidebarItem);
            Assert.True(vm.AssignCapturedShortcut(Key.M, KeyModifiers.Control));
            Assert.Equal("Ctrl+M", vm.Keybinds.GetDisplayShortcut(AppAction.ToggleSidebar));
            Assert.Equal(string.Empty, vm.Keybinds.GetDisplayShortcut(AppAction.SwitchModel));

            var reloaded = new MainViewModel(store, catalog);
            Assert.Equal("Ctrl+M", reloaded.Keybinds.GetDisplayShortcut(AppAction.ToggleSidebar));
            Assert.Equal(string.Empty, reloaded.Keybinds.GetDisplayShortcut(AppAction.SwitchModel));

            reloaded.OpenShortcutsModal();
            var reloadedSidebar = reloaded.ShortcutGroups.SelectMany(g => g.Items).Single(i => i.ConfigKey == "toggle_sidebar");
            Assert.True(reloadedSidebar.IsCustomized);
            reloaded.ResetShortcut(reloadedSidebar);
            Assert.Equal(string.Empty, reloaded.Keybinds.GetDisplayShortcut(AppAction.ToggleSidebar));

            var prevAgentItem = reloaded.ShortcutGroups.SelectMany(g => g.Items).Single(i => i.ConfigKey == "previous_agent");
            reloaded.ClearShortcut(prevAgentItem);
            Assert.Equal(string.Empty, reloaded.Keybinds.GetDisplayShortcut(AppAction.PreviousAgent));

            reloaded.ResetAllShortcuts();
            Assert.Equal("Ctrl+,", reloaded.Keybinds.GetDisplayShortcut(AppAction.PreviousAgent));
            Assert.False(reloaded.HasAnyCustomShortcuts);

            reloaded.OpenShortcutsModal();
            var sendMsgItem = reloaded.ShortcutGroups.SelectMany(g => g.Items).Single(i => i.ConfigKey == "send_message");
            reloaded.BeginShortcutCapture(sendMsgItem);
            Assert.True(reloaded.AssignCapturedShortcut(Key.Return, KeyModifiers.Control));
            Assert.Equal("Ctrl+Enter", reloaded.Keybinds.GetDisplayShortcut(AppAction.SendMessage));
            Assert.Equal(string.Empty, reloaded.Keybinds.GetDisplayShortcut(AppAction.SendMessageNow));
            Assert.Equal("Ctrl+Space", reloaded.Keybinds.GetDisplayShortcut(AppAction.CommandPalette));

            reloaded.ResetAllShortcuts();
            Assert.Equal("enter to queue \u00b7 ctrl+enter to send now", reloaded.ComposerQueueHint);
            await reloaded.ShutdownAllAsync();
            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
