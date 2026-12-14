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

        Assert.True(registry.TryMatch(Key.N, KeyModifiers.Control, KeybindScope.Global, out var newAgent));
        Assert.Equal(AppAction.NewAgent, newAgent);

        Assert.True(registry.TryMatch(Key.K, KeyModifiers.Control, KeybindScope.Global, out var palette));
        Assert.Equal(AppAction.CommandPalette, palette);

        Assert.False(registry.TryMatch(Key.J, KeyModifiers.Control, KeybindScope.Global, out _));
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
            ["new_agent"] = "Ctrl+Shift+N",
            ["expand_all_tools"] = "Ctrl+E",
            ["open_in_terminal"] = "none",
            ["deny_permission"] = ""
        };

        var registry = new KeybindRegistry(overrides);

        Assert.False(registry.TryMatch(Key.N, KeyModifiers.Control, KeybindScope.Global, out _));
        Assert.True(registry.TryMatch(Key.N, KeyModifiers.Control | KeyModifiers.Shift, KeybindScope.Global, out var newAgent));
        Assert.Equal(AppAction.NewAgent, newAgent);

        Assert.True(registry.TryMatch(Key.E, KeyModifiers.Control, KeybindScope.Global, out var expand));
        Assert.Equal(AppAction.ExpandAllTools, expand);

        Assert.False(registry.TryMatch(Key.T, KeyModifiers.Control, KeybindScope.Global, out _));
        Assert.False(registry.TryMatch(Key.N, KeyModifiers.None, KeybindScope.PermissionPrompt, out _));

        Assert.Equal("Ctrl+Shift+N", registry.GetDisplayShortcut(AppAction.NewAgent));
        Assert.Equal("Ctrl+E", registry.GetDisplayShortcut(AppAction.ExpandAllTools));
        Assert.Equal(string.Empty, registry.GetDisplayShortcut(AppAction.OpenInTerminal));
        Assert.Equal("y", registry.GetDisplayShortcut(AppAction.AllowPermission));
    }
}
