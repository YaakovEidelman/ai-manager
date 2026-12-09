namespace AiManager.Services;

public static class EnvVarParser
{
    public static Dictionary<string, string> Parse(string? text)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(text))
        {
            return result;
        }

        var lines = text.Replace("\r\n", "\n").Split('\n');
        foreach (var rawLine in lines)
        {
            var line = rawLine.Trim();
            if (string.IsNullOrEmpty(line) || line.StartsWith('#'))
            {
                continue;
            }

            if (line.StartsWith("export ", StringComparison.Ordinal))
            {
                line = line[7..].TrimStart();
            }

            var eqIdx = line.IndexOf('=');
            if (eqIdx <= 0)
            {
                continue;
            }

            var key = line[..eqIdx].Trim();
            if (string.IsNullOrWhiteSpace(key) ||
                string.Equals(key, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var value = line[(eqIdx + 1)..].Trim();
            if (value.Length >= 2 &&
                ((value.StartsWith('"') && value.EndsWith('"')) ||
                 (value.StartsWith('\'') && value.EndsWith('\''))))
            {
                value = value[1..^1];
            }

            result[key] = value;
        }

        return result;
    }

    public static string Format(IReadOnlyDictionary<string, string>? env)
    {
        if (env is null || env.Count == 0)
        {
            return string.Empty;
        }

        var lines = env
            .Where(kv => !string.IsNullOrWhiteSpace(kv.Key) &&
                         !string.Equals(kv.Key, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key}={kv.Value}");

        return string.Join(Environment.NewLine, lines);
    }

    public static Dictionary<string, string> Merge(
        IReadOnlyDictionary<string, string>? globalEnv,
        IReadOnlyDictionary<string, string>? agentEnv)
    {
        var merged = new Dictionary<string, string>(StringComparer.Ordinal);
        if (globalEnv is not null)
        {
            foreach (var (k, v) in globalEnv)
            {
                if (!string.IsNullOrWhiteSpace(k) &&
                    !string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    merged[k] = v;
                }
            }
        }

        if (agentEnv is not null)
        {
            foreach (var (k, v) in agentEnv)
            {
                if (!string.IsNullOrWhiteSpace(k) &&
                    !string.Equals(k, "ANTHROPIC_API_KEY", StringComparison.OrdinalIgnoreCase))
                {
                    merged[k] = v;
                }
            }
        }

        return merged;
    }
}
