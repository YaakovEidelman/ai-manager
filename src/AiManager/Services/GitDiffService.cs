using System.Diagnostics;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.Services;

public enum DiffLineKind
{
    FileHeader,
    HunkHeader,
    Added,
    Removed,
    Context,
    Notice
}

public sealed class DiffLineItem
{
    public DiffLineKind Kind { get; init; }
    public string OldLineNumber { get; init; } = string.Empty;
    public string NewLineNumber { get; init; } = string.Empty;
    public string Text { get; init; } = string.Empty;

    public bool IsAdded => Kind == DiffLineKind.Added;
    public bool IsRemoved => Kind == DiffLineKind.Removed;
    public bool IsHunk => Kind == DiffLineKind.HunkHeader;
    public bool IsHeader => Kind == DiffLineKind.FileHeader;
    public bool IsNotice => Kind == DiffLineKind.Notice;
    public bool IsContext => Kind == DiffLineKind.Context;
}

public sealed partial class ChangedFileItem : ObservableObject
{
    public required string RelativePath { get; init; }
    public required string StatusCode { get; init; }
    public int AddedLines { get; init; }
    public int RemovedLines { get; init; }
    public bool IsUntracked { get; init; }
    public bool TouchedInChat { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    public string FileName
    {
        get
        {
            var normalized = RelativePath.Replace('\\', '/');
            var idx = normalized.LastIndexOf('/');
            return idx >= 0 && idx < normalized.Length - 1 ? normalized[(idx + 1)..] : normalized;
        }
    }

    public string DirectoryPath
    {
        get
        {
            var normalized = RelativePath.Replace('\\', '/');
            var idx = normalized.LastIndexOf('/');
            return idx > 0 ? normalized[..idx] : string.Empty;
        }
    }

    public bool HasDirectoryPath => DirectoryPath.Length > 0;

    public string StatusLabel => StatusCode switch
    {
        "A" => "added",
        "D" => "deleted",
        "R" => "renamed",
        "?" => "untracked",
        _ => "modified"
    };

    public string StatsText
    {
        get
        {
            if (AddedLines == 0 && RemovedLines == 0)
            {
                return IsUntracked ? "new" : StatusLabel;
            }

            if (AddedLines > 0 && RemovedLines > 0)
            {
                return $"+{AddedLines} \u2212{RemovedLines}";
            }

            return AddedLines > 0 ? $"+{AddedLines}" : $"\u2212{RemovedLines}";
        }
    }

    public bool IsDeleted => StatusCode == "D";
    public bool IsAddedOrUntracked => StatusCode is "A" or "?";
}

public sealed record GitWorkspaceChangesResult(
    bool IsGitRepo,
    string? RepoRoot,
    string? BranchName,
    IReadOnlyList<ChangedFileItem> Files,
    string? ErrorMessage = null);

public interface IGitDiffService
{
    Task<GitWorkspaceChangesResult> LoadChangesAsync(
        string workingDirectory,
        IReadOnlySet<string> chatTouchedPaths,
        CancellationToken ct = default);

    Task<(IReadOnlyList<DiffLineItem> Lines, string RawDiff)> LoadFileDiffAsync(
        string repoRoot,
        ChangedFileItem file,
        CancellationToken ct = default);
}

public sealed class GitDiffService : IGitDiffService
{
    private const int MaxUntrackedBytes = 256 * 1024;
    private static readonly TimeSpan GitTimeout = TimeSpan.FromSeconds(10);

    public async Task<GitWorkspaceChangesResult> LoadChangesAsync(
        string workingDirectory,
        IReadOnlySet<string> chatTouchedPaths,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory) || !Directory.Exists(workingDirectory))
        {
            return new GitWorkspaceChangesResult(false, null, null, [], "Working directory not found.");
        }

        var rootRes = await RunGitAsync(workingDirectory, ["rev-parse", "--show-toplevel"], ct).ConfigureAwait(false);
        if (!rootRes.Success || string.IsNullOrWhiteSpace(rootRes.StdOut))
        {
            return new GitWorkspaceChangesResult(false, null, null, [], "Not a git repository.");
        }

        var repoRoot = rootRes.StdOut.Trim().Replace('/', Path.DirectorySeparatorChar);
        var branchRes = await RunGitAsync(repoRoot, ["rev-parse", "--abbrev-ref", "HEAD"], ct).ConfigureAwait(false);
        var branchName = branchRes.Success && !string.IsNullOrWhiteSpace(branchRes.StdOut)
            ? branchRes.StdOut.Trim()
            : null;

        var statusRes = await RunGitAsync(repoRoot, ["status", "--porcelain=v1", "-uall"], ct).ConfigureAwait(false);
        if (!statusRes.Success)
        {
            return new GitWorkspaceChangesResult(true, repoRoot, branchName, [], statusRes.StdErr.Trim());
        }

        var statusEntries = ParsePorcelainStatus(statusRes.StdOut);
        var headExists = (await RunGitAsync(repoRoot, ["rev-parse", "--verify", "HEAD"], ct).ConfigureAwait(false)).Success;

        var stats = new Dictionary<string, (int Added, int Removed)>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        if (headExists)
        {
            var numstatRes = await RunGitAsync(repoRoot, ["diff", "--numstat", "HEAD"], ct).ConfigureAwait(false);
            if (numstatRes.Success)
            {
                MergeNumstat(stats, ParseNumstat(numstatRes.StdOut));
            }
        }
        else
        {
            var cachedStats = await RunGitAsync(repoRoot, ["diff", "--cached", "--numstat"], ct).ConfigureAwait(false);
            if (cachedStats.Success)
            {
                MergeNumstat(stats, ParseNumstat(cachedStats.StdOut));
            }

            var workStats = await RunGitAsync(repoRoot, ["diff", "--numstat"], ct).ConfigureAwait(false);
            if (workStats.Success)
            {
                MergeNumstat(stats, ParseNumstat(workStats.StdOut));
            }
        }

        var normalizedTouched = new HashSet<string>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var rawPath in chatTouchedPaths)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                continue;
            }

            normalizedTouched.Add(NormalizeComparablePath(rawPath, repoRoot));
        }

        var files = new List<ChangedFileItem>(statusEntries.Count);
        foreach (var entry in statusEntries)
        {
            var normalizedRel = NormalizeComparablePath(entry.RelativePath, repoRoot);
            stats.TryGetValue(normalizedRel, out var lineCounts);
            var added = lineCounts.Added;
            var removed = lineCounts.Removed;
            if (entry.IsUntracked && added == 0)
            {
                added = CountTextLinesSafe(Path.Combine(repoRoot, entry.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
            }

            files.Add(new ChangedFileItem
            {
                RelativePath = entry.RelativePath,
                StatusCode = entry.StatusCode,
                AddedLines = added,
                RemovedLines = removed,
                IsUntracked = entry.IsUntracked,
                TouchedInChat = normalizedTouched.Contains(normalizedRel)
            });
        }

        var ordered = files
            .OrderByDescending(f => f.TouchedInChat)
            .ThenBy(f => f.RelativePath, StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new GitWorkspaceChangesResult(true, repoRoot, branchName, ordered);
    }

    public async Task<(IReadOnlyList<DiffLineItem> Lines, string RawDiff)> LoadFileDiffAsync(
        string repoRoot,
        ChangedFileItem file,
        CancellationToken ct = default)
    {
        if (file.IsUntracked)
        {
            var fullPath = Path.Combine(repoRoot, file.RelativePath.Replace('/', Path.DirectorySeparatorChar));
            return BuildUntrackedFileDiff(file.RelativePath, fullPath);
        }

        var headExists = (await RunGitAsync(repoRoot, ["rev-parse", "--verify", "HEAD"], ct).ConfigureAwait(false)).Success;
        GitCommandResult diffRes;
        if (headExists)
        {
            diffRes = await RunGitAsync(repoRoot, ["diff", "--no-color", "HEAD", "--", file.RelativePath], ct).ConfigureAwait(false);
        }
        else
        {
            diffRes = await RunGitAsync(repoRoot, ["diff", "--no-color", "--cached", "--", file.RelativePath], ct).ConfigureAwait(false);
            if (!diffRes.Success || string.IsNullOrWhiteSpace(diffRes.StdOut))
            {
                diffRes = await RunGitAsync(repoRoot, ["diff", "--no-color", "--", file.RelativePath], ct).ConfigureAwait(false);
            }
        }

        if (!diffRes.Success)
        {
            var err = string.IsNullOrWhiteSpace(diffRes.StdErr) ? "Failed to read diff." : diffRes.StdErr.Trim();
            return ([new DiffLineItem { Kind = DiffLineKind.Notice, Text = err }], err);
        }

        if (string.IsNullOrWhiteSpace(diffRes.StdOut))
        {
            return ([new DiffLineItem { Kind = DiffLineKind.Notice, Text = "No textual diff available." }], string.Empty);
        }

        return (ParseUnifiedDiff(diffRes.StdOut), diffRes.StdOut);
    }

    public static IReadOnlyList<(string RelativePath, string StatusCode, bool IsUntracked)> ParsePorcelainStatus(string output)
    {
        var results = new List<(string RelativePath, string StatusCode, bool IsUntracked)>();
        if (string.IsNullOrWhiteSpace(output))
        {
            return results;
        }

        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var rawLine in lines)
        {
            if (rawLine.Length < 4)
            {
                continue;
            }

            var x = rawLine[0];
            var y = rawLine[1];
            var pathPart = rawLine[3..].Trim();
            if (pathPart.Contains(" -> ", StringComparison.Ordinal))
            {
                var arrowIndex = pathPart.LastIndexOf(" -> ", StringComparison.Ordinal);
                pathPart = pathPart[(arrowIndex + 4)..].Trim();
            }

            pathPart = UnquoteGitPath(pathPart).Replace('\\', '/');
            if (string.IsNullOrWhiteSpace(pathPart))
            {
                continue;
            }

            if (x == '?' && y == '?')
            {
                results.Add((pathPart, "?", true));
            }
            else if (x == 'R' || y == 'R')
            {
                results.Add((pathPart, "R", false));
            }
            else if (x == 'D' || y == 'D')
            {
                results.Add((pathPart, "D", false));
            }
            else if (x == 'A' || y == 'A')
            {
                results.Add((pathPart, "A", false));
            }
            else
            {
                results.Add((pathPart, "M", false));
            }
        }

        return results;
    }

    public static Dictionary<string, (int Added, int Removed)> ParseNumstat(string output)
    {
        var map = new Dictionary<string, (int Added, int Removed)>(
            OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(output))
        {
            return map;
        }

        var lines = output.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (var line in lines)
        {
            var parts = line.Split('\t');
            if (parts.Length < 3)
            {
                continue;
            }

            var added = int.TryParse(parts[0], out var a) ? a : 0;
            var removed = int.TryParse(parts[1], out var r) ? r : 0;
            var path = UnquoteGitPath(parts[2]).Replace('\\', '/').Trim();
            if (path.Length == 0)
            {
                continue;
            }

            map[path] = (added, removed);
        }

        return map;
    }

    public static IReadOnlyList<DiffLineItem> ParseUnifiedDiff(string diffText)
    {
        var lines = new List<DiffLineItem>();
        if (string.IsNullOrEmpty(diffText))
        {
            return lines;
        }

        var rawLines = diffText.Replace("\r\n", "\n").Split('\n');
        var oldLine = 0;
        var newLine = 0;
        var inHunk = false;

        foreach (var raw in rawLines)
        {
            if (raw.StartsWith("@@", StringComparison.Ordinal))
            {
                inHunk = true;
                TryParseHunkHeader(raw, out oldLine, out newLine);
                lines.Add(new DiffLineItem
                {
                    Kind = DiffLineKind.HunkHeader,
                    Text = raw
                });
                continue;
            }

            if (!inHunk)
            {
                if (raw.StartsWith("Binary files ", StringComparison.Ordinal) || raw.StartsWith("GIT binary patch", StringComparison.Ordinal))
                {
                    lines.Add(new DiffLineItem
                    {
                        Kind = DiffLineKind.Notice,
                        Text = raw
                    });
                }
                else if (raw.Length > 0)
                {
                    lines.Add(new DiffLineItem
                    {
                        Kind = DiffLineKind.FileHeader,
                        Text = raw
                    });
                }

                continue;
            }

            if (raw.StartsWith('+'))
            {
                lines.Add(new DiffLineItem
                {
                    Kind = DiffLineKind.Added,
                    NewLineNumber = newLine.ToString(),
                    Text = raw
                });
                newLine++;
            }
            else if (raw.StartsWith('-'))
            {
                lines.Add(new DiffLineItem
                {
                    Kind = DiffLineKind.Removed,
                    OldLineNumber = oldLine.ToString(),
                    Text = raw
                });
                oldLine++;
            }
            else if (raw.StartsWith('\\'))
            {
                lines.Add(new DiffLineItem
                {
                    Kind = DiffLineKind.Notice,
                    Text = raw
                });
            }
            else
            {
                lines.Add(new DiffLineItem
                {
                    Kind = DiffLineKind.Context,
                    OldLineNumber = oldLine.ToString(),
                    NewLineNumber = newLine.ToString(),
                    Text = raw
                });
                oldLine++;
                newLine++;
            }
        }

        return lines;
    }

    public static (IReadOnlyList<DiffLineItem> Lines, string RawDiff) BuildUntrackedFileDiff(
        string relativePath,
        string fullPath)
    {
        if (!File.Exists(fullPath))
        {
            return ([new DiffLineItem { Kind = DiffLineKind.Notice, Text = "File not found." }], string.Empty);
        }

        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var bufferLen = (int)Math.Min(stream.Length, MaxUntrackedBytes);
            var buffer = new byte[bufferLen];
            var read = stream.Read(buffer, 0, bufferLen);
            if (Array.IndexOf(buffer, (byte)0, 0, read) >= 0)
            {
                return ([new DiffLineItem { Kind = DiffLineKind.Notice, Text = "Binary file preview omitted." }], string.Empty);
            }

            var content = Encoding.UTF8.GetString(buffer, 0, read).Replace("\r\n", "\n");
            var rawLines = content.Split('\n');
            var items = new List<DiffLineItem>(rawLines.Length + 3)
            {
                new() { Kind = DiffLineKind.FileHeader, Text = $"new file: {relativePath}" },
                new() { Kind = DiffLineKind.HunkHeader, Text = $"@@ -0,0 +1,{rawLines.Length} @@" }
            };
            var sb = new StringBuilder();
            sb.AppendLine($"--- /dev/null");
            sb.AppendLine($"+++ b/{relativePath}");
            sb.AppendLine($"@@ -0,0 +1,{rawLines.Length} @@");

            for (var i = 0; i < rawLines.Length; i++)
            {
                var lineText = "+" + rawLines[i];
                items.Add(new DiffLineItem
                {
                    Kind = DiffLineKind.Added,
                    NewLineNumber = (i + 1).ToString(),
                    Text = lineText
                });
                sb.AppendLine(lineText);
            }

            if (stream.Length > MaxUntrackedBytes)
            {
                items.Add(new DiffLineItem
                {
                    Kind = DiffLineKind.Notice,
                    Text = "File truncated at 256 KB."
                });
            }

            return (items, sb.ToString());
        }
        catch (Exception ex)
        {
            return ([new DiffLineItem { Kind = DiffLineKind.Notice, Text = ex.Message }], string.Empty);
        }
    }

    public static string NormalizeComparablePath(string rawPath, string repoRoot)
    {
        var trimmed = rawPath.Trim().Trim('"');
        if (Path.IsPathRooted(trimmed) && !string.IsNullOrWhiteSpace(repoRoot))
        {
            try
            {
                trimmed = Path.GetRelativePath(repoRoot, trimmed);
            }
            catch
            {
            }
        }

        var norm = trimmed.Replace('\\', '/');
        while (norm.StartsWith("./", StringComparison.Ordinal))
        {
            norm = norm[2..];
        }

        return norm.TrimStart('/');
    }

    private static void TryParseHunkHeader(string header, out int oldLine, out int newLine)
    {
        oldLine = 1;
        newLine = 1;
        var parts = header.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        foreach (var part in parts)
        {
            if (part.StartsWith('-') && part.Length > 1)
            {
                var numPart = part[1..].Split(',')[0];
                if (int.TryParse(numPart, out var parsedOld))
                {
                    oldLine = parsedOld;
                }
            }
            else if (part.StartsWith('+') && part.Length > 1)
            {
                var numPart = part[1..].Split(',')[0];
                if (int.TryParse(numPart, out var parsedNew))
                {
                    newLine = parsedNew;
                }
            }
        }
    }

    private static void MergeNumstat(
        Dictionary<string, (int Added, int Removed)> target,
        Dictionary<string, (int Added, int Removed)> source)
    {
        foreach (var (key, value) in source)
        {
            if (target.TryGetValue(key, out var existing))
            {
                target[key] = (existing.Added + value.Added, existing.Removed + value.Removed);
            }
            else
            {
                target[key] = value;
            }
        }
    }

    private static string UnquoteGitPath(string path)
    {
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"')
        {
            return path[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\");
        }

        return path;
    }

    private static int CountTextLinesSafe(string fullPath)
    {
        try
        {
            if (!File.Exists(fullPath))
            {
                return 0;
            }

            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            if (stream.Length == 0 || stream.Length > MaxUntrackedBytes)
            {
                return 0;
            }

            var buffer = new byte[stream.Length];
            var read = stream.Read(buffer, 0, buffer.Length);
            if (Array.IndexOf(buffer, (byte)0, 0, read) >= 0)
            {
                return 0;
            }

            var count = 1;
            for (var i = 0; i < read; i++)
            {
                if (buffer[i] == (byte)'\n')
                {
                    count++;
                }
            }

            if (read > 0 && buffer[read - 1] == (byte)'\n')
            {
                count--;
            }

            return Math.Max(0, count);
        }
        catch
        {
            return 0;
        }
    }

    private readonly record struct GitCommandResult(bool Success, string StdOut, string StdErr);

    private static async Task<GitCommandResult> RunGitAsync(
        string workingDirectory,
        IReadOnlyList<string> args,
        CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(GitTimeout);

        var psi = new ProcessStartInfo
        {
            FileName = "git",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        Process? process = null;
        try
        {
            process = Process.Start(psi);
            if (process is null)
            {
                return new GitCommandResult(false, string.Empty, "Failed to start git.");
            }

            var outTask = process.StandardOutput.ReadToEndAsync(cts.Token);
            var errTask = process.StandardError.ReadToEndAsync(cts.Token);
            await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            var stdOut = await outTask.ConfigureAwait(false);
            var stdErr = await errTask.ConfigureAwait(false);
            return new GitCommandResult(process.ExitCode == 0, stdOut, stdErr);
        }
        catch (Exception ex)
        {
            if (process is not null)
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(entireProcessTree: true);
                    }
                }
                catch
                {
                }
            }

            return new GitCommandResult(false, string.Empty, ex.Message);
        }
        finally
        {
            process?.Dispose();
        }
    }
}
