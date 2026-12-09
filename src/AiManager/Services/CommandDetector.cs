namespace AiManager.Services;

public static class CommandDetector
{
    private static readonly HashSet<string> KnownCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "git", "dotnet", "npm", "npx", "yarn", "pnpm", "bun", "node", "python", "python3",
        "pip", "pip3", "uv", "uvx", "cargo", "rustc", "rustup", "go", "docker", "podman",
        "kubectl", "helm", "minikube", "kind", "aws", "az", "gcloud", "gh", "claude",
        "curl", "wget", "ssh", "ssh-keygen", "scp", "sftp", "rsync", "cd", "ls", "dir",
        "pwd", "cat", "echo", "mkdir", "rm", "cp", "mv", "ln", "touch", "stat", "du",
        "df", "free", "uname", "chmod", "chown", "sudo", "kill", "pkill", "ps", "grep",
        "rg", "find", "sed", "awk", "tar", "unzip", "zip", "make", "cmake", "just", "task",
        "mvn", "gradle", "pytest", "jest", "vitest", "tsc", "eslint", "prettier", "ruff",
        "mypy", "black", "clang", "gcc", "g++", "msbuild", "nuget", "brew", "apt",
        "apt-get", "dnf", "pacman", "yay", "paru", "flatpak", "snap", "winget", "choco",
        "scoop", "pwsh", "powershell", "bash", "sh", "zsh", "cmd", "wsl", "systemctl",
        "journalctl", "service", "crontab", "terraform", "tofu", "pulumi", "ansible",
        "cdk", "sam", "sqlite3", "psql", "mysql", "redis-cli", "mongosh", "code", "vim",
        "nvim", "nano", "open", "xdg-open", "explorer", "start", "export", "set", "env",
        "which", "where", "netstat", "lsof", "ss", "ipconfig", "ifconfig", "ip", "nmcli",
        "ufw", "ping", "dig", "nslookup", "traceroute", "mtr", "nc", "tail", "head",
        "less", "watch", "tmux", "screen", "zellij", "rex", "tree", "jq", "xargs", "wc",
        "sort", "uniq", "diff", "patch", "whoami", "htop", "btop", "ollama", "fly",
        "flyctl", "vercel", "netlify", "wrangler", "supabase", "prisma", "ngrok",
        "cloudflared", "tailscale", "adb", "fastboot", "ffmpeg", "flutter", "dart",
        "php", "composer", "ruby", "rails", "bundle", "mix", "zig", "deno", "nix", "mise",
        "asdf", "nvm", "poetry", "pdm", "taskkill", "tasklist", "robocopy", "openssl",
        "gpg", "kitty", "alacritty", "wezterm", "ghostty", "wt", "nginx", "caddy",
        "vite", "next", "astro", "nuxt", "expo", "firebase", "nx", "turbo", "bazel"
    };

    private static readonly HashSet<string> StandaloneCommands = new(StringComparer.OrdinalIgnoreCase)
    {
        "pwd", "ls", "dir", "whoami", "top", "htop", "btop", "claude", "bash", "zsh",
        "pwsh", "ps", "ipconfig", "ifconfig"
    };

    private static readonly HashSet<string> PowerShellVerbs = new(StringComparer.OrdinalIgnoreCase)
    {
        "Get", "Set", "New", "Remove", "Add", "Clear", "Copy", "Move", "Rename", "Start",
        "Stop", "Restart", "Invoke", "Select", "Where", "Sort", "Group", "Measure",
        "ForEach", "Test", "Write", "Read", "Out", "Format", "Export", "Import",
        "ConvertTo", "ConvertFrom", "Install", "Uninstall", "Update", "Enable", "Disable",
        "Register", "Unregister", "Wait", "Watch", "Find", "Search", "Show", "Hide",
        "Enter", "Exit", "Push", "Pop", "Resolve", "Split", "Join"
    };

    public static string NormalizeForCopy(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return string.Empty;
        }

        var trimmed = code.Trim();
        if (!trimmed.Contains('\n'))
        {
            if (trimmed.StartsWith("PS>", StringComparison.OrdinalIgnoreCase) && trimmed.Length > 3)
            {
                return trimmed[3..].TrimStart();
            }

            if ((trimmed.StartsWith("$ ", StringComparison.Ordinal) ||
                 trimmed.StartsWith("> ", StringComparison.Ordinal)) &&
                trimmed.Length > 2)
            {
                return trimmed[2..].TrimStart();
            }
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
        var baseToken = StripExeSuffix(firstToken);

        if (!hasArgs)
        {
            return StandaloneCommands.Contains(baseToken) || IsScriptPath(firstToken);
        }

        if (KnownCommands.Contains(baseToken) ||
            IsPowerShellCmdlet(baseToken) ||
            IsScriptPath(firstToken))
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

    private static string StripExeSuffix(string token)
    {
        return token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && token.Length > 4
            ? token[..^4]
            : token;
    }

    private static bool IsPowerShellCmdlet(string token)
    {
        var dashIdx = token.IndexOf('-');
        if (dashIdx <= 1 || dashIdx >= token.Length - 2)
        {
            return false;
        }

        var verb = token[..dashIdx];
        if (!PowerShellVerbs.Contains(verb))
        {
            return false;
        }

        var noun = token[(dashIdx + 1)..];
        foreach (var ch in noun)
        {
            if (!char.IsLetterOrDigit(ch))
            {
                return false;
            }
        }

        return char.IsLetter(noun[0]);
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
