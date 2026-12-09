namespace AiManager.Services;

public static class BedrockHelper
{
    public static bool IsBedrockEnabled(
        IReadOnlyDictionary<string, string>? agentEnv,
        IReadOnlyDictionary<string, string>? globalEnv,
        IReadOnlyDictionary<string, string>? claudeSettingsEnv = null,
        Func<string, string?>? getProcessEnv = null)
    {
        var raw = GetEffectiveEnvValue("CLAUDE_CODE_USE_BEDROCK", agentEnv, globalEnv, claudeSettingsEnv, getProcessEnv);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        return normalized is "1" or "true" or "yes" or "on";
    }

    public static string? GetEffectiveAwsRegion(
        IReadOnlyDictionary<string, string>? agentEnv,
        IReadOnlyDictionary<string, string>? globalEnv,
        IReadOnlyDictionary<string, string>? claudeSettingsEnv = null,
        Func<string, string?>? getProcessEnv = null,
        string? userProfile = null)
    {
        var region = GetEffectiveEnvValue("AWS_REGION", agentEnv, globalEnv, claudeSettingsEnv, getProcessEnv)
            ?? GetEffectiveEnvValue("AWS_DEFAULT_REGION", agentEnv, globalEnv, claudeSettingsEnv, getProcessEnv);
        if (!string.IsNullOrWhiteSpace(region))
        {
            return region.Trim();
        }

        return ReadAwsConfigRegion(userProfile);
    }

    public static string? GetEffectiveEnvValue(
        string key,
        IReadOnlyDictionary<string, string>? agentEnv,
        IReadOnlyDictionary<string, string>? globalEnv,
        IReadOnlyDictionary<string, string>? claudeSettingsEnv = null,
        Func<string, string?>? getProcessEnv = null)
    {
        if (TryGetIgnoreCase(agentEnv, key, out var agentVal))
        {
            return agentVal;
        }

        if (TryGetIgnoreCase(globalEnv, key, out var globalVal))
        {
            return globalVal;
        }

        if (TryGetIgnoreCase(claudeSettingsEnv, key, out var settingsVal))
        {
            return settingsVal;
        }

        var env = getProcessEnv ?? Environment.GetEnvironmentVariable;
        var procVal = env(key);
        return string.IsNullOrWhiteSpace(procVal) ? null : procVal.Trim();
    }

    public static Dictionary<string, string> BuildBedrockEnvironment(
        IReadOnlyDictionary<string, string>? configuredBedrockEnv,
        string? userProfile = null,
        Func<string, string?>? getProcessEnv = null)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (configuredBedrockEnv is not null)
        {
            foreach (var (k, v) in configuredBedrockEnv)
            {
                if (!string.IsNullOrWhiteSpace(k) &&
                    !string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase) &&
                    !string.IsNullOrWhiteSpace(v))
                {
                    result[k.Trim()] = v.Trim();
                }
            }
        }

        RemoveKeysIgnoreCase(result, "CLAUDE_CODE_USE_BEDROCK");
        result["CLAUDE_CODE_USE_BEDROCK"] = "1";

        if (!TryGetIgnoreCase(result, "AWS_REGION", out _) &&
            !TryGetIgnoreCase(result, "AWS_DEFAULT_REGION", out _))
        {
            var region = GetEffectiveAwsRegion(null, null, null, getProcessEnv, userProfile) ?? "us-east-1";
            result["AWS_REGION"] = region;
        }

        return result;
    }

    private static string? ReadAwsConfigRegion(string? userProfile)
    {
        try
        {
            var home = string.IsNullOrWhiteSpace(userProfile)
                ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
                : userProfile;
            if (string.IsNullOrWhiteSpace(home))
            {
                return null;
            }

            var awsConfigPath = Path.Combine(home, ".aws", "config");
            if (!File.Exists(awsConfigPath))
            {
                return null;
            }

            var inDefaultSection = false;
            foreach (var rawLine in File.ReadLines(awsConfigPath))
            {
                var line = rawLine.Trim();
                if (string.IsNullOrEmpty(line) || line.StartsWith('#') || line.StartsWith(';'))
                {
                    continue;
                }

                if (line.StartsWith('[') && line.EndsWith(']'))
                {
                    var section = line[1..^1].Trim();
                    inDefaultSection = string.Equals(section, "default", StringComparison.OrdinalIgnoreCase);
                    continue;
                }

                if (!inDefaultSection)
                {
                    continue;
                }

                var eqIdx = line.IndexOf('=');
                if (eqIdx <= 0)
                {
                    continue;
                }

                var k = line[..eqIdx].Trim();
                if (string.Equals(k, "region", StringComparison.OrdinalIgnoreCase))
                {
                    var v = line[(eqIdx + 1)..].Trim();
                    if (!string.IsNullOrWhiteSpace(v))
                    {
                        return v.ToLowerInvariant();
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    private static bool TryGetIgnoreCase(IReadOnlyDictionary<string, string>? dict, string key, out string? value)
    {
        if (dict is not null)
        {
            foreach (var (k, v) in dict)
            {
                if (string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
                {
                    value = v;
                    return true;
                }
            }
        }

        value = null;
        return false;
    }

    private static void RemoveKeysIgnoreCase(Dictionary<string, string> dict, string key)
    {
        var keys = dict.Keys
            .Where(k => string.Equals(k, key, StringComparison.OrdinalIgnoreCase))
            .ToList();
        foreach (var k in keys)
        {
            dict.Remove(k);
        }
    }
}
