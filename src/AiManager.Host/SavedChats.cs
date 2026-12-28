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
        Directory.CreateDirectory(Path.GetDirectoryName(agentsFilePath)!);
        var temporary = $"{agentsFilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(temporary, chats.ToJsonString(JsonOptions));
            File.Move(temporary, agentsFilePath, overwrite: true);
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private JsonArray Load() => File.Exists(agentsFilePath)
        ? JsonNode.Parse(File.ReadAllText(agentsFilePath)) as JsonArray ?? throw new InvalidDataException("The saved chat list could not be read.")
        : [];

    private static JsonObject? Find(JsonArray chats, string agentId) =>
        chats.OfType<JsonObject>().FirstOrDefault(chat => (string?)chat["id"] == agentId);
}
