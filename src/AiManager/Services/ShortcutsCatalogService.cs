using AiManager.Models;

namespace AiManager.Services;

public static class ShortcutsCatalogService
{
    private static readonly IReadOnlyDictionary<AppAction, string> ConfigKeysByAction =
        KeybindRegistry.Definitions.ToDictionary(d => d.Action, d => d.ConfigKey);

    public static List<ShortcutGroup> BuildGroups(KeybindRegistry registry, string? searchQuery = null)
    {
        ArgumentNullException.ThrowIfNull(registry);

        var groups = new List<ShortcutGroup>
        {
            BuildGroup(
                "Workspace & Navigation",
                [
                    FromAction(registry, "Workspace & Navigation", AppAction.NewAgent, "New Agent", "Open the new agent creation modal."),
                    FromAction(registry, "Workspace & Navigation", AppAction.NewGroup, "New Group", "Open or close the new group creation modal."),
                    FromAction(registry, "Workspace & Navigation", AppAction.CommandPalette, "Command Palette", "Open or close the searchable command palette."),
                    FromAction(registry, "Workspace & Navigation", AppAction.JumpNextNeedsYou, "Jump to Next Needs You", "Select the next agent waiting on permission, a question, or input."),
                    FromAction(registry, "Workspace & Navigation", AppAction.PreviousAgent, "Previous Agent", "Select the previous agent or subagent in the sidebar."),
                    FromAction(registry, "Workspace & Navigation", AppAction.NextAgent, "Next Agent", "Select the next agent or subagent in the sidebar."),
                    FromAction(registry, "Workspace & Navigation", AppAction.ExpandSubagents, "Expand Subagents", "Expand visible subagents for the selected agent or subagent."),
                    FromAction(registry, "Workspace & Navigation", AppAction.CollapseSubagents, "Collapse Subagents / Back to Parent", "Collapse expanded subagents or return to the parent agent."),
                    FromAction(registry, "Workspace & Navigation", AppAction.OpenSessionsManager, "Manage All Sessions", "Open or close the sessions manager modal."),
                    FromAction(registry, "Workspace & Navigation", AppAction.OpenSettings, "Settings & Environment", "Open or close global settings and environment variables."),
                    FromAction(registry, "Workspace & Navigation", AppAction.ToggleSidebar, "Toggle Left Sidebar", "Show or hide the left agents sidebar."),
                    FromAction(registry, "Workspace & Navigation", AppAction.OpenShortcuts, "Keyboard Shortcuts", "Open or close the keyboard shortcuts page."),
                    FromAction(registry, "Workspace & Navigation", AppAction.ShutdownHostAndQuit, "Stop Background Host & Quit", "Shut down the background host server and close the app.")
                ]),
            BuildGroup(
                "Chat & Tools",
                [
                    FromAction(registry, "Chat & Tools", AppAction.ToggleTerminal, "Toggle Built-in Terminal", "Show or hide the built-in terminal drawer for the selected agent."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenInTerminal, "Open Agent in Terminal", "Launch the selected session in an external terminal window."),
                    FromAction(registry, "Chat & Tools", AppAction.SwitchModel, "Switch Model", "Open the model switcher menu for the active chat."),
                    FromAction(registry, "Chat & Tools", AppAction.CyclePermissionMode, "Cycle Permission Mode", "Cycle through permission modes for the selected agent."),
                    FromAction(registry, "Chat & Tools", AppAction.InterruptOrCancel, "Interrupt or Cancel", "Close active modals or interrupt the running agent turn."),
                    FromAction(registry, "Chat & Tools", AppAction.FocusInput, "Focus Message Input", "Move keyboard focus to the composer message input (also works with Ctrl+/ outside inputs)."),
                    FromAction(registry, "Chat & Tools", AppAction.PreviousUserMessage, "Previous Sent Message", "Jump up to the previous message you sent in the active chat."),
                    FromAction(registry, "Chat & Tools", AppAction.NextUserMessage, "Next Sent Message / Bottom", "Jump down to the next message you sent, or to the bottom of the last response."),
                    FromAction(registry, "Chat & Tools", AppAction.ScrollChatDown, "Scroll Chat Down", "Scroll the active chat down smoothly line by line."),
                    FromAction(registry, "Chat & Tools", AppAction.ScrollChatUp, "Scroll Chat Up", "Scroll the active chat up smoothly line by line."),
                    FromAction(registry, "Chat & Tools", AppAction.ToggleNotes, "Toggle Session Notes", "Show or hide the notes drawer for the active agent."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenPromptInspector, "Prompt & Memory Inspector", "Inspect the system prompt and memory hierarchy for the active agent."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenArtifacts, "Claude Artifacts", "Open Claude Artifacts in your default web browser."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenSearch, "Search Chats & Text", "Search across messages, tool output, notes, and session history."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenChangedFiles, "Changed Files & Git Diff", "View modified files and line-by-line git diffs for the active chat's workspace."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenRawJson, "Raw JSON Inspector", "Open or close the raw JSON stream inspector."),
                    FromAction(registry, "Chat & Tools", AppAction.ToggleRemoteControl, "Toggle Remote Control", "Connect or manage Claude Remote Control for the selected session."),
                    FromAction(registry, "Chat & Tools", AppAction.CompactConversation, "Compact Conversation Context", "Compact conversation history to free up context tokens."),
                    FromAction(registry, "Chat & Tools", AppAction.ForkAgent, "Fork Selected Agent", "Fork the selected session into a new branch."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenSideChat, "Open Side Chat", "Open or focus a separate side chat window anchored to the active conversation without modifying it."),
                    FromAction(registry, "Chat & Tools", AppAction.ExpandAllTools, "Expand All Tool Groups", "Expand every collapsible tool call group in the conversation."),
                    FromAction(registry, "Chat & Tools", AppAction.CollapseAllTools, "Collapse All Tool Groups", "Collapse every collapsible tool call group in the conversation."),
                    FromAction(registry, "Chat & Tools", AppAction.EditAgentDetails, "Edit Agent Details", "Open or close the modal to rename or edit the selected agent."),
                    FromAction(registry, "Chat & Tools", AppAction.RemoveAgent, "Remove Selected Agent", "Delete the currently selected agent after confirmation."),
                    FromAction(registry, "Chat & Tools", AppAction.ToggleSubagents, "Toggle Subagents Tree", "Expand or collapse the subagents tree for the selected agent."),
                    FromAction(registry, "Chat & Tools", AppAction.ToggleTasks, "Toggle Shells & Monitors", "Show or hide background shells and monitor tasks."),
                    FromAction(registry, "Chat & Tools", AppAction.OpenPermissions, "Permissions Dashboard", "Manage blocked tools, allow/deny rules, and conflicts.")
                ]),
            BuildGroup(
                "Composer & Input",
                [
                    FromAction(registry, "Composer & Input", AppAction.SendMessage, "Send or Queue Message", "Send your message, or queue it if the agent is currently busy."),
                    FromAction(registry, "Composer & Input", AppAction.InsertNewLine, "Insert New Line", "Insert a line break inside the message composer without sending."),
                    FromAction(registry, "Composer & Input", AppAction.SendMessageNow, "Interrupt Turn and Send Now", "Send the drafted message immediately without waiting for the queue (avoids interrupting when subagents are running)."),
                    FromAction(registry, "Composer & Input", AppAction.VoiceDictation, "Voice Dictation (Microphone)", "Hold or toggle microphone speech-to-text dictation into the message input."),
                    BuiltIn("Composer & Input", "Slash Commands & Skills", "Type / to browse slash commands and installed skills.", "/"),
                    BuiltIn("Composer & Input", "File Path Mentions", "Type @ to search and insert workspace file paths.", "@"),
                    BuiltIn("Composer & Input", "Run Local Shell Command", "Prefix input with ! to execute a local shell command directly.", "!"),
                    BuiltIn("Composer & Input", "Accept Autocomplete Item", "Accept the highlighted slash command or file mention suggestion.", "Tab / Enter")
                ]),
            BuildGroup(
                "Prompts & Modals",
                [
                    FromAction(registry, "Prompts & Modals", AppAction.AllowPermission, "Allow Permission (Once)", "Approve the pending tool permission request once."),
                    FromAction(registry, "Prompts & Modals", AppAction.AlwaysAllowPermission, "Always Allow Permission", "Approve and remember the pending permission rule for the session."),
                    FromAction(registry, "Prompts & Modals", AppAction.DenyPermission, "Deny Permission", "Reject the pending tool permission request."),
                    BuiltIn("Prompts & Modals", "Select Question Option", "Press a number key to choose an option in an interactive question prompt.", "1-9"),
                    BuiltIn("Prompts & Modals", "Switch Shell or Monitor Tab", "Move between background shell tasks or multi-step question pages.", "Left / Right"),
                    FromAction(registry, "Prompts & Modals", AppAction.RefreshModal, "Refresh Modal View", "Reload output in the shells modal, permissions dashboard, or prompt inspector."),
                    BuiltIn("Prompts & Modals", "Move Through Inspector Lists", "Navigate entries in command palette, sessions, raw JSON, or prompt inspector.", "Up / Down")
                ])
        };

        var query = searchQuery?.Trim();
        if (string.IsNullOrWhiteSpace(query))
        {
            return groups;
        }

        var filtered = new List<ShortcutGroup>();
        foreach (var group in groups)
        {
            var matchingItems = group.Items
                .Where(item => MatchesQuery(item, query))
                .ToList();

            if (matchingItems.Count > 0)
            {
                filtered.Add(new ShortcutGroup
                {
                    Category = group.Category,
                    Items = matchingItems
                });
            }
        }

        return filtered;
    }

    private static ShortcutGroup BuildGroup(string category, IReadOnlyList<ShortcutItem> items) =>
        new()
        {
            Category = category,
            Items = items
        };

    private static ShortcutItem FromAction(
        KeybindRegistry registry,
        string category,
        AppAction action,
        string actionName,
        string description) =>
        new()
        {
            Category = category,
            Action = action,
            ActionName = actionName,
            Description = description,
            Keys = registry.GetDisplayShortcut(action),
            DefaultKeys = registry.GetDefaultDisplayShortcut(action),
            ConfigKey = ConfigKeysByAction.GetValueOrDefault(action)
        };

    private static ShortcutItem BuiltIn(
        string category,
        string actionName,
        string description,
        string keys) =>
        new()
        {
            Category = category,
            ActionName = actionName,
            Description = description,
            Keys = keys,
            ConfigKey = null
        };

    private static bool MatchesQuery(ShortcutItem item, string query) =>
        item.Category.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.ActionName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Description.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.Keys.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        item.DisplayKeys.Contains(query, StringComparison.OrdinalIgnoreCase) ||
        (item.ConfigKey?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false);
}
