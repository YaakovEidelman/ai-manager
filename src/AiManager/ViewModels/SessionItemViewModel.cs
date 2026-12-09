using AiManager.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.ViewModels;

public sealed partial class SessionItemViewModel : ObservableObject
{
    public SessionItemViewModel(DiscoveredSession session, bool isOpenInSidebar)
    {
        Session = session;
        _isOpenInSidebar = isOpenInSidebar;
    }

    public DiscoveredSession Session { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusBadge))]
    [NotifyPropertyChangedFor(nameof(HasStatusBadge))]
    private bool _isOpenInSidebar;

    [ObservableProperty]
    private bool _isChecked;

    public string SessionId => Session.SessionId;
    public string WorkingDirectory => Session.WorkingDirectory ?? Session.ProjectFolderName;
    public string FolderShortName => GetFolderShortName(WorkingDirectory);
    public string? GitBranch => string.IsNullOrWhiteSpace(Session.GitBranch) || Session.GitBranch == "HEAD" ? null : Session.GitBranch;
    public bool IsArchived => Session.IsArchived;
    public bool HasRemoteCopy => !string.IsNullOrWhiteSpace(Session.BridgeSessionId);
    public string? BridgeSessionId => Session.BridgeSessionId;
    public DateTimeOffset ModifiedAtUtc => Session.ModifiedAtUtc;

    public string DisplayTitle
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Session.UserName))
            {
                return Session.UserName;
            }

            if (!string.IsNullOrWhiteSpace(Session.CustomTitle))
            {
                return Session.CustomTitle;
            }

            if (!string.IsNullOrWhiteSpace(Session.FirstPrompt))
            {
                return Session.FirstPrompt;
            }

            if (!string.IsNullOrWhiteSpace(Session.LastPrompt))
            {
                return Session.LastPrompt;
            }

            return SessionId.Length > 12 ? SessionId[..12] : SessionId;
        }
    }

    public string? Description => Session.UserDescription;

    public string PreviewText
    {
        get
        {
            if (!string.IsNullOrWhiteSpace(Session.UserDescription))
            {
                return Session.UserDescription;
            }

            if (!string.IsNullOrWhiteSpace(Session.LastPrompt) && Session.LastPrompt != DisplayTitle)
            {
                return Session.LastPrompt;
            }

            if (!string.IsNullOrWhiteSpace(Session.FirstPrompt) && Session.FirstPrompt != DisplayTitle)
            {
                return Session.FirstPrompt;
            }

            return string.Empty;
        }
    }

    public bool HasPreview => !string.IsNullOrWhiteSpace(PreviewText);

    public string ModifiedRelative => FormatRelativeTime(Session.ModifiedAtUtc);
    public string ModifiedFull => Session.ModifiedAtUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
    public string SizeDisplay => FormatBytes(Session.FileSizeBytes);

    public string StatusBadge => IsArchived ? "archived" : IsOpenInSidebar ? "open" : string.Empty;
    public bool HasStatusBadge => !string.IsNullOrEmpty(StatusBadge);

    public string MetaLine
    {
        get
        {
            var parts = new List<string> { FolderShortName };
            if (GitBranch is not null)
            {
                parts.Add(GitBranch);
            }

            parts.Add(ModifiedRelative);
            parts.Add(SizeDisplay);
            return string.Join(" · ", parts);
        }
    }

    public void UpdateSession(DiscoveredSession updated)
    {
        Session = updated;
        NotifyAllDisplayProperties();
    }

    public void UpdateMetadata(string? name, string? description)
    {
        Session.UserName = string.IsNullOrWhiteSpace(name) ? null : name.Trim();
        Session.UserDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        NotifyAllDisplayProperties();
    }

    private void NotifyAllDisplayProperties()
    {
        OnPropertyChanged(nameof(IsArchived));
        OnPropertyChanged(nameof(DisplayTitle));
        OnPropertyChanged(nameof(Description));
        OnPropertyChanged(nameof(PreviewText));
        OnPropertyChanged(nameof(HasPreview));
        OnPropertyChanged(nameof(StatusBadge));
        OnPropertyChanged(nameof(HasStatusBadge));
        OnPropertyChanged(nameof(MetaLine));
    }

    private static string GetFolderShortName(string path)
    {
        var trimmed = path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmed))
        {
            return path;
        }

        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }

    private static string FormatRelativeTime(DateTimeOffset utc)
    {
        var diff = DateTimeOffset.UtcNow - utc;
        if (diff.TotalMinutes < 1)
        {
            return "just now";
        }

        if (diff.TotalMinutes < 60)
        {
            return $"{(int)diff.TotalMinutes}m ago";
        }

        if (diff.TotalHours < 24)
        {
            return $"{(int)diff.TotalHours}h ago";
        }

        if (diff.TotalDays < 14)
        {
            return $"{(int)diff.TotalDays}d ago";
        }

        return utc.ToLocalTime().ToString("MMM d, yyyy");
    }

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }

        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }

        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }
}
