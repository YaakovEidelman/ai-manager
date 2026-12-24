using Avalonia.Input;

namespace AiManager.Services;

public enum KeybindScope
{
    Global,
    PermissionPrompt,
    Composer,
    Modal
}

public enum AppAction
{
    NewAgent,
    CommandPalette,
    JumpNextNeedsYou,
    PreviousAgent,
    NextAgent,
    OpenInTerminal,
    InterruptOrCancel,
    AllowPermission,
    AlwaysAllowPermission,
    DenyPermission,
    FocusInput,
    ExpandAllTools,
    CollapseAllTools,
    RemoveAgent,
    OpenSessionsManager,
    EditAgentDetails,
    ToggleSubagents,
    ToggleTasks,
    OpenSettings,
    CyclePermissionMode,
    ToggleTerminal,
    SwitchModel,
    ToggleSidebar,
    OpenShortcuts,
    OpenPermissions,
    PreviousUserMessage,
    NextUserMessage,
    ScrollChatDown,
    ScrollChatUp,
    ExpandSubagents,
    CollapseSubagents,
    NewGroup,
    ShutdownHostAndQuit,
    ToggleNotes,
    OpenPromptInspector,
    OpenArtifacts,
    OpenSearch,
    OpenChangedFiles,
    OpenRawJson,
    ToggleRemoteControl,
    CompactConversation,
    ForkAgent,
    OpenSideChat,
    VoiceDictation,
    SendMessage,
    InsertNewLine,
    SendMessageNow,
    RefreshModal
}

public readonly record struct KeyChord(Key Key, KeyModifiers Modifiers)
{
    private const KeyModifiers SupportedModifiers =
        KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Shift | KeyModifiers.Meta;

    public static KeyModifiers NormalizeModifiers(KeyModifiers modifiers) => modifiers & SupportedModifiers;

    public static bool TryParse(string? text, out KeyChord chord)
    {
        chord = default;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0)
        {
            return false;
        }

        var modifiers = KeyModifiers.None;
        Key? key = null;

        for (var i = 0; i < parts.Length; i++)
        {
            var token = parts[i];
            var isLast = i == parts.Length - 1;

            if (!isLast)
            {
                if (TryParseModifier(token, out var mod))
                {
                    modifiers |= mod;
                    continue;
                }

                return false;
            }

            if (!TryParseKey(token, out var parsedKey))
            {
                return false;
            }

            key = parsedKey;
        }

        if (key is null)
        {
            return false;
        }

        chord = new KeyChord(key.Value, NormalizeModifiers(modifiers));
        return true;
    }

    public string FormatDisplay()
    {
        var parts = new List<string>();
        if (Modifiers.HasFlag(KeyModifiers.Control))
        {
            parts.Add("Ctrl");
        }

        if (Modifiers.HasFlag(KeyModifiers.Alt))
        {
            parts.Add("Alt");
        }

        if (Modifiers.HasFlag(KeyModifiers.Shift))
        {
            parts.Add("Shift");
        }

        if (Modifiers.HasFlag(KeyModifiers.Meta))
        {
            parts.Add("Super");
        }

        parts.Add(FormatKeyName(Key, Modifiers));
        return string.Join('+', parts);
    }

    private static bool TryParseModifier(string token, out KeyModifiers modifier)
    {
        modifier = token.ToLowerInvariant() switch
        {
            "ctrl" or "control" => KeyModifiers.Control,
            "alt" => KeyModifiers.Alt,
            "shift" => KeyModifiers.Shift,
            "meta" or "super" or "win" or "cmd" => KeyModifiers.Meta,
            _ => KeyModifiers.None
        };
        return modifier != KeyModifiers.None;
    }

    private static bool TryParseKey(string token, out Key key)
    {
        switch (token.ToLowerInvariant())
        {
            case "esc":
            case "escape":
                key = Key.Escape;
                return true;
            case "enter":
            case "return":
                key = Key.Return;
                return true;
            case "space":
                key = Key.Space;
                return true;
            case "tab":
                key = Key.Tab;
                return true;
            case "up":
                key = Key.Up;
                return true;
            case "down":
                key = Key.Down;
                return true;
            case "left":
                key = Key.Left;
                return true;
            case "right":
                key = Key.Right;
                return true;
            case ",":
            case "comma":
                key = Key.OemComma;
                return true;
            case ".":
            case "period":
            case "dot":
                key = Key.OemPeriod;
                return true;
            case "/":
            case "slash":
                key = Key.OemQuestion;
                return true;
            case "`":
            case "backtick":
            case "tilde":
            case "~":
                key = Key.OemTilde;
                return true;
            case ";":
            case "semicolon":
                key = Key.OemSemicolon;
                return true;
            case "'":
            case "quote":
                key = Key.OemQuotes;
                return true;
            case "[":
            case "lbracket":
                key = Key.OemOpenBrackets;
                return true;
            case "]":
            case "rbracket":
                key = Key.OemCloseBrackets;
                return true;
            case "\\":
            case "backslash":
                key = Key.OemPipe;
                return true;
            case "-":
            case "minus":
                key = Key.OemMinus;
                return true;
            case "=":
            case "equal":
            case "plus":
                key = Key.OemPlus;
                return true;
            case "backspace":
            case "back":
                key = Key.Back;
                return true;
        }

        if (token.Length == 1 && char.IsDigit(token[0]) && Enum.TryParse<Key>($"D{token}", true, out key))
        {
            return true;
        }

        return Enum.TryParse(token, true, out key) && key != Key.None;
    }

    private static string FormatKeyName(Key key, KeyModifiers modifiers)
    {
        if (key == Key.Escape)
        {
            return "Esc";
        }

        if (key == Key.Return)
        {
            return "Enter";
        }

        if (key == Key.OemComma)
        {
            return ",";
        }

        if (key == Key.OemPeriod)
        {
            return ".";
        }

        if (key == Key.OemQuestion || key == Key.Divide)
        {
            return "/";
        }

        if (key == Key.OemTilde)
        {
            return "`";
        }

        if (key == Key.OemSemicolon)
        {
            return ";";
        }

        if (key == Key.OemQuotes)
        {
            return "'";
        }

        if (key == Key.OemOpenBrackets)
        {
            return "[";
        }

        if (key == Key.OemCloseBrackets)
        {
            return "]";
        }

        if (key == Key.OemPipe || key == Key.OemBackslash)
        {
            return "\\";
        }

        if (key == Key.OemMinus)
        {
            return "-";
        }

        if (key == Key.OemPlus)
        {
            return "=";
        }

        if (key == Key.Back)
        {
            return "Backspace";
        }

        if (key is >= Key.D0 and <= Key.D9)
        {
            return ((char)('0' + (key - Key.D0))).ToString();
        }

        var name = key.ToString();
        if (modifiers == KeyModifiers.None && key is >= Key.A and <= Key.Z)
        {
            return name.ToLowerInvariant();
        }

        return name;
    }
}

public sealed record KeybindDefinition(
    AppAction Action,
    string ConfigKey,
    KeybindScope Scope,
    string DefaultSpec);

public sealed class KeybindRegistry
{
    public static readonly IReadOnlyList<KeybindDefinition> Definitions =
    [
        new(AppAction.NewAgent, "new_agent", KeybindScope.Global, "Ctrl+Shift+N"),
        new(AppAction.CommandPalette, "command_palette", KeybindScope.Global, "Ctrl+Space"),
        new(AppAction.JumpNextNeedsYou, "jump_next_needs_you", KeybindScope.Global, string.Empty),
        new(AppAction.PreviousAgent, "previous_agent", KeybindScope.Global, "Ctrl+,"),
        new(AppAction.NextAgent, "next_agent", KeybindScope.Global, "Ctrl+."),
        new(AppAction.OpenInTerminal, "open_in_terminal", KeybindScope.Global, "Ctrl+T"),
        new(AppAction.InterruptOrCancel, "interrupt_or_cancel", KeybindScope.Global, "Esc"),
        new(AppAction.AllowPermission, "allow_permission", KeybindScope.PermissionPrompt, "Y"),
        new(AppAction.AlwaysAllowPermission, "always_allow_permission", KeybindScope.PermissionPrompt, "A"),
        new(AppAction.DenyPermission, "deny_permission", KeybindScope.PermissionPrompt, "N"),
        new(AppAction.FocusInput, "focus_input", KeybindScope.Global, "/"),
        new(AppAction.ExpandAllTools, "expand_all_tools", KeybindScope.Global, string.Empty),
        new(AppAction.CollapseAllTools, "collapse_all_tools", KeybindScope.Global, string.Empty),
        new(AppAction.RemoveAgent, "remove_agent", KeybindScope.Global, string.Empty),
        new(AppAction.OpenSessionsManager, "open_sessions", KeybindScope.Global, "Ctrl+O"),
        new(AppAction.EditAgentDetails, "edit_agent", KeybindScope.Global, string.Empty),
        new(AppAction.ToggleSubagents, "toggle_subagents", KeybindScope.Global, string.Empty),
        new(AppAction.ToggleTasks, "toggle_tasks", KeybindScope.Global, string.Empty),
        new(AppAction.OpenSettings, "open_settings", KeybindScope.Global, string.Empty),
        new(AppAction.CyclePermissionMode, "cycle_permission_mode", KeybindScope.Global, "Shift+Tab"),
        new(AppAction.ToggleTerminal, "toggle_terminal", KeybindScope.Global, "Ctrl+`"),
        new(AppAction.SwitchModel, "switch_model", KeybindScope.Global, string.Empty),
        new(AppAction.ToggleSidebar, "toggle_sidebar", KeybindScope.Global, string.Empty),
        new(AppAction.OpenShortcuts, "open_shortcuts", KeybindScope.Global, string.Empty),
        new(AppAction.OpenPermissions, "open_permissions", KeybindScope.Global, string.Empty),
        new(AppAction.PreviousUserMessage, "previous_message", KeybindScope.Global, "Ctrl+P"),
        new(AppAction.NextUserMessage, "next_message", KeybindScope.Global, "Ctrl+N"),
        new(AppAction.ScrollChatDown, "scroll_chat_down", KeybindScope.Global, "Ctrl+J"),
        new(AppAction.ScrollChatUp, "scroll_chat_up", KeybindScope.Global, "Ctrl+K"),
        new(AppAction.ExpandSubagents, "expand_subagents", KeybindScope.Global, "Ctrl+Right"),
        new(AppAction.CollapseSubagents, "collapse_subagents", KeybindScope.Global, "Ctrl+Left"),
        new(AppAction.NewGroup, "new_group", KeybindScope.Global, string.Empty),
        new(AppAction.ShutdownHostAndQuit, "shutdown_host_and_quit", KeybindScope.Global, string.Empty),
        new(AppAction.ToggleNotes, "toggle_notes", KeybindScope.Global, string.Empty),
        new(AppAction.OpenPromptInspector, "open_prompt_inspector", KeybindScope.Global, string.Empty),
        new(AppAction.OpenArtifacts, "open_artifacts", KeybindScope.Global, string.Empty),
        new(AppAction.OpenSearch, "open_search", KeybindScope.Global, "Ctrl+Shift+F"),
        new(AppAction.OpenChangedFiles, "open_changed_files", KeybindScope.Global, "Ctrl+Shift+D"),
        new(AppAction.OpenRawJson, "open_raw_json", KeybindScope.Global, string.Empty),
        new(AppAction.ToggleRemoteControl, "toggle_remote_control", KeybindScope.Global, string.Empty),
        new(AppAction.CompactConversation, "compact_conversation", KeybindScope.Global, string.Empty),
        new(AppAction.ForkAgent, "fork_agent", KeybindScope.Global, string.Empty),
        new(AppAction.OpenSideChat, "open_side_chat", KeybindScope.Global, "Ctrl+Shift+B"),
        new(AppAction.VoiceDictation, "voice_dictation", KeybindScope.Global, "Ctrl+M"),
        new(AppAction.SendMessage, "send_message", KeybindScope.Composer, "Enter"),
        new(AppAction.InsertNewLine, "insert_newline", KeybindScope.Composer, "Shift+Enter"),
        new(AppAction.SendMessageNow, "send_message_now", KeybindScope.Composer, "Ctrl+Enter"),
        new(AppAction.RefreshModal, "refresh_modal", KeybindScope.Modal, "R")
    ];

    public static Key NormalizeKey(Key key) => key == Key.Divide ? Key.OemQuestion : key;

    private readonly Dictionary<AppAction, (KeybindScope Scope, KeyChord? Chord)> _bindings = [];

    public KeybindRegistry(IReadOnlyDictionary<string, string>? overrides = null)
    {
        var byConfigKey = Definitions.ToDictionary(d => d.ConfigKey, StringComparer.OrdinalIgnoreCase);

        foreach (var def in Definitions)
        {
            var chord = KeyChord.TryParse(def.DefaultSpec, out var parsed) ? parsed : (KeyChord?)null;
            _bindings[def.Action] = (def.Scope, chord);
        }

        if (overrides is null)
        {
            return;
        }

        foreach (var (key, value) in overrides)
        {
            if (!byConfigKey.TryGetValue(key, out var def))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(value) ||
                string.Equals(value.Trim(), "none", StringComparison.OrdinalIgnoreCase))
            {
                _bindings[def.Action] = (def.Scope, null);
                continue;
            }

            if (KeyChord.TryParse(value, out var parsed))
            {
                _bindings[def.Action] = (def.Scope, parsed);
            }
        }
    }

    public bool TryMatch(Key key, KeyModifiers modifiers, KeybindScope scope, out AppAction action)
    {
        var normalizedKey = NormalizeKey(key);
        var normalized = KeyChord.NormalizeModifiers(modifiers);
        foreach (var def in Definitions)
        {
            if (!_bindings.TryGetValue(def.Action, out var entry) || entry.Scope != scope || entry.Chord is not { } chord)
            {
                continue;
            }

            if (NormalizeKey(chord.Key) == normalizedKey && chord.Modifiers == normalized)
            {
                action = def.Action;
                return true;
            }
        }

        action = default;
        return false;
    }

    public bool TryFindActionForChord(KeyChord chord, KeybindScope scope, out AppAction action)
    {
        return TryMatch(chord.Key, chord.Modifiers, scope, out action);
    }

    public string GetDisplayShortcut(AppAction action)
    {
        if (_bindings.TryGetValue(action, out var entry) && entry.Chord is { } chord)
        {
            return chord.FormatDisplay();
        }

        return string.Empty;
    }

    public string GetDefaultDisplayShortcut(AppAction action)
    {
        foreach (var def in Definitions)
        {
            if (def.Action == action)
            {
                return KeyChord.TryParse(def.DefaultSpec, out var parsed) ? parsed.FormatDisplay() : string.Empty;
            }
        }

        return string.Empty;
    }
}
