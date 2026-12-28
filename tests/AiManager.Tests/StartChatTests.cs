using System.Text.Json.Nodes;
using AiManager.Host;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class StartChatTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("aim").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string AgentsFile => Path.Combine(_folder, "agents.json");

    private string PromptFile(string text = "hello")
    {
        var path = Path.Combine(_folder, "prompt.md");
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void Options_are_read()
    {
        var chat = ChatCommands.ReadNewChat(["--name", "Nightly", "--prompt-file", PromptFile(), "--folder", _folder, "--group", "Jobs", "--wait", "--timeout-minutes", "5", "--", "--model", "sonnet", "--name"]);
        Assert.Equal(("Nightly", "Jobs", "hello", true, false), (chat.Name, chat.Group, chat.Prompt, chat.Wait, chat.NoPrompts));
        Assert.Equal(TimeSpan.FromMinutes(5), chat.Timeout);
        Assert.Equal(["--model", "sonnet", "--name"], chat.ClaudeArguments);
    }

    [Theory]
    [InlineData("--name")]
    [InlineData("--name", "x")]
    [InlineData("--name", "x", "--oops")]
    [InlineData("--name", "x", "--timeout-minutes", "0")]
    public void Bad_options_are_refused(params string[] options)
    {
        var args = options.Contains("--timeout-minutes") ? [.. options, "--prompt-file", PromptFile(), "--folder", _folder] : options;
        Assert.Throws<ArgumentException>(() => ChatCommands.ReadNewChat(args));
    }

    [Fact]
    public void Claude_options_win_over_the_saved_settings()
    {
        var starter = new ChatStarter(new SavedChats(AgentsFile), new AgentHostClient(), new ChatDefaults("claude", PermissionMode: "auto"));
        var plain = starter.BuildArguments(new NewChat("n", _folder, "p"), "sid");
        Assert.Equal("auto", plain[plain.IndexOf("--permission-mode") + 1]);
        Assert.Contains("--chrome", plain);
        Assert.Contains("--permission-prompt-tool", plain);

        var locked = starter.BuildArguments(new NewChat("n", _folder, "p") { NoPrompts = true, ClaudeArguments = ["--permission-mode", "dontAsk", "--no-chrome"] }, "sid");
        Assert.Equal(["--session-id", "sid", "--permission-mode", "dontAsk", "--no-chrome"], locked[^5..]);
        Assert.Single(locked, "--permission-mode");
        Assert.DoesNotContain("--chrome", locked);
        Assert.DoesNotContain("--permission-prompt-tool", locked);
        Assert.DoesNotContain("stdio", locked);
    }

    [Fact]
    public void Saved_chats_keep_everything_else_and_survive_a_broken_file()
    {
        File.WriteAllText(AgentsFile, """[{"id":"mine","someNewerField":{"a":1}}]""");
        var chats = new SavedChats(AgentsFile);
        chats.Add("new", "Nightly", "Jobs", _folder, "sid");
        Assert.True(chats.Rename("new", "Renamed"));
        Assert.False(chats.Rename("nope", "x"));
        var saved = JsonNode.Parse(File.ReadAllText(AgentsFile))!.AsArray();
        Assert.Equal("""{"id":"mine","someNewerField":{"a":1}}""", saved[0]!.ToJsonString());
        Assert.Equal("Renamed", (string?)saved[1]!["name"]);

        var record = new AgentStore(agentsFilePath: AgentsFile).LoadAgents()[1];
        Assert.Equal(("new", "Jobs", "sid", false), (record.Id, record.GroupName, record.SessionId, record.IsViewed));

        File.WriteAllText(AgentsFile, "[{ broken");
        Assert.ThrowsAny<Exception>(() => chats.Add("x", "x", null, _folder, "s"));
        Assert.Equal("[{ broken", File.ReadAllText(AgentsFile));
    }

    [Theory]
    [InlineData("""{"type":"result","is_error":false,"result":"all good"}""", true, false, "all good")]
    [InlineData(null, false, true, null)]
    public async Task Waiting_returns_the_answer_and_closes_claude(string? reply, bool answered, bool isError, string? answer)
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        var fake = Path.Combine(_folder, "claude.cmd");
        File.WriteAllText(fake, reply is null ? "@exit /b 3" : "@powershell -NoProfile -ExecutionPolicy Bypass -File \"%~dp0fake.ps1\"");
        File.WriteAllText(Path.Combine(_folder, "fake.ps1"), $"$null = [Console]::In.ReadLine(); $null = [Console]::In.ReadLine(); [Console]::Out.WriteLine('{reply}'); $null = [Console]::In.ReadLine()");
        var socket = Path.Combine(_folder, "h.sock");
        await using var server = new AgentHostServer(socket);
        await server.StartAsync();
        await using var client = new AgentHostClient();
        Assert.True(await client.ConnectOrStartAsync(socket, autoStartHost: false));

        StartedChat? result = null;
        try
        {
            result = await new ChatStarter(new SavedChats(AgentsFile), client, new ChatDefaults(fake))
                .StartAsync(new NewChat("Nightly", _folder, "go") { Group = "Jobs", Wait = true, Timeout = TimeSpan.FromSeconds(20) });
        }
        catch (InvalidOperationException) when (reply is null)
        {
        }

        if (result is not null)
        {
            Assert.Equal((answered, isError), (result.Answered, result.IsError));
            Assert.True(answer is null || answer == result.Answer);
        }

        Assert.Equal(0, server.ActiveSessionCount);
        var saved = Assert.Single(JsonNode.Parse(File.ReadAllText(AgentsFile))!.AsArray())!;
        Assert.Equal(("Nightly", "Jobs", "Done"), ((string?)saved["name"], (string?)saved["groupName"], (string?)saved["status"]));
    }
}
