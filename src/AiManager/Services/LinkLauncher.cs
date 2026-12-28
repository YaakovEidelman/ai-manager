using System.Diagnostics;

namespace AiManager.Services;

public static class LinkLauncher
{
    public static bool TryResolveTarget(string? rawTarget, string? baseDirectory, out string launchTarget)
    {
        launchTarget = string.Empty;
        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            return false;
        }

        var candidate = rawTarget.Trim();
        if (candidate.Length >= 2 && candidate[0] == '<' && candidate[^1] == '>')
        {
            candidate = candidate[1..^1].Trim();
        }

        if (string.IsNullOrWhiteSpace(candidate))
        {
            return false;
        }

        if (candidate.StartsWith("www.", StringComparison.OrdinalIgnoreCase))
        {
            candidate = $"https://{candidate}";
        }

        if (Uri.TryCreate(candidate, UriKind.Absolute, out var uri))
        {
            if (uri.Scheme is "http" or "https" or "mailto")
            {
                launchTarget = uri.AbsoluteUri;
                return true;
            }

            if (uri.Scheme == "file")
            {
                if (candidate.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
                {
                    launchTarget = uri.AbsoluteUri;
                    return true;
                }
            }
            else
            {
                return false;
            }
        }

        var hashIdx = candidate.IndexOf('#');
        var pathPart = hashIdx >= 0 ? candidate[..hashIdx] : candidate;
        if (string.IsNullOrWhiteSpace(pathPart))
        {
            return false;
        }

        pathPart = PlatformPaths.ExpandHome(pathPart);
        try
        {
            var fullPath = Path.IsPathRooted(pathPart)
                ? Path.GetFullPath(pathPart)
                : (!string.IsNullOrWhiteSpace(baseDirectory)
                    ? Path.GetFullPath(Path.Combine(baseDirectory, pathPart))
                    : null);

            if (!string.IsNullOrWhiteSpace(fullPath) &&
                (File.Exists(fullPath) || Directory.Exists(fullPath)))
            {
                launchTarget = fullPath;
                return true;
            }
        }
        catch
        {
        }

        return false;
    }

    public static bool Open(string? rawTarget, string? baseDirectory = null)
    {
        if (!TryResolveTarget(rawTarget, baseDirectory, out var target))
        {
            return false;
        }

        try
        {
            if (OperatingSystem.IsWindows())
            {
                Process.Start(new ProcessStartInfo(target)
                {
                    UseShellExecute = true
                });
                return true;
            }

            var opener = OperatingSystem.IsMacOS() ? "open" : "xdg-open";
            var psi = new ProcessStartInfo(opener)
            {
                UseShellExecute = false
            };
            psi.ArgumentList.Add(target);
            Process.Start(psi);
            return true;
        }
        catch
        {
            return false;
        }
    }
}
