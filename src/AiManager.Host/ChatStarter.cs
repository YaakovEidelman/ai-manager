using System.Text.Json;
using AiManager.Services;

namespace AiManager.Host;

public sealed record NewChat(string Name, string Folder, string Prompt)
{
    public string? Group { get; init; }
    public bool Wait { get; init; }
    public bool NoPrompts { get; init; }
    public TimeSpan Timeout { get; init; } = TimeSpan.FromMinutes(30);
    public IReadOnlyList<string> ClaudeArguments { get; init; } = [];
}

public sealed record ChatDefaults(
    string ClaudePath,
    string? PermissionMode = null,
    bool EnableChrome = true,
    bool DisableHooks = true,
    Dictionary<string, string>? Environment = null);

public sealed record StartedChat(string AgentId, string SessionId, bool? Answered = null, bool? IsError = null, string? Answer = null);

public sealed class ChatStarter(SavedChats chats, AgentHostClient host, ChatDefaults defaults)
{
    public async Task<StartedChat> StartAsync(NewChat chat)
    {
        var agentId = Guid.NewGuid().ToString("N")[..12];
        var sessionId = Guid.NewGuid().ToString();
        var ended = new TaskCompletionSource<StartedChat>(TaskCreationOptions.RunContinuationsAsynchronously);
        void EndWithout(string reason) => ended.TrySetResult(new StartedChat(agentId, sessionId, Answered: false, IsError: true, reason));

        void OnRawLine(string id, string line)
        {
            if (id == agentId && ReadAnswer(line) is { } answer)
            {
                ended.TrySetResult(new StartedChat(agentId, sessionId, Answered: true, answer.IsError, answer.Text));
            }
        }

        void OnSessionExited(string id, int _, string? stderr)
        {
            if (id == agentId)
            {
                EndWithout(string.IsNullOrWhiteSpace(stderr) ? "Claude closed before answering." : stderr.Trim());
            }
        }

        void OnDisconnected() => EndWithout("The host closed.");

        host.RawLineReceived += OnRawLine;
        host.SessionExited += OnSessionExited;
        host.Disconnected += OnDisconnected;

        try
        {
            await SaveAsync(agentId, sessionId, chat);
            try
            {
                await host.StartSessionAsync(new HostStartSessionArgs
                {
                    AgentId = agentId,
                    ClaudePath = defaults.ClaudePath,
                    WorkingDirectory = chat.Folder,
                    ExtraEnvironment = defaults.Environment,
                    RawCommandArgs = BuildArguments(chat, sessionId)
                });
                await host.SendLineAsync(agentId, JsonSerializer.Serialize(new
                {
                    type = "control_request",
                    request_id = $"init_{Guid.NewGuid():N}",
                    request = new { subtype = "initialize" }
                }));
                await host.SendLineAsync(
                    agentId,
                    JsonSerializer.Serialize(new { type = "user", message = new { role = "user", content = chat.Prompt } }),
                    userMessageText: chat.Prompt);
            }
            catch
            {
                try
                {
                    await host.StopSessionAsync(agentId);
                }
                catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException)
                {
                }

                chats.Remove(agentId);
                await host.NotifyAgentsChangedAsync();
                throw;
            }

            if (!chat.Wait)
            {
                return new StartedChat(agentId, sessionId);
            }

            StartedChat result;
            try
            {
                result = await ended.Task.WaitAsync(chat.Timeout);
            }
            catch (TimeoutException)
            {
                result = new StartedChat(agentId, sessionId, Answered: false, IsError: true, "Claude took too long.");
            }

            await CloseAsync(agentId);
            return result;
        }
        finally
        {
            host.RawLineReceived -= OnRawLine;
            host.SessionExited -= OnSessionExited;
            host.Disconnected -= OnDisconnected;
        }
    }

    public List<string> BuildArguments(NewChat chat, string sessionId)
    {
        var hasPermissionMode = chat.ClaudeArguments.Any(a =>
            string.Equals(a, "--permission-mode", StringComparison.Ordinal) ||
            a.StartsWith("--permission-mode=", StringComparison.Ordinal));
        var arguments = HostedClaudeSession.BuildClaudeArguments(new HostStartSessionArgs
        {
            DisableHooks = defaults.DisableHooks,
            EnableChrome = defaults.EnableChrome,
            PermissionMode = hasPermissionMode ? null : defaults.PermissionMode
        });
        if (chat.ClaudeArguments.Contains("--chrome") || chat.ClaudeArguments.Contains("--no-chrome"))
        {
            arguments.RemoveAll(argument => argument is "--chrome" or "--no-chrome");
        }

        if (chat.NoPrompts)
        {
            arguments.RemoveRange(arguments.IndexOf("--permission-prompt-tool"), 2);
        }

        return [.. arguments, "--session-id", sessionId, .. chat.ClaudeArguments];
    }

    private async Task SaveAsync(string agentId, string sessionId, NewChat chat)
    {
        for (var attempt = 0; attempt < 5; attempt++)
        {
            chats.Add(agentId, chat.Name, chat.Group, chat.Folder, sessionId);
            await host.NotifyAgentsChangedAsync();
            await Task.Delay(500);
            if (chats.Contains(agentId))
            {
                return;
            }
        }

        throw new InvalidOperationException("The chat could not be added to the list.");
    }

    private async Task CloseAsync(string agentId)
    {
        try
        {
            await host.StopSessionAsync(agentId);
        }
        catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException)
        {
        }

        chats.MarkDone(agentId);
        await host.NotifyAgentsChangedAsync();
    }

    private static (bool IsError, string Text)? ReadAnswer(string line)
    {
        if (!line.Contains("\"result\"", StringComparison.Ordinal))
        {
            return null;
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(line);
        }
        catch (JsonException)
        {
            return null;
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("type", out var type) ||
                type.ValueKind != JsonValueKind.String ||
                type.GetString() != "result")
            {
                return null;
            }

            var isError = root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True;
            var text = root.TryGetProperty("result", out var result) && result.ValueKind == JsonValueKind.String ? result.GetString()! : "";
            return (isError, text);
        }
    }
}
