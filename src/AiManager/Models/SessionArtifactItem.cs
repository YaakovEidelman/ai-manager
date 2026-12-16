using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.Models;

public enum ArtifactKind
{
    Plan,
    Markdown,
    WebArtifact,
    Image,
    Html,
    Code,
    Data,
    Attachment,
    File
}

public sealed partial class SessionArtifactItem : ObservableObject
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required ArtifactKind Kind { get; init; }
    public required string CategoryLabel { get; init; }
    public required string SourceLabel { get; init; }
    public string? FilePath { get; init; }
    public required string DisplayPath { get; init; }
    public string? MediaType { get; init; }
    public string? Base64Data { get; init; }
    public string? Url { get; init; }
    public string Content { get; init; } = string.Empty;
    public bool IsTruncated { get; init; }
    public bool IsBinary { get; init; }
    public bool ExistsOnDisk { get; init; }
    public long? FileSizeBytes { get; init; }
    public int LineCount { get; init; }
    public bool IsAccentBadge { get; init; }
    public DateTimeOffset? LastUpdatedUtc { get; init; }

    [ObservableProperty]
    private bool _isSelected;

    public bool HasFilePath => !string.IsNullOrWhiteSpace(FilePath);
    public bool HasUrl => !string.IsNullOrWhiteSpace(Url);
    public bool HasFileOrUrl => HasFilePath || HasUrl;
    public string CopyPathValue => HasFilePath ? FilePath! : (Url ?? DisplayPath);
    public bool HasBase64Image => !string.IsNullOrWhiteSpace(Base64Data);
    public bool IsImageArtifact => Kind == ArtifactKind.Image && (HasBase64Image || (HasFilePath && ExistsOnDisk));
    public bool HasTextContent => !string.IsNullOrWhiteSpace(Content);
    public bool IsMarkdownRenderable => (Kind == ArtifactKind.Plan || Kind == ArtifactKind.Markdown) && HasTextContent;
    public bool IsWebRenderable => Kind == ArtifactKind.WebArtifact || (Kind == ArtifactKind.Html && (HasTextContent || (HasFilePath && ExistsOnDisk)));
    public bool CanToggleRawView => IsMarkdownRenderable || (Kind == ArtifactKind.Html && HasTextContent);
    public bool CanRevealInFolder => HasFilePath && ExistsOnDisk;

    public string FilterGroup => Kind switch
    {
        ArtifactKind.Plan or ArtifactKind.Markdown => "docs",
        ArtifactKind.WebArtifact or ArtifactKind.Html => "web",
        ArtifactKind.Image => "images",
        ArtifactKind.Code or ArtifactKind.Data => "code",
        _ => "other"
    };

    public string DetailHeader => Title;

    public string MetaSummary
    {
        get
        {
            var parts = new List<string> { SourceLabel };
            if (Kind == ArtifactKind.WebArtifact)
            {
                parts.Add("live artifact");
            }
            else if (Kind == ArtifactKind.Image)
            {
                if (!string.IsNullOrWhiteSpace(MediaType))
                {
                    parts.Add(MediaType);
                }

                if (FileSizeBytes is > 0)
                {
                    parts.Add(FormatSize(FileSizeBytes.Value));
                }
                else if (HasFilePath && !ExistsOnDisk)
                {
                    parts.Add("not on disk");
                }
            }
            else if (IsBinary)
            {
                parts.Add("binary");
                if (FileSizeBytes is > 0)
                {
                    parts.Add(FormatSize(FileSizeBytes.Value));
                }
            }
            else if (HasTextContent)
            {
                if (LineCount > 0)
                {
                    parts.Add(LineCount == 1 ? "1 line" : $"{LineCount} lines");
                }

                if (FileSizeBytes is > 0)
                {
                    parts.Add(FormatSize(FileSizeBytes.Value));
                }

                if (IsTruncated)
                {
                    parts.Add("truncated");
                }
            }
            else if (HasFilePath && !ExistsOnDisk)
            {
                parts.Add("not on disk");
            }
            else if (!string.IsNullOrWhiteSpace(Url))
            {
                parts.Add("link");
            }

            return string.Join(" · ", parts);
        }
    }

    private static string FormatSize(long bytes)
    {
        if (bytes >= 1024 * 1024)
        {
            return $"{bytes / (1024.0 * 1024.0):0.#} MB";
        }

        if (bytes >= 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }

        return $"{bytes} B";
    }
}
