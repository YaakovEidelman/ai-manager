using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.Models;

public sealed partial class QueuedMessageItem : ObservableObject
{
    public required string Id { get; init; }
    public required string Text { get; init; }
    public string? SlashDescription { get; init; }

    public string PreviewText => BuildPreview(Text);

    public Func<QueuedMessageItem, Task>? SendNowCallback { get; set; }
    public Action<QueuedMessageItem>? RemoveCallback { get; set; }

    [RelayCommand]
    private Task SendNowAsync() => SendNowCallback?.Invoke(this) ?? Task.CompletedTask;

    [RelayCommand]
    private void Remove() => RemoveCallback?.Invoke(this);

    private static string BuildPreview(string text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return string.Empty;
        }

        var sb = new StringBuilder(Math.Min(text.Length, 120));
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
                if (sb.Length >= 112)
                {
                    sb.Append('\u2026');
                    break;
                }
            }
        }

        return sb.ToString().TrimEnd();
    }
}
