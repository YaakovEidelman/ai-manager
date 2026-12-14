using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AiManager.Services;

public static partial class DisplayScaleService
{
    public const double MinScale = 0.75;
    public const double MaxScale = 2.5;

    [GeneratedRegex(@"^\s*monitor\s*=\s*[^,\r\n]*,[^,\r\n]*,[^,\r\n]*,\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Multiline)]
    private static partial Regex HyprlandMonitorRegex();

    [GeneratedRegex(@"^\s*output\s+\S+.*?\bscale\s+([0-9]+(?:\.[0-9]+)?)", RegexOptions.Multiline)]
    private static partial Regex SwayOutputRegex();

    [GeneratedRegex(@"^\s*Xft\.dpi\s*:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex XftDpiRegex();

    [GeneratedRegex(@"^(\S+)\s+connected\s+(primary\s+)?(\d+)x(\d+)\+\d+\+\d+.*?(\d+)mm\s*x\s*(\d+)mm", RegexOptions.Multiline)]
    private static partial Regex XrandrConnectedRegex();

    [GeneratedRegex(@"(?:uint32\s+)?([0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex NumberTokenRegex();

    public static double ClampScale(double scale)
    {
        if (double.IsNaN(scale) || double.IsInfinity(scale) || scale <= 0)
        {
            return 1.0;
        }

        return Math.Round(Math.Clamp(scale, MinScale, MaxScale), 2);
    }

    public static double ComputeLayoutMultiplier(
        double? configuredUiScale,
        double detectedDesktopScale,
        double windowRenderScaling,
        bool isLinux)
    {
        if (configuredUiScale is > 0)
        {
            return ClampScale(configuredUiScale.Value);
        }

        if (!isLinux)
        {
            return 1.0;
        }

        var safeRender = windowRenderScaling > 0.1 ? windowRenderScaling : 1.0;
        if (detectedDesktopScale <= 0.1)
        {
            return 1.0;
        }

        var ratio = detectedDesktopScale / safeRender;
        if (Math.Abs(ratio - 1.0) < 0.04)
        {
            return 1.0;
        }

        return ClampScale(ratio);
    }

    public static double? ParseMonitorsXml(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            var doc = XDocument.Parse(xml);
            var monitors = doc.Descendants("logicalmonitor").ToList();
            double? fallback = null;

            foreach (var monitor in monitors)
            {
                var scaleEl = monitor.Element("scale");
                if (scaleEl is null ||
                    !double.TryParse(scaleEl.Value.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) ||
                    scale <= 0)
                {
                    continue;
                }

                var isPrimary = string.Equals(
                    monitor.Element("primary")?.Value.Trim(),
                    "yes",
                    StringComparison.OrdinalIgnoreCase);
                if (isPrimary)
                {
                    return scale;
                }

                fallback ??= scale;
            }

            return fallback;
        }
        catch
        {
            return null;
        }
    }

    public static double? ParseKdeGlobals(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var currentSection = string.Empty;
        double? scaleFactor = null;
        double? forceFontDpi = null;

        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] == '#' || line[0] == ';')
            {
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                currentSection = line[1..^1].Trim();
                continue;
            }

            var eq = line.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = line[..eq].Trim();
            var value = line[(eq + 1)..].Trim();

            if (string.Equals(currentSection, "KScreen", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(key, "ScaleFactor", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedScale) &&
                parsedScale > 0)
            {
                scaleFactor = parsedScale;
            }
            else if (string.Equals(currentSection, "General", StringComparison.OrdinalIgnoreCase) &&
                     string.Equals(key, "forceFontDPI", StringComparison.OrdinalIgnoreCase) &&
                     double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsedDpi) &&
                     parsedDpi > 0)
            {
                forceFontDpi = parsedDpi / 96.0;
            }
        }

        if (scaleFactor is > 0)
        {
            return scaleFactor;
        }

        return forceFontDpi;
    }

    public static double? ParseXfceXsettings(string? xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
        {
            return null;
        }

        try
        {
            var doc = XDocument.Parse(xml);
            double? windowScale = null;
            double? dpiScale = null;

            foreach (var prop in doc.Descendants("property"))
            {
                var name = prop.Attribute("name")?.Value;
                var valStr = prop.Attribute("value")?.Value;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(valStr))
                {
                    continue;
                }

                if (string.Equals(name, "WindowScalingFactor", StringComparison.OrdinalIgnoreCase) &&
                    double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var ws) &&
                    ws > 0)
                {
                    windowScale = ws;
                }
                else if (string.Equals(name, "DPI", StringComparison.OrdinalIgnoreCase) &&
                         double.TryParse(valStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var dpi) &&
                         dpi > 0)
                {
                    var normalizedDpi = dpi > 1000 ? dpi / 1024.0 : dpi;
                    dpiScale = normalizedDpi / 96.0;
                }
            }

            if (dpiScale is > 1.0 && (windowScale is null || Math.Abs(windowScale.Value - 1.0) < 0.01))
            {
                return dpiScale;
            }

            if (windowScale is > 0 && dpiScale is > 0)
            {
                return Math.Max(windowScale.Value, dpiScale.Value);
            }

            return windowScale ?? dpiScale;
        }
        catch
        {
            return null;
        }
    }

    public static double? ParseHyprlandConfig(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var cleanedLines = content
            .Split('\n')
            .Where(l => !l.TrimStart().StartsWith('#'));
        var cleaned = string.Join('\n', cleanedLines);

        foreach (Match match in HyprlandMonitorRegex().Matches(cleaned))
        {
            if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) &&
                scale > 0)
            {
                return scale;
            }
        }

        return null;
    }

    public static double? ParseSwayConfig(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var cleanedLines = content
            .Split('\n')
            .Where(l => !l.TrimStart().StartsWith('#'));
        var cleaned = string.Join('\n', cleanedLines);

        foreach (Match match in SwayOutputRegex().Matches(cleaned))
        {
            if (double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) &&
                scale > 0)
            {
                return scale;
            }
        }

        return null;
    }

    public static double? ParseXftDpi(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var match = XftDpiRegex().Match(content);
        if (match.Success &&
            double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dpi) &&
            dpi > 0)
        {
            return dpi / 96.0;
        }

        return null;
    }

    public static double? ParseXrandrPhysicalScale(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        double? fallback = null;
        foreach (Match match in XrandrConnectedRegex().Matches(output))
        {
            var isPrimary = match.Groups[2].Success;
            if (!double.TryParse(match.Groups[3].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var widthPx) ||
                !double.TryParse(match.Groups[5].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var widthMm) ||
                widthPx <= 0 ||
                widthMm <= 0)
            {
                continue;
            }

            var dpi = widthPx / (widthMm / 25.4);
            var scale = dpi < 115.0
                ? 1.0
                : Math.Clamp(Math.Round(dpi / 96.0 * 4.0) / 4.0, 1.0, MaxScale);

            if (isPrimary)
            {
                return scale;
            }

            fallback ??= scale;
        }

        return fallback;
    }

    public static double DetectLinuxDesktopScale(
        Func<string, string?>? readFile = null,
        Func<string, string, string?>? runCommand = null,
        Func<string, string?>? getEnv = null,
        string? homeDir = null)
    {
        var fileReader = readFile ?? TryReadFile;
        var cmdRunner = runCommand ?? TryRunCommand;
        var envGetter = getEnv ?? Environment.GetEnvironmentVariable;
        var home = string.IsNullOrWhiteSpace(homeDir)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : homeDir;
        var xdgConfig = envGetter("XDG_CONFIG_HOME");
        var configRoot = !string.IsNullOrWhiteSpace(xdgConfig)
            ? xdgConfig
            : Path.Combine(home, ".config");

        double? baseDisplayScale =
            ParseMonitorsXml(fileReader(Path.Combine(configRoot, "monitors.xml")))
            ?? ParseKdeGlobals(fileReader(Path.Combine(configRoot, "kdeglobals")))
            ?? ParseXfceXsettings(fileReader(Path.Combine(configRoot, "xfce4", "xfconf", "xfce-perchannel-xml", "xsettings.xml")))
            ?? ParseHyprlandConfig(fileReader(Path.Combine(configRoot, "hypr", "monitors.conf")))
            ?? ParseHyprlandConfig(fileReader(Path.Combine(configRoot, "hypr", "hyprland.conf")))
            ?? ParseSwayConfig(fileReader(Path.Combine(configRoot, "sway", "config")));

        if (baseDisplayScale is null)
        {
            var gsettingsScale = ParsePositiveScaleToken(cmdRunner("gsettings", "get org.gnome.desktop.interface scaling-factor"));
            if (gsettingsScale is > 0)
            {
                baseDisplayScale = gsettingsScale;
            }
        }

        if (baseDisplayScale is null &&
            double.TryParse(envGetter("GDK_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var gdkScale) &&
            gdkScale > 0)
        {
            baseDisplayScale = gdkScale;
        }

        double? textScale =
            ParsePositiveScaleToken(cmdRunner("gsettings", "get org.gnome.desktop.interface text-scaling-factor"))
            ?? ParsePositiveScaleToken(cmdRunner("gsettings", "get org.cinnamon.desktop.interface text-scaling-factor"))
            ?? ParsePositiveScaleToken(cmdRunner("gsettings", "get org.mate.interface text-scaling-factor"));

        if (textScale is null &&
            double.TryParse(envGetter("GDK_DPI_SCALE"), NumberStyles.Float, CultureInfo.InvariantCulture, out var gdkDpiScale) &&
            gdkDpiScale > 0)
        {
            textScale = gdkDpiScale;
        }

        double? xftScale = null;
        var hasDisplayScaleOverOne = baseDisplayScale is > 1.01;
        var hasNonUnitTextScale = textScale is > 0 && Math.Abs(textScale.Value - 1.0) >= 0.01;
        if (!hasDisplayScaleOverOne && !hasNonUnitTextScale)
        {
            xftScale = ParseXftDpi(cmdRunner("xrdb", "-query"))
                ?? ParseXftDpi(fileReader(Path.Combine(home, ".Xresources")))
                ?? ParseXftDpi(fileReader(Path.Combine(home, ".Xdefaults")));
        }

        double? combined = null;
        if (baseDisplayScale is not null && textScale is not null)
        {
            combined = baseDisplayScale.Value * textScale.Value;
        }
        else if (baseDisplayScale is not null)
        {
            combined = baseDisplayScale.Value;
        }
        else if (textScale is not null)
        {
            combined = textScale.Value;
        }
        else if (xftScale is not null)
        {
            combined = xftScale.Value;
        }
        else
        {
            combined = ParseXrandrPhysicalScale(cmdRunner("xrandr", "--query"));
        }

        return combined is > 0 ? ClampScale(combined.Value) : 1.0;
    }

    private static double? ParsePositiveScaleToken(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var match = NumberTokenRegex().Match(output);
        if (match.Success &&
            double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var val) &&
            val > 0)
        {
            return val;
        }

        return null;
    }

    private static string? TryReadFile(string path)
    {
        try
        {
            return File.Exists(path) ? File.ReadAllText(path) : null;
        }
        catch
        {
            return null;
        }
    }

    private static string? TryRunCommand(string fileName, string arguments)
    {
        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = fileName,
                    Arguments = arguments,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true
                }
            };
            if (!process.Start())
            {
                return null;
            }

            var output = process.StandardOutput.ReadToEnd();
            if (!process.WaitForExit(250))
            {
                try
                {
                    process.Kill();
                }
                catch
                {
                }

                return null;
            }

            return process.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }
}
