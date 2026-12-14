using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class DisplayScaleTests
{
    [Fact]
    public void ComputeLayoutMultiplier_HandlesAutoManualAndAvoidsDoubleScaling()
    {
        Assert.Equal(1.0, DisplayScaleService.ComputeLayoutMultiplier(null, 1.5, 1.0, isLinux: false));
        Assert.Equal(1.5, DisplayScaleService.ComputeLayoutMultiplier(1.5, 1.0, 1.0, isLinux: false));
        Assert.Equal(1.5, DisplayScaleService.ComputeLayoutMultiplier(null, 1.5, 1.0, isLinux: true));
        Assert.Equal(1.0, DisplayScaleService.ComputeLayoutMultiplier(null, 1.5, 1.5, isLinux: true));
        Assert.Equal(1.25, DisplayScaleService.ComputeLayoutMultiplier(null, 2.5, 2.0, isLinux: true));
        Assert.Equal(2.5, DisplayScaleService.ComputeLayoutMultiplier(4.0, 1.0, 1.0, isLinux: true));
        Assert.Equal(0.75, DisplayScaleService.ComputeLayoutMultiplier(0.2, 1.0, 1.0, isLinux: true));
        Assert.Equal(1.0, DisplayScaleService.ComputeLayoutMultiplier(double.NaN, 1.0, 1.0, isLinux: true));
    }

    [Fact]
    public void ParseMonitorsXml_PrefersPrimaryAndFallsBackToFirstValid()
    {
        var xml = """
            <monitors version="2">
              <configuration>
                <logicalmonitor>
                  <scale>1.25</scale>
                </logicalmonitor>
                <logicalmonitor>
                  <scale>1.75</scale>
                  <primary>yes</primary>
                </logicalmonitor>
              </configuration>
            </monitors>
            """;

        Assert.Equal(1.75, DisplayScaleService.ParseMonitorsXml(xml));

        var noPrimaryXml = """
            <monitors version="2">
              <configuration>
                <logicalmonitor>
                  <scale>1.5</scale>
                </logicalmonitor>
              </configuration>
            </monitors>
            """;

        Assert.Equal(1.5, DisplayScaleService.ParseXfceXsettings(null) ?? DisplayScaleService.ParseMonitorsXml(noPrimaryXml));
        Assert.Null(DisplayScaleService.ParseMonitorsXml("not xml"));
    }

    [Fact]
    public void ParseKdeGlobals_ReadsKScreenScaleFactorOrForceFontDpi()
    {
        var kdeWithScale = """
            [KScreen]
            ScaleFactor=1.5

            [General]
            forceFontDPI=120
            """;
        Assert.Equal(1.5, DisplayScaleService.ParseKdeGlobals(kdeWithScale));

        var kdeDpiOnly = """
            [General]
            forceFontDPI=144
            """;
        Assert.Equal(1.5, DisplayScaleService.ParseKdeGlobals(kdeDpiOnly));
    }

    [Fact]
    public void ParseXfceXsettings_ReadsWindowScalingAndDpi()
    {
        var xfceWindowScale = """
            <channel name="xsettings" version="1.0">
              <property name="Xfce" type="empty">
                <property name="WindowScalingFactor" type="int" value="2"/>
                <property name="DPI" type="int" value="96"/>
              </property>
            </channel>
            """;
        Assert.Equal(2.0, DisplayScaleService.ParseXfceXsettings(xfceWindowScale));

        var xfceDpiOnly = """
            <channel name="xsettings" version="1.0">
              <property name="Xft" type="empty">
                <property name="DPI" type="int" value="120"/>
              </property>
              <property name="Gdk" type="empty">
                <property name="WindowScalingFactor" type="int" value="1"/>
              </property>
            </channel>
            """;
        Assert.Equal(1.25, DisplayScaleService.ParseXfceXsettings(xfceDpiOnly));
    }

    [Fact]
    public void ParseHyprlandSwayXftAndXrandr_ExtractsExpectedScales()
    {
        var hypr = """
            # monitor=DP-1,1920x1080,0x0,2
            monitor=eDP-1,2560x1600@60,0x0,1.6
            """;
        Assert.Equal(1.6, DisplayScaleService.ParseHyprlandConfig(hypr));

        var sway = """
            # output DP-1 scale 2
            output eDP-1 resolution 2880x1800 scale 1.5
            """;
        Assert.Equal(1.5, DisplayScaleService.ParseSwayConfig(sway));

        var xresources = "Xft.dpi: 144\n";
        Assert.Equal(1.5, DisplayScaleService.ParseXftDpi(xresources));

        var xrandr4k = "eDP-1 connected primary 3840x2160+0+0 (normal left inverted right x axis y axis) 344mm x 194mm";
        Assert.Equal(2.75 > 2.5 ? 2.5 : 2.75, DisplayScaleService.ParseXrandrPhysicalScale(xrandr4k));

        var xrandr1080p = "HDMI-1 connected primary 1920x1080+0+0 (normal left inverted right x axis y axis) 527mm x 296mm";
        Assert.Equal(1.0, DisplayScaleService.ParseXrandrPhysicalScale(xrandr1080p));
    }

    [Fact]
    public void DetectLinuxDesktopScale_CombinesGnomeBaseAndTextScaling_AndFallsBackToXrandr()
    {
        var home = Path.Combine(Path.GetTempPath(), "fake-home");
        var monitorsPath = Path.Combine(home, ".config", "monitors.xml");
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [monitorsPath] = "<monitors><configuration><logicalmonitor><scale>1</scale><primary>yes</primary></logicalmonitor></configuration></monitors>"
        };

        var scaleCombined = DisplayScaleService.DetectLinuxDesktopScale(
            readFile: p => files.TryGetValue(p, out var val) ? val : null,
            runCommand: (exe, args) => exe == "gsettings" && args.Contains("text-scaling-factor", StringComparison.Ordinal)
                ? "1.25"
                : null,
            getEnv: _ => null,
            homeDir: home);

        Assert.Equal(1.25, scaleCombined);

        var scaleXrandr = DisplayScaleService.DetectLinuxDesktopScale(
            readFile: _ => null,
            runCommand: (exe, args) => exe == "xrandr"
                ? "eDP-1 connected primary 2880x1800+0+0 (normal) 302mm x 189mm"
                : null,
            getEnv: _ => null,
            homeDir: home);

        Assert.Equal(2.5, scaleXrandr);
    }

    [Fact]
    public async Task MainViewModel_SaveSettings_PersistsAndReloadsUiScale()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-scale-vm-{Guid.NewGuid():N}");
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
            Assert.Null(vm.ConfiguredUiScale);

            vm.OpenSettings();
            Assert.True(vm.IsSettingsScaleAuto);

            vm.SetSettingsUiScale("1.25");
            Assert.True(vm.IsSettingsScale125);

            vm.SaveSettings();
            Assert.Equal(1.25, vm.ConfiguredUiScale);
            Assert.Equal(1.25, store.LoadConfig().UiScale);

            vm.UpdateEffectiveUiScale(1.25, 1.0);
            Assert.Equal("125%", vm.EffectiveUiScaleLabel);
            await vm.ShutdownAllAsync();

            var reloaded = new MainViewModel(store, catalog);
            Assert.Equal(1.25, reloaded.ConfiguredUiScale);
            reloaded.OpenSettings();
            Assert.True(reloaded.IsSettingsScale125);
            reloaded.SetSettingsUiScale("");
            reloaded.SaveSettings();
            Assert.Null(reloaded.ConfiguredUiScale);
            Assert.Null(store.LoadConfig().UiScale);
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
