using AiManager.Controls;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Avalonia;
using Avalonia.Controls;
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

    [Fact]
    public void SidebarSlidePanel_EaseOutCubic_StartsAtZeroEndsAtOneAndDecelerates()
    {
        Assert.Equal(0.0, SidebarSlidePanel.EaseOutCubic(0.0), 6);
        Assert.Equal(1.0, SidebarSlidePanel.EaseOutCubic(1.0), 6);
        Assert.Equal(0.0, SidebarSlidePanel.EaseOutCubic(-0.25), 6);
        Assert.Equal(1.0, SidebarSlidePanel.EaseOutCubic(1.25), 6);

        var q1 = SidebarSlidePanel.EaseOutCubic(0.25);
        var mid = SidebarSlidePanel.EaseOutCubic(0.5);
        var q3 = SidebarSlidePanel.EaseOutCubic(0.75);

        Assert.True(q1 > 0.0 && q1 < mid && mid < q3 && q3 < 1.0);
        Assert.True(mid > 0.5);
    }

    [Fact]
    public void SidebarSlidePanel_ComputeSlideOpacityAndWorkspaceMargin_ScaleSmoothly()
    {
        Assert.Equal(0.0, SidebarSlidePanel.ComputeSlideOpacity(0.0), 6);
        Assert.Equal(1.0, SidebarSlidePanel.ComputeSlideOpacity(1.0), 6);

        var o1 = SidebarSlidePanel.ComputeSlideOpacity(0.25);
        var o2 = SidebarSlidePanel.ComputeSlideOpacity(0.5);
        var o3 = SidebarSlidePanel.ComputeSlideOpacity(0.75);
        Assert.True(o1 > 0.0 && o1 < o2 && o2 < o3 && o3 < 1.0);

        Assert.Equal(10.0, SidebarSlidePanel.ComputeWorkspaceLeftMargin(0.0), 6);
        Assert.Equal(7.0, SidebarSlidePanel.ComputeWorkspaceLeftMargin(0.5), 6);
        Assert.Equal(4.0, SidebarSlidePanel.ComputeWorkspaceLeftMargin(1.0), 6);
    }

    [Theory]
    [InlineData(1.0, 252.0, 0.0)]
    [InlineData(0.5, 126.0, -126.0)]
    [InlineData(0.0, 0.0, -252.0)]
    public void SidebarSlidePanel_MeasureAndArrange_SlidesChildWithoutSquishingWidth(
        double progress,
        double expectedVisibleWidth,
        double expectedChildX)
    {
        var child = new Border();
        var panel = new SidebarSlidePanel
        {
            PanelWidth = 252.0,
            RevealProgress = progress,
            Child = child
        };

        panel.Measure(new Size(1000.0, 600.0));
        Assert.Equal(expectedVisibleWidth, panel.DesiredSize.Width, 3);

        panel.Arrange(new Rect(0.0, 0.0, panel.DesiredSize.Width, 600.0));
        Assert.Equal(expectedChildX, child.Bounds.X, 3);
        Assert.Equal(0.0, child.Bounds.Y, 3);
        Assert.Equal(252.0, child.Bounds.Width, 3);
        Assert.Equal(600.0, child.Bounds.Height, 3);
    }

    [Theory]
    [InlineData(1.0, 264.0)]
    [InlineData(0.5, 132.0)]
    [InlineData(0.0, 0.0)]
    public void SidebarSlidePanel_SlideFromRight_KeepsChildAnchoredAtZeroWithFixedWidth(
        double progress,
        double expectedVisibleWidth)
    {
        var child = new Border();
        var panel = new SidebarSlidePanel
        {
            PanelWidth = 264.0,
            RevealProgress = progress,
            SlideFromRight = true,
            Child = child
        };

        panel.Measure(new Size(1000.0, 600.0));
        Assert.Equal(expectedVisibleWidth, panel.DesiredSize.Width, 3);

        panel.Arrange(new Rect(0.0, 0.0, panel.DesiredSize.Width, 600.0));
        Assert.Equal(0.0, child.Bounds.X, 3);
        Assert.Equal(0.0, child.Bounds.Y, 3);
        Assert.Equal(264.0, child.Bounds.Width, 3);
        Assert.Equal(600.0, child.Bounds.Height, 3);
    }
}
