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

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var json = reader.ReadToEnd();
                return JsonSerializer.Deserialize<T>(json, JsonOptions);
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            catch (JsonException)
            {
                TryBackupCorruptFile(path);
                return default;
            }
            catch
            {
                return default;
            }
        }

        return default;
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
        try
        {
            File.WriteAllText(tmpPath, json);
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    File.Move(tmpPath, path, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(20 * (attempt + 1));
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
            }
        }
    }

    private static void TryBackupCorruptFile(string path)
    {
        try
        {
            if (File.Exists(path) && new FileInfo(path).Length > 0)
            {
                File.Copy(path, $"{path}.corrupt", overwrite: true);
            }
        }
        catch
        {
        }
    }
}
