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
    private readonly string _slashCacheFilePath;
    private readonly string _modelsCacheFilePath;

    public AgentStore(
        string? agentsFilePath = null,
        string? configFilePath = null,
        string? slashCacheFilePath = null,
        string? modelsCacheFilePath = null)
    {
        _agentsFilePath = agentsFilePath ?? PlatformPaths.GetAgentsFilePath();
        _configFilePath = configFilePath ?? PlatformPaths.GetConfigFilePath();
        _slashCacheFilePath = slashCacheFilePath ?? PlatformPaths.GetSlashCommandsCacheFilePath();
        _modelsCacheFilePath = modelsCacheFilePath ?? PlatformPaths.GetModelsCacheFilePath();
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

    public List<SlashCommandInfo> LoadCachedSlashCommands()
    {
        return LoadJson<List<SlashCommandInfo>>(_slashCacheFilePath) ?? [];
    }

    public void SaveCachedSlashCommands(IReadOnlyList<SlashCommandInfo> commands)
    {
        SaveJsonAtomic(_slashCacheFilePath, commands);
    }

    public List<ModelOptionInfo> LoadCachedModels()
    {
        return LoadJson<List<ModelOptionInfo>>(_modelsCacheFilePath) ?? [];
    }

    public void SaveCachedModels(IReadOnlyList<ModelOptionInfo> models)
    {
        SaveJsonAtomic(_modelsCacheFilePath, models);
    }

    public DateTime? GetModelsCacheLastWriteUtc()
    {
        try
        {
            return File.Exists(_modelsCacheFilePath)
                ? File.GetLastWriteTimeUtc(_modelsCacheFilePath)
                : null;
        }
        catch
        {
            return null;
        }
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
