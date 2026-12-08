using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.ViewModels;

public sealed partial class AgentViewModel : ObservableObject
{
    private readonly ConversationBuilder _builder = new();
    private readonly Action<Action> _dispatch;
    private readonly Action<AgentViewModel> _onChanged;
    private readonly Action<List<SlashCommandInfo>> _onSlashCommands;
    private ClaudeAgentProcess? _process;
    private bool _stoppingIntentional;

    public AgentViewModel(
        AgentRecord record,
        Action<AgentViewModel> onChanged,
        Action<List<SlashCommandInfo>> onSlashCommands,
        Action<Action>? dispatch = null)
    {
        Record = record;
        _onChanged = onChanged;
        _onSlashCommands = onSlashCommands;
        _dispatch = dispatch ?? (action => Dispatcher.UIThread.Post(action));
        _name = record.Name;
        _description = record.Description;
        _sessionId = record.SessionId;
        _status = record.Status == AgentStatus.Working ? AgentStatus.Done : record.Status;
    }

    public AgentRecord Record { get; }
    public string Id => Record.Id;
    public string WorkingDirectory => Record.WorkingDirectory;
    public string FolderShortName => GetFolderShortName(Record.WorkingDirectory);

    public ObservableCollection<ConversationItem> Items { get; } = [];

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasDescription))]
    private string? _description;

    public bool HasDescription => !string.IsNullOrWhiteSpace(Description);

    [ObservableProperty]
    private string? _sessionId;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusSymbol))]
    [NotifyPropertyChangedFor(nameof(IsNeedsYou))]
    [NotifyPropertyChangedFor(nameof(IsWorking))]
    [NotifyPropertyChangedFor(nameof(IsDone))]
    private AgentStatus _status;

    [ObservableProperty]
    private PermissionPromptItem? _pendingPermission;

    [ObservableProperty]
    private bool _isInExternalTerminal;

    [ObservableProperty]
    private string? _errorMessage;

    [ObservableProperty]
    private bool _isSelected;

    public string StatusSymbol => Status switch
    {
        AgentStatus.NeedsYou => "\u25cf",
        AgentStatus.Working => "\u25d0",
        _ => "\u2713"
    };

    public bool IsNeedsYou => Status == AgentStatus.NeedsYou;
    public bool IsWorking => Status == AgentStatus.Working;
    public bool IsDone => Status == AgentStatus.Done;

    public event Action? ConversationUpdated;

    public void LoadTranscriptFromDisk()
    {
        if (string.IsNullOrWhiteSpace(SessionId))
        {
            return;
        }

        var path = PlatformPaths.FindTranscriptPath(WorkingDirectory, SessionId);
        if (path is null)
        {
            return;
        }

        TranscriptLoader.LoadFromFile(path, Items, _builder);
        ConversationUpdated?.Invoke();
    }

    public async Task EnsureProcessStartedAsync(string claudePath)
    {
        if (_process is { IsRunning: true })
        {
            return;
        }

        if (!Directory.Exists(WorkingDirectory))
        {
            throw new DirectoryNotFoundException($"Directory not found: {WorkingDirectory}");
        }

        _stoppingIntentional = false;
        var proc = new ClaudeAgentProcess();
        proc.EventReceived += HandleClaudeEvent;
        proc.Exited += HandleProcessExited;
        _process = proc;

        await proc.StartAsync(claudePath, WorkingDirectory, SessionId);
    }

    public async Task SendMessageAsync(string text, string? claudePath)
    {
        var trimmed = text.Trim();
        if (string.IsNullOrEmpty(trimmed))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(claudePath))
        {
            ErrorMessage = "claude CLI not found on PATH";
            Status = AgentStatus.NeedsYou;
            SyncRecord();
            return;
        }

        if (IsInExternalTerminal)
        {
            IsInExternalTerminal = false;
            LoadTranscriptFromDisk();
        }

        ErrorMessage = null;
        Items.Add(new UserMessageItem
        {
            Text = trimmed,
            Timestamp = DateTimeOffset.UtcNow
        });
        ConversationUpdated?.Invoke();

        Status = AgentStatus.Working;
        SyncRecord();

        try
        {
            await EnsureProcessStartedAsync(claudePath);
            if (_process is not null)
            {
                await _process.SendUserMessageAsync(trimmed);
            }
        }
        catch (Exception ex)
        {
            ErrorMessage = ex.Message;
            Status = AgentStatus.NeedsYou;
            SyncRecord();
        }
    }

    public async Task RespondPermissionAsync(PermissionPromptItem prompt, bool allow, bool always)
    {
        if (prompt.IsResolved)
        {
            return;
        }

        prompt.IsResolved = true;
        prompt.ResolutionText = allow ? (always ? "always allowed" : "allowed") : "denied";

        if (ReferenceEquals(PendingPermission, prompt))
        {
            PendingPermission = null;
        }

        Status = AgentStatus.Working;
        SyncRecord();

        if (_process is not null && _process.IsRunning)
        {
            try
            {
                if (allow)
                {
                    await _process.SendPermissionAllowAsync(prompt, always);
                }
                else
                {
                    await _process.SendPermissionDenyAsync(prompt);
                }
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        }
    }

    public async Task InterruptAsync()
    {
        if (_process is { IsRunning: true } && Status == AgentStatus.Working)
        {
            try
            {
                await _process.SendInterruptAsync();
            }
            catch (Exception ex)
            {
                ErrorMessage = ex.Message;
            }
        }
    }

    public async Task StopProcessAsync()
    {
        var proc = _process;
        if (proc is null)
        {
            return;
        }

        _stoppingIntentional = true;
        _process = null;
        proc.EventReceived -= HandleClaudeEvent;
        proc.Exited -= HandleProcessExited;
        await proc.StopAsync();
        await proc.DisposeAsync();
    }

    public void UpdateDetails(string name, string? description)
    {
        var cleanName = string.IsNullOrWhiteSpace(name) ? Name : name.Trim();
        var cleanDesc = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        Name = cleanName;
        Description = cleanDesc;
        Record.Name = cleanName;
        Record.Description = cleanDesc;
        SyncRecord();
    }

    public void SetAllToolGroupsExpanded(bool expanded)
    {
        foreach (var item in Items)
        {
            if (item is ToolActivityGroupItem group)
            {
                group.IsExpanded = expanded;
            }
        }
    }

    private void HandleClaudeEvent(ClaudeEvent ev)
    {
        _dispatch(() =>
        {
            switch (ev)
            {
                case SessionInitEvent initEv:
                    if (!string.IsNullOrWhiteSpace(initEv.SessionId) && SessionId != initEv.SessionId)
                    {
                        SessionId = initEv.SessionId;
                        SyncRecord();
                    }
                    break;

                case InitControlResponseEvent ctrlEv:
                    if (ctrlEv.Commands.Count > 0)
                    {
                        _onSlashCommands(ctrlEv.Commands);
                    }
                    break;

                case PermissionControlRequestEvent permEv:
                    permEv.Prompt.RespondCallback = RespondPermissionAsync;
                    _builder.Apply(Items, permEv);
                    PendingPermission = permEv.Prompt;
                    Status = AgentStatus.NeedsYou;
                    SyncRecord();
                    ConversationUpdated?.Invoke();
                    break;

                case TurnResultEvent resEv:
                    if (!string.IsNullOrWhiteSpace(resEv.SessionId) && SessionId != resEv.SessionId)
                    {
                        SessionId = resEv.SessionId;
                    }

                    PendingPermission = null;
                    if (resEv.IsError && resEv.TerminalReason != "aborted_streaming")
                    {
                        ErrorMessage = string.IsNullOrWhiteSpace(resEv.ResultText)
                            ? "Turn ended with an error"
                            : resEv.ResultText;
                        Status = AgentStatus.NeedsYou;
                    }
                    else
                    {
                        ErrorMessage = null;
                        Status = AgentStatus.Done;
                    }

                    SyncRecord();
                    ConversationUpdated?.Invoke();
                    break;

                default:
                    _builder.Apply(Items, ev);
                    ConversationUpdated?.Invoke();
                    break;
            }
        });
    }

    private void HandleProcessExited(int exitCode, string? stderr)
    {
        _dispatch(() =>
        {
            if (_stoppingIntentional)
            {
                return;
            }

            _process = null;
            if (Status == AgentStatus.Working)
            {
                ErrorMessage = !string.IsNullOrWhiteSpace(stderr)
                    ? stderr.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim()
                    : $"claude exited with code {exitCode}";
                Status = AgentStatus.NeedsYou;
                SyncRecord();
            }
        });
    }

    private void SyncRecord()
    {
        Record.SessionId = SessionId;
        Record.Status = Status;
        Record.UpdatedAtUtc = DateTimeOffset.UtcNow;
        _onChanged(this);
    }

    private static string GetFolderShortName(string workingDirectory)
    {
        var trimmed = workingDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (string.IsNullOrEmpty(trimmed))
        {
            return workingDirectory;
        }

        var name = Path.GetFileName(trimmed);
        return string.IsNullOrEmpty(name) ? trimmed : name;
    }
}
