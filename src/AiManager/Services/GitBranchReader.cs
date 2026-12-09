namespace AiManager.Services;

public static class GitBranchReader
{
    public static string? ReadBranch(string? workingDirectory)
    {
        if (string.IsNullOrWhiteSpace(workingDirectory))
        {
            return null;
        }

        try
        {
            var dir = new DirectoryInfo(workingDirectory);
            while (dir is not null && dir.Exists)
            {
                var dotGit = Path.Combine(dir.FullName, ".git");
                string? headPath = null;

                if (Directory.Exists(dotGit))
                {
                    headPath = Path.Combine(dotGit, "HEAD");
                }
                else if (File.Exists(dotGit))
                {
                    var content = File.ReadAllText(dotGit).Trim();
                    const string prefix = "gitdir:";
                    if (content.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                    {
                        var gitDir = content[prefix.Length..].Trim();
                        if (!Path.IsPathRooted(gitDir))
                        {
                            gitDir = Path.GetFullPath(Path.Combine(dir.FullName, gitDir));
                        }

                        headPath = Path.Combine(gitDir, "HEAD");
                    }
                }

                if (headPath is not null && File.Exists(headPath))
                {
                    return ParseHead(File.ReadAllText(headPath));
                }

                dir = dir.Parent;
            }
        }
        catch
        {
        }

        return null;
    }

    private static string? ParseHead(string rawHead)
    {
        var head = rawHead.Trim();
        if (string.IsNullOrEmpty(head))
        {
            return null;
        }

        const string refPrefix = "ref:";
        if (head.StartsWith(refPrefix, StringComparison.OrdinalIgnoreCase))
        {
            var target = head[refPrefix.Length..].Trim();
            const string headsPrefix = "refs/heads/";
            return target.StartsWith(headsPrefix, StringComparison.Ordinal)
                ? target[headsPrefix.Length..]
                : target;
        }

        if (head.Length >= 7 && IsHexString(head))
        {
            return head[..7];
        }

        return null;
    }

    private static bool IsHexString(string text)
    {
        foreach (var c in text)
        {
            var hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
            if (!hex)
            {
                return false;
            }
        }

        return true;
    }
}
