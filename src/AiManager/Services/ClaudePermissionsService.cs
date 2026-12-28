using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AiManager.Models;

namespace AiManager.Services;

public static class ClaudePermissionsService
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true
    };

    private static readonly HashSet<string> TwoTokenCommandTools = new(StringComparer.OrdinalIgnoreCase)
    {
        "git",
        "npm",
        "pnpm",
        "yarn",
        "dotnet",
        "cargo",
        "docker",
        "kubectl",
        "gh",
        "uv",
        "python",
        "python3",
        "pytest",
        "go",
        "az",
        "aws",
        "systemctl"
    };

    private static readonly string[] PermissionErrorKeywords =
    [
        "permission",
        "not allowed",
        "denied",
        "blocked by",
        "requires approval",
        "haven't granted",
        "don't have access",
        "auto-denied",
        "disallowed"
    ];

    public static string GetSettingsFilePath(
        PermissionScopeTarget scope,
        string? projectDirectory,
        string? userProfileOverride = null)
    {
        if (scope == PermissionScopeTarget.Global || string.IsNullOrWhiteSpace(projectDirectory))
        {
            return Path.Combine(PlatformPaths.GetClaudeRootDirectory(userProfileOverride), "settings.json");
        }

        var fileName = scope == PermissionScopeTarget.ProjectShared ? "settings.json" : "settings.local.json";
        return Path.Combine(projectDirectory, ".claude", fileName);
    }

    public static (string ExactRule, string? BroadRule) BuildSuggestedRules(string toolName, string? target)
    {
        var cleanTool = string.IsNullOrWhiteSpace(toolName) ? "Unknown" : toolName.Trim();
        var cleanTarget = target?.Replace('\r', ' ').Replace('\n', ' ').Trim();

        if (string.Equals(cleanTool, "Bash", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanTool, "PowerShell", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(cleanTarget))
            {
                return (cleanTool, null);
            }

            var exactSpec = cleanTarget.Length > 140 ? $"{cleanTarget[..140]}*" : cleanTarget;
            var exact = $"{cleanTool}({exactSpec})";
            var tokens = cleanTarget.Split(' ', StringSplitOptions.RemoveEmptyEntries);

            string? broad = null;
            if (tokens.Length >= 2 &&
                TwoTokenCommandTools.Contains(tokens[0]) &&
                !tokens[1].StartsWith('-'))
            {
                broad = $"{cleanTool}({tokens[0]} {tokens[1]} *)";
            }
            else if (tokens.Length > 1)
            {
                broad = $"{cleanTool}({tokens[0]} *)";
            }
            else
            {
                broad = cleanTool;
            }

            return (exact, string.Equals(broad, exact, StringComparison.Ordinal) ? null : broad);
        }

        if (string.Equals(cleanTool, "Read", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanTool, "Edit", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanTool, "Write", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanTool, "MultiEdit", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(cleanTool, "NotebookEdit", StringComparison.OrdinalIgnoreCase))
        {
            if (string.IsNullOrWhiteSpace(cleanTarget))
            {
                return (cleanTool, null);
            }

            return ($"{cleanTool}({cleanTarget})", cleanTool);
        }

        if (string.Equals(cleanTool, "WebFetch", StringComparison.OrdinalIgnoreCase))
        {
            if (!string.IsNullOrWhiteSpace(cleanTarget) &&
                Uri.TryCreate(cleanTarget, UriKind.Absolute, out var uri) &&
                !string.IsNullOrWhiteSpace(uri.Host))
            {
                return ($"WebFetch(domain:{uri.Host})", "WebFetch");
            }

            return ("WebFetch", null);
        }

        return (cleanTool, null);
    }

    public static bool LooksLikePermissionError(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        foreach (var keyword in PermissionErrorKeywords)
        {
            if (text.Contains(keyword, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    public static (string Tool, string? Spec) ParseRule(string rule)
    {
        var trimmed = (rule ?? string.Empty).Trim();
        var open = trimmed.IndexOf('(');
        var close = trimmed.LastIndexOf(')');
        if (open > 0 && close > open)
        {
            var tool = trimmed[..open].Trim();
            var spec = trimmed[(open + 1)..close].Trim();
            return (tool, string.IsNullOrEmpty(spec) ? null : spec);
        }

        return (trimmed, null);
    }

    public static bool RuleCovers(string patternRule, string candidateRule)
    {
        if (string.IsNullOrWhiteSpace(patternRule) || string.IsNullOrWhiteSpace(candidateRule))
        {
            return false;
        }

        var (patternTool, patternSpec) = ParseRule(patternRule);
        var (candidateTool, candidateSpec) = ParseRule(candidateRule);

        if (string.IsNullOrEmpty(patternTool) || string.IsNullOrEmpty(candidateTool))
        {
            return false;
        }

        if (!string.Equals(patternTool, "*", StringComparison.Ordinal) &&
            !string.Equals(patternTool, candidateTool, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(patternSpec) || string.Equals(patternSpec, "*", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.IsNullOrWhiteSpace(candidateSpec))
        {
            return false;
        }

        if (string.Equals(patternSpec, candidateSpec, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (patternSpec.EndsWith(" *", StringComparison.Ordinal))
        {
            var barePrefix = patternSpec[..^2].TrimEnd();
            if (string.Equals(barePrefix, candidateSpec, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var regexPattern = "^" + Regex.Escape(patternSpec).Replace("\\*", ".*") + "$";
        return Regex.IsMatch(candidateSpec, regexPattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    public static bool RulesConflict(string denyRule, string allowRule)
    {
        return RuleCovers(denyRule, allowRule) || RuleCovers(allowRule, denyRule);
    }

    public static List<PermissionRuleEntry> LoadAllRules(
        string? projectDirectory,
        string? userProfileOverride = null)
    {
        var result = new List<PermissionRuleEntry>();
        var seenFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AppendScope(PermissionScopeTarget scope)
        {
            var path = GetSettingsFilePath(scope, projectDirectory, userProfileOverride);
            if (!seenFiles.Add(path))
            {
                return;
            }

            result.AddRange(LoadRulesFromFile(path, scope));
        }

        AppendScope(PermissionScopeTarget.Global);
        if (!string.IsNullOrWhiteSpace(projectDirectory))
        {
            AppendScope(PermissionScopeTarget.ProjectShared);
            AppendScope(PermissionScopeTarget.ProjectLocal);
        }

        return result;
    }

    public static List<PermissionRuleEntry> LoadRulesFromFile(string filePath, PermissionScopeTarget scope)
    {
        var list = new List<PermissionRuleEntry>();
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return list;
        }

        try
        {
            var content = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(content))
            {
                return list;
            }

            using var doc = JsonDocument.Parse(content);
            if (doc.RootElement.ValueKind != JsonValueKind.Object ||
                !doc.RootElement.TryGetProperty("permissions", out var perms) ||
                perms.ValueKind != JsonValueKind.Object)
            {
                return list;
            }

            ReadArray(perms, "allow", PermissionRuleKind.Allow, scope, filePath, list);
            ReadArray(perms, "ask", PermissionRuleKind.Ask, scope, filePath, list);
            ReadArray(perms, "deny", PermissionRuleKind.Deny, scope, filePath, list);
        }
        catch
        {
        }

        return list;
    }

    public static List<PermissionConflictItem> DetectConflicts(IReadOnlyList<PermissionRuleEntry> rules)
    {
        foreach (var r in rules)
        {
            r.HasConflict = false;
        }

        var allows = rules.Where(r => r.Kind == PermissionRuleKind.Allow).ToList();
        var denies = rules.Where(r => r.Kind == PermissionRuleKind.Deny).ToList();
        var conflicts = new List<PermissionConflictItem>();
        var seenPairs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var deny in denies)
        {
            foreach (var allow in allows)
            {
                if (!RulesConflict(deny.Rule, allow.Rule))
                {
                    continue;
                }

                deny.HasConflict = true;
                allow.HasConflict = true;
                var key = $"{deny.FilePath}|{deny.Rule}||{allow.FilePath}|{allow.Rule}";
                if (!seenPairs.Add(key))
                {
                    continue;
                }

                var summary = string.Equals(deny.Rule, allow.Rule, StringComparison.OrdinalIgnoreCase)
                    ? deny.Rule
                    : $"{allow.Rule} vs {deny.Rule}";

                conflicts.Add(new PermissionConflictItem
                {
                    AllowRule = allow,
                    DenyRule = deny,
                    Summary = summary
                });
            }
        }

        return conflicts;
    }

    public static bool AddRule(string filePath, PermissionRuleKind kind, string rule)
    {
        var cleanRule = rule?.Trim();
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(cleanRule))
        {
            return false;
        }

        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var root = LoadJsonObject(filePath);
        if (root is null)
        {
            return false;
        }

        if (root["permissions"] is not JsonObject permsObj)
        {
            permsObj = new JsonObject();
            root["permissions"] = permsObj;
        }

        var arrayKey = GetArrayKey(kind);
        if (permsObj[arrayKey] is not JsonArray arr)
        {
            arr = new JsonArray();
            permsObj[arrayKey] = arr;
        }

        foreach (var node in arr)
        {
            if (node is JsonValue val &&
                val.TryGetValue<string>(out var existing) &&
                string.Equals(existing, cleanRule, StringComparison.Ordinal))
            {
                return false;
            }
        }

        arr.Add(cleanRule);
        SaveJsonObjectAtomic(filePath, root);
        return true;
    }

    public static bool RemoveRule(string filePath, PermissionRuleKind kind, string rule)
    {
        var cleanRule = rule?.Trim();
        if (string.IsNullOrWhiteSpace(filePath) || string.IsNullOrWhiteSpace(cleanRule) || !File.Exists(filePath))
        {
            return false;
        }

        var root = LoadJsonObject(filePath);
        if (root is null || root["permissions"] is not JsonObject permsObj)
        {
            return false;
        }

        var arrayKey = GetArrayKey(kind);
        if (permsObj[arrayKey] is not JsonArray arr)
        {
            return false;
        }

        var removed = false;
        for (var i = arr.Count - 1; i >= 0; i--)
        {
            if (arr[i] is JsonValue val &&
                val.TryGetValue<string>(out var existing) &&
                string.Equals(existing, cleanRule, StringComparison.Ordinal))
            {
                arr.RemoveAt(i);
                removed = true;
            }
        }

        if (removed)
        {
            SaveJsonObjectAtomic(filePath, root);
        }

        return removed;
    }

    public static void ReplaceDenyWithAllow(PermissionRuleEntry denyRule, string allowRule, string targetAllowFilePath)
    {
        RemoveRule(denyRule.FilePath, PermissionRuleKind.Deny, denyRule.Rule);
        AddRule(targetAllowFilePath, PermissionRuleKind.Allow, allowRule);
    }

    private static string GetArrayKey(PermissionRuleKind kind) => kind switch
    {
        PermissionRuleKind.Allow => "allow",
        PermissionRuleKind.Ask => "ask",
        _ => "deny"
    };

    private static void ReadArray(
        JsonObjectOrElement perms,
        string propertyName,
        PermissionRuleKind kind,
        PermissionScopeTarget scope,
        string filePath,
        List<PermissionRuleEntry> list)
    {
        if (!perms.Element.TryGetProperty(propertyName, out var arr) || arr.ValueKind != JsonValueKind.Array)
        {
            return;
        }

        foreach (var item in arr.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                continue;
            }

            var val = item.GetString()?.Trim();
            if (string.IsNullOrWhiteSpace(val))
            {
                continue;
            }

            list.Add(new PermissionRuleEntry
            {
                Rule = val,
                Kind = kind,
                Scope = scope,
                FilePath = filePath
            });
        }
    }

    private readonly record struct JsonObjectOrElement(JsonElement Element)
    {
        public static implicit operator JsonObjectOrElement(JsonElement el) => new(el);
    }

    private static JsonObject? LoadJsonObject(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return new JsonObject();
        }

        for (var attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                using var reader = new StreamReader(stream);
                var text = reader.ReadToEnd();
                if (string.IsNullOrWhiteSpace(text))
                {
                    return new JsonObject();
                }

                return JsonNode.Parse(text, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                }) as JsonObject;
            }
            catch (IOException) when (attempt < 4)
            {
                Thread.Sleep(20 * (attempt + 1));
            }
            catch
            {
                return null;
            }
        }

        return null;
    }

    private static void SaveJsonObjectAtomic(string filePath, JsonObject root)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrWhiteSpace(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllText(tmpPath, root.ToJsonString(WriteOptions));
            for (var attempt = 0; attempt < 5; attempt++)
            {
                try
                {
                    File.Move(tmpPath, filePath, overwrite: true);
                    return;
                }
                catch (IOException) when (attempt < 4)
                {
                    Thread.Sleep(20 * (attempt + 1));
                }
            }
        }
        finally
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
            }
        }
    }
}
