using System.Diagnostics;
using System.Text;

namespace AiManager.Services;

public sealed record MentionSpan(int StartIndex, int Length, string Query);

public sealed record FileMentionItem(string RelativePath, bool IsDirectory)
{
    public string FileName
    {
        get
        {
            var idx = RelativePath.LastIndexOf('/');
            return idx >= 0 && idx + 1 < RelativePath.Length ? RelativePath[(idx + 1)..] : RelativePath;
        }
    }

    public string DirectoryPath
    {
        get
        {
            var idx = RelativePath.LastIndexOf('/');
            return idx > 0 ? RelativePath[..idx] : string.Empty;
        }
    }

    public string DisplayName => IsDirectory ? $"{FileName}/" : FileName;

    public string KindGlyph => IsDirectory ? "\u25b8" : "\u00b7";

    public string InsertPath => IsDirectory ? $"{RelativePath}/" : RelativePath;
}

public static class FileMentionService
{
    private static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git",
        "node_modules",
        "bin",
        "obj",
        ".vs",
        ".idea",
        ".venv",
        "venv",
        "__pycache__",
        "dist",
        "build",
        "target",
        ".next",
        ".cache",
        "publish"
    };

    public static bool TryFindActiveMention(string? text, int caretIndex, out MentionSpan span)
    {
        span = default!;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        var caret = Math.Clamp(caretIndex, 0, text.Length);
        var i = caret - 1;
        while (i >= 0 && !char.IsWhiteSpace(text[i]))
        {
            i--;
        }

        var tokenStart = i + 1;
        while (tokenStart < caret && text[tokenStart] is '(' or '[' or '{' or '"' or '\'')
        {
            tokenStart++;
        }

        if (tokenStart >= caret || text[tokenStart] != '@')
        {
            return false;
        }

        var query = text[(tokenStart + 1)..caret];
        span = new MentionSpan(tokenStart, caret - tokenStart, query);
        return true;
    }

    public static (string NewText, int NewCaretIndex) ApplyMention(string text, MentionSpan span, FileMentionItem item)
    {
        var path = item.InsertPath;
        var token = !item.IsDirectory && path.Any(char.IsWhiteSpace)
            ? $"@\"{path}\""
            : $"@{path}";

        var afterIndex = span.StartIndex + span.Length;
        var hasTrailingSpace = afterIndex < text.Length && char.IsWhiteSpace(text[afterIndex]);
        var suffix = item.IsDirectory || hasTrailingSpace ? string.Empty : " ";
        var insertion = token + suffix;

        var newText = string.Concat(
            text.AsSpan(0, span.StartIndex),
            insertion,
            text.AsSpan(afterIndex));

        return (newText, span.StartIndex + insertion.Length);
    }

    public static List<FileMentionItem> ListWorkspaceEntries(string? workingDirectory, int maxFiles = 5000)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            return [];
        }

        var comparer = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        var files = new HashSet<string>(comparer);
        var dirs = new HashSet<string>(comparer);

        var gitMarker = Path.Combine(workingDirectory, ".git");
        var usedGit = false;
        if (Directory.Exists(gitMarker) || File.Exists(gitMarker))
        {
            usedGit = TryListViaGit(workingDirectory, maxFiles, files, dirs);
        }

        if (!usedGit)
        {
            WalkDirectory(workingDirectory, maxFiles, files, dirs);
        }

        var result = new List<FileMentionItem>(dirs.Count + files.Count);
        foreach (var d in dirs)
        {
            result.Add(new FileMentionItem(d, true));
        }

        foreach (var f in files)
        {
            result.Add(new FileMentionItem(f, false));
        }

        result.Sort((a, b) => string.Compare(a.RelativePath, b.RelativePath, StringComparison.OrdinalIgnoreCase));
        return result;
    }

    public static List<FileMentionItem> FilterEntries(IReadOnlyList<FileMentionItem> entries, string query, int limit = 60)
    {
        if (entries.Count == 0)
        {
            return [];
        }

        var q = query.Trim().Replace('\\', '/');
        while (q.StartsWith("./", StringComparison.Ordinal))
        {
            q = q[2..];
        }

        if (string.IsNullOrEmpty(q))
        {
            return entries
                .OrderBy(e => CountSlashes(e.RelativePath))
                .ThenBy(e => e.IsDirectory ? 0 : 1)
                .ThenBy(e => e.RelativePath, StringComparer.OrdinalIgnoreCase)
                .Take(limit)
                .ToList();
        }

        return entries
            .Select(e => (Item: e, Rank: GetMatchRank(e, q)))
            .Where(x => x.Rank >= 0)
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Item.RelativePath.Length)
            .ThenBy(x => x.Item.RelativePath, StringComparer.OrdinalIgnoreCase)
            .Select(x => x.Item)
            .Take(limit)
            .ToList();
    }

    private static bool TryListViaGit(string workingDirectory, int maxFiles, HashSet<string> files, HashSet<string> dirs)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = workingDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = Encoding.UTF8
            };
            psi.ArgumentList.Add("ls-files");
            psi.ArgumentList.Add("--cached");
            psi.ArgumentList.Add("--others");
            psi.ArgumentList.Add("--exclude-standard");

            using var process = Process.Start(psi);
            if (process is null)
            {
                return false;
            }

            var outTask = process.StandardOutput.ReadToEndAsync();
            var errTask = process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(2000))
            {
                try { process.Kill(entireProcessTree: true); } catch { }
                return false;
            }

            var output = outTask.GetAwaiter().GetResult();
            _ = errTask;

            if (process.ExitCode != 0)
            {
                return false;
            }

            foreach (var rawLine in output.Split('\n', StringSplitOptions.RemoveEmptyEntries))
            {
                var line = rawLine.Trim().Replace('\\', '/').Trim('/');
                if (string.IsNullOrEmpty(line))
                {
                    continue;
                }

                if (files.Count >= maxFiles)
                {
                    break;
                }

                files.Add(line);
                AddAncestorDirectories(line, dirs);
            }

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(workingDirectory))
                {
                    var name = Path.GetFileName(subDir);
                    if (!string.IsNullOrWhiteSpace(name) &&
                        !name.StartsWith('.') &&
                        !SkippedDirectories.Contains(name))
                    {
                        dirs.Add(name);
                    }
                }
            }
            catch
            {
            }

            return true;
        }
        catch
        {
            files.Clear();
            dirs.Clear();
            return false;
        }
    }

    private static void WalkDirectory(string rootDir, int maxFiles, HashSet<string> files, HashSet<string> dirs)
    {
        var queue = new Queue<(string FullPath, string RelPrefix, int Depth)>();
        queue.Enqueue((rootDir, string.Empty, 0));

        while (queue.Count > 0 && files.Count < maxFiles)
        {
            var (currentDir, relPrefix, depth) = queue.Dequeue();

            try
            {
                foreach (var file in Directory.EnumerateFiles(currentDir))
                {
                    if (files.Count >= maxFiles)
                    {
                        break;
                    }

                    var name = Path.GetFileName(file);
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var rel = string.IsNullOrEmpty(relPrefix) ? name : $"{relPrefix}/{name}";
                    files.Add(rel);
                }
            }
            catch
            {
            }

            if (depth >= 10)
            {
                continue;
            }

            try
            {
                foreach (var subDir in Directory.EnumerateDirectories(currentDir))
                {
                    var name = Path.GetFileName(subDir);
                    if (string.IsNullOrWhiteSpace(name) ||
                        name.StartsWith('.') ||
                        SkippedDirectories.Contains(name))
                    {
                        continue;
                    }

                    var rel = string.IsNullOrEmpty(relPrefix) ? name : $"{relPrefix}/{name}";
                    dirs.Add(rel);
                    queue.Enqueue((subDir, rel, depth + 1));
                }
            }
            catch
            {
            }
        }
    }

    private static void AddAncestorDirectories(string relativeFilePath, HashSet<string> dirs)
    {
        var idx = relativeFilePath.IndexOf('/');
        while (idx > 0)
        {
            dirs.Add(relativeFilePath[..idx]);
            idx = relativeFilePath.IndexOf('/', idx + 1);
        }
    }

    private static int CountSlashes(string path)
    {
        var count = 0;
        foreach (var ch in path)
        {
            if (ch == '/')
            {
                count++;
            }
        }

        return count;
    }

    private static int GetMatchRank(FileMentionItem item, string query)
    {
        var fileName = item.FileName;
        var path = item.RelativePath;

        if (fileName.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (path.StartsWith(query, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (fileName.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        if (path.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            return 3;
        }

        if (IsSubsequenceMatch(path, query))
        {
            return 4;
        }

        return -1;
    }

    private static bool IsSubsequenceMatch(string text, string pattern)
    {
        if (pattern.Length == 0)
        {
            return true;
        }

        var pi = 0;
        for (var ti = 0; ti < text.Length && pi < pattern.Length; ti++)
        {
            if (char.ToUpperInvariant(text[ti]) == char.ToUpperInvariant(pattern[pi]))
            {
                pi++;
            }
        }

        return pi == pattern.Length;
    }
}
