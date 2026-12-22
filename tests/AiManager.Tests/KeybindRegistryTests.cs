using AiManager.Services;
using Avalonia.Input;
using Xunit;

namespace AiManager.Tests;

public sealed class KeybindRegistryTests
{
    [Fact]
    public void MatchesDefaultGlobalAndPermissionShortcuts()
    {
        var registry = new KeybindRegistry();

        Assert.True(registry.TryMatch(Key.N, KeyModifiers.Control | KeyModifiers.Shift, KeybindScope.Global, out var newAgent));
        Assert.Equal(AppAction.NewAgent, newAgent);

        Assert.True(registry.TryMatch(Key.P, KeyModifiers.Control, KeybindScope.Global, out var prevMsg));
        Assert.Equal(AppAction.PreviousUserMessage, prevMsg);

        Assert.True(registry.TryMatch(Key.N, KeyModifiers.Control, KeybindScope.Global, out var nextMsg));
        Assert.Equal(AppAction.NextUserMessage, nextMsg);

        Assert.True(registry.TryMatch(Key.Right, KeyModifiers.Control, KeybindScope.Global, out var expandSub));
        Assert.Equal(AppAction.ExpandSubagents, expandSub);

        Assert.True(registry.TryMatch(Key.Left, KeyModifiers.Control, KeybindScope.Global, out var collapseSub));
        Assert.Equal(AppAction.CollapseSubagents, collapseSub);

        Assert.True(registry.TryMatch(Key.Return, KeyModifiers.None, KeybindScope.Composer, out var sendMsg));
        Assert.Equal(AppAction.SendMessage, sendMsg);

        Assert.True(registry.TryMatch(Key.Return, KeyModifiers.Shift, KeybindScope.Composer, out var newLine));
        Assert.Equal(AppAction.InsertNewLine, newLine);

        Assert.True(registry.TryMatch(Key.Return, KeyModifiers.Control, KeybindScope.Composer, out var sendNow));
        Assert.Equal(AppAction.SendMessageNow, sendNow);

        Assert.True(registry.TryMatch(Key.R, KeyModifiers.None, KeybindScope.Modal, out var refresh));
        Assert.Equal(AppAction.RefreshModal, refresh);

        Assert.True(registry.TryMatch(Key.Space, KeyModifiers.Control, KeybindScope.Global, out var palette));
        Assert.Equal(AppAction.CommandPalette, palette);

        Assert.True(registry.TryMatch(Key.J, KeyModifiers.Control, KeybindScope.Global, out var scrollDown));
        Assert.Equal(AppAction.ScrollChatDown, scrollDown);

        Assert.True(registry.TryMatch(Key.K, KeyModifiers.Control, KeybindScope.Global, out var scrollUp));
        Assert.Equal(AppAction.ScrollChatUp, scrollUp);

        Assert.Equal(string.Empty, registry.GetDisplayShortcut(AppAction.JumpNextNeedsYou));
        Assert.Equal(string.Empty, registry.GetDisplayShortcut(AppAction.OpenSettings));

        Assert.True(registry.TryMatch(Key.OemComma, KeyModifiers.Control, KeybindScope.Global, out var prev));
        Assert.Equal(AppAction.PreviousAgent, prev);

        Assert.True(registry.TryMatch(Key.OemPeriod, KeyModifiers.Control, KeybindScope.Global, out var next));
        Assert.Equal(AppAction.NextAgent, next);

        Assert.True(registry.TryMatch(Key.OemQuestion, KeyModifiers.None, KeybindScope.Global, out var focus));
        Assert.Equal(AppAction.FocusInput, focus);

        Assert.True(registry.TryMatch(Key.Divide, KeyModifiers.None, KeybindScope.Global, out var focusNumPad));
        Assert.Equal(AppAction.FocusInput, focusNumPad);
        Assert.Equal("/", registry.GetDisplayShortcut(AppAction.FocusInput));

        Assert.True(registry.TryMatch(Key.T, KeyModifiers.Control, KeybindScope.Global, out var term));
        Assert.Equal(AppAction.OpenInTerminal, term);

        Assert.True(registry.TryMatch(Key.O, KeyModifiers.Control, KeybindScope.Global, out var sessions));
        Assert.Equal(AppAction.OpenSessionsManager, sessions);

        Assert.True(registry.TryMatch(Key.Escape, KeyModifiers.None, KeybindScope.Global, out var esc));
        Assert.Equal(AppAction.InterruptOrCancel, esc);

        Assert.True(registry.TryMatch(Key.Y, KeyModifiers.None, KeybindScope.PermissionPrompt, out var allow));
        Assert.Equal(AppAction.AllowPermission, allow);

        Assert.True(registry.TryMatch(Key.A, KeyModifiers.None, KeybindScope.PermissionPrompt, out var always));
        Assert.Equal(AppAction.AlwaysAllowPermission, always);

        Assert.True(registry.TryMatch(Key.N, KeyModifiers.None, KeybindScope.PermissionPrompt, out var deny));
        Assert.Equal(AppAction.DenyPermission, deny);
    }

    [Fact]
    public void SupportsOverridesBindingUnboundActionsAndUnbinding()
    {
        var overrides = new Dictionary<string, string>
        {
            ["new_agent"] = "Ctrl+Alt+N",
            ["expand_all_tools"] = "Ctrl+E",
            ["open_in_terminal"] = "none",
            ["deny_permission"] = "",
            ["send_message"] = "Ctrl+Enter",
            ["insert_newline"] = "Enter",
            ["send_message_now"] = "Ctrl+Shift+Enter",
            ["refresh_modal"] = "F5",
            ["new_group"] = "Ctrl+G",
            ["open_raw_json"] = "Ctrl+Shift+J",
            ["scroll_chat_down"] = "Ctrl+Alt+J",
            ["toggle_notes"] = "Ctrl+Shift+M"
        };

        var registry = new KeybindRegistry(overrides);

        Assert.False(registry.TryMatch(Key.N, KeyModifiers.Control | KeyModifiers.Shift, KeybindScope.Global, out _));
        Assert.True(registry.TryMatch(Key.N, KeyModifiers.Control | KeyModifiers.Alt, KeybindScope.Global, out var newAgent));
        Assert.Equal(AppAction.NewAgent, newAgent);

        Assert.True(registry.TryMatch(Key.E, KeyModifiers.Control, KeybindScope.Global, out var expand));
        Assert.Equal(AppAction.ExpandAllTools, expand);

        Assert.True(registry.TryMatch(Key.G, KeyModifiers.Control, KeybindScope.Global, out var newGroup));
        Assert.Equal(AppAction.NewGroup, newGroup);

        Assert.True(registry.TryMatch(Key.J, KeyModifiers.Control | KeyModifiers.Shift, KeybindScope.Global, out var rawJson));
        Assert.Equal(AppAction.OpenRawJson, rawJson);

        Assert.True(registry.TryMatch(Key.J, KeyModifiers.Control | KeyModifiers.Alt, KeybindScope.Global, out var scrollDownOverride));
        Assert.Equal(AppAction.ScrollChatDown, scrollDownOverride);

        Assert.True(registry.TryMatch(Key.M, KeyModifiers.Control | KeyModifiers.Shift, KeybindScope.Global, out var toggleNotes));
        Assert.Equal(AppAction.ToggleNotes, toggleNotes);

        Assert.True(registry.TryMatch(Key.Return, KeyModifiers.Control, KeybindScope.Composer, out var swappedSend));
        Assert.Equal(AppAction.SendMessage, swappedSend);

        Assert.True(registry.TryMatch(Key.Return, KeyModifiers.None, KeybindScope.Composer, out var swappedNewline));
        Assert.Equal(AppAction.InsertNewLine, swappedNewline);

        Assert.True(registry.TryMatch(Key.Return, KeyModifiers.Control | KeyModifiers.Shift, KeybindScope.Composer, out var sendNowOverride));
        Assert.Equal(AppAction.SendMessageNow, sendNowOverride);

        Assert.False(registry.TryMatch(Key.R, KeyModifiers.None, KeybindScope.Modal, out _));
        Assert.True(registry.TryMatch(Key.F5, KeyModifiers.None, KeybindScope.Modal, out var f5Refresh));
        Assert.Equal(AppAction.RefreshModal, f5Refresh);

        Assert.False(registry.TryMatch(Key.T, KeyModifiers.Control, KeybindScope.Global, out _));
        Assert.False(registry.TryMatch(Key.N, KeyModifiers.None, KeybindScope.PermissionPrompt, out _));

        Assert.Equal("Ctrl+Alt+N", registry.GetDisplayShortcut(AppAction.NewAgent));
        Assert.Equal("Ctrl+E", registry.GetDisplayShortcut(AppAction.ExpandAllTools));
        Assert.Equal("Ctrl+Enter", registry.GetDisplayShortcut(AppAction.SendMessage));
        Assert.Equal("Enter", registry.GetDisplayShortcut(AppAction.InsertNewLine));
        Assert.Equal("F5", registry.GetDisplayShortcut(AppAction.RefreshModal));
        Assert.Equal(string.Empty, registry.GetDisplayShortcut(AppAction.OpenInTerminal));
        Assert.Equal("y", registry.GetDisplayShortcut(AppAction.AllowPermission));
    }
}
