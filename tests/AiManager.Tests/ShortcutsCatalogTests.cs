using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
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

        Assert.Equal("Ctrl+K", itemsByConfigKey["command_palette"].Keys);
        Assert.Equal("Ctrl+N", itemsByConfigKey["new_agent"].Keys);
        Assert.Equal("Ctrl+O", itemsByConfigKey["open_sessions"].Keys);
        Assert.Equal("Ctrl+,", itemsByConfigKey["open_settings"].Keys);
        Assert.Equal("Shift+Tab", itemsByConfigKey["cycle_permission_mode"].Keys);
        Assert.Equal("Ctrl+`", itemsByConfigKey["toggle_terminal"].Keys);
        Assert.Equal("Esc", itemsByConfigKey["interrupt_or_cancel"].Keys);
        Assert.Equal("unassigned", itemsByConfigKey["focus_input"].DisplayKeys);
        Assert.False(itemsByConfigKey["focus_input"].HasKeys);
    }

    [Fact]
    public void BuildGroups_ReflectsCustomOverridesAndUnassignedActions()
    {
        var overrides = new Dictionary<string, string>
        {
            ["command_palette"] = "Alt+P",
            ["open_settings"] = "none",
            ["focus_input"] = "Ctrl+L"
        };
        var registry = new KeybindRegistry(overrides);

        var itemsByConfigKey = ShortcutsCatalogService
            .BuildGroups(registry)
            .SelectMany(g => g.Items)
            .Where(i => i.ConfigKey is not null)
            .ToDictionary(i => i.ConfigKey!, StringComparer.Ordinal);

        Assert.Equal("Alt+P", itemsByConfigKey["command_palette"].Keys);
        Assert.Equal("Alt+P", itemsByConfigKey["command_palette"].DisplayKeys);
        Assert.Equal(string.Empty, itemsByConfigKey["open_settings"].Keys);
        Assert.Equal("unassigned", itemsByConfigKey["open_settings"].DisplayKeys);
        Assert.False(itemsByConfigKey["open_settings"].HasKeys);
        Assert.Equal("Ctrl+L", itemsByConfigKey["focus_input"].Keys);
        Assert.True(itemsByConfigKey["focus_input"].HasKeys);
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

            vm.OpenShortcutsModal();
            Assert.True(vm.IsShortcutsModalOpen);
            Assert.Equal(4, vm.ShortcutGroups.Count);
            Assert.Equal(string.Empty, vm.ShortcutsSearchText);

            vm.ShortcutsSearchText = "command_palette";
            var group = Assert.Single(vm.ShortcutGroups);
            var item = Assert.Single(group.Items);
            Assert.Equal("Ctrl+K", item.Keys);

            vm.CloseShortcutsModal();
            Assert.False(vm.IsShortcutsModalOpen);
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
