using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using AiManager.Models;
using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.ViewModels;

public sealed partial class MainViewModel : ObservableObject
{
    public const string ClaudePrivacySettingsUrl = "https://claude.ai/settings/data-privacy-controls";
    public const string ClaudeUsageSettingsUrl = "https://claude.ai/settings/usage";
    public const string ClaudeBugReportUrl = "https://github.com/anthropics/claude-code/issues/new";
    public const string ClaudeChangelogUrl = "https://github.com/anthropics/claude-code/blob/main/CHANGELOG.md";

    public Action<AgentViewModel, string>? LaunchBuiltInTerminalCommandAction { get; set; }

    public static List<string> SplitCommandArguments(string? args)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(args))
        {
            return result;
        }

        var current = new StringBuilder();
        char? quote = null;
        var hasToken = false;

        for (var i = 0; i < args.Length; i++)
        {
            var c = args[i];
            if (quote.HasValue)
            {
                if (c == quote.Value)
                {
                    quote = null;
                }
                else if (c == '\\' && quote.Value == '"' && i + 1 < args.Length && args[i + 1] is '"' or '\\')
                {
                    current.Append(args[++i]);
                }
                else
                {
                    current.Append(c);
                }

                continue;
            }

            if (c is '"' or '\'')
            {
                quote = c;
                hasToken = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (hasToken)
                {
                    result.Add(current.ToString());
                    current.Clear();
                    hasToken = false;
                }

                continue;
            }

            current.Append(c);
            hasToken = true;
        }

        if (hasToken)
        {
            result.Add(current.ToString());
        }

        return result;
    }

    public static string BuildTerminalClaudeCommand(string claudePath, string? subcommandArgs, string? shellName)
    {
        var cleanArgs = string.IsNullOrWhiteSpace(subcommandArgs) ? string.Empty : $" {subcommandArgs.Trim()}";
        var normalizedShell = (shellName ?? string.Empty).Trim().ToLowerInvariant();
        if (normalizedShell.Contains("pwsh") || normalizedShell.Contains("powershell"))
        {
            var escaped = claudePath.Replace("'", "''", StringComparison.Ordinal);
            return $"& '{escaped}'{cleanArgs}";
        }

        if (normalizedShell.Contains("cmd"))
        {
            var escaped = claudePath.Replace("\"", "\\\"", StringComparison.Ordinal);
            return $"\"{escaped}\"{cleanArgs}";
        }

        var posixEscaped = claudePath.Replace("'", "'\\''", StringComparison.Ordinal);
        return $"'{posixEscaped}'{cleanArgs}";
    }

    private string ResolveClaudeSettingsPath()
    {
        var claudeRoot = !string.IsNullOrWhiteSpace(_userProfileOverride)
            ? Path.Combine(_userProfileOverride, ".claude")
            : PlatformPaths.GetClaudeRootDirectory();
        return Path.Combine(claudeRoot, "settings.json");
    }

    private void LaunchInBuiltInTerminal(AgentViewModel targetAgent, string command)
    {
        if (LaunchBuiltInTerminalCommandAction is not null)
        {
            LaunchBuiltInTerminalCommandAction(targetAgent, command);
            return;
        }

        if (!targetAgent.IsTerminalOpen)
        {
            targetAgent.ToggleTerminal();
        }

        targetAgent.EnsureTerminalStarted(_config.Environment);
        targetAgent.Terminal.SendInput(command + (OperatingSystem.IsWindows() ? "\r" : "\n"));
        FocusTerminalRequested?.Invoke();
    }

    private bool OpenExternalUrlFromSlash(string url)
    {
        return ExternalUrlLauncher(url);
    }

    private string GetSlashDescription(string cmdName)
    {
        return _allSlashCommands
            .FirstOrDefault(c => string.Equals(c.Name, cmdName, StringComparison.OrdinalIgnoreCase))
            ?.Description ?? string.Empty;
    }

    private async Task<bool> TryHandleLocalSlashCommandAsync(AgentViewModel targetAgent, string text)
    {
        if (!AgentViewModel.TryParseSlashCommand(text, out var cmdToken, out var cmdArgs))
        {
            return false;
        }

        var cmdName = cmdToken[1..].ToLowerInvariant();
        var desc = GetSlashDescription(cmdName);

        switch (cmdName)
        {
            case "permissions":
                OpenPermissionsDashboard(targetAgent);
                return true;

            case "memory":
                OpenPromptInspector(targetAgent);
                return true;

            case "diff":
                OpenChangedFilesModal();
                return true;

            case "tasks":
            case "bashes":
                if (targetAgent.BackgroundTasks.Count == 0)
                {
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        "No background shells or tasks in this session.");
                }
                else
                {
                    OpenShellsModal(targetAgent);
                }

                return true;

            case "resume":
                await OpenSessionsManagerAsync();
                if (!string.IsNullOrWhiteSpace(cmdArgs))
                {
                    SessionsManager.SearchQuery = cmdArgs;
                }

                return true;

            case "keybindings":
            case "shortcuts":
                if (string.Equals(cmdArgs, "edit", StringComparison.OrdinalIgnoreCase))
                {
                    OpenSettingsAt("shortcuts");
                }
                else
                {
                    OpenShortcutsModal();
                }

                return true;

            case "settings":
                OpenSettingsAt(string.IsNullOrWhiteSpace(cmdArgs) ? "general" : cmdArgs);
                return true;

            case "theme":
                OpenSettingsAt("appearance");
                return true;

            case "voice":
                await ToggleVoiceDictationAsync();
                return true;

            case "plan":
                if (cmdArgs.Trim().ToLowerInvariant() is "off" or "exit" or "false" or "done")
                {
                    var fallbackMode = string.IsNullOrWhiteSpace(_config.PermissionMode) ? "auto" : _config.PermissionMode!;
                    await SetSelectedPermissionModeAsync(fallbackMode);
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        $"Exited plan mode. Permission mode is now: {fallbackMode}");
                }
                else
                {
                    await SetSelectedPermissionModeAsync("plan");
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        "Switched permission mode to: plan");
                }

                return true;

            case "mode":
                if (string.IsNullOrWhiteSpace(cmdArgs))
                {
                    await CycleSelectedPermissionModeAsync();
                    var activeMode = targetAgent.PermissionMode ?? _config.PermissionMode ?? "auto";
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        $"Permission mode cycled to: {activeMode}");
                    return true;
                }

                var normalizedMode = cmdArgs.Trim().ToLowerInvariant() switch
                {
                    "auto" => "auto",
                    "manual" or "default" => "manual",
                    "acceptedits" or "accept-edits" => "acceptEdits",
                    "plan" => "plan",
                    "bypasspermissions" or "bypass" => "bypassPermissions",
                    "dontask" or "dont-ask" => "dontAsk",
                    _ => null
                };
                if (normalizedMode is null)
                {
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        "Unknown mode. Valid modes: auto, manual, acceptEdits, plan, bypassPermissions, dontAsk",
                        isError: true);
                    return true;
                }

                await SetSelectedPermissionModeAsync(normalizedMode);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Permission mode set to: {normalizedMode}");
                return true;

            case "model":
                if (string.IsNullOrWhiteSpace(cmdArgs))
                {
                    OpenModelSwitcherRequested?.Invoke();
                    return true;
                }

                var requestedModel = cmdArgs.Trim();
                var matchedModel = _availableModels.FirstOrDefault(m =>
                    string.Equals(m.Value, requestedModel, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.ResolvedModel, requestedModel, StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(m.DisplayName, requestedModel, StringComparison.OrdinalIgnoreCase));
                if (matchedModel is not null)
                {
                    await SetSelectedModelAsync(matchedModel);
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        $"Model set to: {matchedModel.DisplayName} ({matchedModel.ResolvedModel})");
                }
                else
                {
                    await targetAgent.SetModelAsync(requestedModel, null);
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        $"Model set to: {requestedModel}");
                }

                return true;

            case "effort":
                if (string.IsNullOrWhiteSpace(cmdArgs))
                {
                    OpenEffortSwitcherRequested?.Invoke();
                    return true;
                }

                if (cmdArgs.Trim().StartsWith("ultracode", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                var normalizedEffort = cmdArgs.Trim().ToLowerInvariant();
                if (normalizedEffort is not ("low" or "medium" or "high" or "xhigh" or "max" or "auto"))
                {
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        "Usage: /effort <low|medium|high|xhigh|max|auto|ultracode [on|off]>",
                        isError: true);
                    return true;
                }

                await SetSelectedEffortLevelAsync(normalizedEffort);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Thinking effort set to: {normalizedEffort}");
                return true;

            case "rename":
                if (string.IsNullOrWhiteSpace(cmdArgs))
                {
                    OpenEditAgentFor(targetAgent);
                    return true;
                }

                targetAgent.UpdateDetails(cmdArgs, targetAgent.Description);
                if (targetAgent.IsProcessRunning)
                {
                    return false;
                }

                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Renamed session to: {targetAgent.Name}");
                return true;

            case "copy":
                var lastAssistant = targetAgent.Items
                    .OfType<AssistantMessageItem>()
                    .LastOrDefault(m => !string.IsNullOrWhiteSpace(m.Markdown));
                if (lastAssistant is null)
                {
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        "No assistant response available to copy yet.",
                        isError: true);
                    return true;
                }

                CopyToClipboardRequested?.Invoke(lastAssistant.Markdown);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Copied last assistant response ({lastAssistant.Markdown.Length:N0} chars) to clipboard.");
                return true;

            case "export":
                var markdown = targetAgent.BuildConversationMarkdownExport();
                var safeName = SanitizeFileName(targetAgent.Name);
                var baseDir = !string.IsNullOrWhiteSpace(targetAgent.WorkingDirectory) && Directory.Exists(targetAgent.WorkingDirectory)
                    ? targetAgent.WorkingDirectory
                    : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
                var exportPath = string.IsNullOrWhiteSpace(cmdArgs)
                    ? Path.Combine(baseDir, $"claude-export-{safeName}-{DateTime.Now:yyyyMMdd-HHmmss}.md")
                    : (Path.IsPathRooted(cmdArgs) ? Path.GetFullPath(cmdArgs) : Path.GetFullPath(Path.Combine(baseDir, cmdArgs)));
                var exportDir = Path.GetDirectoryName(exportPath);
                if (!string.IsNullOrWhiteSpace(exportDir))
                {
                    Directory.CreateDirectory(exportDir);
                }

                await File.WriteAllTextAsync(exportPath, markdown, new UTF8Encoding(false));
                CopyToClipboardRequested?.Invoke(exportPath);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Exported conversation to {exportPath} ({markdown.Length:N0} chars). Path copied to clipboard.");
                return true;

            case "chrome":
                var chromeArg = cmdArgs.Trim().ToLowerInvariant();
                if (chromeArg is "on" or "true" or "enable")
                {
                    _config.EnableChrome = true;
                    _store.SaveConfig(_config);
                    SettingsEnableChrome = true;
                    RebuildSlashCommands();
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        "Claude in Chrome enabled for new and restarted sessions.");
                }
                else if (chromeArg is "off" or "false" or "disable")
                {
                    _config.EnableChrome = false;
                    _store.SaveConfig(_config);
                    SettingsEnableChrome = false;
                    RebuildSlashCommands();
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        "Claude in Chrome disabled for new and restarted sessions.");
                }
                else
                {
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        $"Claude in Chrome is currently {(EnableChrome ? "enabled" : "disabled")}.\nUsage: /chrome <on|off>");
                }

                return true;

            case "focus":
                var focusArg = cmdArgs.Trim().ToLowerInvariant();
                var enableFocus = focusArg switch
                {
                    "on" or "true" or "enable" => true,
                    "off" or "false" or "disable" => false,
                    _ => IsSidebarOpen
                };
                IsSidebarOpen = !enableFocus;
                _config.IsSidebarOpen = IsSidebarOpen;
                _store.SaveConfig(_config);
                if (enableFocus)
                {
                    IsSideChatOpen = false;
                    IsThreadDeckOpen = false;
                }

                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    enableFocus ? "Focus mode on (sidebars hidden)." : "Focus mode off (left sidebar shown).");
                return true;

            case "exit":
            case "quit":
                await targetAgent.StopProcessAsync();
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    "Session process stopped. Send a message anytime to resume.");
                return true;

            case "help":
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    BuildHelpText());
                return true;

            case "status":
                var statusSummary = BuildAgentStatusSummary(targetAgent);
                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, statusSummary);
                    return true;
                }

                await targetAgent.RunLocalClaudeCliAsync(
                    cmdToken,
                    cmdArgs,
                    desc,
                    ["auth", "status"],
                    _claudePath,
                    _config.Environment,
                    (raw, _) => FormatStatusWithAuth(raw, statusSummary));
                return true;

            case "login":
                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, "claude CLI not found on PATH.", isError: true);
                    return true;
                }

                var loginSubArgs = string.IsNullOrWhiteSpace(cmdArgs) ? "auth login" : $"auth login {cmdArgs}";
                var loginCmd = BuildTerminalClaudeCommand(_claudePath, loginSubArgs, targetAgent.Terminal.ShellName);
                LaunchInBuiltInTerminal(targetAgent, loginCmd);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Launched `claude {loginSubArgs}` in the built-in terminal. Complete sign-in there.");
                return true;

            case "logout":
                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, "claude CLI not found on PATH.", isError: true);
                    return true;
                }

                var logoutCmd = BuildTerminalClaudeCommand(_claudePath, "auth logout", targetAgent.Terminal.ShellName);
                LaunchInBuiltInTerminal(targetAgent, logoutCmd);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    "Launched `claude auth logout` in the built-in terminal.");
                return true;

            case "upgrade":
            case "update":
                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, "claude CLI not found on PATH.", isError: true);
                    return true;
                }

                var updateArgs = new List<string> { "update" };
                updateArgs.AddRange(SplitCommandArguments(cmdArgs));
                await targetAgent.RunLocalClaudeCliAsync(cmdToken, cmdArgs, desc, updateArgs, _claudePath, _config.Environment);
                return true;

            case "plugin":
            case "plugins":
                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, "claude CLI not found on PATH.", isError: true);
                    return true;
                }

                var pluginTokens = SplitCommandArguments(cmdArgs);
                var isDefaultList = pluginTokens.Count == 0;
                var pluginArgs = new List<string> { "plugin" };
                if (isDefaultList)
                {
                    pluginArgs.Add("list");
                }
                else
                {
                    pluginArgs.AddRange(pluginTokens);
                }

                await targetAgent.RunLocalClaudeCliAsync(
                    cmdToken,
                    cmdArgs,
                    desc,
                    pluginArgs,
                    _claudePath,
                    _config.Environment,
                    isDefaultList
                        ? (raw, _) => $"{(string.IsNullOrWhiteSpace(raw) ? "No plugins installed." : raw)}\n\nUsage: /plugin <list|install|uninstall|enable|disable|update|details|configure|marketplace>"
                        : null);
                return true;

            case "mcp":
                var mcpTokens = SplitCommandArguments(cmdArgs);
                var mcpSub = mcpTokens.Count > 0 ? mcpTokens[0].ToLowerInvariant() : string.Empty;
                if (mcpSub is "reconnect" or "enable" or "disable")
                {
                    return false;
                }

                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, "claude CLI not found on PATH.", isError: true);
                    return true;
                }

                if (mcpSub == "login")
                {
                    var mcpLoginCmd = BuildTerminalClaudeCommand(_claudePath, $"mcp {cmdArgs}", targetAgent.Terminal.ShellName);
                    LaunchInBuiltInTerminal(targetAgent, mcpLoginCmd);
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        $"Launched `claude mcp {cmdArgs}` in the built-in terminal.");
                    return true;
                }

                var mcpArgs = new List<string> { "mcp" };
                if (mcpTokens.Count == 0)
                {
                    mcpArgs.Add("list");
                }
                else
                {
                    mcpArgs.AddRange(mcpTokens);
                }

                await targetAgent.RunLocalClaudeCliAsync(cmdToken, cmdArgs, desc, mcpArgs, _claudePath, _config.Environment);
                return true;

            case "add-dir":
                await HandleAddDirSlashCommandAsync(targetAgent, cmdToken, cmdArgs, desc);
                return true;

            case "hooks":
                HandleHooksSlashCommand(targetAgent, cmdToken, cmdArgs, desc);
                return true;

            case "sandbox":
                HandleSandboxSlashCommand(targetAgent, cmdToken, cmdArgs, desc);
                return true;

            case "privacy-settings":
                OpenExternalUrlFromSlash(ClaudePrivacySettingsUrl);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Opened privacy settings in browser: {ClaudePrivacySettingsUrl}");
                return true;

            case "rate-limit-options":
                OpenExternalUrlFromSlash(ClaudeUsageSettingsUrl);
                var usageNote = targetAgent.TotalCostUsd > 0
                    ? $"\nCurrent session cost: ${targetAgent.TotalCostUsd:0.0000}\nContext: {targetAgent.ContextShortText}"
                    : $"\nContext: {targetAgent.ContextShortText}";
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Opened usage and plan settings in browser: {ClaudeUsageSettingsUrl}{usageNote}");
                return true;

            case "bug":
            case "feedback":
                OpenExternalUrlFromSlash(ClaudeBugReportUrl);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Opened issue/feedback page in browser: {ClaudeBugReportUrl}");
                return true;

            case "release-notes":
                OpenExternalUrlFromSlash(ClaudeChangelogUrl);
                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(
                        cmdToken,
                        cmdArgs,
                        desc,
                        $"Opened release notes in browser: {ClaudeChangelogUrl}");
                    return true;
                }

                await targetAgent.RunLocalClaudeCliAsync(
                    cmdToken,
                    cmdArgs,
                    desc,
                    ["--version"],
                    _claudePath,
                    _config.Environment,
                    (raw, _) => $"Installed Claude Code version: {raw}\nRelease notes opened in browser: {ClaudeChangelogUrl}");
                return true;

            case "rewind":
                await OpenAgentInTerminalAsync(targetAgent);
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    "Opened session in interactive terminal so you can run /rewind. Press Enter here when done to reload.");
                return true;

            case "install-github-app":
            case "install-slack-app":
            case "terminal-setup":
            case "statusline":
            case "ide":
            case "vim":
                _claudePath ??= ClaudeLocator.FindClaudeExecutable(_config.ClaudePath);
                if (string.IsNullOrWhiteSpace(_claudePath))
                {
                    targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, "claude CLI not found on PATH.", isError: true);
                    return true;
                }

                var interactiveCmd = BuildTerminalClaudeCommand(_claudePath, null, targetAgent.Terminal.ShellName);
                LaunchInBuiltInTerminal(targetAgent, interactiveCmd);
                var extraHint = cmdName == "vim"
                    ? " The built-in terminal is ready for interactive mode; run /vim inside Claude there."
                    : $" Run /{cmdName} inside the interactive Claude prompt there.";
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Launched interactive Claude CLI in the built-in terminal.{extraHint}");
                return true;

            default:
                return false;
        }
    }

    private async Task HandleAddDirSlashCommandAsync(AgentViewModel targetAgent, string cmdToken, string cmdArgs, string desc)
    {
        var dirs = targetAgent.Record.AdditionalDirectories ?? [];
        if (string.IsNullOrWhiteSpace(cmdArgs))
        {
            var listing = dirs.Count == 0
                ? "No additional directories configured for this session."
                : "Additional directories:\n" + string.Join("\n", dirs.Select(d => $"  - {d}"));
            targetAgent.AddLocalSlashCommandResult(
                cmdToken,
                cmdArgs,
                desc,
                $"{listing}\n\nUsage: /add-dir <path>  or  /add-dir remove <path>");
            return;
        }

        var tokens = SplitCommandArguments(cmdArgs);
        if (tokens.Count >= 2 && (string.Equals(tokens[0], "remove", StringComparison.OrdinalIgnoreCase) ||
                                  string.Equals(tokens[0], "rm", StringComparison.OrdinalIgnoreCase)))
        {
            var removeRaw = string.Join(' ', tokens.Skip(1));
            var removeResolved = Path.IsPathRooted(removeRaw)
                ? Path.GetFullPath(removeRaw)
                : Path.GetFullPath(Path.Combine(targetAgent.WorkingDirectory, removeRaw));
            var updated = dirs
                .Where(d => !string.Equals(d, removeRaw, StringComparison.OrdinalIgnoreCase) &&
                            !string.Equals(d, removeResolved, StringComparison.OrdinalIgnoreCase))
                .ToList();
            targetAgent.Record.AdditionalDirectories = updated.Count > 0 ? updated : null;
            SaveAgents();
            targetAgent.AddLocalSlashCommandResult(
                cmdToken,
                cmdArgs,
                desc,
                updated.Count < dirs.Count
                    ? $"Removed directory: {removeResolved}"
                    : $"Directory not found in list: {removeResolved}",
                isError: updated.Count == dirs.Count);
            return;
        }

        var addRaw = tokens.Count == 1 ? tokens[0] : cmdArgs.Trim();
        var expanded = PlatformPaths.ExpandHome(addRaw);
        string fullPath;
        try
        {
            fullPath = Path.IsPathRooted(expanded)
                ? Path.GetFullPath(expanded)
                : Path.GetFullPath(Path.Combine(targetAgent.WorkingDirectory, expanded));
        }
        catch (Exception ex)
        {
            targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, $"Invalid path: {ex.Message}", isError: true);
            return;
        }

        if (!Directory.Exists(fullPath))
        {
            targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, $"Directory not found: {fullPath}", isError: true);
            return;
        }

        var list = targetAgent.Record.AdditionalDirectories is { Count: > 0 } existing
            ? new List<string>(existing)
            : [];
        if (!list.Any(d => string.Equals(d, fullPath, StringComparison.OrdinalIgnoreCase)))
        {
            list.Add(fullPath);
            targetAgent.Record.AdditionalDirectories = list;
            SaveAgents();
        }

        var restarted = false;
        if (targetAgent.Status == AgentStatus.Done && targetAgent.IsProcessRunning && !string.IsNullOrWhiteSpace(_claudePath))
        {
            await RestartAgentCoreAsync(targetAgent);
            restarted = true;
        }

        var suffix = restarted
            ? " Session restarted so Claude has immediate access."
            : " Takes effect on the next session start or restart.";
        targetAgent.AddLocalSlashCommandResult(
            cmdToken,
            cmdArgs,
            desc,
            $"Added directory: {fullPath}.{suffix}");
    }

    private void HandleHooksSlashCommand(AgentViewModel targetAgent, string cmdToken, string cmdArgs, string desc)
    {
        var arg = cmdArgs.Trim().ToLowerInvariant();
        if (arg is "on" or "enable" or "true")
        {
            _config.DisableHooks = false;
            _store.SaveConfig(_config);
            targetAgent.AddLocalSlashCommandResult(
                cmdToken,
                cmdArgs,
                desc,
                "Hooks enabled for new and restarted sessions.");
            return;
        }

        if (arg is "off" or "disable" or "false")
        {
            _config.DisableHooks = true;
            _store.SaveConfig(_config);
            targetAgent.AddLocalSlashCommandResult(
                cmdToken,
                cmdArgs,
                desc,
                "Hooks disabled for new and restarted sessions.");
            return;
        }

        var sb = new StringBuilder();
        sb.AppendLine($"App setting: hooks are {(DisableHooks ? "disabled" : "enabled")} (DisableHooks={DisableHooks}).");
        var paths = new[]
        {
            ("user", ResolveClaudeSettingsPath()),
            ("project", Path.Combine(targetAgent.WorkingDirectory, ".claude", "settings.json")),
            ("local", Path.Combine(targetAgent.WorkingDirectory, ".claude", "settings.local.json"))
        };

        var foundAny = false;
        foreach (var (scope, path) in paths)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("hooks", out var hooksEl) && hooksEl.ValueKind == JsonValueKind.Object)
                {
                    var eventNames = hooksEl.EnumerateObject().Select(p => p.Name).ToList();
                    if (eventNames.Count > 0)
                    {
                        foundAny = true;
                        sb.AppendLine($"{scope} ({path}): {string.Join(", ", eventNames)}");
                    }
                }
            }
            catch
            {
            }
        }

        if (!foundAny)
        {
            sb.AppendLine("No hooks configured in user, project, or local settings files.");
        }

        sb.AppendLine();
        sb.Append("Usage: /hooks [on|off]");
        targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, sb.ToString());
    }

    private void HandleSandboxSlashCommand(AgentViewModel targetAgent, string cmdToken, string cmdArgs, string desc)
    {
        var userSettingsPath = ResolveClaudeSettingsPath();
        var arg = cmdArgs.Trim().ToLowerInvariant();
        if (arg is "on" or "off" or "true" or "false" or "enable" or "disable")
        {
            var enabled = arg is "on" or "true" or "enable";
            try
            {
                var dir = Path.GetDirectoryName(userSettingsPath);
                if (!string.IsNullOrWhiteSpace(dir))
                {
                    Directory.CreateDirectory(dir);
                }

                JsonObject rootObj;
                if (File.Exists(userSettingsPath))
                {
                    rootObj = JsonNode.Parse(File.ReadAllText(userSettingsPath)) as JsonObject ?? new JsonObject();
                }
                else
                {
                    rootObj = new JsonObject();
                }

                var sandboxObj = rootObj["sandbox"] as JsonObject ?? new JsonObject();
                sandboxObj["enabled"] = enabled;
                rootObj["sandbox"] = sandboxObj;
                File.WriteAllText(userSettingsPath, rootObj.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Sandbox {(enabled ? "enabled" : "disabled")} in {userSettingsPath}. Takes effect on next session start or restart.");
            }
            catch (Exception ex)
            {
                targetAgent.AddLocalSlashCommandResult(
                    cmdToken,
                    cmdArgs,
                    desc,
                    $"Failed to update sandbox setting: {ex.Message}",
                    isError: true);
            }

            return;
        }

        var sb = new StringBuilder();
        var paths = new[]
        {
            ("user", userSettingsPath),
            ("project", Path.Combine(targetAgent.WorkingDirectory, ".claude", "settings.json")),
            ("local", Path.Combine(targetAgent.WorkingDirectory, ".claude", "settings.local.json"))
        };

        var foundAny = false;
        foreach (var (scope, path) in paths)
        {
            if (!File.Exists(path))
            {
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path));
                if (doc.RootElement.TryGetProperty("sandbox", out var sandboxEl) && sandboxEl.ValueKind == JsonValueKind.Object)
                {
                    foundAny = true;
                    var isEnabled = sandboxEl.TryGetProperty("enabled", out var enEl) && enEl.ValueKind == JsonValueKind.True;
                    sb.AppendLine($"{scope} ({path}): enabled={isEnabled}");
                }
            }
            catch
            {
            }
        }

        if (!foundAny)
        {
            sb.AppendLine("No sandbox setting configured in user, project, or local settings files.");
        }

        sb.AppendLine();
        sb.Append("Usage: /sandbox [on|off]");
        targetAgent.AddLocalSlashCommandResult(cmdToken, cmdArgs, desc, sb.ToString());
    }

    private string BuildAgentStatusSummary(AgentViewModel targetAgent)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"Session: {targetAgent.Name}");
        if (!string.IsNullOrWhiteSpace(targetAgent.SessionId))
        {
            sb.AppendLine($"Session ID: {targetAgent.SessionId}");
        }

        sb.AppendLine($"Directory: {targetAgent.WorkingDirectory}");
        if (!string.IsNullOrWhiteSpace(targetAgent.GitBranch))
        {
            sb.AppendLine($"Branch: {targetAgent.GitBranch}");
        }

        sb.AppendLine($"Model: {targetAgent.ModelName ?? "default"}");
        sb.AppendLine($"Thinking effort: {targetAgent.EffortLevel ?? "auto"}");
        sb.AppendLine($"Permission mode: {targetAgent.PermissionMode ?? _config.PermissionMode ?? "default"}");
        sb.AppendLine($"Context: {targetAgent.ContextShortText}");
        if (targetAgent.TotalCostUsd > 0)
        {
            sb.AppendLine($"Cost: ${targetAgent.TotalCostUsd:0.0000}");
        }

        sb.AppendLine($"Chrome: {(EnableChrome ? "enabled" : "disabled")}");
        sb.AppendLine($"Hooks: {(DisableHooks ? "disabled" : "enabled")}");
        sb.AppendLine($"Host: {(IsHostConnected ? $"connected (pid {HostPid})" : "disconnected")}");
        sb.Append($"Remote control: {(targetAgent.IsRemoteControlConnected ? "connected" : "off")}");
        return sb.ToString();
    }

    private static string FormatStatusWithAuth(string rawAuthOutput, string sessionSummary)
    {
        var sb = new StringBuilder();
        try
        {
            using var doc = JsonDocument.Parse(rawAuthOutput);
            var root = doc.RootElement;
            if (root.ValueKind == JsonValueKind.Object)
            {
                var loggedIn = root.TryGetProperty("loggedIn", out var li) && li.ValueKind == JsonValueKind.True;
                sb.AppendLine($"Logged in: {loggedIn}");
                if (root.TryGetProperty("email", out var em) && em.ValueKind == JsonValueKind.String)
                {
                    sb.AppendLine($"Account: {em.GetString()}");
                }

                if (root.TryGetProperty("orgName", out var org) && org.ValueKind == JsonValueKind.String)
                {
                    sb.AppendLine($"Organization: {org.GetString()}");
                }

                if (root.TryGetProperty("subscriptionType", out var sub) && sub.ValueKind == JsonValueKind.String)
                {
                    sb.AppendLine($"Plan: {sub.GetString()}");
                }

                if (root.TryGetProperty("authMethod", out var am) && am.ValueKind == JsonValueKind.String)
                {
                    sb.AppendLine($"Auth method: {am.GetString()}");
                }

                sb.AppendLine();
            }
        }
        catch
        {
            if (!string.IsNullOrWhiteSpace(rawAuthOutput))
            {
                sb.AppendLine(rawAuthOutput.Trim());
                sb.AppendLine();
            }
        }

        sb.Append(sessionSummary);
        return sb.ToString();
    }

    private static string SanitizeFileName(string name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return "chat";
        }

        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name.Trim())
        {
            if (invalid.Contains(ch) || char.IsWhiteSpace(ch))
            {
                sb.Append('-');
            }
            else
            {
                sb.Append(char.ToLowerInvariant(ch));
            }
        }

        var cleaned = sb.ToString().Trim('-');
        return string.IsNullOrWhiteSpace(cleaned) ? "chat" : cleaned;
    }

    private string BuildHelpText()
    {
        return string.Join(Environment.NewLine,
        [
            "Available slash commands in ai-manager:",
            "",
            "Account & status:",
            "  /login [options]        Sign in to Claude in the built-in terminal",
            "  /logout                 Sign out of Claude in the built-in terminal",
            "  /status                 Show account auth, model, context, and host status",
            "  /usage, /cost           Show session usage and cost",
            "  /rate-limit-options     Open plan and usage settings in browser",
            "  /privacy-settings       Open data privacy settings in browser",
            "  /upgrade, /update       Check for and install Claude CLI updates",
            "  /release-notes          Open Claude Code changelog and show version",
            "  /bug, /feedback         Open issue/feedback form in browser",
            "",
            "Session & UI:",
            "  /btw <question>         Open side chat without changing this thread",
            "  /clear [name]           Start a fresh session",
            "  /compact [instructions] Summarize conversation to free context",
            "  /fork [name]            Fork this chat into a new session",
            "  /resume [query]         Open sessions manager",
            "  /rewind                 Open interactive terminal to rewind",
            "  /rename [name]          Rename current session",
            "  /copy                   Copy last assistant reply to clipboard",
            "  /export [path]          Export conversation as Markdown",
            "  /diff                   Open changed files and git diff",
            "  /tasks, /bashes         Open background shells and tasks",
            "  /memory                 Open prompt, CLAUDE.md, and memory inspector",
            "  /permissions            Open permissions dashboard",
            "  /settings [section]     Open app settings",
            "  /theme                  Open appearance settings",
            "  /keybindings [edit]     View or edit keyboard shortcuts",
            "  /shortcuts              View keyboard shortcuts",
            "  /focus [on|off]         Toggle focus mode (hide/show sidebars)",
            "  /voice                  Toggle voice dictation",
            "  /remote-control [on|off] Toggle Remote Control",
            "  /exit, /quit            Stop this session's background process",
            "",
            "Model, mode & environment:",
            "  /model [name]           Switch model or open model picker",
            "  /effort [level]         Set thinking effort or open picker",
            "  /mode [mode]            Set or cycle permission mode",
            "  /plan [on|off]          Enter or exit plan mode",
            "  /add-dir [path|remove]  Add, list, or remove extra working directories",
            "  /hooks [on|off]         Inspect or toggle hooks",
            "  /sandbox [on|off]       Inspect or toggle sandbox setting",
            "  /chrome [on|off]        Inspect or toggle Claude in Chrome",
            "  /mcp [subcommand]       List, manage, or log into MCP servers",
            "  /plugin [subcommand]    List or manage plugins",
            "",
            "Interactive CLI setup (opens built-in terminal):",
            "  /install-github-app, /install-slack-app, /terminal-setup, /statusline, /ide, /vim"
        ]);
    }
}
