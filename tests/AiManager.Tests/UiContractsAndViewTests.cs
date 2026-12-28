using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class UiContractsAndViewTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AiManager.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate repository root.");
    }

    [Fact]
    public void XamlContracts_PreserveIdleMascotsAndGuardShellsStopButton()
    {
        var root = FindRepoRoot();
        var mainXaml = File.ReadAllText(Path.Combine(root, "src", "AiManager", "Views", "MainWindow.axaml"));
        Assert.Contains("<ctrl:WorkingMascot IsActive=\"{Binding IsWorking}\" />", mainXaml);
        Assert.Contains("<ctrl:WorkingMascot IsActive=\"{Binding IsWorking, FallbackValue=False}\" IsVisible=\"{Binding IsWorking, FallbackValue=False}\" />", mainXaml);

        var shellsXaml = File.ReadAllText(Path.Combine(root, "src", "AiManager", "Views", "Modals", "ShellsModalView.axaml"));
        Assert.Contains("IsVisible=\"{Binding IsRunning, FallbackValue=False, TargetNullValue=False}\"", shellsXaml);
    }

    [Fact]
    public void ControlContracts_GuardHiddenRevealAndUseEnvironmentNewLineLength()
    {
        var root = FindRepoRoot();
        var md = File.ReadAllText(Path.Combine(root, "src", "AiManager", "Controls", "SimpleMarkdownBlock.cs"));
        Assert.Contains("!IsEffectivelyVisible", md);

        var mascot = File.ReadAllText(Path.Combine(root, "src", "AiManager", "Controls", "WorkingMascot.cs"));
        Assert.Contains("if (!IsEffectivelyVisible)", mascot);

        var term = File.ReadAllText(Path.Combine(root, "src", "AiManager", "Controls", "TerminalEmulatorControl.cs"));
        Assert.Contains("if (!IsEffectivelyVisible)", term);
        Assert.Contains("OnPointerCaptureLost", term);

        var link = File.ReadAllText(Path.Combine(root, "src", "AiManager", "Controls", "LinkSelectableTextBlock.cs"));
        Assert.Contains("offset += Environment.NewLine.Length;", link);
    }

    [Fact]
    public void ConversationScrollState_ResolvesNavigationWithUnmaterializedHeadMessages()
    {
        double[] ys = [double.NegativeInfinity, double.NegativeInfinity, 100.0, 500.0];
        var prev = ConversationScrollState.ResolveUserMessageNavigation(
            messageCount: 4,
            direction: -1,
            currentNavIndex: null,
            messageTargetYs: ys,
            scrollOffsetY: 600.0,
            bottomScrollY: 800.0,
            spacerHeight: 0);
        Assert.Equal(3, prev.MessageIndex);
        Assert.False(prev.ScrollToBottom);

        var prevFromMid = ConversationScrollState.ResolveUserMessageNavigation(
            messageCount: 4,
            direction: -1,
            currentNavIndex: null,
            messageTargetYs: ys,
            scrollOffsetY: 300.0,
            bottomScrollY: 800.0,
            spacerHeight: 0);
        Assert.Equal(2, prevFromMid.MessageIndex);

        var nextToBottom = ConversationScrollState.ResolveUserMessageNavigation(
            messageCount: 4,
            direction: 1,
            currentNavIndex: null,
            messageTargetYs: ys,
            scrollOffsetY: 600.0,
            bottomScrollY: 800.0,
            spacerHeight: 0);
        Assert.True(nextToBottom.ScrollToBottom);
    }

    [Fact]
    public async Task MainViewModel_HasAnyOverlayModalOpenCoversAllModals()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "aim-modal-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(
                Path.Combine(tempDir, "agents.json"),
                Path.Combine(tempDir, "config.json"),
                Path.Combine(tempDir, "slash.json"),
                Path.Combine(tempDir, "models.json"));
            var vm = new MainViewModel(store, new ClaudeSessionCatalog(Path.Combine(tempDir, "projects")), userProfileOverride: tempDir);

            Assert.False(vm.HasAnyOverlayModalOpen);

            vm.GitDiff.IsOpen = true;
            Assert.True(vm.HasAnyOverlayModalOpen);
            vm.OpenPalette();
            Assert.False(vm.GitDiff.IsOpen);
            Assert.True(vm.IsPaletteOpen);

            vm.OpenSettings();
            Assert.False(vm.IsPaletteOpen);
            Assert.True(vm.IsSettingsOpen);

            vm.OpenNewAgent();
            Assert.False(vm.IsSettingsOpen);
            Assert.True(vm.IsNewAgentOpen);

            await vm.OpenHostModalAsync();
            Assert.False(vm.IsNewAgentOpen);
            Assert.True(vm.IsHostModalOpen);
            Assert.True(vm.HasAnyOverlayModalOpen);

            vm.CloseHostModal();
            Assert.False(vm.HasAnyOverlayModalOpen);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, true);
            }
        }
    }
}
