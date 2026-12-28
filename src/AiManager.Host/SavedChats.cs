using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AiManager.Host;

public sealed class SavedChats(string agentsFilePath)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Add(string agentId, string name, string? group, string folder, string sessionId) => Edit(chats =>
    {
        if (Find(chats, agentId) is not null)
        {
            return;
        }

        var now = DateTimeOffset.UtcNow;
        chats.Add(new JsonObject
        {
            ["id"] = agentId,
            ["name"] = name,
            ["workingDirectory"] = folder,
            ["sessionId"] = sessionId,
            ["status"] = "Working",
            ["groupName"] = group,
            ["isViewed"] = false,
            ["createdAtUtc"] = now,
            ["updatedAtUtc"] = now
        });
    });

    public bool Contains(string agentId) => Find(Load(), agentId) is not null;

    public bool Rename(string agentId, string name) => Set(agentId, "name", name);

    public bool MarkDone(string agentId) => Set(agentId, "status", "Done");

    public bool Remove(string agentId)
    {
        var removed = false;
        Edit(chats =>
        {
            for (var i = chats.Count - 1; i >= 0; i--)
            {
                if (chats[i] is JsonObject chat && (string?)chat["id"] == agentId)
                {
                    chats.RemoveAt(i);
                    removed = true;
                }
            }
        });
        return removed;
    }

    private bool Set(string agentId, string property, string value)
    {
        var found = false;
        Edit(chats =>
        {
            if (Find(chats, agentId) is { } chat)
            {
                chat[property] = value;
                found = true;
            }
        });
        return found;
    }

    private void Edit(Action<JsonArray> change)
    {
        var chats = Load();
        change(chats);
        var dir = Path.GetDirectoryName(agentsFilePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var temporary = $"{agentsFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, chats.ToJsonString(JsonOptions));
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    File.Move(temporary, agentsFilePath, overwrite: true);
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
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }
            catch
            {
            }
        }
    }

    private JsonArray Load()
    {
        if (!File.Exists(agentsFilePath))
        {
            return [];
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var stream = new FileStream(agentsFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var text = reader.ReadToEnd();
                return JsonNode.Parse(text) as JsonArray ?? throw new InvalidDataException("The saved chat list could not be read.");
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
        }

        throw new IOException("The saved chat list could not be read.");
    }

    private static JsonObject? Find(JsonArray chats, string agentId) =>
        chats.OfType<JsonObject>().FirstOrDefault(chat => (string?)chat["id"] == agentId);
}
