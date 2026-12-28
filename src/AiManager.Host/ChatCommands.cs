using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using AiManager.Services;

namespace AiManager.Host;

public static class ChatCommands
{
    private const string Usage = """
        Start a chat from another program. It shows up in ai-manager, even if the window is closed right now.

        ai-manager-host start-chat --name <name> --prompt-file <path> [--folder <path>] [--group <name>]
                                   [--wait] [--timeout-minutes <n>] [--no-prompts] [-- <claude options>]
          --group        puts the chat in this group, and creates the group if needed
          --wait         waits for the first answer, prints it, then closes Claude; the chat can still be continued
          --no-prompts   never asks for permission; anything not already allowed is refused
          --             everything after this goes to Claude as is

        ai-manager-host rename-chat --id <agentId> --name <name>

        start-chat prints JSON with agentId and sessionId, and with --wait also answered, isError and answer.
        """;

    private static readonly JsonSerializerOptions Output = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull };

    public static bool IsCommand(string? argument) => argument is "start-chat" or "rename-chat" or "help" or "--help" or "-h";

    public static async Task<int> RunAsync(string[] args)
    {
        Console.OutputEncoding = new UTF8Encoding(false);
        try
        {
            switch (args[0])
            {
                case "start-chat":
                    await StartAsync(args[1..]);
                    return 0;
                case "rename-chat":
                    await RenameAsync(args[1..]);
                    return 0;
                default:
                    Console.WriteLine(Usage);
                    return 0;
            }
        }
        catch (Exception error)
        {
            Console.Error.WriteLine(error.Message);
            return 1;
        }
    }

    public static NewChat ReadNewChat(string[] args)
    {
        var separator = Array.IndexOf(args, "--");
        var claudeArguments = separator < 0 ? [] : args[(separator + 1)..];
        var options = ReadOptions(
            separator < 0 ? args : args[..separator],
            ["--name", "--prompt-file", "--folder", "--group", "--timeout-minutes"],
            ["--wait", "--no-prompts"]);

        var folder = Path.GetFullPath(options.GetValueOrDefault("--folder") ?? Environment.CurrentDirectory);
        if (!Directory.Exists(folder))
        {
            throw new ArgumentException($"The folder does not exist: {folder}");
        }

        var prompt = File.ReadAllText(Required(options, "--prompt-file")).Trim();
        if (prompt.Length == 0)
        {
            throw new ArgumentException("The prompt file is empty.");
        }

        var minutes = 30;
        if (options.TryGetValue("--timeout-minutes", out var text) &&
            (!int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out minutes) || minutes is < 1 or > 1440))
        {
            throw new ArgumentException("--timeout-minutes must be a number from 1 to 1440.");
        }

        var group = options.GetValueOrDefault("--group")?.Trim();
        return new NewChat(Required(options, "--name"), folder, prompt)
        {
            Group = string.IsNullOrEmpty(group) ? null : group,
            Wait = options.ContainsKey("--wait"),
            NoPrompts = options.ContainsKey("--no-prompts"),
            Timeout = TimeSpan.FromMinutes(minutes),
            ClaudeArguments = claudeArguments
        };
    }

    private static async Task StartAsync(string[] args)
    {
        var chat = ReadNewChat(args);
        await using var host = new AgentHostClient();
        if (!await host.ConnectOrStartAsync())
        {
            throw new InvalidOperationException("The ai-manager host could not be started.");
        }

        var started = await new ChatStarter(new SavedChats(PlatformPaths.GetAgentsFilePath()), host, LoadDefaults()).StartAsync(chat);
        Console.WriteLine(JsonSerializer.Serialize(started, Output));
    }

    private static async Task RenameAsync(string[] args)
    {
        var options = ReadOptions(args, ["--id", "--name"], []);
        if (!new SavedChats(PlatformPaths.GetAgentsFilePath()).Rename(Required(options, "--id"), Required(options, "--name")))
        {
            throw new ArgumentException("There is no chat with that id.");
        }

        await using var host = new AgentHostClient();
        if (await host.ConnectOrStartAsync(autoStartHost: false))
        {
            await host.NotifyAgentsChangedAsync();
        }
    }

    private static ChatDefaults LoadDefaults()
    {
        var path = PlatformPaths.GetConfigFilePath();
        var config = File.Exists(path)
            ? JsonSerializer.Deserialize<UiConfig>(File.ReadAllText(path), JsonSerializerOptions.Web) ?? new UiConfig()
            : new UiConfig();
        var claudePath = ClaudeLocator.FindClaudeExecutable(config.ClaudePath)
            ?? throw new InvalidOperationException("Claude was not found on this computer.");
        return new ChatDefaults(claudePath, config.PermissionMode, config.EnableChrome ?? true, config.DisableHooks ?? true, config.Environment);
    }

    private static Dictionary<string, string> ReadOptions(string[] args, string[] withValue, string[] switches)
    {
        var options = new Dictionary<string, string>(StringComparer.Ordinal);
        for (var i = 0; i < args.Length; i++)
        {
            var name = args[i];
            var takesValue = withValue.Contains(name);
            if (!takesValue && !switches.Contains(name))
            {
                throw new ArgumentException($"Unknown option: {name}");
            }

            if (takesValue && i + 1 >= args.Length)
            {
                throw new ArgumentException($"{name} needs a value.");
            }

            options[name] = takesValue ? args[++i] : "";
        }

        return options;
    }

    private static string Required(Dictionary<string, string> options, string name) =>
        options.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value.Trim() : throw new ArgumentException($"{name} is required.");

    private sealed record UiConfig
    {
        public string? ClaudePath { get; init; }
        public string? PermissionMode { get; init; }
        public bool? EnableChrome { get; init; }
        public bool? DisableHooks { get; init; }
        public Dictionary<string, string>? Environment { get; init; }
    }
}
