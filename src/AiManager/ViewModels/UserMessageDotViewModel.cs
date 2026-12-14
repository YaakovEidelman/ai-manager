using System.Text;
using AiManager.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.ViewModels;

public sealed partial class UserMessageDotViewModel : ObservableObject
{
    public const int GroupSize = 10;
    public const int MaxVisibleDots = 12;

    public UserMessageDotViewModel(int index, UserMessageItem message)
        : this(index, index, [message])
    {
    }

    public UserMessageDotViewModel(int dotIndex, int startMessageIndex, IReadOnlyList<UserMessageItem> messages)
    {
        Index = dotIndex;
        StartMessageIndex = startMessageIndex;
        EndMessageIndex = startMessageIndex + messages.Count - 1;
        Messages = messages;
        Message = messages[0];
        TooltipText = BuildTooltip(startMessageIndex, EndMessageIndex, messages);
    }

    public int Index { get; }
    public int StartMessageIndex { get; }
    public int EndMessageIndex { get; }
    public IReadOnlyList<UserMessageItem> Messages { get; }
    public UserMessageItem Message { get; }
    public bool IsMerged => Messages.Count > 1;
    public string RangeLabel => IsMerged ? $"{StartMessageIndex}\u2013{EndMessageIndex}" : StartMessageIndex.ToString();
    public string TooltipText { get; }

    [ObservableProperty]
    private bool _isActive;

    public static List<UserMessageDotViewModel> BuildDots(IEnumerable<ConversationItem> items, int maxDots = MaxVisibleDots)
    {
        var userMessages = new List<UserMessageItem>();
        foreach (var item in items)
        {
            if (item is UserMessageItem userMsg && !userMsg.IsSystemNotice)
            {
                userMessages.Add(userMsg);
            }
        }

        var count = userMessages.Count;
        var result = new List<UserMessageDotViewModel>();
        if (count == 0)
        {
            return result;
        }

        var cap = Math.Max(1, maxDots);
        if (count <= GroupSize && count <= cap)
        {
            for (var i = 0; i < count; i++)
            {
                result.Add(new UserMessageDotViewModel(i + 1, userMessages[i]));
            }

            return result;
        }

        var chunkSize = GroupSize;
        while ((count + chunkSize - 1) / chunkSize > cap)
        {
            chunkSize += GroupSize;
        }

        if (chunkSize == GroupSize)
        {
            var fullGroups = count / GroupSize;
            var remainder = count % GroupSize;
            if (remainder > 0 && fullGroups + remainder <= cap)
            {
                var dotIdx = 1;
                for (var g = 0; g < fullGroups; g++)
                {
                    var start = g * GroupSize;
                    var slice = userMessages.GetRange(start, GroupSize);
                    result.Add(new UserMessageDotViewModel(dotIdx++, start + 1, slice));
                }

                for (var r = fullGroups * GroupSize; r < count; r++)
                {
                    var slice = userMessages.GetRange(r, 1);
                    result.Add(new UserMessageDotViewModel(dotIdx++, r + 1, slice));
                }

                return result;
            }
        }

        var index = 1;
        for (var start = 0; start < count; start += chunkSize)
        {
            var sliceCount = Math.Min(chunkSize, count - start);
            var slice = userMessages.GetRange(start, sliceCount);
            result.Add(new UserMessageDotViewModel(index++, start + 1, slice));
        }

        return result;
    }

    public static string FormatPreview(int messageNumber, string text)
    {
        return $"{messageNumber}. {CleanPreview(text)}";
    }

    private static string BuildTooltip(int startIndex, int endIndex, IReadOnlyList<UserMessageItem> messages)
    {
        if (messages.Count == 1)
        {
            return FormatPreview(startIndex, messages[0].Text);
        }

        var sb = new StringBuilder();
        sb.AppendLine($"{startIndex}\u2013{endIndex} ({messages.Count} messages)");
        var previewLimit = Math.Min(6, messages.Count);
        for (var i = 0; i < previewLimit; i++)
        {
            sb.AppendLine(FormatPreview(startIndex + i, messages[i].Text));
        }

        if (messages.Count > previewLimit)
        {
            sb.Append($"\u2026 +{messages.Count - previewLimit} more");
        }

        return sb.ToString().TrimEnd();
    }

    private static string CleanPreview(string text)
    {
        var clean = text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
        while (clean.Contains("  ", StringComparison.Ordinal))
        {
            clean = clean.Replace("  ", " ", StringComparison.Ordinal);
        }

        if (clean.Length > 72)
        {
            clean = clean[..71] + "\u2026";
        }

        return clean;
    }
}
