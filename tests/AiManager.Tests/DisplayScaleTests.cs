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
    public void ParseModernLinuxCompositorsAndDpiFiles_ExtractsExpectedScales()
    {
        var kwinJson = """
            [
              {
                "name": "outputs",
                "data": [
                  { "scale": 1.25, "enabled": true, "priority": 1 },
                  { "scale": 1.75, "enabled": true, "priority": 0 }
                ]
              }
            ]
            """;
        Assert.Equal(1.75, DisplayScaleService.ParseKwinOutputConfigJson(kwinJson));

        var kscreenOutput = """
            Output: 1 eDP-1
                    enabled
                    priority 1
                    Scale: 1.5
            Output: 2 HDMI-1
                    disabled
                    Scale: 2
            """;
        Assert.Equal(1.5, DisplayScaleService.ParseKscreenDoctorOutput(kscreenOutput));

        var mutterOutput = "(uint32 1, [(0, 0, 1.5, uint32 0, true, [('eDP-1', 'BOE', '0x0001', '0x0000')], {})])";
        Assert.Equal(1.5, DisplayScaleService.ParseMutterDisplayConfigOutput(mutterOutput));

        var hyprJson = """
            [
              { "name": "HDMI-A-1", "scale": 1.0, "focused": false },
              { "name": "eDP-1", "scale": 1.6, "focused": true }
            ]
            """;
        Assert.Equal(1.6, DisplayScaleService.ParseHyprctlMonitorsJson(hyprJson));

        var swayJson = """
            [
              { "name": "HDMI-A-1", "active": false, "scale": 2.0 },
              { "name": "eDP-1", "active": true, "focused": true, "scale": 1.5 }
            ]
            """;
        Assert.Equal(1.5, DisplayScaleService.ParseSwayOutputsJson(swayJson));

        var wlrOutput = """
            eDP-1 "Vendor"
              Enabled: yes
              Scale: 1.500000
            """;
        Assert.Equal(1.5, DisplayScaleService.ParseWlrRandrOutput(wlrOutput));

        Assert.Equal(1.5, DisplayScaleService.ParseGtkSettingsIni("[Settings]\ngtk-xft-dpi=147456\n"));
        Assert.Equal(1.25, DisplayScaleService.ParseXsettingsdConf("Xft/DPI 122880\n"));
    }

    [Fact]
    public void DetectLinuxDesktopScale_DoesNotShortCircuitOnDefaultUnitTextScaling()
    {
        var home = Path.Combine(Path.GetTempPath(), "fake-home-unit");
        var kwinPath = Path.Combine(home, ".config", "kwinoutputconfig.json");
        var files = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [kwinPath] = """[{"name":"outputs","data":[{"scale":1.5,"enabled":true,"priority":0}]}]"""
        };

        var fromKwin = DisplayScaleService.DetectLinuxDesktopScale(
            readFile: p => files.TryGetValue(p, out var val) ? val : null,
            runCommand: (exe, args) => exe == "gsettings" && args.Contains("text-scaling-factor", StringComparison.Ordinal)
                ? "1.0"
                : null,
            getEnv: _ => null,
            homeDir: home);
        Assert.Equal(1.5, fromKwin);

        var fromXftAfterUnitTextScale = DisplayScaleService.DetectLinuxDesktopScale(
            readFile: _ => null,
            runCommand: (exe, args) =>
            {
                if (exe == "gsettings" && args.Contains("text-scaling-factor", StringComparison.Ordinal))
                {
                    return "1.0";
                }

                if (exe == "xrdb")
                {
                    return "Xft.dpi: 144\n";
                }

                return null;
            },
            getEnv: k => k == "DISPLAY" ? ":0" : null,
            homeDir: home);
        Assert.Equal(1.5, fromXftAfterUnitTextScale);

        Assert.Equal(2.0, DisplayScaleService.ComputeLayoutMultiplier(null, 1.0, 1.0, isLinux: true, screenPixelWidth: 3840));
        Assert.Equal(1.25, DisplayScaleService.ComputeLayoutMultiplier(null, 1.0, 1.0, isLinux: true, screenPixelWidth: 2560));
        Assert.Equal(1.0, DisplayScaleService.ComputeLayoutMultiplier(null, 1.0, 2.0, isLinux: true, screenPixelWidth: 3840));
        Assert.Equal(1.0, DisplayScaleService.ComputeLayoutMultiplier(null, 1.0, 1.0, isLinux: false, screenPixelWidth: 3840));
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
