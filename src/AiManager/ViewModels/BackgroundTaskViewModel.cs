using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class BackgroundTaskViewModel : ObservableObject
{
    private readonly Func<string, Task>? _onStop;

    public BackgroundTaskViewModel(
        string taskId,
        string? toolUseId,
        string taskType,
        string description,
        string? command,
        string? outputFile,
        DateTimeOffset startedAtUtc,
        Func<string, Task>? onStop)
    {
        TaskId = taskId;
        ToolUseId = toolUseId;
        _taskType = taskType;
        _description = description;
        _command = command;
        _outputFile = outputFile;
        StartedAtUtc = startedAtUtc;
        _onStop = onStop;
    }

    public string TaskId { get; }
    public string? ToolUseId { get; set; }
    public string? SessionId { get; set; }
    public DateTimeOffset StartedAtUtc { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(KindLabel))]
    [NotifyPropertyChangedFor(nameof(TerminalHeaderLine))]
    private string _taskType;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    [NotifyPropertyChangedFor(nameof(PromptLine))]
    private string _description;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasCommand))]
    [NotifyPropertyChangedFor(nameof(TabTitle))]
    [NotifyPropertyChangedFor(nameof(PromptLine))]
    private string? _command;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsRunning))]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    [NotifyPropertyChangedFor(nameof(StatusLabel))]
    [NotifyPropertyChangedFor(nameof(TerminalHeaderLine))]
    private string _status = "running";

    [ObservableProperty]
    private bool _isSelected;

    [ObservableProperty]
    private string? _summary;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputFile))]
    private string? _outputFile;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ExpandGlyph))]
    private bool _isExpanded;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasOutputPreview))]
    private string? _outputPreview;

    public string KindLabel => TaskType.Contains("monitor", StringComparison.OrdinalIgnoreCase)
        ? "monitor"
        : "shell";

    public bool IsRunning => string.Equals(Status, "running", StringComparison.OrdinalIgnoreCase);

    public string StatusSymbol => Status.ToLowerInvariant() switch
    {
        "running" => "\u25d0",
        "completed" => "\u2713",
        "failed" => "\u00d7",
        "stopped" or "killed" => "\u25a0",
        _ => "\u25d0"
    };

    public string StatusLabel => Status.ToLowerInvariant() switch
    {
        "running" => "running",
        "completed" => "completed",
        "failed" => "failed",
        "stopped" or "killed" => "stopped",
        _ => Status.ToLowerInvariant()
    };

    public string StartedDisplay => StartedAtUtc.ToLocalTime().ToString("HH:mm:ss");
    public string PromptLine => !string.IsNullOrWhiteSpace(Command) ? $"$ {Command}" : $"$ {Description}";
    public string TerminalHeaderLine => $"[{KindLabel} \u00b7 {StatusLabel} \u00b7 {StartedDisplay}]";

    public string TabTitle
    {
        get
        {
            var raw = !string.IsNullOrWhiteSpace(Description)
                ? Description
                : !string.IsNullOrWhiteSpace(Command)
                    ? Command
                    : KindLabel;
            var clean = raw.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Trim();
            return clean.Length <= 28 ? clean : clean[..27] + "\u2026";
        }
    }

    public string ExpandGlyph => IsExpanded ? "\u25be" : "\u25b8";
    public bool HasCommand => !string.IsNullOrWhiteSpace(Command);
    public bool HasOutputFile => !string.IsNullOrWhiteSpace(OutputFile);
    public bool HasOutputPreview => !string.IsNullOrWhiteSpace(OutputPreview);

    [RelayCommand]
    public void ToggleExpanded()
    {
        IsExpanded = !IsExpanded;
        if (IsExpanded)
        {
            RefreshOutput();
        }
    }

    [RelayCommand]
    public void RefreshOutput()
    {
        if (string.IsNullOrWhiteSpace(OutputFile) || !File.Exists(OutputFile))
        {
            var located = TryLocateTaskOutputFile(SessionId, TaskId);
            if (!string.IsNullOrWhiteSpace(located))
            {
                OutputFile = located;
            }
        }

        if (!string.IsNullOrWhiteSpace(OutputFile) && File.Exists(OutputFile))
        {
            OutputPreview = ReadTail(OutputFile, 64 * 1024);
            return;
        }

        if (!string.IsNullOrWhiteSpace(Summary))
        {
            OutputPreview = Summary;
        }
    }

    private static string? TryLocateTaskOutputFile(string? sessionId, string taskId)
    {
        if (string.IsNullOrWhiteSpace(taskId))
        {
            return null;
        }

        try
        {
            var tempRoot = Path.GetTempPath();
            var candidateRoots = new List<string>();
            var defaultClaudeDir = Path.Combine(tempRoot, "claude");
            if (Directory.Exists(defaultClaudeDir))
            {
                candidateRoots.Add(defaultClaudeDir);
            }

            foreach (var dir in Directory.EnumerateDirectories(tempRoot, "claude-*", SearchOption.TopDirectoryOnly))
            {
                candidateRoots.Add(dir);
            }

            var fileName = $"{taskId}.output";
            foreach (var root in candidateRoots)
            {
                foreach (var hashDir in Directory.EnumerateDirectories(root))
                {
                    if (!string.IsNullOrWhiteSpace(sessionId))
                    {
                        var direct = Path.Combine(hashDir, sessionId, "tasks", fileName);
                        if (File.Exists(direct))
                        {
                            return direct;
                        }
                    }
                    else
                    {
                        foreach (var sessDir in Directory.EnumerateDirectories(hashDir))
                        {
                            var candidate = Path.Combine(sessDir, "tasks", fileName);
                            if (File.Exists(candidate))
                            {
                                return candidate;
                            }
                        }
                    }
                }
            }
        }
        catch
        {
        }

        return null;
    }

    [RelayCommand]
    private Task StopAsync()
    {
        return _onStop?.Invoke(TaskId) ?? Task.CompletedTask;
    }

    private static string? ReadTail(string path, int maxBytes)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var len = stream.Length;
            if (len == 0)
            {
                return "(no output yet)";
            }

            var seekPos = Math.Max(0, len - maxBytes);
            stream.Seek(seekPos, SeekOrigin.Begin);
            var count = (int)(len - seekPos);
            var buf = new byte[count];
            var total = 0;
            while (total < count)
            {
                var r = stream.Read(buf, total, count - total);
                if (r == 0)
                {
                    break;
                }

                total += r;
            }

            var text = Encoding.UTF8.GetString(buf, 0, total);
            if (seekPos > 0)
            {
                var nl = text.IndexOf('\n');
                if (nl >= 0 && nl + 1 < text.Length)
                {
                    text = text[(nl + 1)..];
                }
            }

            return text.TrimEnd();
        }
        catch
        {
            return null;
        }
    }
}
