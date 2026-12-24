using System.Text.Json;

namespace AiManager.Services;

public sealed record ClaudeUserSettings(
    string? DefaultModel,
    string? DefaultPermissionMode,
    IReadOnlyDictionary<string, string> Env,
    bool RemoteControlAtStartup = false,
    string? EffortLevel = null,
    string? VoiceMode = null);

public static class ClaudeSettingsReader
{
    public static ClaudeUserSettings Read(string? workingDirectory = null, string? claudeRootOverride = null)
    {
        string? defaultModel = null;
        string? defaultMode = null;
        string? effortLevel = null;
        string? voiceMode = null;
        var remoteControlAtStartup = false;
        var env = new Dictionary<string, string>(StringComparer.Ordinal);

        var claudeRoot = string.IsNullOrWhiteSpace(claudeRootOverride)
            ? PlatformPaths.GetClaudeRootDirectory()
            : claudeRootOverride;

        ReadLayer(Path.Combine(claudeRoot, "settings.json"), ref defaultModel, ref defaultMode, ref effortLevel, ref voiceMode, ref remoteControlAtStartup, env);

        if (!string.IsNullOrWhiteSpace(workingDirectory))
        {
            var projectClaudeDir = Path.Combine(workingDirectory, ".claude");
            ReadLayer(Path.Combine(projectClaudeDir, "settings.json"), ref defaultModel, ref defaultMode, ref effortLevel, ref voiceMode, ref remoteControlAtStartup, env);
            ReadLayer(Path.Combine(projectClaudeDir, "settings.local.json"), ref defaultModel, ref defaultMode, ref effortLevel, ref voiceMode, ref remoteControlAtStartup, env);
        }

        return new ClaudeUserSettings(defaultModel, defaultMode, env, remoteControlAtStartup, effortLevel, voiceMode);
    }

    private static void ReadLayer(
        string path,
        ref string? defaultModel,
        ref string? defaultMode,
        ref string? effortLevel,
        ref string? voiceMode,
        ref bool remoteControlAtStartup,
        Dictionary<string, string> env)
    {
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            var json = File.ReadAllText(path);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            if (root.TryGetProperty("model", out var modelEl) &&
                modelEl.ValueKind == JsonValueKind.String)
            {
                var model = modelEl.GetString();
                if (!string.IsNullOrWhiteSpace(model))
                {
                    defaultModel = model.Trim();
                }
            }

            if (root.TryGetProperty("effortLevel", out var effortEl) &&
                effortEl.ValueKind == JsonValueKind.String)
            {
                var effort = effortEl.GetString();
                if (!string.IsNullOrWhiteSpace(effort))
                {
                    effortLevel = effort.Trim();
                }
            }

            if (root.TryGetProperty("permissions", out var permsEl) &&
                permsEl.ValueKind == JsonValueKind.Object &&
                permsEl.TryGetProperty("defaultMode", out var modeEl) &&
                modeEl.ValueKind == JsonValueKind.String)
            {
                var mode = modeEl.GetString();
                if (!string.IsNullOrWhiteSpace(mode))
                {
                    defaultMode = mode.Trim();
                }
            }

            if (root.TryGetProperty("remoteControlAtStartup", out var rcEl) &&
                rcEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                remoteControlAtStartup = rcEl.GetBoolean();
            }

            if (root.TryGetProperty("voice", out var voiceEl) &&
                voiceEl.ValueKind == JsonValueKind.Object &&
                voiceEl.TryGetProperty("mode", out var voiceModeEl) &&
                voiceModeEl.ValueKind == JsonValueKind.String)
            {
                var mode = voiceModeEl.GetString();
                if (!string.IsNullOrWhiteSpace(mode))
                {
                    voiceMode = mode.Trim().ToLowerInvariant();
                }
            }

            if (root.TryGetProperty("env", out var envEl) &&
                envEl.ValueKind == JsonValueKind.Object)
            {
                foreach (var prop in envEl.EnumerateObject())
                {
                    if (string.IsNullOrWhiteSpace(prop.Name) ||
                        string.Equals(prop.Name, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (prop.Value.ValueKind == JsonValueKind.String)
                    {
                        env[prop.Name] = prop.Value.GetString() ?? string.Empty;
                    }
                    else if (prop.Value.ValueKind is JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False)
                    {
                        env[prop.Name] = prop.Value.ToString();
                    }
                }
            }
        }
        catch
        {
        }
    }
}
