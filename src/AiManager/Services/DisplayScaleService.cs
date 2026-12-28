using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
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

    [GeneratedRegex(@"^\s*gtk-xft-dpi\s*=\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex GtkXftDpiRegex();

    [GeneratedRegex(@"^\s*Xft/DPI\s+([0-9]+(?:\.[0-9]+)?)", RegexOptions.Multiline | RegexOptions.IgnoreCase)]
    private static partial Regex XsettingsdDpiRegex();

    [GeneratedRegex(@"^(\S+)\s+connected\s+(primary\s+)?(\d+)x(\d+)\+\d+\+\d+[^\r\n]*", RegexOptions.Multiline)]
    private static partial Regex XrandrConnectedRegex();

    [GeneratedRegex(@"(\d+)mm\s*x\s*(\d+)mm")]
    private static partial Regex XrandrSizeMmRegex();

    [GeneratedRegex(@"(?:uint32\s+)?([0-9]+(?:\.[0-9]+)?)")]
    private static partial Regex NumberTokenRegex();

    [GeneratedRegex(@"\(\s*-?\d+\s*,\s*-?\d+\s*,\s*([0-9]+(?:\.[0-9]+)?)\s*,\s*(?:uint32\s+)?\d+\s*,\s*(true|false)\b", RegexOptions.IgnoreCase)]
    private static partial Regex MutterLogicalMonitorRegex();

    [GeneratedRegex(@"\x1B\[[0-9;]*[A-Za-z]")]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"Scale:\s*([0-9]+(?:\.[0-9]+)?)", RegexOptions.IgnoreCase)]
    private static partial Regex ScaleLabelRegex();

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
        bool isLinux,
        int screenPixelWidth = 0)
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
        if (detectedDesktopScale > 1.01)
        {
            var ratio = detectedDesktopScale / safeRender;
            if (Math.Abs(ratio - 1.0) < 0.04)
            {
                return 1.0;
            }

            return ClampScale(ratio);
        }

        if (safeRender <= 1.01 && screenPixelWidth >= 2560)
        {
            return ClampScale(ScaleFromResolutionWidth(screenPixelWidth));
        }

        return 1.0;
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

    public static double? ParseKwinOutputConfigJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            double? preferred = null;
            double? fallback = null;
            InspectKwinJsonElement(doc.RootElement, ref preferred, ref fallback);
            return preferred ?? fallback;
        }
        catch
        {
            return null;
        }
    }

    public static double? ParseKscreenDoctorOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var clean = AnsiEscapeRegex().Replace(output, string.Empty);
        double? preferred = null;
        double? fallback = null;
        var currentEnabled = true;
        var currentPriority = int.MaxValue;

        foreach (var rawLine in clean.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.StartsWith("Output:", StringComparison.OrdinalIgnoreCase))
            {
                currentEnabled = !line.Contains("disabled", StringComparison.OrdinalIgnoreCase);
                currentPriority = int.MaxValue;
                continue;
            }

            if (line.Equals("enabled", StringComparison.OrdinalIgnoreCase))
            {
                currentEnabled = true;
                continue;
            }

            if (line.Equals("disabled", StringComparison.OrdinalIgnoreCase))
            {
                currentEnabled = false;
                continue;
            }

            if (line.StartsWith("priority ", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(line[9..].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var prio))
            {
                currentPriority = prio;
                continue;
            }

            var scaleMatch = ScaleLabelRegex().Match(line);
            if (currentEnabled &&
                scaleMatch.Success &&
                double.TryParse(scaleMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) &&
                scale > 0)
            {
                if (currentPriority == 1)
                {
                    preferred ??= scale;
                }

                fallback ??= scale;
            }
        }

        return preferred ?? fallback;
    }

    public static double? ParseMutterDisplayConfigOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        double? fallback = null;
        foreach (Match match in MutterLogicalMonitorRegex().Matches(output))
        {
            if (!double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) ||
                scale <= 0)
            {
                continue;
            }

            if (string.Equals(match.Groups[2].Value, "true", StringComparison.OrdinalIgnoreCase))
            {
                return scale;
            }

            fallback ??= scale;
        }

        return fallback;
    }

    public static double? ParseHyprctlMonitorsJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            double? fallback = null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (item.TryGetProperty("disabled", out var disabledProp) &&
                    disabledProp.ValueKind == JsonValueKind.True)
                {
                    continue;
                }

                if (!item.TryGetProperty("scale", out var scaleProp) ||
                    scaleProp.ValueKind != JsonValueKind.Number ||
                    !scaleProp.TryGetDouble(out var scale) ||
                    scale <= 0)
                {
                    continue;
                }

                if (item.TryGetProperty("focused", out var focusedProp) &&
                    focusedProp.ValueKind == JsonValueKind.True)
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

    public static double? ParseSwayOutputsJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            double? fallback = null;
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (item.TryGetProperty("active", out var activeProp) &&
                    activeProp.ValueKind == JsonValueKind.False)
                {
                    continue;
                }

                if (!item.TryGetProperty("scale", out var scaleProp) ||
                    scaleProp.ValueKind != JsonValueKind.Number ||
                    !scaleProp.TryGetDouble(out var scale) ||
                    scale <= 0)
                {
                    continue;
                }

                if (item.TryGetProperty("focused", out var focusedProp) &&
                    focusedProp.ValueKind == JsonValueKind.True)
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

    public static double? ParseWlrRandrOutput(string? output)
    {
        if (string.IsNullOrWhiteSpace(output))
        {
            return null;
        }

        var enabled = true;
        foreach (var rawLine in output.Split('\n'))
        {
            if (rawLine.Length > 0 && !char.IsWhiteSpace(rawLine[0]))
            {
                enabled = true;
                continue;
            }

            var line = rawLine.Trim();
            if (line.StartsWith("Enabled:", StringComparison.OrdinalIgnoreCase))
            {
                enabled = line.Contains("yes", StringComparison.OrdinalIgnoreCase);
                continue;
            }

            var match = ScaleLabelRegex().Match(line);
            if (enabled &&
                match.Success &&
                double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var scale) &&
                scale > 0)
            {
                return scale;
            }
        }

        return null;
    }

    public static double? ParseGtkSettingsIni(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var match = GtkXftDpiRegex().Match(content);
        if (match.Success &&
            double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dpi) &&
            dpi > 0)
        {
            var normalizedDpi = dpi > 1000 ? dpi / 1024.0 : dpi;
            return normalizedDpi / 96.0;
        }

        return null;
    }

    public static double? ParseXsettingsdConf(string? content)
    {
        if (string.IsNullOrWhiteSpace(content))
        {
            return null;
        }

        var match = XsettingsdDpiRegex().Match(content);
        if (match.Success &&
            double.TryParse(match.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dpi) &&
            dpi > 0)
        {
            var normalizedDpi = dpi > 1000 ? dpi / 1024.0 : dpi;
            return normalizedDpi / 96.0;
        }

        return null;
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
                widthPx <= 0)
            {
                continue;
            }

            double scale;
            var sizeMatch = XrandrSizeMmRegex().Match(match.Value);
            if (sizeMatch.Success &&
                double.TryParse(sizeMatch.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var widthMm) &&
                widthMm > 0)
            {
                var dpi = widthPx / (widthMm / 25.4);
                scale = dpi < 108.0
                    ? 1.0
                    : Math.Clamp(Math.Round(dpi / 96.0 * 4.0) / 4.0, 1.0, MaxScale);
            }
            else
            {
                scale = ScaleFromResolutionWidth((int)Math.Round(widthPx));
            }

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

        var desktop = envGetter("XDG_CURRENT_DESKTOP") ?? string.Empty;
        var hasHyprland = !string.IsNullOrWhiteSpace(envGetter("HYPRLAND_INSTANCE_SIGNATURE"));
        var hasSway = !string.IsNullOrWhiteSpace(envGetter("SWAYSOCK"));
        var hasWayland = !string.IsNullOrWhiteSpace(envGetter("WAYLAND_DISPLAY"));
        var hasDisplay = !string.IsNullOrWhiteSpace(envGetter("DISPLAY"));

        double? baseDisplayScale =
            ParseMonitorsXml(fileReader(Path.Combine(configRoot, "monitors.xml")))
            ?? ParseKdeGlobals(fileReader(Path.Combine(configRoot, "kdeglobals")))
            ?? ParseKwinOutputConfigJson(fileReader(Path.Combine(configRoot, "kwinoutputconfig.json")))
            ?? ParseXfceXsettings(fileReader(Path.Combine(configRoot, "xfce4", "xfconf", "xfce-perchannel-xml", "xsettings.xml")))
            ?? ParseHyprlandConfig(fileReader(Path.Combine(configRoot, "hypr", "monitors.conf")))
            ?? ParseHyprlandConfig(fileReader(Path.Combine(configRoot, "hypr", "hyprland.conf")))
            ?? ParseSwayConfig(fileReader(Path.Combine(configRoot, "sway", "config")));

        if (baseDisplayScale is null && hasHyprland)
        {
            baseDisplayScale = ParseHyprctlMonitorsJson(cmdRunner("hyprctl", "monitors -j"));
        }

        if (baseDisplayScale is null && hasSway)
        {
            baseDisplayScale = ParseSwayOutputsJson(cmdRunner("swaymsg", "-t get_outputs"));
        }

        if (baseDisplayScale is null && desktop.Contains("KDE", StringComparison.OrdinalIgnoreCase))
        {
            baseDisplayScale = ParseKscreenDoctorOutput(cmdRunner("kscreen-doctor", "-o"));
        }

        if (baseDisplayScale is null &&
            (desktop.Contains("GNOME", StringComparison.OrdinalIgnoreCase) ||
             desktop.Contains("ubuntu", StringComparison.OrdinalIgnoreCase) ||
             desktop.Contains("Unity", StringComparison.OrdinalIgnoreCase) ||
             (hasWayland && !hasHyprland && !hasSway)))
        {
            baseDisplayScale = ParseMutterDisplayConfigOutput(
                cmdRunner("gdbus", "call --session --dest org.gnome.Mutter.DisplayConfig --object-path /org/gnome/Mutter/DisplayConfig --method org.gnome.Mutter.DisplayConfig.GetCurrentState"));
        }

        if (baseDisplayScale is null && hasWayland)
        {
            baseDisplayScale = ParseWlrRandrOutput(cmdRunner("wlr-randr", string.Empty));
        }

        if (baseDisplayScale is null)
        {
            var gsettingsScale = ParsePositiveScaleToken(cmdRunner("gsettings", "get org.gnome.desktop.interface scaling-factor"));
            if (gsettingsScale is > 0)
            {
                baseDisplayScale = gsettingsScale;
            }
        }

        if (baseDisplayScale is null)
        {
            baseDisplayScale =
                ParsePositiveEnvScale(envGetter("GDK_SCALE"))
                ?? ParsePositiveEnvScale(envGetter("QT_SCALE_FACTOR"))
                ?? ParsePositiveEnvScale(envGetter("ELM_SCALE"));
        }

        double? textScale =
            ParsePositiveScaleToken(cmdRunner("gsettings", "get org.gnome.desktop.interface text-scaling-factor"))
            ?? ParsePositiveScaleToken(cmdRunner("gsettings", "get org.cinnamon.desktop.interface text-scaling-factor"))
            ?? ParsePositiveScaleToken(cmdRunner("gsettings", "get org.mate.interface text-scaling-factor"))
            ?? ParsePositiveEnvScale(envGetter("GDK_DPI_SCALE"));

        var hasDisplayScaleOverOne = baseDisplayScale is > 1.01;
        var hasNonUnitTextScale = textScale is > 0 && Math.Abs(textScale.Value - 1.0) >= 0.01;

        double? xftScale = null;
        if (!hasDisplayScaleOverOne && !hasNonUnitTextScale)
        {
            xftScale = (hasDisplay || runCommand is not null ? ParseXftDpi(cmdRunner("xrdb", "-query")) : null)
                ?? ParseXftDpi(fileReader(Path.Combine(home, ".Xresources")))
                ?? ParseXftDpi(fileReader(Path.Combine(home, ".Xdefaults")))
                ?? ParseGtkSettingsIni(fileReader(Path.Combine(configRoot, "gtk-3.0", "settings.ini")))
                ?? ParseGtkSettingsIni(fileReader(Path.Combine(configRoot, "gtk-4.0", "settings.ini")))
                ?? ParseXsettingsdConf(fileReader(Path.Combine(configRoot, "xsettingsd", "xsettingsd.conf")));

            if (xftScale is null &&
                double.TryParse(envGetter("QT_FONT_DPI"), NumberStyles.Float, CultureInfo.InvariantCulture, out var qtDpi) &&
                qtDpi > 0)
            {
                xftScale = qtDpi / 96.0;
            }
        }

        double? combined = null;
        if (hasDisplayScaleOverOne && hasNonUnitTextScale)
        {
            combined = baseDisplayScale!.Value * textScale!.Value;
        }
        else if (hasDisplayScaleOverOne)
        {
            combined = baseDisplayScale!.Value;
        }
        else if (hasNonUnitTextScale)
        {
            combined = textScale!.Value;
        }
        else if (xftScale is > 1.01)
        {
            combined = xftScale.Value;
        }
        else if (hasDisplay || runCommand is not null)
        {
            combined = ParseXrandrPhysicalScale(cmdRunner("xrandr", "--query"));
        }

        combined ??= xftScale ?? baseDisplayScale ?? textScale;
        return combined is > 0 ? ClampScale(combined.Value) : 1.0;
    }

    private static double ScaleFromResolutionWidth(int widthPx)
    {
        if (widthPx >= 3600)
        {
            return 2.0;
        }

        if (widthPx >= 2800)
        {
            return 1.75;
        }

        if (widthPx >= 2560)
        {
            return 1.25;
        }

        return 1.0;
    }

    private static void InspectKwinJsonElement(JsonElement element, ref double? preferred, ref double? fallback)
    {
        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in element.EnumerateArray())
            {
                InspectKwinJsonElement(child, ref preferred, ref fallback);
            }

            return;
        }

        if (element.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (element.TryGetProperty("scale", out var scaleProp) &&
            scaleProp.ValueKind == JsonValueKind.Number &&
            scaleProp.TryGetDouble(out var scale) &&
            scale > 0)
        {
            var isDisabled = element.TryGetProperty("enabled", out var enabledProp) &&
                             enabledProp.ValueKind == JsonValueKind.False;
            if (!isDisabled)
            {
                fallback ??= scale;
                if (element.TryGetProperty("priority", out var prioProp) &&
                    prioProp.ValueKind == JsonValueKind.Number &&
                    prioProp.TryGetInt32(out var prio) &&
                    prio == 0)
                {
                    preferred ??= scale;
                }
            }
        }

        if (element.TryGetProperty("data", out var dataProp))
        {
            InspectKwinJsonElement(dataProp, ref preferred, ref fallback);
        }

        if (element.TryGetProperty("outputs", out var outputsProp))
        {
            InspectKwinJsonElement(outputsProp, ref preferred, ref fallback);
        }
    }

    private static double? ParsePositiveEnvScale(string? raw)
    {
        return double.TryParse(raw?.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var val) && val > 0
            ? val
            : null;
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

            var outTask = process.StandardOutput.ReadToEndAsync();
            var errTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(600))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                }

                return null;
            }

            var output = outTask.GetAwaiter().GetResult();
            _ = errTask;
            return process.ExitCode == 0 ? output : null;
        }
        catch
        {
            return null;
        }
    }
}
