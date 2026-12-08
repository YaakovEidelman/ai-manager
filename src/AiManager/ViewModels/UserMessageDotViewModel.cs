using AiManager.Models;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.ViewModels;

public sealed partial class UserMessageDotViewModel : ObservableObject
{
    public UserMessageDotViewModel(int index, UserMessageItem message)
    {
        Index = index;
        Message = message;
        TooltipText = BuildTooltip(index, message.Text);
    }

    public int Index { get; }
    public UserMessageItem Message { get; }
    public string TooltipText { get; }

    [ObservableProperty]
    private bool _isActive;

    private static string BuildTooltip(int index, string text)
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

        return $"{index}. {clean}";
    }
}
