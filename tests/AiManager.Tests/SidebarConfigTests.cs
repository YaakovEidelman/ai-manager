using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SidebarConfigTests
{
    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    [InlineData(true)]
    public void AgentStore_SaveAndLoadConfig_PreservesIsSidebarOpen(bool? isSidebarOpen)
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-sidebar-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(
                Path.Combine(tempDir, "agents.json"),
                Path.Combine(tempDir, "config.json"));

            store.SaveConfig(new AppConfig
            {
                IsSidebarOpen = isSidebarOpen
            });

            var loadedConfig = store.LoadConfig();

            Assert.Equal(isSidebarOpen, loadedConfig.IsSidebarOpen);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task MainViewModel_ToggleSidebar_PersistsAcrossReload()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-sidebar-vm-{Guid.NewGuid():N}");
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
            Assert.True(vm.IsSidebarOpen);

            vm.ToggleSidebar();
            Assert.False(vm.IsSidebarOpen);
            Assert.False(store.LoadConfig().IsSidebarOpen);
            await vm.ShutdownAllAsync();

            var reloaded = new MainViewModel(store, catalog);
            Assert.False(reloaded.IsSidebarOpen);
            reloaded.ToggleSidebar();
            Assert.True(reloaded.IsSidebarOpen);
            Assert.True(store.LoadConfig().IsSidebarOpen);
            await reloaded.ShutdownAllAsync();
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
