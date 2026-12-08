using System.Text.Json;
using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class ClaudeProtocolTests
{
    [Fact]
    public void BuildsCompactProtocolMessages()
    {
        var initJson = ClaudeProtocol.BuildInitializeRequest("req_1");
        using var initDoc = JsonDocument.Parse(initJson);
        Assert.Equal("control_request", initDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("initialize", initDoc.RootElement.GetProperty("request").GetProperty("subtype").GetString());

        var userJson = ClaudeProtocol.BuildUserMessage("hello world");
        using var userDoc = JsonDocument.Parse(userJson);
        Assert.Equal("user", userDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("hello world", userDoc.RootElement.GetProperty("message").GetProperty("content").GetString());

        var intJson = ClaudeProtocol.BuildInterruptRequest("req_2");
        using var intDoc = JsonDocument.Parse(intJson);
        Assert.Equal("control_request", intDoc.RootElement.GetProperty("type").GetString());
        Assert.Equal("interrupt", intDoc.RootElement.GetProperty("request").GetProperty("subtype").GetString());
    }

    [Fact]
    public void BuildsPermissionAllowAndDenyResponses()
    {
        using var reqDoc = JsonDocument.Parse("""
            {
              "type":"control_request",
              "request_id":"r42",
              "request":{
                "subtype":"can_use_tool",
                "tool_name":"Bash",
                "input":{"command":"npm test"},
                "permission_suggestions":[{"type":"addRules","rules":[{"toolName":"Bash","ruleContent":"npm test"}],"behavior":"allow","destination":"localSettings"}]
              }
            }
            """);

        var events = ClaudeProtocol.ParseStreamLine(reqDoc.RootElement.GetRawText());
        var perm = Assert.IsType<PermissionControlRequestEvent>(Assert.Single(events));
        Assert.Equal("wants to run: npm test", perm.Prompt.PromptText);

        var allowJson = ClaudeProtocol.BuildPermissionAllowResponse(
            perm.Prompt.RequestId,
            perm.Prompt.ToolName,
            perm.Prompt.RawInput,
            always: true,
            perm.Prompt.PermissionSuggestions);
        using var allowDoc = JsonDocument.Parse(allowJson);
        var inner = allowDoc.RootElement.GetProperty("response").GetProperty("response");
        Assert.Equal("allow", inner.GetProperty("behavior").GetString());
        Assert.Equal("npm test", inner.GetProperty("updatedInput").GetProperty("command").GetString());
        Assert.Equal(JsonValueKind.Array, inner.GetProperty("updatedPermissions").ValueKind);

        var denyJson = ClaudeProtocol.BuildPermissionDenyResponse("r42", "No");
        using var denyDoc = JsonDocument.Parse(denyJson);
        Assert.Equal("deny", denyDoc.RootElement.GetProperty("response").GetProperty("response").GetProperty("behavior").GetString());
    }

    [Fact]
    public void ParsesSystemInitSlashCommandsAndEditDiffs()
    {
        var sysLine = """{"type":"system","subtype":"init","session_id":"sess-123","model":"claude-opus-5-5","cwd":"/tmp/proj"}""";
        var sysEvents = ClaudeProtocol.ParseStreamLine(sysLine);
        var init = Assert.IsType<SessionInitEvent>(Assert.Single(sysEvents));
        Assert.Equal("sess-123", init.SessionId);

        var ctrlResp = """{"type":"control_response","response":{"subtype":"success","request_id":"init_1","response":{"commands":[{"name":"compact","description":"Compact context","argumentHint":"[notes]"}]}}}""";
        var ctrlEvents = ClaudeProtocol.ParseStreamLine(ctrlResp);
        var initResp = Assert.IsType<InitControlResponseEvent>(Assert.Single(ctrlEvents));
        Assert.Single(initResp.Commands);
        Assert.Equal("compact", initResp.Commands[0].Name);

        var assistantLine = """
            {
              "type":"assistant",
              "uuid":"u1",
              "parent_tool_use_id":"toolu_parent_1",
              "message":{
                "role":"assistant",
                "content":[
                  {"type":"tool_use","id":"toolu_1","name":"Edit","input":{"file_path":"/repo/src/App.cs","old_string":"a\nb\nc","new_string":"a\nx\ny\nz\nc"}}
                ]
              }
            }
            """;
        var toolEvents = ClaudeProtocol.ParseStreamLine(assistantLine);
        var toolEv = Assert.IsType<ToolUseEvent>(Assert.Single(toolEvents));
        Assert.Equal("toolu_parent_1", toolEv.Entry.ParentToolUseId);
        Assert.Equal(ToolCategory.Edit, toolEv.Entry.Category);
        Assert.Equal(3, toolEv.Entry.AddedLines);
        Assert.Equal(1, toolEv.Entry.RemovedLines);
    }

    [Fact]
    public void SanitizesChildEnvironmentFromTerminalHooksAndApiKey()
    {
        var env = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase)
        {
            ["PATH"] = "/usr/bin",
            ["HOME"] = "/home/alice",
            ["ANTHROPIC_API_KEY"] = "sk-ant-secret",
            ["REX_BLOCK"] = "1",
            ["OSC7577_TOKEN"] = "tok",
            ["HERDR_ENV"] = "1",
            ["HERDR_PANE_ID"] = "pane-1",
            ["WT_SESSION"] = "guid",
            ["TERM_PROGRAM"] = "WezTerm",
            ["KITTY_WINDOW_ID"] = "4",
            ["TMUX"] = "/tmp/tmux-1000/default,123,0"
        };

        ClaudeAgentProcess.SanitizeChildEnvironment(env);

        Assert.Equal("/usr/bin", env["PATH"]);
        Assert.Equal("/home/alice", env["HOME"]);
        Assert.Equal("1", env["CLAUDE_CODE_DISABLE_TERMINAL_TITLE"]);
        Assert.Equal("1", env["NO_COLOR"]);
        Assert.False(env.ContainsKey("ANTHROPIC_API_KEY"));
        Assert.False(env.ContainsKey("REX_BLOCK"));
        Assert.False(env.ContainsKey("OSC7577_TOKEN"));
        Assert.False(env.ContainsKey("HERDR_ENV"));
        Assert.False(env.ContainsKey("HERDR_PANE_ID"));
        Assert.False(env.ContainsKey("WT_SESSION"));
        Assert.False(env.ContainsKey("TERM_PROGRAM"));
        Assert.False(env.ContainsKey("KITTY_WINDOW_ID"));
        Assert.False(env.ContainsKey("TMUX"));
    }
}
