using System.Buffers;
using System.Text;
using System.Text.Json;
using AiManager.Models;

namespace AiManager.Services;

public abstract record ClaudeEvent;

public sealed record SessionInitEvent(string SessionId, string? Model, string? Cwd, string? PermissionMode = null) : ClaudeEvent;
public sealed record PermissionModeChangedEvent(string Mode) : ClaudeEvent;
public sealed record ModelChangedEvent(string Model) : ClaudeEvent;
public sealed record ModelChangeFailedEvent(string RequestId, string Error) : ClaudeEvent;
public sealed record EffortLevelChangedEvent(string EffortLevel) : ClaudeEvent;
public sealed record AvailableModelsEvent(List<ModelOptionInfo> Models) : ClaudeEvent;
public sealed record RemoteControlCapabilitiesEvent(bool Available, bool AutoEnable) : ClaudeEvent;
public sealed record RemoteControlStateEvent(string RequestId, bool? IsConnected, string? State, string? SessionUrl, string? ErrorMessage = null) : ClaudeEvent;
public sealed record InitControlResponseEvent(string RequestId, List<SlashCommandInfo> Commands) : ClaudeEvent;
public sealed record InterruptAcknowledgedEvent(string RequestId, bool IsError, string? ErrorMessage = null) : ClaudeEvent;
public sealed record UserTextEvent(string Uuid, string Text, string? ParentToolUseId, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record LocalShellCommandEvent(string Uuid, string Command, string? ParentToolUseId, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record LocalShellOutputEvent(string Uuid, string Output, bool IsError, string? ParentToolUseId, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record SkillPromptEvent(string Uuid, string SkillName, string Content, string? ParentToolUseId, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record AssistantTextDeltaEvent(string DeltaText, int ContentBlockIndex, string? ParentToolUseId, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record AssistantTextEvent(string Uuid, string Text, string? ParentToolUseId, DateTimeOffset Timestamp, int ContentBlockIndex = -1) : ClaudeEvent;
public sealed record AssistantAttachmentEvent(
    string Uuid,
    string Kind,
    string Title,
    string? MediaType,
    string? Base64Data,
    string? Url,
    string? TextContent,
    string? ParentToolUseId,
    DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record ToolUseEvent(string Uuid, ToolCallEntry Entry, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record ToolResultEvent(string ToolUseId, bool IsError, string? Preview, string? ParentToolUseId, string? BackgroundTaskId = null, string? BackgroundOutputFile = null, string? FullText = null) : ClaudeEvent;
public sealed record TodoListReplacedEvent(List<TodoItemSnapshot> Todos, string? ParentToolUseId) : ClaudeEvent;
public sealed record TaskItemCreatedEvent(string ToolUseId, string Subject, string? ActiveForm, string? ParentToolUseId) : ClaudeEvent;
public sealed record TaskItemUpdatedEvent(string TaskId, string? Status, string? Subject, string? ActiveForm, string? ParentToolUseId) : ClaudeEvent;
public sealed record PermissionControlRequestEvent(PermissionPromptItem Prompt) : ClaudeEvent;
public sealed record AskUserQuestionEvent(AskUserQuestionPromptItem Prompt) : ClaudeEvent;
public sealed record TurnResultEvent(string? SessionId, bool IsError, string? Subtype, string? TerminalReason, string? ResultText, DateTimeOffset? Timestamp = null, string? ErrorDetail = null) : ClaudeEvent;
public sealed record SubagentStartedEvent(string TaskId, string ToolUseId, string Description, string SubagentType, string? Prompt, int SpawnDepth, bool IsBackground, DateTimeOffset Timestamp, string? ParentToolUseId = null) : ClaudeEvent;
public sealed record SubagentUpdatedEvent(string TaskId, string? ToolUseId, string Status, string? Summary, string? OutputFile = null, bool? IsBackground = null) : ClaudeEvent;
public sealed record PermissionDenialInfo(string ToolName, string? ToolUseId, string? Target, string? Reason);
public sealed record PermissionDenialsEvent(IReadOnlyList<PermissionDenialInfo> Denials, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record BackgroundTaskSnapshot(string TaskId, string TaskType, string Description, DateTimeOffset? StartedAtUtc);
public sealed record BackgroundTaskStartedEvent(string TaskId, string? ToolUseId, string TaskType, string Description, string? Command, string? OutputFile, DateTimeOffset StartedAtUtc) : ClaudeEvent;
public sealed record BackgroundTasksChangedEvent(List<BackgroundTaskSnapshot> Tasks) : ClaudeEvent;
public sealed record UsageUpdateEvent(
    int? InputTokens,
    int? CacheCreationTokens,
    int? CacheReadTokens,
    int? OutputTokens,
    int? ContextWindow,
    string? Model,
    double? TotalCostUsd,
    string? ParentToolUseId = null,
    bool IsSidechain = false,
    IReadOnlyDictionary<string, int>? ModelContextWindows = null,
    DateTimeOffset? Timestamp = null,
    int? Ephemeral5mCacheTokens = null,
    int? Ephemeral1hCacheTokens = null) : ClaudeEvent;
public sealed record CompactBoundaryEvent(string Uuid, string Trigger, int? PreTokens, int? DurationMs, string? ParentToolUseId, DateTimeOffset Timestamp, int? PostTokens = null) : ClaudeEvent;
public sealed record CompactSummaryEvent(string Uuid, string SummaryContent, string? ParentToolUseId, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record CompactingStatusEvent(bool IsCompacting) : ClaudeEvent;
public sealed record SlashCommandOutputEvent(string Uuid, string Output, bool IsError, string? ParentToolUseId, DateTimeOffset Timestamp) : ClaudeEvent;
public sealed record SystemNoticeEvent(string Uuid, string Text, string? ParentToolUseId, DateTimeOffset Timestamp, bool StopsTurn = false) : ClaudeEvent;

public static class ClaudeProtocol
{
    private static readonly JsonSerializerOptions IndentedJsonOptions = new()
    {
        WriteIndented = true
    };
    public static string BuildInitializeRequest(string requestId)
    {
        var payload = new
        {
            type = "control_request",
            request_id = requestId,
            request = new { subtype = "initialize" }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildUserMessage(string text)
    {
        var payload = new
        {
            type = "user",
            message = new
            {
                role = "user",
                content = text
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildInterruptRequest(string requestId)
    {
        var payload = new
        {
            type = "control_request",
            request_id = requestId,
            request = new { subtype = "interrupt" }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildStopTaskRequest(string requestId, string taskId)
    {
        var payload = new
        {
            type = "control_request",
            request_id = requestId,
            request = new { subtype = "stop_task", task_id = taskId }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildSetPermissionModeRequest(string requestId, string mode)
    {
        var payload = new
        {
            type = "control_request",
            request_id = requestId,
            request = new { subtype = "set_permission_mode", mode }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildSetModelRequest(string requestId, string model)
    {
        var payload = new
        {
            type = "control_request",
            request_id = requestId,
            request = new { subtype = "set_model", model }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildRemoteControlRequest(string requestId, bool enabled)
    {
        var payload = new
        {
            type = "control_request",
            request_id = requestId,
            request = new { subtype = "remote_control", enabled }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildPermissionAllowResponse(
        string requestId,
        string toolName,
        JsonElement originalInput,
        bool always,
        JsonElement? permissionSuggestions)
    {
        JsonElement? updatedPermissions = null;
        if (always)
        {
            if (permissionSuggestions is { ValueKind: JsonValueKind.Array } suggestions && suggestions.GetArrayLength() > 0)
            {
                updatedPermissions = suggestions;
            }
            else
            {
                var fallback = JsonSerializer.SerializeToElement(new[]
                {
                    new
                    {
                        type = "addRules",
                        rules = new[] { new { toolName } },
                        behavior = "allow",
                        destination = "session"
                    }
                });
                updatedPermissions = fallback;
            }
        }

        object innerResponse = updatedPermissions.HasValue
            ? new
            {
                behavior = "allow",
                updatedInput = originalInput.ValueKind == JsonValueKind.Undefined
                    ? JsonSerializer.SerializeToElement(new { })
                    : originalInput,
                updatedPermissions = updatedPermissions.Value
            }
            : new
            {
                behavior = "allow",
                updatedInput = originalInput.ValueKind == JsonValueKind.Undefined
                    ? JsonSerializer.SerializeToElement(new { })
                    : originalInput
            };

        var payload = new
        {
            type = "control_response",
            response = new
            {
                subtype = "success",
                request_id = requestId,
                response = innerResponse
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildPermissionDenyResponse(string requestId, string reason = "User denied permission")
    {
        var payload = new
        {
            type = "control_response",
            response = new
            {
                subtype = "success",
                request_id = requestId,
                response = new
                {
                    behavior = "deny",
                    message = reason
                }
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static string BuildAskUserQuestionAllowResponse(
        string requestId,
        JsonElement originalInput,
        IReadOnlyDictionary<string, string> answers)
    {
        var updatedInput = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (originalInput.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in originalInput.EnumerateObject())
            {
                updatedInput[prop.Name] = prop.Value.Clone();
            }
        }

        updatedInput["answers"] = answers;

        var payload = new
        {
            type = "control_response",
            response = new
            {
                subtype = "success",
                request_id = requestId,
                response = new
                {
                    behavior = "allow",
                    updatedInput
                }
            }
        };
        return JsonSerializer.Serialize(payload);
    }

    public static bool IsStreamEventLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line) || !line.Contains("\"stream_event\"", StringComparison.Ordinal))
        {
            return false;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            return doc.RootElement.ValueKind == JsonValueKind.Object &&
                   doc.RootElement.TryGetProperty("type", out var t) &&
                   t.ValueKind == JsonValueKind.String &&
                   string.Equals(t.GetString(), "stream_event", StringComparison.Ordinal);
        }
        catch
        {
            return false;
        }
    }

    private static bool IsHandledEventType(ReadOnlySpan<byte> utf8Type) =>
        utf8Type.SequenceEqual("assistant"u8) ||
        utf8Type.SequenceEqual("user"u8) ||
        utf8Type.SequenceEqual("system"u8) ||
        utf8Type.SequenceEqual("result"u8) ||
        utf8Type.SequenceEqual("stream_event"u8) ||
        utf8Type.SequenceEqual("control_request"u8) ||
        utf8Type.SequenceEqual("control_response"u8);

    private static bool HasHandledTopLevelType(ReadOnlySpan<byte> utf8)
    {
        try
        {
            var reader = new Utf8JsonReader(utf8);
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
            {
                return false;
            }

            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.EndObject)
                {
                    return false;
                }

                if (reader.TokenType == JsonTokenType.PropertyName)
                {
                    if (reader.ValueTextEquals("type"u8))
                    {
                        return reader.Read() &&
                               reader.TokenType == JsonTokenType.String &&
                               !reader.HasValueSequence &&
                               IsHandledEventType(reader.ValueSpan);
                    }

                    reader.Skip();
                }
            }
        }
        catch
        {
        }

        return false;
    }

    public static IReadOnlyList<ClaudeEvent> ParseStreamLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return [];
        }

        var maxBytes = Encoding.UTF8.GetMaxByteCount(line.Length);
        var rented = ArrayPool<byte>.Shared.Rent(maxBytes);
        try
        {
            var byteCount = Encoding.UTF8.GetBytes(line, rented);
            var utf8Span = rented.AsSpan(0, byteCount);
            if (!HasHandledTopLevelType(utf8Span))
            {
                return [];
            }

            using var doc = JsonDocument.Parse(new ReadOnlyMemory<byte>(rented, 0, byteCount));
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return [];
            }

            var type = GetString(root, "type");
            if (string.IsNullOrEmpty(type))
            {
                return [];
            }

            var events = new List<ClaudeEvent>();
            var sessionId = GetString(root, "session_id") ?? GetString(root, "sessionId");
            if (!string.IsNullOrEmpty(sessionId) && type == "system")
            {
                events.Add(new SessionInitEvent(sessionId, GetString(root, "model"), GetString(root, "cwd"), GetString(root, "permissionMode")));
            }

            switch (type)
            {
                case "system":
                    ParseSystemMessage(root, events);
                    break;
                case "control_response":
                    ParseControlResponse(root, events);
                    break;
                case "control_request":
                    ParseControlRequest(root, events);
                    break;
                case "assistant":
                    ParseAssistantMessage(root, events);
                    break;
                case "stream_event":
                    ParseStreamEvent(root, events);
                    break;
                case "user":
                    ParseUserMessage(root, events);
                    break;
                case "result":
                    ParseResultUsage(root, events);
                    ParsePermissionDenials(root, events);
                    string? errorDetail = null;
                    if (root.TryGetProperty("errors", out var errorsEl))
                    {
                        if (errorsEl.ValueKind == JsonValueKind.Array)
                        {
                            var parts = new List<string>();
                            foreach (var errItem in errorsEl.EnumerateArray())
                            {
                                if (errItem.ValueKind == JsonValueKind.String)
                                {
                                    var s = errItem.GetString()?.Trim();
                                    if (!string.IsNullOrEmpty(s))
                                    {
                                        parts.Add(s);
                                    }
                                }
                            }

                            if (parts.Count > 0)
                            {
                                errorDetail = string.Join("; ", parts);
                            }
                        }
                        else if (errorsEl.ValueKind == JsonValueKind.String)
                        {
                            var s = errorsEl.GetString()?.Trim();
                            if (!string.IsNullOrEmpty(s))
                            {
                                errorDetail = s;
                            }
                        }
                    }

                    events.Add(new TurnResultEvent(
                        sessionId,
                        GetBool(root, "is_error"),
                        GetString(root, "subtype"),
                        GetString(root, "terminal_reason"),
                        GetString(root, "result"),
                        GetTimestamp(root),
                        errorDetail));
                    break;
            }

            return events;
        }
        catch
        {
            return [];
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    private static void ParseControlResponse(JsonElement root, List<ClaudeEvent> events)
    {
        if (!root.TryGetProperty("response", out var respEnvelope) || respEnvelope.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var requestId = GetString(respEnvelope, "request_id") ?? string.Empty;
        var respSubtype = GetString(respEnvelope, "subtype");
        if (string.Equals(respSubtype, "error", StringComparison.Ordinal))
        {
            if (requestId.StartsWith("rc_", StringComparison.Ordinal))
            {
                var errMsg = GetString(respEnvelope, "error") ?? "Remote Control request failed";
                events.Add(new RemoteControlStateEvent(requestId, false, "error", null, errMsg));
            }
            else if (requestId.StartsWith("int_", StringComparison.Ordinal))
            {
                events.Add(new InterruptAcknowledgedEvent(requestId, true, GetString(respEnvelope, "error")));
            }
            else if (requestId.StartsWith("mdl_", StringComparison.Ordinal))
            {
                events.Add(new ModelChangeFailedEvent(requestId, GetString(respEnvelope, "error") ?? "Model change failed"));
            }

            return;
        }

        if (!respEnvelope.TryGetProperty("response", out var inner) || inner.ValueKind != JsonValueKind.Object)
        {
            if (requestId.StartsWith("rc_off_", StringComparison.Ordinal))
            {
                events.Add(new RemoteControlStateEvent(requestId, false, "disconnected", null));
            }
            else if (requestId.StartsWith("rc_on_", StringComparison.Ordinal))
            {
                events.Add(new RemoteControlStateEvent(requestId, true, "connected", null));
            }
            else if (requestId.StartsWith("int_", StringComparison.Ordinal))
            {
                events.Add(new InterruptAcknowledgedEvent(requestId, false));
            }

            return;
        }

        if (inner.TryGetProperty("commands", out var cmds) && cmds.ValueKind == JsonValueKind.Array)
        {
            var list = new List<SlashCommandInfo>();
            foreach (var item in cmds.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var name = GetString(item, "name");
                if (string.IsNullOrWhiteSpace(name))
                {
                    continue;
                }

                var desc = GetString(item, "menuDescription") ?? GetString(item, "description") ?? string.Empty;
                var hint = GetString(item, "argumentHint") ?? string.Empty;
                list.Add(new SlashCommandInfo(name, Truncate(desc, 72), hint));
            }

            events.Add(new InitControlResponseEvent(requestId, list));
        }

        if (inner.TryGetProperty("models", out var modelsEl) && modelsEl.ValueKind == JsonValueKind.Array)
        {
            var models = new List<ModelOptionInfo>();
            foreach (var item in modelsEl.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var value = GetString(item, "value");
                if (string.IsNullOrWhiteSpace(value))
                {
                    continue;
                }

                var resolvedModel = GetString(item, "resolvedModel") ?? value;
                var displayName = GetString(item, "displayName") ?? value;
                var description = GetString(item, "description") ?? string.Empty;
                var isOverflow = GetBool(item, "overflow");
                List<string>? supportedLevels = null;
                if (item.TryGetProperty("supportedEffortLevels", out var levelsEl) &&
                    levelsEl.ValueKind == JsonValueKind.Array)
                {
                    var parsedLevels = new List<string>();
                    foreach (var levelEl in levelsEl.EnumerateArray())
                    {
                        if (levelEl.ValueKind == JsonValueKind.String)
                        {
                            var lvl = levelEl.GetString()?.Trim().ToLowerInvariant();
                            if (!string.IsNullOrWhiteSpace(lvl))
                            {
                                parsedLevels.Add(lvl);
                            }
                        }
                    }

                    if (parsedLevels.Count > 0)
                    {
                        supportedLevels = parsedLevels;
                    }
                }

                bool supportsEffort;
                if (item.TryGetProperty("supportsEffort", out var seEl))
                {
                    supportsEffort = seEl.ValueKind == JsonValueKind.True;
                }
                else if (supportedLevels is { Count: > 0 })
                {
                    supportsEffort = true;
                }
                else if (item.TryGetProperty("supportsThinkingOff", out _))
                {
                    supportsEffort = false;
                }
                else
                {
                    supportsEffort = true;
                }

                models.Add(new ModelOptionInfo(value, resolvedModel, displayName, description, isOverflow, supportsEffort, supportedLevels));
            }

            if (models.Count > 0)
            {
                events.Add(new AvailableModelsEvent(models));
            }
        }

        var updatedMode = GetString(inner, "mode");
        if (!string.IsNullOrWhiteSpace(updatedMode))
        {
            events.Add(new PermissionModeChangedEvent(updatedMode));
        }

        var updatedModel = GetString(inner, "model");
        if (!string.IsNullOrWhiteSpace(updatedModel))
        {
            events.Add(new ModelChangedEvent(updatedModel));
        }

        if (inner.TryGetProperty("remote_control_available", out _) ||
            inner.TryGetProperty("remote_control_auto_enable", out _))
        {
            events.Add(new RemoteControlCapabilitiesEvent(
                GetBool(inner, "remote_control_available"),
                GetBool(inner, "remote_control_auto_enable")));
        }

        var sessionUrl = GetString(inner, "session_url");
        if (!string.IsNullOrWhiteSpace(sessionUrl))
        {
            events.Add(new RemoteControlStateEvent(requestId, true, "connected", sessionUrl));
        }
        else if (requestId.StartsWith("rc_off_", StringComparison.Ordinal))
        {
            events.Add(new RemoteControlStateEvent(requestId, false, "disconnected", null));
        }
        else if (requestId.StartsWith("rc_on_", StringComparison.Ordinal))
        {
            events.Add(new RemoteControlStateEvent(requestId, true, "connected", null));
        }

        if (requestId.StartsWith("int_", StringComparison.Ordinal))
        {
            events.Add(new InterruptAcknowledgedEvent(requestId, false));
        }
    }

    private static void ParseControlRequest(JsonElement root, List<ClaudeEvent> events)
    {
        var requestId = GetString(root, "request_id");
        if (string.IsNullOrEmpty(requestId))
        {
            return;
        }

        if (!root.TryGetProperty("request", out var req) || req.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var subtype = GetString(req, "subtype");
        if (subtype != "can_use_tool")
        {
            return;
        }

        var toolName = GetString(req, "tool_name") ?? "Tool";
        var toolUseId = GetString(req, "tool_use_id");
        var parentToolUseId = GetString(req, "parent_tool_use_id") ?? GetString(root, "parent_tool_use_id") ?? GetString(req, "agent_id") ?? GetString(root, "agent_id");
        var description = GetString(req, "description");
        var rawInput = req.TryGetProperty("input", out var inputEl) ? inputEl.Clone() : default;
        if (string.Equals(toolName, "AskUserQuestion", StringComparison.Ordinal) &&
            TryParseAskUserQuestionPrompt(requestId, toolUseId, parentToolUseId, rawInput, out var questionPrompt))
        {
            events.Add(new AskUserQuestionEvent(questionPrompt!));
            return;
        }

        JsonElement? suggestions = req.TryGetProperty("permission_suggestions", out var sugEl) && sugEl.ValueKind == JsonValueKind.Array
            ? sugEl.Clone()
            : null;

        var promptText = BuildPermissionPromptText(toolName, rawInput, description);
        events.Add(new PermissionControlRequestEvent(new PermissionPromptItem
        {
            RequestId = requestId,
            ToolUseId = toolUseId,
            ParentToolUseId = parentToolUseId,
            ToolName = toolName,
            PromptText = promptText,
            RawInput = rawInput,
            PermissionSuggestions = suggestions
        }));
    }

    private static void ParseSystemMessage(JsonElement root, List<ClaudeEvent> events)
    {
        var subtype = GetString(root, "subtype");
        if (string.IsNullOrEmpty(subtype))
        {
            return;
        }

        if (subtype == "task_started")
        {
            var taskId = GetString(root, "task_id") ?? string.Empty;
            var toolUseId = GetString(root, "tool_use_id") ?? string.Empty;
            if (string.IsNullOrEmpty(taskId) && string.IsNullOrEmpty(toolUseId))
            {
                return;
            }

            var taskType = GetString(root, "task_type") ?? string.Empty;
            var subagentType = GetString(root, "subagent_type");
            var description = GetString(root, "description") ?? string.Empty;
            var timestamp = GetTimestamp(root);

            var isAgentTask = taskType is "local_agent" or "remote_agent"
                || (string.IsNullOrEmpty(taskType) && !string.IsNullOrEmpty(subagentType));

            if (isAgentTask)
            {
                var agentType = subagentType ?? "Agent";
                var prompt = GetString(root, "prompt");
                var spawnDepth = GetInt(root, "spawn_depth", 1);
                var isBackground = GetBool(root, "is_backgrounded") || GetBool(root, "run_in_background");
                var parentToolUseId = GetString(root, "parent_tool_use_id")
                    ?? GetString(root, "parentToolUseId")
                    ?? GetString(root, "parent_task_id")
                    ?? GetString(root, "parentTaskId");
                events.Add(new SubagentStartedEvent(
                    taskId,
                    toolUseId,
                    string.IsNullOrWhiteSpace(description) ? agentType : description,
                    agentType,
                    prompt,
                    spawnDepth,
                    isBackground,
                    timestamp,
                    parentToolUseId));
            }
            else
            {
                var isExplicitlyForeground = root.TryGetProperty("is_backgrounded", out var bgProp) &&
                    bgProp.ValueKind == JsonValueKind.False;
                var isOwnedBySubagent = GetBool(root, "owned_by_subagent");
                if (isExplicitlyForeground || isOwnedBySubagent)
                {
                    return;
                }

                var command = GetString(root, "command");
                var outputFile = GetString(root, "output_file");
                var effectiveType = string.IsNullOrWhiteSpace(taskType) ? "local_bash" : taskType;
                events.Add(new BackgroundTaskStartedEvent(
                    taskId,
                    string.IsNullOrEmpty(toolUseId) ? null : toolUseId,
                    effectiveType,
                    string.IsNullOrWhiteSpace(description) ? effectiveType : description,
                    command,
                    outputFile,
                    timestamp));
            }
        }
        else if (subtype == "task_updated")
        {
            var taskId = GetString(root, "task_id") ?? string.Empty;
            var toolUseId = GetString(root, "tool_use_id");
            string? status = null;
            string? outputFile = null;
            bool? isBackground = null;
            if (root.TryGetProperty("patch", out var patch) && patch.ValueKind == JsonValueKind.Object)
            {
                status = GetString(patch, "status");
                outputFile = GetString(patch, "output_file");
                if (patch.TryGetProperty("is_backgrounded", out var bgEl) &&
                    bgEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
                {
                    isBackground = bgEl.ValueKind == JsonValueKind.True;
                }
            }

            if (!isBackground.HasValue &&
                root.TryGetProperty("is_backgrounded", out var rootBgEl) &&
                rootBgEl.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                isBackground = rootBgEl.ValueKind == JsonValueKind.True;
            }

            if (!string.IsNullOrEmpty(taskId) || !string.IsNullOrEmpty(toolUseId))
            {
                if (!string.IsNullOrEmpty(status) || isBackground.HasValue || !string.IsNullOrEmpty(outputFile))
                {
                    events.Add(new SubagentUpdatedEvent(taskId, toolUseId, status ?? string.Empty, null, outputFile, isBackground));
                }
            }
        }
        else if (subtype == "task_notification")
        {
            var taskId = GetString(root, "task_id") ?? string.Empty;
            var toolUseId = GetString(root, "tool_use_id");
            if (!string.IsNullOrEmpty(taskId) || !string.IsNullOrEmpty(toolUseId))
            {
                var status = GetString(root, "status") ?? "completed";
                var summary = GetString(root, "summary");
                var outputFile = GetString(root, "output_file");
                events.Add(new SubagentUpdatedEvent(taskId, toolUseId, status, summary, outputFile));
            }
        }
        else if (subtype == "background_tasks_changed")
        {
            var snapshots = new List<BackgroundTaskSnapshot>();
            if (root.TryGetProperty("tasks", out var tasksEl) && tasksEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var t in tasksEl.EnumerateArray())
                {
                    if (t.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var tid = GetString(t, "task_id");
                    if (string.IsNullOrEmpty(tid))
                    {
                        continue;
                    }

                    var ttype = GetString(t, "task_type") ?? "local_bash";
                    var tdesc = GetString(t, "description") ?? ttype;
                    DateTimeOffset? started = null;
                    if (t.TryGetProperty("start_time", out var st) && st.ValueKind == JsonValueKind.Number)
                    {
                        long ms;
                        var hasMs = st.TryGetInt64(out ms);
                        if (!hasMs && st.TryGetDouble(out var msDouble) && double.IsFinite(msDouble))
                        {
                            ms = (long)Math.Clamp(msDouble, DateTimeOffset.MinValue.ToUnixTimeMilliseconds(), DateTimeOffset.MaxValue.ToUnixTimeMilliseconds());
                            hasMs = true;
                        }

                        if (hasMs &&
                            ms >= DateTimeOffset.MinValue.ToUnixTimeMilliseconds() &&
                            ms <= DateTimeOffset.MaxValue.ToUnixTimeMilliseconds())
                        {
                            started = DateTimeOffset.FromUnixTimeMilliseconds(ms);
                        }
                    }

                    snapshots.Add(new BackgroundTaskSnapshot(tid, ttype, tdesc, started));
                }
            }

            events.Add(new BackgroundTasksChangedEvent(snapshots));
        }
        else if (subtype is "compact_boundary" or "microcompact_boundary")
        {
            var uuid = GetString(root, "uuid") ?? Guid.NewGuid().ToString("N");
            var parentToolUseId = GetString(root, "parent_tool_use_id");
            var timestamp = GetTimestamp(root);
            var trigger = subtype == "microcompact_boundary" ? "auto" : "manual";
            int? preTokens = null;
            int? postTokens = null;
            int? durationMs = null;

            if ((root.TryGetProperty("compactMetadata", out var meta) ||
                 root.TryGetProperty("compact_metadata", out meta)) &&
                meta.ValueKind == JsonValueKind.Object)
            {
                trigger = GetString(meta, "trigger") ?? trigger;
                var pt = GetInt(meta, "preTokens", 0);
                if (pt <= 0)
                {
                    pt = GetInt(meta, "pre_tokens", 0);
                }

                if (pt > 0)
                {
                    preTokens = pt;
                }

                var postT = GetInt(meta, "postTokens", 0);
                if (postT <= 0)
                {
                    postT = GetInt(meta, "post_tokens", 0);
                }

                if (postT > 0)
                {
                    postTokens = postT;
                }

                var dur = GetInt(meta, "durationMs", 0);
                if (dur <= 0)
                {
                    dur = GetInt(meta, "duration_ms", 0);
                }

                if (dur > 0)
                {
                    durationMs = dur;
                }
            }

            events.Add(new CompactBoundaryEvent(uuid, trigger, preTokens, durationMs, parentToolUseId, timestamp, postTokens));
        }
        else if (subtype == "status")
        {
            var mode = GetString(root, "permissionMode");
            if (!string.IsNullOrWhiteSpace(mode))
            {
                events.Add(new PermissionModeChangedEvent(mode));
            }

            if (root.TryGetProperty("status", out var statusEl))
            {
                if (statusEl.ValueKind == JsonValueKind.String &&
                    string.Equals(statusEl.GetString(), "compacting", StringComparison.OrdinalIgnoreCase))
                {
                    events.Add(new CompactingStatusEvent(true));
                }
                else if (statusEl.ValueKind == JsonValueKind.Null)
                {
                    events.Add(new CompactingStatusEvent(false));
                }
            }
        }
        else if (subtype == "bridge_state")
        {
            var state = GetString(root, "state") ?? string.Empty;
            var url = GetString(root, "session_url");
            bool? connected = state.ToLowerInvariant() switch
            {
                "ready" or "connected" => true,
                "disconnected" or "closed" or "failed" or "error" => false,
                _ => null
            };
            events.Add(new RemoteControlStateEvent(string.Empty, connected, state, url));
        }
        else if (subtype == "init")
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var list = new List<SlashCommandInfo>();

            void ReadNameArray(string propName, string source)
            {
                if (!root.TryGetProperty(propName, out var arr) || arr.ValueKind != JsonValueKind.Array)
                {
                    return;
                }

                foreach (var el in arr.EnumerateArray())
                {
                    var name = el.ValueKind == JsonValueKind.String ? el.GetString() : GetString(el, "name");
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        var clean = name.Trim().TrimStart('/');
                        if (seen.Add(clean))
                        {
                            list.Add(new SlashCommandInfo(clean, string.Empty, string.Empty, source));
                        }
                    }
                }
            }

            ReadNameArray("skills", "skill");
            ReadNameArray("slash_commands", "claude");

            if (list.Count > 0)
            {
                events.Add(new InitControlResponseEvent("system_init", list));
            }
        }
        else if (subtype == "informational")
        {
            var content = GetString(root, "content")?.Trim();
            var level = GetString(root, "level");
            if (!string.IsNullOrWhiteSpace(content) && IsHookBlockedInformationalMessage(content, level))
            {
                var uuid = GetString(root, "uuid") ?? $"hook-info:{content.GetHashCode(StringComparison.Ordinal)}";
                var parentToolUseId = GetString(root, "parent_tool_use_id");
                var timestamp = GetTimestamp(root);
                var stopsTurn = content.Contains("UserPromptSubmit", StringComparison.OrdinalIgnoreCase) ||
                    content.Contains("Stop operation blocked", StringComparison.OrdinalIgnoreCase);
                events.Add(new SystemNoticeEvent(uuid, content, parentToolUseId, timestamp, stopsTurn));
            }
        }
        else if (subtype == "hook_response")
        {
            var outcome = GetString(root, "outcome");
            var exitCode = GetInt(root, "exit_code", 0);
            if (exitCode == 0)
            {
                exitCode = GetInt(root, "exitCode", 0);
            }

            var prevented = GetBool(root, "prevented_continuation") || GetBool(root, "preventedContinuation");
            var hookEvent = GetString(root, "hook_event") ?? GetString(root, "hookEvent");
            var hookName = GetString(root, "hook_name") ?? GetString(root, "hookName");
            var isBlocking = exitCode == 2 ||
                prevented ||
                string.Equals(outcome, "error", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(outcome, "blocked", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(outcome, "failed", StringComparison.OrdinalIgnoreCase);
            if (isBlocking)
            {
                var body = FirstNonWhitespace(
                    GetString(root, "stderr"),
                    GetString(root, "stop_reason"),
                    GetString(root, "stopReason"),
                    GetString(root, "reason"),
                    GetString(root, "output"),
                    GetString(root, "stdout"),
                    GetString(root, "message"));
                if (!string.IsNullOrWhiteSpace(body))
                {
                    var trimmedBody = body.Trim();
                    var label = !string.IsNullOrWhiteSpace(hookEvent)
                        ? hookEvent
                        : !string.IsNullOrWhiteSpace(hookName)
                            ? hookName
                            : "Operation";
                    var text = trimmedBody.Contains("hook", StringComparison.OrdinalIgnoreCase)
                        ? trimmedBody
                        : $"{label} blocked by hook:\n{trimmedBody}";
                    var uuid = GetString(root, "uuid") ?? $"hook-resp:{hookEvent}:{hookName}:{trimmedBody.GetHashCode(StringComparison.Ordinal)}";
                    var stopsTurn = prevented ||
                        string.Equals(hookEvent, "UserPromptSubmit", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(hookEvent, "Stop", StringComparison.OrdinalIgnoreCase);
                    events.Add(new SystemNoticeEvent(uuid, text, GetString(root, "parent_tool_use_id"), GetTimestamp(root), stopsTurn));
                }
            }
        }
        else if (subtype == "stop_hook_summary")
        {
            var prevented = GetBool(root, "preventedContinuation") || GetBool(root, "prevented_continuation");
            var stopReason = GetString(root, "stopReason") ?? GetString(root, "stop_reason");
            var errors = new List<string>();
            if ((root.TryGetProperty("hookErrors", out var errArr) ||
                 root.TryGetProperty("hook_errors", out errArr)) &&
                errArr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in errArr.EnumerateArray())
                {
                    var errText = item.ValueKind == JsonValueKind.String
                        ? item.GetString()
                        : item.ValueKind == JsonValueKind.Object
                            ? FirstNonWhitespace(GetString(item, "message"), GetString(item, "error"), GetString(item, "stderr"))
                            : null;
                    if (!string.IsNullOrWhiteSpace(errText))
                    {
                        errors.Add(errText.Trim());
                    }
                }
            }

            if (prevented || !string.IsNullOrWhiteSpace(stopReason) || errors.Count > 0)
            {
                var parts = new List<string>();
                if (!string.IsNullOrWhiteSpace(stopReason))
                {
                    parts.Add(stopReason.Trim());
                }

                if (errors.Count > 0)
                {
                    parts.Add(string.Join("\n", errors));
                }

                var rawText = parts.Count > 0 ? string.Join("\n", parts) : "Response blocked by stop hook.";
                var text = rawText.Contains("hook", StringComparison.OrdinalIgnoreCase)
                    ? rawText
                    : $"Stop hook blocked response:\n{rawText}";
                var uuid = GetString(root, "uuid") ?? $"stop-hook:{text.GetHashCode(StringComparison.Ordinal)}";
                events.Add(new SystemNoticeEvent(uuid, text, GetString(root, "parent_tool_use_id"), GetTimestamp(root), StopsTurn: prevented));
            }
        }
    }

    private static bool IsHookBlockedInformationalMessage(string content, string? level)
    {
        if (content.Contains("blocked by hook", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("hook blocked", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        var isWarnOrError = string.Equals(level, "warning", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(level, "error", StringComparison.OrdinalIgnoreCase);
        if (!isWarnOrError || !content.Contains("hook", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return content.Contains("blocked", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("denied", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("prevented", StringComparison.OrdinalIgnoreCase) ||
            content.Contains("rejected", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FirstNonWhitespace(params string?[] candidates)
    {
        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                return candidate;
            }
        }

        return null;
    }

    private static void ParseResultUsage(JsonElement root, List<ClaudeEvent> events)
    {
        var cost = GetDouble(root, "total_cost_usd");
        Dictionary<string, int>? modelWindows = null;
        string? primaryModel = null;
        int? primaryContextWindow = null;
        long bestActivity = -1;

        if (root.TryGetProperty("modelUsage", out var mu) && mu.ValueKind == JsonValueKind.Object)
        {
            foreach (var prop in mu.EnumerateObject())
            {
                if (string.Equals(prop.Name.Trim(), "<synthetic>", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (prop.Value.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                if (prop.Value.TryGetProperty("contextWindow", out var cw) &&
                    cw.ValueKind == JsonValueKind.Number &&
                    cw.TryGetInt32(out var cwVal) &&
                    cwVal > 0)
                {
                    modelWindows ??= new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                    modelWindows[prop.Name] = cwVal;

                    var activity = (long)GetInt(prop.Value, "inputTokens", 0)
                        + GetInt(prop.Value, "cacheReadInputTokens", 0)
                        + GetInt(prop.Value, "cacheCreationInputTokens", 0)
                        + GetInt(prop.Value, "outputTokens", 0);

                    if (primaryContextWindow is null || activity > bestActivity)
                    {
                        bestActivity = activity;
                        primaryModel = prop.Name;
                        primaryContextWindow = cwVal;
                    }
                }
            }
        }

        if (cost.HasValue || primaryContextWindow.HasValue || (modelWindows is not null && modelWindows.Count > 0))
        {
            var eventModel = modelWindows is { Count: 1 } ? primaryModel : null;
            events.Add(new UsageUpdateEvent(
                null,
                null,
                null,
                null,
                primaryContextWindow,
                eventModel,
                cost,
                null,
                false,
                modelWindows));
        }
    }

    private static void ParsePermissionDenials(JsonElement root, List<ClaudeEvent> events)
    {
        if (!root.TryGetProperty("permission_denials", out var denialsEl) ||
            denialsEl.ValueKind != JsonValueKind.Array ||
            denialsEl.GetArrayLength() == 0)
        {
            return;
        }

        var denials = new List<PermissionDenialInfo>();
        foreach (var item in denialsEl.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var toolName = GetString(item, "tool_name") ?? GetString(item, "toolName");
            if (string.IsNullOrWhiteSpace(toolName))
            {
                continue;
            }

            var toolUseId = GetString(item, "tool_use_id") ?? GetString(item, "toolUseId");
            var reason = GetString(item, "reason") ?? GetString(item, "message");
            string? target = null;
            if (item.TryGetProperty("tool_input", out var inputEl) && inputEl.ValueKind == JsonValueKind.Object)
            {
                target = ExtractRawToolTarget(toolName, inputEl);
            }
            else if (item.TryGetProperty("input", out var altInputEl) && altInputEl.ValueKind == JsonValueKind.Object)
            {
                target = ExtractRawToolTarget(toolName, altInputEl);
            }

            denials.Add(new PermissionDenialInfo(toolName, toolUseId, target, reason));
        }

        if (denials.Count > 0)
        {
            events.Add(new PermissionDenialsEvent(denials, GetTimestamp(root)));
        }
    }

    public static string ExtractRawToolTarget(string toolName, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        var direct = GetString(input, "command")
            ?? GetString(input, "file_path")
            ?? GetString(input, "notebook_path")
            ?? GetString(input, "path")
            ?? GetString(input, "url")
            ?? GetString(input, "pattern");

        if (!string.IsNullOrWhiteSpace(direct))
        {
            return FirstLine(direct);
        }

        return ExtractToolTarget(toolName, ClassifyTool(toolName), input);
    }

    public static int InferContextWindowFromModel(string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
        {
            return 200_000;
        }

        var m = model.ToLowerInvariant();
        if (m.Contains("opus-5", StringComparison.Ordinal) ||
            m.Contains("sonnet-5", StringComparison.Ordinal) ||
            m.Contains("fable-5", StringComparison.Ordinal) ||
            m.Contains("opus-6", StringComparison.Ordinal) ||
            m.Contains("sonnet-6", StringComparison.Ordinal) ||
            m.Contains("fable-6", StringComparison.Ordinal) ||
            m.Contains("[1m]", StringComparison.Ordinal))
        {
            return 1_000_000;
        }

        return 200_000;
    }

    private static void ParseStreamEvent(JsonElement root, List<ClaudeEvent> events)
    {
        if (!root.TryGetProperty("event", out var evEl) || evEl.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        var evType = GetString(evEl, "type");
        var parentToolUseId = GetString(root, "parent_tool_use_id");
        var timestamp = GetTimestamp(root);
        var blockIndex = GetInt(evEl, "index", 0);

        if (string.Equals(evType, "content_block_delta", StringComparison.Ordinal))
        {
            if (evEl.TryGetProperty("delta", out var deltaEl) &&
                deltaEl.ValueKind == JsonValueKind.Object &&
                string.Equals(GetString(deltaEl, "type"), "text_delta", StringComparison.Ordinal))
            {
                var text = GetString(deltaEl, "text");
                if (!string.IsNullOrEmpty(text))
                {
                    events.Add(new AssistantTextDeltaEvent(text, blockIndex, parentToolUseId, timestamp));
                }
            }
        }
        else if (string.Equals(evType, "content_block_start", StringComparison.Ordinal))
        {
            if (evEl.TryGetProperty("content_block", out var cbEl) &&
                cbEl.ValueKind == JsonValueKind.Object &&
                string.Equals(GetString(cbEl, "type"), "text", StringComparison.Ordinal))
            {
                var text = GetString(cbEl, "text");
                if (!string.IsNullOrEmpty(text))
                {
                    events.Add(new AssistantTextDeltaEvent(text, blockIndex, parentToolUseId, timestamp));
                }
            }
        }
    }

    private static void ParseAssistantMessage(JsonElement root, List<ClaudeEvent> events)
    {
        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!msg.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var uuid = GetString(root, "uuid") ?? GetString(msg, "id") ?? Guid.NewGuid().ToString("N");
        var parentToolUseId = GetString(root, "parent_tool_use_id");
        var isApiError = GetBool(root, "isApiErrorMessage") || GetBool(root, "is_api_error_message");
        var isSidechain = GetBool(root, "isSidechain") || GetBool(root, "is_sidechain");
        var timestamp = GetTimestamp(root);
        var model = GetString(msg, "model");
        var isSynthetic = string.Equals(model?.Trim(), "<synthetic>", StringComparison.OrdinalIgnoreCase);
        if (isSynthetic)
        {
            model = null;
        }

        if (!isApiError)
        {
            if (msg.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object)
            {
                var inputTokens = GetInt(usage, "input_tokens", 0);
                var cacheCreate = GetInt(usage, "cache_creation_input_tokens", 0);
                var cacheRead = GetInt(usage, "cache_read_input_tokens", 0);
                var outputTokens = GetInt(usage, "output_tokens", 0);
                var ephemeral5m = 0;
                var ephemeral1h = 0;
                if (usage.TryGetProperty("cache_creation", out var cacheCreationObj) &&
                    cacheCreationObj.ValueKind == JsonValueKind.Object)
                {
                    ephemeral5m = GetInt(cacheCreationObj, "ephemeral_5m_input_tokens", 0);
                    ephemeral1h = GetInt(cacheCreationObj, "ephemeral_1h_input_tokens", 0);
                }

                var hasInputUsage = inputTokens > 0 || cacheCreate > 0 || cacheRead > 0;
                if (hasInputUsage)
                {
                    events.Add(new UsageUpdateEvent(
                        inputTokens,
                        cacheCreate,
                        cacheRead,
                        outputTokens,
                        null,
                        model,
                        null,
                        parentToolUseId,
                        isSidechain,
                        null,
                        timestamp,
                        ephemeral5m > 0 ? ephemeral5m : null,
                        ephemeral1h > 0 ? ephemeral1h : null));
                }
                else if (!string.IsNullOrWhiteSpace(model))
                {
                    events.Add(new UsageUpdateEvent(
                        null,
                        null,
                        null,
                        null,
                        null,
                        model,
                        null,
                        parentToolUseId,
                        isSidechain));
                }
            }
            else if (!string.IsNullOrWhiteSpace(model))
            {
                events.Add(new UsageUpdateEvent(
                    null,
                    null,
                    null,
                    null,
                    null,
                    model,
                    null,
                    parentToolUseId,
                    isSidechain));
            }
        }

        if (root.TryGetProperty("local_command_outcome", out var outcomeEl) &&
            outcomeEl.ValueKind == JsonValueKind.Object &&
            string.Equals(GetString(outcomeEl, "kind"), "unavailable_headless", StringComparison.Ordinal))
        {
            var unavailableParts = new List<string>();
            foreach (var block in content.EnumerateArray())
            {
                if (block.ValueKind == JsonValueKind.Object &&
                    string.Equals(GetString(block, "type"), "text", StringComparison.Ordinal))
                {
                    var text = GetString(block, "text");
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        unavailableParts.Add(text.Trim());
                    }
                }
            }

            if (unavailableParts.Count == 0)
            {
                var sourceXml = GetString(root, "local_command_source");
                if (!string.IsNullOrWhiteSpace(sourceXml))
                {
                    var stripped = ExtractXmlTagValue(sourceXml, "local-command-stdout")
                        ?? ExtractXmlTagValue(sourceXml, "local-command-stderr");
                    if (!string.IsNullOrWhiteSpace(stripped))
                    {
                        unavailableParts.Add(stripped.Trim());
                    }
                }
            }

            var message = unavailableParts.Count > 0
                ? string.Join(Environment.NewLine, unavailableParts)
                : "This command isn't available in headless mode.";
            events.Add(new SlashCommandOutputEvent(
                $"{uuid}:unavailable",
                $"{message}{Environment.NewLine}Use Ctrl+T (Open in Terminal) to run interactive CLI commands in Claude Code.",
                true,
                parentToolUseId,
                timestamp));
            return;
        }

        var index = 0;

        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object)
            {
                index++;
                continue;
            }

            var blockType = GetString(block, "type");
            if (blockType == "text")
            {
                var text = GetString(block, "text");
                if (!string.IsNullOrWhiteSpace(text))
                {
                    if (isSynthetic && TryParseEffortLevelFromOutput(text, out var parsedEffort))
                    {
                        events.Add(new EffortLevelChangedEvent(parsedEffort));
                    }

                    events.Add(new AssistantTextEvent($"{uuid}:text:{index}", text, parentToolUseId, timestamp, index));
                }
            }
            else if (blockType == "tool_use")
            {
                var toolUseId = GetString(block, "id") ?? $"{uuid}:tool:{index}";
                var toolName = GetString(block, "name") ?? "Tool";
                var input = block.TryGetProperty("input", out var inp) ? inp : default;
                var entry = CreateToolCallEntry(toolUseId, parentToolUseId, toolName, input);
                events.Add(new ToolUseEvent($"{uuid}:tool:{toolUseId}", entry, timestamp));
                TryEmitTodoEvent(toolUseId, parentToolUseId, toolName, input, events);
            }
            else if (blockType == "redacted_thinking")
            {
            }
            else if (blockType == "thinking")
            {
                var thinking = GetString(block, "thinking");
                if (!string.IsNullOrWhiteSpace(thinking))
                {
                    events.Add(new AssistantAttachmentEvent(
                        $"{uuid}:thinking:{index}",
                        "thinking",
                        "thought",
                        null,
                        null,
                        null,
                        thinking,
                        parentToolUseId,
                        timestamp));
                }
            }
            else if (blockType == "image")
            {
                if (TryParseImageAttachment(block, $"{uuid}:image:{index}", parentToolUseId, timestamp, out var imageEvent))
                {
                    events.Add(imageEvent);
                }
            }
            else if (blockType == "document")
            {
                events.Add(ParseDocumentAttachment(block, $"{uuid}:document:{index}", parentToolUseId, timestamp));
            }
            else if (blockType == "web_search_tool_result")
            {
                events.Add(ParseWebSearchAttachment(block, $"{uuid}:search:{index}", parentToolUseId, timestamp));
            }
            else if (!string.IsNullOrWhiteSpace(blockType))
            {
                events.Add(new AssistantAttachmentEvent(
                    $"{uuid}:{blockType}:{index}",
                    blockType,
                    blockType,
                    null,
                    null,
                    null,
                    FormatBlockJson(block),
                    parentToolUseId,
                    timestamp));
            }

            index++;
        }
    }

    private static void ParseUserMessage(JsonElement root, List<ClaudeEvent> events)
    {
        var isMeta = GetBool(root, "isMeta");
        var isSynthetic = GetBool(root, "isSynthetic");
        var isCompactSummary = GetBool(root, "isCompactSummary") || GetBool(root, "is_compact_summary");
        var isVisibleInTranscriptOnly = GetBool(root, "isVisibleInTranscriptOnly") || GetBool(root, "is_visible_in_transcript_only");
        var sourceToolUseId = GetString(root, "sourceToolUseID");

        if (!root.TryGetProperty("message", out var msg) || msg.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (!msg.TryGetProperty("content", out var content))
        {
            return;
        }

        var uuid = GetString(root, "uuid") ?? GetString(msg, "id") ?? Guid.NewGuid().ToString("N");
        var parentToolUseId = GetString(root, "parent_tool_use_id");
        var timestamp = GetTimestamp(root);

        if (content.ValueKind == JsonValueKind.String)
        {
            var text = content.GetString();
            EmitUserTextBlock($"{uuid}:user", text, isMeta, isSynthetic, isCompactSummary, isVisibleInTranscriptOnly, sourceToolUseId, parentToolUseId, timestamp, events);
            return;
        }

        if (content.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        var index = 0;
        foreach (var block in content.EnumerateArray())
        {
            if (block.ValueKind != JsonValueKind.Object)
            {
                index++;
                continue;
            }

            var blockType = GetString(block, "type");
            if (blockType == "tool_result")
            {
                var toolUseId = GetString(block, "tool_use_id");
                if (!string.IsNullOrEmpty(toolUseId))
                {
                    var isError = GetBool(block, "is_error");
                    var fullText = ExtractToolResultText(block);
                    var preview = string.IsNullOrEmpty(fullText) ? null : Truncate(FirstLine(fullText), 120);
                    var (bgTaskId, bgOutputFile) = ExtractBackgroundToolResultMetadata(fullText);
                    events.Add(new ToolResultEvent(toolUseId, isError, preview, parentToolUseId, bgTaskId, bgOutputFile, fullText));
                }
            }
            else if (blockType == "text")
            {
                var text = GetString(block, "text");
                EmitUserTextBlock($"{uuid}:user:{index}", text, isMeta, isSynthetic, isCompactSummary, isVisibleInTranscriptOnly, sourceToolUseId, parentToolUseId, timestamp, events);
            }

            index++;
        }
    }

    private static void EmitUserTextBlock(
        string eventUuid,
        string? text,
        bool isMeta,
        bool isSynthetic,
        bool isCompactSummary,
        bool isVisibleInTranscriptOnly,
        string? sourceToolUseId,
        string? parentToolUseId,
        DateTimeOffset timestamp,
        List<ClaudeEvent> events)
    {
        if (TryParseTaskNotificationXml(text, out var taskEv))
        {
            events.Add(taskEv!);
            return;
        }

        if (TryParseBashXml(eventUuid, text, parentToolUseId, timestamp, out var bashEv))
        {
            events.Add(bashEv!);
            return;
        }

        if (IsCompactSummaryText(text, isCompactSummary, isVisibleInTranscriptOnly))
        {
            events.Add(new CompactSummaryEvent(eventUuid, text!.Trim(), parentToolUseId, timestamp));
            return;
        }

        if (TryParseLocalCommandOutputXml(eventUuid, text, parentToolUseId, timestamp, out var localCmdOutEv))
        {
            if (localCmdOutEv is not null)
            {
                events.Add(localCmdOutEv);
            }

            return;
        }

        if (IsIgnoredUserText(text))
        {
            return;
        }

        if (TryParseSkillPrompt(text!, isMeta, isSynthetic, sourceToolUseId, out var skillName))
        {
            events.Add(new SkillPromptEvent(eventUuid, skillName, text!, parentToolUseId, timestamp));
            return;
        }

        if (isMeta || isVisibleInTranscriptOnly)
        {
            return;
        }

        events.Add(new UserTextEvent(eventUuid, text!, parentToolUseId, timestamp));
    }

    private static ToolCallEntry CreateToolCallEntry(string toolUseId, string? parentToolUseId, string toolName, JsonElement input)
    {
        var category = ClassifyTool(toolName);
        var target = ExtractToolTarget(toolName, category, input);
        var rawFilePath = input.ValueKind == JsonValueKind.Object
            ? (GetString(input, "file_path") ?? GetString(input, "notebook_path"))
            : null;
        string? writtenContent = null;
        string? subagentPrompt = null;
        string? subagentType = null;
        var subagentRunInBackground = false;
        var added = 0;
        var removed = 0;

        if (category == ToolCategory.Subagent && input.ValueKind == JsonValueKind.Object)
        {
            subagentPrompt = GetString(input, "prompt");
            subagentType = GetString(input, "subagent_type");
            subagentRunInBackground = GetBool(input, "run_in_background") || GetBool(input, "is_backgrounded");
        }

        if (category == ToolCategory.Edit && input.ValueKind == JsonValueKind.Object)
        {
            if (toolName.Equals("Write", StringComparison.OrdinalIgnoreCase))
            {
                var content = GetString(input, "content") ?? string.Empty;
                added = CountLines(content);
                if (!string.IsNullOrEmpty(content))
                {
                    const int maxCapturedChars = 256 * 1024;
                    writtenContent = content.Length > maxCapturedChars
                        ? content[..maxCapturedChars]
                        : content;
                }
            }
            else if (toolName.Equals("MultiEdit", StringComparison.OrdinalIgnoreCase) &&
                     input.TryGetProperty("edits", out var editsEl) &&
                     editsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var edit in editsEl.EnumerateArray())
                {
                    if (edit.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var oldText = GetString(edit, "old_string") ?? GetString(edit, "old_str");
                    var newText = GetString(edit, "new_string") ?? GetString(edit, "new_str");
                    var (ea, er) = CountLineDiff(oldText, newText);
                    added += ea;
                    removed += er;
                }
            }
            else
            {
                var oldText = GetString(input, "old_string") ?? GetString(input, "old_str");
                var newText = GetString(input, "new_string") ?? GetString(input, "new_str");
                (added, removed) = CountLineDiff(oldText, newText);
            }
        }

        return new ToolCallEntry
        {
            ToolUseId = toolUseId,
            ParentToolUseId = parentToolUseId,
            ToolName = toolName,
            Category = category,
            Target = target,
            FilePath = rawFilePath,
            WrittenContent = writtenContent,
            SubagentPrompt = subagentPrompt,
            SubagentType = subagentType,
            SubagentRunInBackground = subagentRunInBackground,
            AddedLines = added,
            RemovedLines = removed
        };
    }

    public static ToolCategory ClassifyTool(string toolName)
    {
        return toolName switch
        {
            "Read" or "NotebookRead" or "ListMcpResources" or "ReadMcpResource" => ToolCategory.Read,
            "Glob" or "Grep" or "WebSearch" or "WebFetch" or "ToolSearch" => ToolCategory.Search,
            "Bash" or "PowerShell" or "Monitor" => ToolCategory.Command,
            "Edit" or "MultiEdit" or "Write" or "NotebookEdit" => ToolCategory.Edit,
            "Agent" or "Task" => ToolCategory.Subagent,
            _ => ToolCategory.Other
        };
    }

    private static void TryEmitTodoEvent(
        string toolUseId,
        string? parentToolUseId,
        string toolName,
        JsonElement input,
        List<ClaudeEvent> events)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        if (toolName.Equals("TodoWrite", StringComparison.OrdinalIgnoreCase) &&
            input.TryGetProperty("todos", out var todosEl) &&
            todosEl.ValueKind == JsonValueKind.Array)
        {
            var todos = new List<TodoItemSnapshot>();
            var seq = 1;
            foreach (var itemEl in todosEl.EnumerateArray())
            {
                if (itemEl.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var content = GetString(itemEl, "content") ?? GetString(itemEl, "subject") ?? GetString(itemEl, "title");
                if (string.IsNullOrWhiteSpace(content))
                {
                    continue;
                }

                var id = GetString(itemEl, "id");
                if (string.IsNullOrWhiteSpace(id))
                {
                    id = seq.ToString();
                }

                seq++;
                var activeForm = GetString(itemEl, "activeForm") ?? GetString(itemEl, "active_form");
                var status = GetString(itemEl, "status") ?? "pending";
                todos.Add(new TodoItemSnapshot(id, content, activeForm, status));
            }

            events.Add(new TodoListReplacedEvent(todos, parentToolUseId));
            return;
        }

        if (toolName.Equals("TaskCreate", StringComparison.OrdinalIgnoreCase))
        {
            var subject = GetString(input, "subject") ?? GetString(input, "content") ?? GetString(input, "title");
            if (!string.IsNullOrWhiteSpace(subject))
            {
                var activeForm = GetString(input, "activeForm") ?? GetString(input, "active_form");
                events.Add(new TaskItemCreatedEvent(toolUseId, subject, activeForm, parentToolUseId));
            }

            return;
        }

        if (toolName.Equals("TaskUpdate", StringComparison.OrdinalIgnoreCase))
        {
            string? taskId = null;
            if (input.TryGetProperty("taskId", out var tidEl) ||
                input.TryGetProperty("task_id", out tidEl) ||
                input.TryGetProperty("id", out tidEl))
            {
                taskId = tidEl.ValueKind switch
                {
                    JsonValueKind.String => tidEl.GetString(),
                    JsonValueKind.Number => tidEl.ToString(),
                    _ => null
                };
            }

            if (!string.IsNullOrWhiteSpace(taskId))
            {
                var status = GetString(input, "status");
                var subject = GetString(input, "subject") ?? GetString(input, "content") ?? GetString(input, "title");
                var activeForm = GetString(input, "activeForm") ?? GetString(input, "active_form");
                events.Add(new TaskItemUpdatedEvent(taskId, status, subject, activeForm, parentToolUseId));
            }
        }
    }

    private static string ExtractToolTarget(string toolName, ToolCategory category, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return string.Empty;
        }

        if (toolName.Equals("TodoWrite", StringComparison.OrdinalIgnoreCase) &&
            input.TryGetProperty("todos", out var todoArr) &&
            todoArr.ValueKind == JsonValueKind.Array)
        {
            var count = todoArr.GetArrayLength();
            return count == 1 ? "1 task" : $"{count} tasks";
        }

        if (toolName.Equals("TaskCreate", StringComparison.OrdinalIgnoreCase))
        {
            var subject = GetString(input, "subject") ?? GetString(input, "content") ?? GetString(input, "title");
            if (!string.IsNullOrWhiteSpace(subject))
            {
                return Truncate(FirstLine(subject), 60);
            }
        }

        if (toolName.Equals("TaskUpdate", StringComparison.OrdinalIgnoreCase))
        {
            string? taskId = null;
            if (input.TryGetProperty("taskId", out var tidEl) ||
                input.TryGetProperty("task_id", out tidEl) ||
                input.TryGetProperty("id", out tidEl))
            {
                taskId = tidEl.ValueKind switch
                {
                    JsonValueKind.String => tidEl.GetString(),
                    JsonValueKind.Number => tidEl.ToString(),
                    _ => null
                };
            }

            var status = GetString(input, "status");
            if (!string.IsNullOrWhiteSpace(taskId))
            {
                return string.IsNullOrWhiteSpace(status) ? $"#{taskId}" : $"#{taskId} {status}";
            }
        }

        if (toolName.Equals("Skill", StringComparison.OrdinalIgnoreCase))
        {
            var skill = GetString(input, "skill");
            var args = GetString(input, "args");
            if (!string.IsNullOrWhiteSpace(skill))
            {
                return string.IsNullOrWhiteSpace(args)
                    ? Truncate(skill, 60)
                    : Truncate($"{skill} {FirstLine(args)}", 60);
            }
        }

        if (toolName.Equals("AskUserQuestion", StringComparison.OrdinalIgnoreCase) &&
            input.TryGetProperty("questions", out var qArr) &&
            qArr.ValueKind == JsonValueKind.Array &&
            qArr.GetArrayLength() > 0)
        {
            var count = qArr.GetArrayLength();
            var first = qArr[0];
            var header = first.ValueKind == JsonValueKind.Object
                ? (GetString(first, "header") ?? GetString(first, "question"))
                : null;
            if (!string.IsNullOrWhiteSpace(header))
            {
                return count > 1
                    ? Truncate($"{header} (+{count - 1})", 60)
                    : Truncate(header, 60);
            }

            return count == 1 ? "1 question" : $"{count} questions";
        }

        return category switch
        {
            ToolCategory.Read or ToolCategory.Edit =>
                ShortenPath(GetString(input, "file_path") ?? GetString(input, "notebook_path") ?? string.Empty),
            ToolCategory.Command =>
                Truncate(FirstLine(GetString(input, "command") ?? GetString(input, "description") ?? string.Empty), 80),
            ToolCategory.Search =>
                Truncate(GetString(input, "pattern") ?? GetString(input, "query") ?? GetString(input, "url") ?? string.Empty, 60),
            ToolCategory.Subagent =>
                Truncate(GetString(input, "description") ?? GetString(input, "subagent_type") ?? string.Empty, 60),
            _ =>
                Truncate(GetString(input, "description") ?? GetString(input, "file_path") ?? string.Empty, 60)
        };
    }

    public static string BuildPermissionPromptText(string toolName, JsonElement input, string? description)
    {
        if (input.ValueKind == JsonValueKind.Object)
        {
            if (toolName is "Bash" or "PowerShell" or "Monitor")
            {
                var cmd = GetString(input, "command");
                if (!string.IsNullOrWhiteSpace(cmd))
                {
                    return $"wants to run: {Truncate(FirstLine(cmd), 100)}";
                }
            }

            if (toolName is "Edit" or "MultiEdit" or "Write" or "NotebookEdit")
            {
                var path = GetString(input, "file_path") ?? GetString(input, "notebook_path");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return $"wants to edit: {ShortenPath(path)}";
                }
            }

            if (toolName is "Read")
            {
                var path = GetString(input, "file_path");
                if (!string.IsNullOrWhiteSpace(path))
                {
                    return $"wants to read: {ShortenPath(path)}";
                }
            }

            if (toolName is "WebFetch")
            {
                var url = GetString(input, "url");
                if (!string.IsNullOrWhiteSpace(url))
                {
                    return $"wants to fetch: {Truncate(url, 90)}";
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(description))
        {
            return $"wants to use {toolName}: {Truncate(FirstLine(description), 80)}";
        }

        return $"wants to use: {toolName}";
    }

    private static bool TryParseAskUserQuestionPrompt(
        string requestId,
        string? toolUseId,
        string? parentToolUseId,
        JsonElement rawInput,
        out AskUserQuestionPromptItem? prompt)
    {
        prompt = null;
        if (rawInput.ValueKind != JsonValueKind.Object ||
            !rawInput.TryGetProperty("questions", out var questionsEl) ||
            questionsEl.ValueKind != JsonValueKind.Array ||
            questionsEl.GetArrayLength() == 0)
        {
            return false;
        }

        var item = new AskUserQuestionPromptItem
        {
            RequestId = requestId,
            ToolUseId = toolUseId,
            ParentToolUseId = parentToolUseId,
            RawInput = rawInput,
            Timestamp = DateTimeOffset.UtcNow
        };

        var qIdx = 0;
        foreach (var qEl in questionsEl.EnumerateArray())
        {
            if (qEl.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            var questionText = GetString(qEl, "question");
            if (string.IsNullOrWhiteSpace(questionText))
            {
                continue;
            }

            var header = GetString(qEl, "header");
            if (string.IsNullOrWhiteSpace(header))
            {
                header = $"Q{qIdx + 1}";
            }

            var multiSelect = GetBool(qEl, "multiSelect");
            var step = new QuestionStepItem
            {
                Index = qIdx,
                Question = questionText,
                Header = header,
                MultiSelect = multiSelect
            };

            if (qEl.TryGetProperty("options", out var optsEl) && optsEl.ValueKind == JsonValueKind.Array)
            {
                var optNum = 1;
                foreach (var optEl in optsEl.EnumerateArray())
                {
                    if (optEl.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var label = GetString(optEl, "label");
                    if (string.IsNullOrWhiteSpace(label))
                    {
                        continue;
                    }

                    step.Options.Add(new QuestionOptionItem
                    {
                        Number = optNum++,
                        Label = label,
                        Description = GetString(optEl, "description") ?? string.Empty,
                        MarkdownPreview = GetString(optEl, "markdown"),
                        MultiSelect = multiSelect
                    });
                }
            }

            item.Questions.Add(step);
            qIdx++;
        }

        if (item.Questions.Count == 0)
        {
            return false;
        }

        item.InitializeSteps();
        prompt = item;
        return true;
    }

    public static (int Added, int Removed) CountLineDiff(string? oldText, string? newText)
    {
        var oldLines = SplitNormalizedLines(oldText);
        var newLines = SplitNormalizedLines(newText);

        var prefix = 0;
        while (prefix < oldLines.Length && prefix < newLines.Length && oldLines[prefix] == newLines[prefix])
        {
            prefix++;
        }

        var oldEnd = oldLines.Length - 1;
        var newEnd = newLines.Length - 1;
        while (oldEnd >= prefix && newEnd >= prefix && oldLines[oldEnd] == newLines[newEnd])
        {
            oldEnd--;
            newEnd--;
        }

        var oldSpan = oldEnd - prefix + 1;
        var newSpan = newEnd - prefix + 1;

        if (oldSpan <= 0 && newSpan <= 0)
        {
            return (0, 0);
        }

        if (oldSpan <= 0)
        {
            return (newSpan, 0);
        }

        if (newSpan <= 0)
        {
            return (0, oldSpan);
        }

        if (oldSpan > 300 || newSpan > 300)
        {
            return (newSpan, oldSpan);
        }

        var dp = new int[oldSpan + 1, newSpan + 1];
        for (var i = oldSpan - 1; i >= 0; i--)
        {
            for (var j = newSpan - 1; j >= 0; j--)
            {
                dp[i, j] = oldLines[prefix + i] == newLines[prefix + j]
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var lcs = dp[0, 0];
        return (newSpan - lcs, oldSpan - lcs);
    }

    private static string[] SplitNormalizedLines(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return [];
        }

        return text.Replace("\r\n", "\n").Split('\n');
    }

    private static int CountLines(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return 0;
        }

        return text.Replace("\r\n", "\n").Split('\n').Length;
    }

    private static bool IsCompactSummaryText(string? text, bool isCompactSummary, bool isVisibleInTranscriptOnly)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        if (isCompactSummary)
        {
            return true;
        }

        var trimmed = text.TrimStart();
        if (trimmed.StartsWith("This session is being continued from a previous conversation", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return isVisibleInTranscriptOnly &&
            trimmed.Contains("The summary below covers the earlier portion of the conversation", StringComparison.OrdinalIgnoreCase);
    }

    private static bool TryParseLocalCommandOutputXml(
        string eventUuid,
        string? text,
        string? parentToolUseId,
        DateTimeOffset timestamp,
        out SlashCommandOutputEvent? outputEvent)
    {
        outputEvent = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!trimmed.Contains("<local-command-stdout>", StringComparison.Ordinal) &&
            !trimmed.Contains("<local-command-stderr>", StringComparison.Ordinal))
        {
            return false;
        }

        var stdout = ExtractXmlTagValue(trimmed, "local-command-stdout");
        var stderr = ExtractXmlTagValue(trimmed, "local-command-stderr");
        var strippedStdout = string.IsNullOrWhiteSpace(stdout) ? string.Empty : LocalShellRunner.StripAnsi(stdout).Trim();
        var strippedStderr = string.IsNullOrWhiteSpace(stderr) ? string.Empty : LocalShellRunner.StripAnsi(stderr).Trim();
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(strippedStdout))
        {
            parts.Add(strippedStdout);
        }

        if (!string.IsNullOrWhiteSpace(strippedStderr))
        {
            parts.Add(strippedStderr);
        }

        var combined = string.Join(Environment.NewLine, parts);
        if (!string.IsNullOrWhiteSpace(combined))
        {
            outputEvent = new SlashCommandOutputEvent(eventUuid, combined, !string.IsNullOrWhiteSpace(strippedStderr), parentToolUseId, timestamp);
        }

        return true;
    }

    public static bool TryParseEffortLevelFromOutput(string? text, out string effortLevel)
    {
        effortLevel = string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var rawLine in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = rawLine.Trim();
            string? candidate = null;
            const string prefixA = "Set effort level to ";
            const string prefixB = "Effort level set to ";
            if (line.StartsWith(prefixA, StringComparison.OrdinalIgnoreCase))
            {
                candidate = line[prefixA.Length..];
            }
            else if (line.StartsWith(prefixB, StringComparison.OrdinalIgnoreCase))
            {
                candidate = line[prefixB.Length..];
            }

            if (string.IsNullOrWhiteSpace(candidate))
            {
                continue;
            }

            var end = 0;
            while (end < candidate.Length && char.IsLetter(candidate[end]))
            {
                end++;
            }

            if (end == 0)
            {
                continue;
            }

            if (end < candidate.Length && candidate[end] is not (' ' or '(' or ':' or '.'))
            {
                continue;
            }

            var token = candidate[..end].ToLowerInvariant();
            if (token is "low" or "medium" or "high" or "xhigh" or "max" or "auto")
            {
                effortLevel = token;
                return true;
            }
        }

        return false;
    }

    private static bool IsIgnoredUserText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        var trimmed = text.Trim();
        return trimmed.StartsWith("<system-reminder>", StringComparison.Ordinal)
            || trimmed.StartsWith("<local-command-", StringComparison.Ordinal)
            || trimmed.StartsWith("<command-name>", StringComparison.Ordinal)
            || trimmed.StartsWith("<task-notification>", StringComparison.Ordinal);
    }

    private static bool TryParseBashXml(
        string eventUuid,
        string? text,
        string? parentToolUseId,
        DateTimeOffset timestamp,
        out ClaudeEvent? bashEvent)
    {
        bashEvent = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (trimmed.StartsWith("<bash-input>", StringComparison.Ordinal))
        {
            var cmd = ExtractXmlTagValue(trimmed, "bash-input")?.Trim();
            if (!string.IsNullOrWhiteSpace(cmd))
            {
                bashEvent = new LocalShellCommandEvent(eventUuid, cmd, parentToolUseId, timestamp);
                return true;
            }

            return false;
        }

        if (trimmed.StartsWith("<bash-stdout>", StringComparison.Ordinal) ||
            trimmed.StartsWith("<bash-stderr>", StringComparison.Ordinal))
        {
            var stdout = ExtractXmlTagValue(trimmed, "bash-stdout");
            var stderr = ExtractXmlTagValue(trimmed, "bash-stderr");
            var strippedStdout = string.IsNullOrWhiteSpace(stdout) ? string.Empty : LocalShellRunner.StripAnsi(stdout).TrimEnd();
            var strippedStderr = string.IsNullOrWhiteSpace(stderr) ? string.Empty : LocalShellRunner.StripAnsi(stderr).TrimEnd();
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(strippedStdout))
            {
                parts.Add(strippedStdout);
            }

            if (!string.IsNullOrWhiteSpace(strippedStderr))
            {
                parts.Add(strippedStderr);
            }

            var combined = string.Join(Environment.NewLine, parts);
            var isErr = !string.IsNullOrWhiteSpace(strippedStderr);
            bashEvent = new LocalShellOutputEvent(eventUuid, combined, isErr, parentToolUseId, timestamp);
            return true;
        }

        return false;
    }

    private const string SkillBaseDirPrefix = "Base directory for this skill:";

    private static bool TryParseSkillPrompt(
        string text,
        bool isMeta,
        bool isSynthetic,
        string? sourceToolUseId,
        out string skillName)
    {
        var trimmed = text.TrimStart();
        if (trimmed.StartsWith(SkillBaseDirPrefix, StringComparison.OrdinalIgnoreCase))
        {
            skillName = ExtractSkillNameFromBaseDir(trimmed);
            return true;
        }

        if (isSynthetic || (isMeta && !string.IsNullOrWhiteSpace(sourceToolUseId)))
        {
            skillName = InferSkillNameFromContent(trimmed);
            return true;
        }

        skillName = string.Empty;
        return false;
    }

    private static string ExtractSkillNameFromBaseDir(string text)
    {
        var rest = text[SkillBaseDirPrefix.Length..];
        var newlineIdx = rest.IndexOfAny(['\r', '\n']);
        var pathLine = (newlineIdx >= 0 ? rest[..newlineIdx] : rest).Trim().TrimEnd('/', '\\');
        var segments = pathLine.Split(['/', '\\'], StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 ? segments[^1] : "skill";
    }

    private static string InferSkillNameFromContent(string text)
    {
        foreach (var rawLine in text.Replace("\r\n", "\n").Split('\n'))
        {
            var line = rawLine.Trim();
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            if (line.StartsWith('#'))
            {
                var heading = line.TrimStart('#').Trim();
                if (!string.IsNullOrWhiteSpace(heading))
                {
                    return Truncate(heading, 48);
                }
            }

            break;
        }

        return "skill";
    }

    private static bool TryParseTaskNotificationXml(string? text, out SubagentUpdatedEvent? ev)
    {
        ev = null;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        var trimmed = text.Trim();
        if (!trimmed.StartsWith("<task-notification>", StringComparison.Ordinal))
        {
            return false;
        }

        var taskId = ExtractXmlTagValue(trimmed, "task-id");
        var toolUseId = ExtractXmlTagValue(trimmed, "tool-use-id");
        if (string.IsNullOrWhiteSpace(taskId) && string.IsNullOrWhiteSpace(toolUseId))
        {
            return false;
        }

        var status = ExtractXmlTagValue(trimmed, "status") ?? "completed";
        var outputFile = ExtractXmlTagValue(trimmed, "output-file");
        var summary = ExtractXmlTagValue(trimmed, "summary");
        ev = new SubagentUpdatedEvent(taskId ?? string.Empty, toolUseId, status, summary, outputFile);
        return true;
    }

    private static string? ExtractXmlTagValue(string xml, string tagName)
    {
        var open = $"<{tagName}>";
        var close = $"</{tagName}>";
        var start = xml.IndexOf(open, StringComparison.Ordinal);
        if (start < 0)
        {
            return null;
        }

        start += open.Length;
        var end = xml.IndexOf(close, start, StringComparison.Ordinal);
        if (end < 0)
        {
            return null;
        }

        var val = xml[start..end].Trim();
        return string.IsNullOrEmpty(val) ? null : val;
    }

    private static string? ExtractToolResultText(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return content.GetString();
        }

        if (content.ValueKind == JsonValueKind.Array)
        {
            var sb = new StringBuilder();
            foreach (var item in content.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.Object &&
                    GetString(item, "type") == "text")
                {
                    var text = GetString(item, "text");
                    if (!string.IsNullOrEmpty(text))
                    {
                        if (sb.Length > 0)
                        {
                            sb.Append('\n');
                        }

                        sb.Append(text);
                    }
                }
            }

            return sb.Length > 0 ? sb.ToString() : null;
        }

        return null;
    }

    private static (string? TaskId, string? OutputFile) ExtractBackgroundToolResultMetadata(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return (null, null);
        }

        string? taskId = null;
        const string idPrefix = "Command running in background with ID: ";
        var idIdx = raw.IndexOf(idPrefix, StringComparison.Ordinal);
        if (idIdx >= 0)
        {
            var rest = raw[(idIdx + idPrefix.Length)..];
            var endIdx = 0;
            while (endIdx < rest.Length && !char.IsWhiteSpace(rest[endIdx]) && rest[endIdx] != '.')
            {
                endIdx++;
            }

            if (endIdx > 0)
            {
                taskId = rest[..endIdx];
            }
        }
        else
        {
            const string monitorPrefix = "Monitor started (task ";
            var monIdx = raw.IndexOf(monitorPrefix, StringComparison.Ordinal);
            if (monIdx >= 0)
            {
                var rest = raw[(monIdx + monitorPrefix.Length)..];
                var endIdx = 0;
                while (endIdx < rest.Length && !char.IsWhiteSpace(rest[endIdx]) && rest[endIdx] != ',' && rest[endIdx] != ')')
                {
                    endIdx++;
                }

                if (endIdx > 0)
                {
                    taskId = rest[..endIdx];
                }
            }
        }

        string? outputFile = null;
        const string outPrefix = "Output is being written to: ";
        var outIdx = raw.IndexOf(outPrefix, StringComparison.Ordinal);
        if (outIdx >= 0)
        {
            var rest = raw[(outIdx + outPrefix.Length)..];
            var stopIdx = rest.IndexOf(". You will be notified", StringComparison.Ordinal);
            if (stopIdx < 0)
            {
                stopIdx = rest.IndexOfAny(['\r', '\n']);
            }

            var candidate = (stopIdx >= 0 ? rest[..stopIdx] : rest).Trim().TrimEnd('.');
            if (!string.IsNullOrWhiteSpace(candidate))
            {
                outputFile = candidate;
            }
        }

        return (taskId, outputFile);
    }

    private static string? ExtractToolResultPreview(JsonElement block)
    {
        if (!block.TryGetProperty("content", out var content))
        {
            return null;
        }

        if (content.ValueKind == JsonValueKind.String)
        {
            return Truncate(FirstLine(content.GetString() ?? string.Empty), 120);
        }

        return null;
    }

    private static bool TryParseImageAttachment(
        JsonElement block,
        string uuid,
        string? parentToolUseId,
        DateTimeOffset timestamp,
        out AssistantAttachmentEvent attachment)
    {
        attachment = null!;
        if (!block.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        var sourceType = GetString(source, "type");
        var mediaType = GetString(source, "media_type");
        var data = string.Equals(sourceType, "base64", StringComparison.OrdinalIgnoreCase)
            ? GetString(source, "data")
            : null;
        var url = string.Equals(sourceType, "url", StringComparison.OrdinalIgnoreCase)
            ? GetString(source, "url")
            : null;

        if (string.IsNullOrWhiteSpace(data) && string.IsNullOrWhiteSpace(url))
        {
            return false;
        }

        var title = GetString(block, "title");
        attachment = new AssistantAttachmentEvent(
            uuid,
            "image",
            string.IsNullOrWhiteSpace(title) ? "image" : title,
            mediaType,
            data,
            url,
            null,
            parentToolUseId,
            timestamp);
        return true;
    }

    private static AssistantAttachmentEvent ParseDocumentAttachment(
        JsonElement block,
        string uuid,
        string? parentToolUseId,
        DateTimeOffset timestamp)
    {
        var title = GetString(block, "title");
        var displayTitle = string.IsNullOrWhiteSpace(title) ? "document" : title;
        string? mediaType = null;
        string? url = null;
        string? textContent = null;

        if (block.TryGetProperty("source", out var source) && source.ValueKind == JsonValueKind.Object)
        {
            var sourceType = GetString(source, "type");
            mediaType = GetString(source, "media_type");
            if (string.Equals(sourceType, "text", StringComparison.OrdinalIgnoreCase))
            {
                textContent = GetString(source, "data") ?? GetString(source, "text");
            }
            else if (string.Equals(sourceType, "url", StringComparison.OrdinalIgnoreCase))
            {
                url = GetString(source, "url");
            }
            else if (string.Equals(sourceType, "base64", StringComparison.OrdinalIgnoreCase))
            {
                textContent = string.IsNullOrWhiteSpace(mediaType)
                    ? "[base64 document attached]"
                    : $"[{mediaType} document attached]";
            }
            else
            {
                textContent = FormatBlockJson(block);
            }
        }
        else
        {
            textContent = FormatBlockJson(block);
        }

        return new AssistantAttachmentEvent(
            uuid,
            "document",
            displayTitle,
            mediaType,
            null,
            url,
            textContent,
            parentToolUseId,
            timestamp);
    }

    private static AssistantAttachmentEvent ParseWebSearchAttachment(
        JsonElement block,
        string uuid,
        string? parentToolUseId,
        DateTimeOffset timestamp)
    {
        var lines = new List<string>();
        if (block.TryGetProperty("content", out var content) && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in content.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    continue;
                }

                var url = GetString(item, "url");
                var title = GetString(item, "title");
                if (!string.IsNullOrWhiteSpace(url))
                {
                    var label = string.IsNullOrWhiteSpace(title) ? url : title.Replace('[', '(').Replace(']', ')');
                    lines.Add($"- [{label}]({url})");
                }
                else if (!string.IsNullOrWhiteSpace(title))
                {
                    lines.Add($"- {title}");
                }
            }
        }

        var body = lines.Count > 0 ? string.Join('\n', lines) : FormatBlockJson(block);
        return new AssistantAttachmentEvent(
            uuid,
            "search_results",
            "web search results",
            null,
            null,
            null,
            body,
            parentToolUseId,
            timestamp);
    }

    private static string FormatBlockJson(JsonElement block)
    {
        const int maxChars = 16384;
        var json = JsonSerializer.Serialize(block, IndentedJsonOptions);
        return json.Length <= maxChars ? json : json[..maxChars] + "\n...";
    }

    private static string ShortenPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return string.Empty;
        }

        var normalized = path.Replace('\\', '/');
        var parts = normalized.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length <= 3)
        {
            return normalized;
        }

        return string.Join('/', parts[^3..]);
    }

    private static string FirstLine(string text)
    {
        var idx = text.IndexOfAny(['\r', '\n']);
        return idx >= 0 ? text[..idx] : text;
    }

    private static string Truncate(string text, int maxLen)
    {
        var clean = text.Trim();
        if (clean.Length <= maxLen)
        {
            return clean;
        }

        return clean[..(maxLen - 1)] + "…";
    }

    public static DateTimeOffset? TryExtractLineTimestamp(string line)
    {
        if (string.IsNullOrWhiteSpace(line) ||
            (!line.Contains("\"timestamp\"", StringComparison.Ordinal) &&
             !line.Contains("\"written_at\"", StringComparison.Ordinal)))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(line);
            if (doc.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var ts = GetString(doc.RootElement, "timestamp") ?? GetString(doc.RootElement, "written_at");
            return DateTimeOffset.TryParse(ts, out var parsed) ? parsed : null;
        }
        catch
        {
            return null;
        }
    }

    private static DateTimeOffset GetTimestamp(JsonElement root)
    {
        var ts = GetString(root, "timestamp") ?? GetString(root, "written_at");
        return DateTimeOffset.TryParse(ts, out var parsed) ? parsed : DateTimeOffset.UtcNow;
    }

    private static string? GetString(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;
    }

    private static bool GetBool(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.True;
    }

    private static int GetInt(JsonElement obj, string propertyName, int fallback)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetInt32(out var val)
            ? val
            : fallback;
    }

    private static double? GetDouble(JsonElement obj, string propertyName)
    {
        return obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.Number && prop.TryGetDouble(out var val)
            ? val
            : null;
    }
}
