using System.Text;
using AiManager.Models;

namespace AiManager.Services;

public static class SkillDiscoveryService
{
    public static List<SlashCommandInfo> DiscoverUserSkills(string? userProfile = null)
    {
        var home = string.IsNullOrWhiteSpace(userProfile)
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : userProfile;
        if (string.IsNullOrWhiteSpace(home))
        {
            return [];
        }

        var byName = new Dictionary<string, SlashCommandInfo>(StringComparer.OrdinalIgnoreCase);

        ScanSkillDirectories(Path.Combine(home, ".agents", "skills"), 2, byName);
        ScanSkillDirectories(Path.Combine(home, ".claude", "skills"), 3, byName);
        ScanCommandFiles(Path.Combine(home, ".claude", "commands"), 2, byName);

        return byName.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static List<SlashCommandInfo> DiscoverProjectSkills(string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            return [];
        }

        var byName = new Dictionary<string, SlashCommandInfo>(StringComparer.OrdinalIgnoreCase);

        ScanSkillDirectories(Path.Combine(workingDirectory, ".agents", "skills"), 2, byName);
        ScanSkillDirectories(Path.Combine(workingDirectory, ".claude", "skills"), 2, byName);
        ScanCommandFiles(Path.Combine(workingDirectory, ".claude", "commands"), 2, byName);

        return byName.Values.OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static SlashCommandInfo? ParseSkillMarkdownFile(string filePath, string fallbackName)
    {
        try
        {
            if (!File.Exists(filePath))
            {
                return null;
            }

            string? name = null;
            string? description = null;
            string? argumentHint = null;

            using var reader = new StreamReader(filePath, Encoding.UTF8);
            var firstLine = reader.ReadLine();
            if (firstLine is not null && firstLine.Trim() == "---")
            {
                string? activeKey = null;
                var blockValue = new StringBuilder();
                var lineCount = 0;

                void FlushActiveBlock()
                {
                    if (activeKey is null)
                    {
                        return;
                    }

                    var val = CollapseWhitespace(blockValue.ToString());
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        if (activeKey == "description" && string.IsNullOrWhiteSpace(description))
                        {
                            description = val;
                        }
                        else if (activeKey == "argument-hint" && string.IsNullOrWhiteSpace(argumentHint))
                        {
                            argumentHint = val;
                        }
                    }

                    activeKey = null;
                    blockValue.Clear();
                }

                while (lineCount++ < 50 && reader.ReadLine() is { } line)
                {
                    var trimmed = line.Trim();
                    if (trimmed == "---")
                    {
                        FlushActiveBlock();
                        break;
                    }

                    if (activeKey is not null)
                    {
                        if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
                        {
                            if (!string.IsNullOrWhiteSpace(trimmed))
                            {
                                if (blockValue.Length > 0)
                                {
                                    blockValue.Append(' ');
                                }

                                blockValue.Append(trimmed);
                            }

                            continue;
                        }

                        FlushActiveBlock();
                    }

                    var colonIdx = line.IndexOf(':');
                    if (colonIdx <= 0)
                    {
                        continue;
                    }

                    var key = line[..colonIdx].Trim().ToLowerInvariant();
                    var rawVal = line[(colonIdx + 1)..].Trim();

                    if (rawVal is ">" or "|" or ">-" or "|-")
                    {
                        if (key is "description" or "argument-hint")
                        {
                            activeKey = key;
                            blockValue.Clear();
                        }

                        continue;
                    }

                    var unquoted = UnquoteYaml(rawVal);
                    switch (key)
                    {
                        case "name" when !string.IsNullOrWhiteSpace(unquoted):
                            name = unquoted;
                            break;
                        case "description" when !string.IsNullOrWhiteSpace(unquoted):
                            description = CollapseWhitespace(unquoted);
                            break;
                        case "argument-hint" when !string.IsNullOrWhiteSpace(unquoted):
                            argumentHint = CollapseWhitespace(unquoted);
                            break;
                    }
                }

                FlushActiveBlock();
            }

            var resolvedName = !string.IsNullOrWhiteSpace(name) ? name.Trim().TrimStart('/') : fallbackName.Trim().TrimStart('/');
            if (string.IsNullOrWhiteSpace(resolvedName))
            {
                return null;
            }

            return new SlashCommandInfo(
                resolvedName,
                Truncate(description ?? string.Empty, 72),
                Truncate(argumentHint ?? string.Empty, 40),
                "skill");
        }
        catch
        {
            return null;
        }
    }

    private static void ScanSkillDirectories(string rootDir, int maxDepth, Dictionary<string, SlashCommandInfo> byName)
    {
        if (!Directory.Exists(rootDir))
        {
            return;
        }

        foreach (var dir in EnumerateSubdirectoriesSafe(rootDir, maxDepth))
        {
            var skillFile = Path.Combine(dir, "SKILL.md");
            if (!File.Exists(skillFile))
            {
                continue;
            }

            var folderName = Path.GetFileName(dir);
            if (string.IsNullOrWhiteSpace(folderName) || folderName.StartsWith('.'))
            {
                continue;
            }

            var info = ParseSkillMarkdownFile(skillFile, folderName);
            if (info is not null)
            {
                AddOrUpgrade(byName, info);
            }
        }
    }

    private static void ScanCommandFiles(string rootDir, int maxDepth, Dictionary<string, SlashCommandInfo> byName)
    {
        if (!Directory.Exists(rootDir))
        {
            return;
        }

        ScanCommandFolder(rootDir, string.Empty, maxDepth, byName);
    }

    private static void ScanCommandFolder(string dir, string prefix, int remainingDepth, Dictionary<string, SlashCommandInfo> byName)
    {
        if (remainingDepth < 0)
        {
            return;
        }

        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.md"))
            {
                var baseName = Path.GetFileNameWithoutExtension(file);
                if (string.IsNullOrWhiteSpace(baseName) || baseName.StartsWith('.'))
                {
                    continue;
                }

                var fallbackName = string.IsNullOrEmpty(prefix) ? baseName : $"{prefix}:{baseName}";
                var info = ParseSkillMarkdownFile(file, fallbackName);
                if (info is not null)
                {
                    AddOrUpgrade(byName, info);
                }
            }
        }
        catch
        {
        }

        if (remainingDepth == 0)
        {
            return;
        }

        try
        {
            foreach (var subDir in Directory.EnumerateDirectories(dir))
            {
                var subName = Path.GetFileName(subDir);
                if (string.IsNullOrWhiteSpace(subName) || subName.StartsWith('.'))
                {
                    continue;
                }

                var nextPrefix = string.IsNullOrEmpty(prefix) ? subName : $"{prefix}:{subName}";
                ScanCommandFolder(subDir, nextPrefix, remainingDepth - 1, byName);
            }
        }
        catch
        {
        }
    }

    private static IEnumerable<string> EnumerateSubdirectoriesSafe(string rootDir, int maxDepth)
    {
        var queue = new Queue<(string Dir, int Depth)>();
        queue.Enqueue((rootDir, 0));

        while (queue.Count > 0)
        {
            var (current, depth) = queue.Dequeue();
            if (depth > 0)
            {
                yield return current;
            }

            if (depth >= maxDepth)
            {
                continue;
            }

            IEnumerable<string> children;
            try
            {
                children = Directory.EnumerateDirectories(current).ToList();
            }
            catch
            {
                continue;
            }

            foreach (var child in children)
            {
                var name = Path.GetFileName(child);
                if (!string.IsNullOrWhiteSpace(name) && !name.StartsWith('.'))
                {
                    queue.Enqueue((child, depth + 1));
                }
            }
        }
    }

    private static void AddOrUpgrade(Dictionary<string, SlashCommandInfo> byName, SlashCommandInfo incoming)
    {
        if (!byName.TryGetValue(incoming.Name, out var existing))
        {
            byName[incoming.Name] = incoming;
            return;
        }

        var desc = !string.IsNullOrWhiteSpace(incoming.Description) ? incoming.Description : existing.Description;
        var hint = !string.IsNullOrWhiteSpace(incoming.ArgumentHint) ? incoming.ArgumentHint : existing.ArgumentHint;
        var source = !string.IsNullOrWhiteSpace(incoming.Source) ? incoming.Source : existing.Source;
        byName[incoming.Name] = new SlashCommandInfo(existing.Name, desc, hint, source);
    }

    private static string UnquoteYaml(string value)
    {
        if (value.Length >= 2 &&
            ((value[0] == '"' && value[^1] == '"') || (value[0] == '\'' && value[^1] == '\'')))
        {
            return value[1..^1].Trim();
        }

        return value;
    }

    private static string CollapseWhitespace(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(text.Length);
        var inSpace = false;
        foreach (var ch in text)
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!inSpace && sb.Length > 0)
                {
                    sb.Append(' ');
                    inSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                inSpace = false;
            }
        }

        return sb.ToString().Trim();
    }

    private static string Truncate(string text, int max)
    {
        if (string.IsNullOrEmpty(text) || text.Length <= max)
        {
            return text;
        }

        return text[..(max - 1)] + "\u2026";
    }
}
