using System.Text.Json;
using System.Text.Json.Serialization;
using AiManager.Models;

namespace AiManager.Services;

public sealed class AgentStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string _agentsFilePath;
    private readonly string _configFilePath;

    public AgentStore(string? agentsFilePath = null, string? configFilePath = null)
    {
        _agentsFilePath = agentsFilePath ?? PlatformPaths.GetAgentsFilePath();
        _configFilePath = configFilePath ?? PlatformPaths.GetConfigFilePath();
    }

    public List<AgentRecord> LoadAgents()
    {
        return LoadJson<List<AgentRecord>>(_agentsFilePath) ?? [];
    }

    public void SaveAgents(IReadOnlyList<AgentRecord> agents)
    {
        SaveJsonAtomic(_agentsFilePath, agents);
    }

    public AppConfig LoadConfig()
    {
        return LoadJson<AppConfig>(_configFilePath) ?? new AppConfig();
    }

    public void SaveConfig(AppConfig config)
    {
        SaveJsonAtomic(_configFilePath, config);
    }

    private static T? LoadJson<T>(string path)
    {
        if (!File.Exists(path))
        {
            return default;
        }

        try
        {
            var json = File.ReadAllText(path);
            return JsonSerializer.Deserialize<T>(json, JsonOptions);
        }
        catch
        {
            return default;
        }
    }

    private static void SaveJsonAtomic<T>(string path, T value)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{path}.{Guid.NewGuid():N}.tmp";
        var json = JsonSerializer.Serialize(value, JsonOptions);
        File.WriteAllText(tmpPath, json);
        File.Move(tmpPath, path, overwrite: true);
    }
}
