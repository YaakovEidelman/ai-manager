namespace AiManager.Services;

public static class CommandDetector
{
    private static readonly HashSet<string> KnownCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "git", "dotnet", "npm", "npx", "yarn", "pnpm", "bun", "node", "python", "python3",
        "pip", "pip3", "uv", "cargo", "rustc", "go", "docker", "podman", "kubectl", "helm",
        "aws", "az", "gcloud", "gh", "claude", "curl", "wget", "ssh", "scp", "rsync",
        "cd", "ls", "dir", "pwd", "cat", "echo", "mkdir", "rm", "cp", "mv", "chmod",
        "chown", "sudo", "kill", "pkill", "ps", "grep", "rg", "find", "sed", "awk",
        "tar", "unzip", "zip", "make", "cmake", "mvn", "gradle", "pytest", "jest", "vitest",
        "tsc", "eslint", "prettier", "brew", "apt", "apt-get", "dnf", "pacman", "winget",
        "choco", "scoop", "pwsh", "powershell", "bash", "sh", "zsh", "systemctl", "journalctl",
        "terraform", "tofu", "ansible", "sqlite3", "psql", "mysql", "redis-cli", "mongosh",
        "code", "vim", "nvim", "nano", "open", "xdg-open", "export", "set", "env",
        "which", "where", "netstat", "lsof", "ss", "ping", "dig", "nslookup", "tail",
        "head", "less", "watch", "tmux", "screen", "rex", "tree", "jq", "xargs",
        "wc", "sort", "uniq", "diff", "patch", "whoami"
    };

    private static readonly HashSet<string> StandaloneCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "pwd", "ls", "dir", "whoami", "top", "htop", "claude", "bash", "zsh", "pwsh", "ps"
    };

    public static string NormalizeForCopy(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        var trimmed = code.Trim();
        if (!trimmed.Contains('\n') && trimmed.StartsWith("$ ", StringComparison.Ordinal) && trimmed.Length > 2)
        {
            return trimmed[2..].TrimStart();
        }

        return trimmed;
    }

    public static bool LooksLikeCommand(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var normalized = NormalizeForCopy(code);
        if (normalized.Length < 2 || normalized.Length > 300 || normalized.Contains('\n'))
        {
            return false;
        }

        if (normalized.StartsWith('{') ||
            normalized.StartsWith('[') ||
            normalized.StartsWith('<') ||
            normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            normalized.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var remaining = SkipLeadingEnvAssignments(normalized.AsSpan()).TrimStart();
        if (remaining.IsEmpty)
        {
            return false;
        }

        var spaceIdx = IndexOfWhitespace(remaining);
        var hasArgs = spaceIdx > 0;
        var firstToken = hasArgs ? remaining[..spaceIdx].ToString() : remaining.ToString();

        if (!hasArgs)
        {
            return StandaloneCommands.Contains(firstToken) || IsScriptPath(firstToken);
        }

        if (KnownCommands.Contains(firstToken) || IsScriptPath(firstToken))
        {
            return true;
        }

        if (!IsCommandToken(firstToken))
        {
            return false;
        }

        var tail = remaining[spaceIdx..].ToString();
        return tail.Contains(" --", StringComparison.Ordinal) ||
               tail.Contains(" -", StringComparison.Ordinal) ||
               tail.Contains(" && ", StringComparison.Ordinal) ||
               tail.Contains(" || ", StringComparison.Ordinal) ||
               tail.Contains(" | ", StringComparison.Ordinal) ||
               tail.Contains(" > ", StringComparison.Ordinal) ||
               tail.Contains(" >> ", StringComparison.Ordinal);
    }

    private static ReadOnlySpan<char> SkipLeadingEnvAssignments(ReadOnlySpan<char> span)
    {
        while (!span.IsEmpty)
        {
            var spaceIdx = IndexOfWhitespace(span);
            var token = spaceIdx > 0 ? span[..spaceIdx] : span;
            var eqIdx = token.IndexOf('=');
            if (eqIdx <= 0 || !IsEnvVarName(token[..eqIdx]))
            {
                break;
            }

            span = spaceIdx > 0 ? span[(spaceIdx + 1)..].TrimStart() : ReadOnlySpan<char>.Empty;
        }

        return span;
    }

    private static bool IsEnvVarName(ReadOnlySpan<char> name)
    {
        if (name.IsEmpty || (!char.IsLetter(name[0]) && name[0] != '_'))
        {
            return false;
        }

        foreach (var ch in name)
        {
            if (!char.IsLetterOrDigit(ch) && ch != '_')
            {
                return false;
            }
        }

        return true;
    }

    private static bool IsScriptPath(string token)
    {
        return token.StartsWith("./", StringComparison.Ordinal) ||
               token.StartsWith("../", StringComparison.Ordinal) ||
               token.StartsWith("~/", StringComparison.Ordinal) ||
               token.StartsWith("/usr/", StringComparison.Ordinal) ||
               token.StartsWith("/bin/", StringComparison.Ordinal) ||
               token.EndsWith(".sh", StringComparison.OrdinalIgnoreCase) ||
               token.EndsWith(".ps1", StringComparison.OrdinalIgnoreCase) ||
               token.EndsWith(".bat", StringComparison.OrdinalIgnoreCase) ||
               token.EndsWith(".cmd", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsCommandToken(string token)
    {
        if (token.Length == 0)
        {
            return false;
        }

        foreach (var ch in token)
        {
            if (!char.IsLetterOrDigit(ch) && ch is not ('-' or '_' or '.' or '/' or '\\' or ':'))
            {
                return false;
            }
        }

        return char.IsLetterOrDigit(token[0]) || token[0] is '.' or '/' or '~';
    }

    private static int IndexOfWhitespace(ReadOnlySpan<char> span)
    {
        for (var i = 0; i < span.Length; i++)
        {
            if (char.IsWhiteSpace(span[i]))
            {
                return i;
            }
        }

        return -1;
    }
}
