using System.Collections.ObjectModel;
using System.Text.Json;
using System.Text.RegularExpressions;
using AiManager.Models;

namespace AiManager.Services;

public sealed partial class TodoListTracker
{
    private readonly Dictionary<string, TodoListItem> _byTaskId = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, TodoListItem> _byToolUseId = new(StringComparer.Ordinal);
    private int _nextSyntheticId = 1;

    public ObservableCollection<TodoListItem> Items { get; } = [];

    public bool HasItems => Items.Count > 0;

    public bool HasIncomplete => Items.Any(i => !i.IsCompleted);

    public void Clear()
    {
        Items.Clear();
        _byTaskId.Clear();
        _byToolUseId.Clear();
        _nextSyntheticId = 1;
    }

    public void ApplyReplaced(IReadOnlyList<TodoItemSnapshot> todos)
    {
        Items.Clear();
        _byTaskId.Clear();
        _byToolUseId.Clear();
        _nextSyntheticId = 1;

        foreach (var snap in todos)
        {
            if (string.IsNullOrWhiteSpace(snap.Content))
            {
                continue;
            }

            var status = NormalizeStatus(snap.Status);
            if (status is "deleted" or "cancelled")
            {
                continue;
            }

            var id = string.IsNullOrWhiteSpace(snap.Id)
                ? (_nextSyntheticId++).ToString()
                : snap.Id.Trim();

            var item = new TodoListItem
            {
                Id = id,
                Content = snap.Content.Trim(),
                ActiveForm = string.IsNullOrWhiteSpace(snap.ActiveForm) ? null : snap.ActiveForm.Trim(),
                Status = status
            };

            Items.Add(item);
            _byTaskId[id] = item;
        }
    }

    public void ApplyTaskCreated(string toolUseId, string subject, string? activeForm)
    {
        if (string.IsNullOrWhiteSpace(subject))
        {
            return;
        }

        var id = (_nextSyntheticId++).ToString();
        while (_byTaskId.ContainsKey(id))
        {
            id = (_nextSyntheticId++).ToString();
        }

        var item = new TodoListItem
        {
            Id = id,
            Content = subject.Trim(),
            ActiveForm = string.IsNullOrWhiteSpace(activeForm) ? null : activeForm.Trim(),
            Status = "pending"
        };

        Items.Add(item);
        _byTaskId[id] = item;
        if (!string.IsNullOrWhiteSpace(toolUseId))
        {
            _byToolUseId[toolUseId] = item;
        }
    }

    public bool ApplyTaskCreateResult(string toolUseId, string? resultPreview)
    {
        if (string.IsNullOrWhiteSpace(toolUseId) ||
            !_byToolUseId.TryGetValue(toolUseId, out var item))
        {
            return false;
        }

        var realId = TryExtractTaskIdFromResult(resultPreview);
        if (string.IsNullOrWhiteSpace(realId))
        {
            return false;
        }

        if (string.Equals(item.Id, realId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (_byTaskId.TryGetValue(item.Id, out var mapped) && ReferenceEquals(mapped, item))
        {
            _byTaskId.Remove(item.Id);
        }

        item.Id = realId;
        _byTaskId[realId] = item;
        return true;
    }

    public bool ApplyTaskUpdated(string taskId, string? status, string? subject, string? activeForm)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return false;
        }

        var normalizedId = taskId.Trim().TrimStart('#');
        if (!_byTaskId.TryGetValue(normalizedId, out var item))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(status))
        {
            var normalizedStatus = NormalizeStatus(status);
            if (normalizedStatus is "deleted" or "cancelled")
            {
                _byTaskId.Remove(normalizedId);
                Items.Remove(item);
                return true;
            }

            item.Status = normalizedStatus;
        }

        if (!string.IsNullOrWhiteSpace(subject))
        {
            item.Content = subject.Trim();
        }

        if (!string.IsNullOrWhiteSpace(activeForm))
        {
            item.ActiveForm = activeForm.Trim();
        }

        return true;
    }

    public string GetProgressText()
    {
        if (Items.Count == 0)
        {
            return string.Empty;
        }

        var completed = Items.Count(i => i.IsCompleted);
        return $"{completed}/{Items.Count}";
    }

    public string GetActiveSummary()
    {
        var active = Items.FirstOrDefault(i => i.IsInProgress);
        if (active is not null)
        {
            return active.DisplayText;
        }

        var nextPending = Items.FirstOrDefault(i => i.IsPending);
        if (nextPending is not null)
        {
            return nextPending.Content;
        }

        return Items.Count > 0 ? "all done" : string.Empty;
    }

    private static string NormalizeStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return "pending";
        }

        return status.Trim().ToLowerInvariant() switch
        {
            "in_progress" or "in-progress" or "inprogress" or "working" or "active" => "in_progress",
            "completed" or "complete" or "done" => "completed",
            "deleted" or "removed" => "deleted",
            "cancelled" or "canceled" => "cancelled",
            _ => "pending"
        };
    }

    private static string? TryExtractTaskIdFromResult(string? preview)
    {
        if (string.IsNullOrWhiteSpace(preview))
        {
            return null;
        }

        var trimmed = preview.Trim();
        if (trimmed.StartsWith('{'))
        {
            try
            {
                using var doc = JsonDocument.Parse(trimmed);
                var root = doc.RootElement;
                if (root.ValueKind == JsonValueKind.Object)
                {
                    if (TryReadIdProp(root, "taskId", out var id) ||
                        TryReadIdProp(root, "task_id", out id) ||
                        TryReadIdProp(root, "id", out id))
                    {
                        return id;
                    }
                }
            }
            catch
            {
            }
        }

        var match = TaskIdPattern().Match(trimmed);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static bool TryReadIdProp(JsonElement obj, string name, out string value)
    {
        value = string.Empty;
        if (!obj.TryGetProperty(name, out var el))
        {
            return false;
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            var str = el.GetString()?.Trim().TrimStart('#');
            if (!string.IsNullOrWhiteSpace(str))
            {
                value = str;
                return true;
            }
        }
        else if (el.ValueKind == JsonValueKind.Number)
        {
            value = el.ToString();
            return true;
        }

        return false;
    }

    [GeneratedRegex(@"\bTask\s+#([A-Za-z0-9_-]+)\b", RegexOptions.IgnoreCase)]
    private static partial Regex TaskIdPattern();
}
