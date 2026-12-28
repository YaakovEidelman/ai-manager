using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class SideChatViewModel : ObservableObject, IAsyncDisposable
{
    private const string SideChatSystemPrompt =
        "You are answering a quick side question (/btw or Side Chat) in a separate window anchored to the user's main conversation. " +
        "Answer concisely and directly. Do not claim to have modified files or the main conversation.";

    private const string ReadOnlyToolList = "Read,Glob,Grep";

    private readonly AgentViewModel _parentAgent;
    private readonly Func<string?> _claudePathProvider;
    private readonly Func<IReadOnlyDictionary<string, string>?> _environmentProvider;
    private readonly Func<bool> _disableHooksProvider;
    private readonly Func<string> _whisperModelProvider;
    private readonly Func<bool> _voiceHoldModeProvider;
    private readonly Action<Action> _dispatchToUi;

    private ClaudeAgentProcess? _process;
    private string? _forkedFromSessionId;
    private bool _runningWithReadOnlyTools;
    private AssistantMessageItem? _streamingAssistantItem;
    private ToolActivityGroupItem? _activeToolGroup;
    private readonly SemaphoreSlim _sendLock = new(1, 1);
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasItems))]
    [NotifyPropertyChangedFor(nameof(IsEmpty))]
    private int _itemCount;

    [ObservableProperty]
    private string _inputText = string.Empty;

    [ObservableProperty]
    private bool _isWorking;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    private string? _errorMessage;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ModeButtonLabel))]
    [NotifyPropertyChangedFor(nameof(ModeTooltip))]
    private bool _allowReadOnlyTools;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingPermission))]
    private PermissionPromptItem? _pendingPermission;

    [ObservableProperty]
    private string _voiceButtonTooltip = "voice dictation";

    public SideChatViewModel(
        AgentViewModel parentAgent,
        IMicrophoneRecorder recorder,
        IVoiceTranscriptionService transcriber,
        Func<string?> claudePathProvider,
        Func<IReadOnlyDictionary<string, string>?> environmentProvider,
        Func<bool> disableHooksProvider,
        Func<string> whisperModelProvider,
        Func<bool> voiceHoldModeProvider,
        Action<Action>? dispatchToUi = null)
    {
        _parentAgent = parentAgent;
        _claudePathProvider = claudePathProvider;
        _environmentProvider = environmentProvider;
        _disableHooksProvider = disableHooksProvider;
        _whisperModelProvider = whisperModelProvider;
        _voiceHoldModeProvider = voiceHoldModeProvider;
        _dispatchToUi = dispatchToUi ?? DefaultDispatch;

        Voice = new VoiceDictationController(recorder, transcriber, _dispatchToUi);
        Voice.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is nameof(VoiceDictationController.IsRecording) or nameof(VoiceDictationController.IsActive))
            {
                OnPropertyChanged(nameof(IsVoiceActive));
            }
        };

        Items.CollectionChanged += (_, _) =>
        {
            ItemCount = Items.Count;
        };

        _parentAgent.PropertyChanged += OnParentAgentPropertyChanged;
    }

    public ObservableCollection<ConversationItem> Items { get; } = [];

    public VoiceDictationController Voice { get; }

    public AgentViewModel ParentAgent => _parentAgent;

    public string ParentAgentId => _parentAgent.Id;

    public string ParentAgentName => _parentAgent.Name;

    public string WorkingDirectory => _parentAgent.WorkingDirectory;

    public string? ForkedFromSessionId => _forkedFromSessionId;

    public bool HasItems => ItemCount > 0;

    public bool IsEmpty => ItemCount == 0;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);

    public bool HasPendingPermission => PendingPermission is not null;

    public bool IsVoiceActive => Voice.IsActive;

    public string ModeButtonLabel => AllowReadOnlyTools ? "read files: on" : "context only";

    public string ModeTooltip => AllowReadOnlyTools
        ? "Claude can read, glob, and grep files (never writes). Click to switch to fast context-only answers."
        : "Fast answers using only the forked conversation context (no tools). Click to allow read-only file inspection.";

    public string ContextHint => string.IsNullOrWhiteSpace(_parentAgent.SessionId)
        ? "fresh side context · won't affect main chat"
        : "forked context · won't affect main chat";

    public event Action? ScrollToBottomRequested;
    public event Action? VoiceDictationStarted;
    public event Action<string>? LiveVoiceTranscriptUpdated;
    public event Action? VoiceDictationCancelled;
    public event Action<string>? InsertTranscriptRequested;
    public event Action? FocusInputRequested;

    public void RefreshVoiceTooltip(string shortcutDisplay)
    {
        var hold = _voiceHoldModeProvider();
        var modeText = hold ? "hold" : "press";
        VoiceButtonTooltip = string.IsNullOrWhiteSpace(shortcutDisplay)
            ? "click to dictate"
            : $"{modeText} {shortcutDisplay} or click to dictate";
    }

    public string GetWhisperModelId() => _whisperModelProvider();

    public bool IsVoiceHoldMode() => _voiceHoldModeProvider();

    public string? GetVoiceContextPrompt() => _parentAgent.Name;

    [RelayCommand]
    public async Task SendMessageAsync(string? overrideText = null)
    {
        if (_disposed)
        {
            return;
        }

        var text = (overrideText ?? InputText).Trim();
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        if (overrideText is null)
        {
            InputText = string.Empty;
        }

        await _sendLock.WaitAsync().ConfigureAwait(false);
        try
        {
            _dispatchToUi(() =>
            {
                ErrorMessage = null;
                Items.Add(new UserMessageItem
                {
                    Text = text,
                    Timestamp = DateTimeOffset.UtcNow
                });
                _streamingAssistantItem = null;
                _activeToolGroup = null;
                IsWorking = true;
                ScrollToBottomRequested?.Invoke();
            });

            var process = await EnsureProcessStartedAsync().ConfigureAwait(false);
            if (process is null)
            {
                return;
            }

            await process.SendUserMessageAsync(text).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                IsWorking = false;
                ErrorMessage = ex.Message;
            });
        }
        finally
        {
            _sendLock.Release();
        }
    }

    [RelayCommand]
    public async Task InterruptAsync()
    {
        var process = _process;
        if (process is null || !process.IsRunning)
        {
            _dispatchToUi(() => IsWorking = false);
            return;
        }

        try
        {
            await process.SendInterruptAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() => ErrorMessage = ex.Message);
        }
    }

    [RelayCommand]
    public async Task ClearChatAsync()
    {
        await StopProcessAsync().ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            Items.Clear();
            ErrorMessage = null;
            PendingPermission = null;
            _streamingAssistantItem = null;
            _activeToolGroup = null;
            IsWorking = false;
            _forkedFromSessionId = null;
            OnPropertyChanged(nameof(ContextHint));
            FocusInputRequested?.Invoke();
        });
    }

    [RelayCommand]
    public async Task SyncWithMainChatAsync()
    {
        await StopProcessAsync().ConfigureAwait(false);
        _dispatchToUi(() =>
        {
            _forkedFromSessionId = null;
            PendingPermission = null;
            _streamingAssistantItem = null;
            _activeToolGroup = null;
            IsWorking = false;
            ErrorMessage = null;
            Items.Add(new UserMessageItem
            {
                Text = "synced with latest main chat context — next question will fork from here",
                IsSystemNotice = true,
                Timestamp = DateTimeOffset.UtcNow
            });
            OnPropertyChanged(nameof(ContextHint));
            ScrollToBottomRequested?.Invoke();
        });
    }

    [RelayCommand]
    public async Task ToggleReadOnlyToolsAsync()
    {
        AllowReadOnlyTools = !AllowReadOnlyTools;
        if (_process is not null)
        {
            await StopProcessAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                _forkedFromSessionId = null;
                IsWorking = false;
                PendingPermission = null;
                _streamingAssistantItem = null;
                _activeToolGroup = null;
                Items.Add(new UserMessageItem
                {
                    Text = AllowReadOnlyTools
                        ? "read-only file tools enabled (Read, Glob, Grep) — applies on next question"
                        : "context-only mode enabled (no tools) — applies on next question",
                    IsSystemNotice = true,
                    Timestamp = DateTimeOffset.UtcNow
                });
                ScrollToBottomRequested?.Invoke();
            });
        }
    }

    [RelayCommand]
    public async Task ToggleVoiceAsync()
    {
        if (!Voice.IsActive)
        {
            VoiceDictationStarted?.Invoke();
        }

        await Voice.ToggleAsync(
            _whisperModelProvider(),
            _parentAgent.Name,
            transcript => LiveVoiceTranscriptUpdated?.Invoke(transcript),
            transcript => InsertTranscriptRequested?.Invoke(transcript),
            () => VoiceDictationCancelled?.Invoke()).ConfigureAwait(false);
    }

    [RelayCommand]
    public Task CancelVoiceAsync() => Voice.CancelAsync(() => VoiceDictationCancelled?.Invoke());

    [RelayCommand]
    public async Task AllowPendingPermissionAsync()
    {
        var prompt = PendingPermission;
        var process = _process;
        if (prompt is null || process is null)
        {
            return;
        }

        _dispatchToUi(() => PendingPermission = null);
        try
        {
            await process.SendPermissionAllowAsync(prompt, always: false).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                IsWorking = false;
                ErrorMessage = ex.Message;
            });
        }
    }

    [RelayCommand]
    public async Task DenyPendingPermissionAsync()
    {
        var prompt = PendingPermission;
        var process = _process;
        if (prompt is null || process is null)
        {
            return;
        }

        _dispatchToUi(() => PendingPermission = null);
        try
        {
            await process.SendPermissionDenyAsync(prompt, "Denied from side chat").ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _dispatchToUi(() =>
            {
                IsWorking = false;
                ErrorMessage = ex.Message;
            });
        }
    }

    private async Task<ClaudeAgentProcess?> EnsureProcessStartedAsync()
    {
        var desiredReadOnly = AllowReadOnlyTools;
        if (_process is { IsRunning: true } existing && _runningWithReadOnlyTools == desiredReadOnly)
        {
            return existing;
        }

        if (_process is not null)
        {
            await StopProcessAsync().ConfigureAwait(false);
        }

        var claudePath = _claudePathProvider();
        if (string.IsNullOrWhiteSpace(claudePath))
        {
            _dispatchToUi(() =>
            {
                IsWorking = false;
                ErrorMessage = "claude CLI not found on PATH";
            });
            return null;
        }

        var workDir = !string.IsNullOrWhiteSpace(_parentAgent.WorkingDirectory) &&
                      Directory.Exists(_parentAgent.WorkingDirectory)
            ? _parentAgent.WorkingDirectory
            : Environment.CurrentDirectory;

        var parentSessionId = _parentAgent.SessionId;
        var hasParentSession = !string.IsNullOrWhiteSpace(parentSessionId);
        var process = new ClaudeAgentProcess();
        process.EventReceived += OnClaudeEventReceived;
        process.Exited += OnClaudeProcessExited;

        _process = process;
        _forkedFromSessionId = parentSessionId;
        _runningWithReadOnlyTools = desiredReadOnly;

        try
        {
            await process.StartAsync(
                claudePath: claudePath,
                workingDirectory: workDir,
                resumeSessionId: hasParentSession ? parentSessionId : null,
                disableHooks: _disableHooksProvider(),
                forkSession: hasParentSession,
                permissionMode: desiredReadOnly ? "default" : null,
                extraEnvironment: _environmentProvider(),
                enableChrome: false,
                model: _parentAgent.ModelName,
                effortLevel: _parentAgent.EffortLevel,
                noSessionPersistence: true,
                appendSystemPrompt: SideChatSystemPrompt,
                tools: desiredReadOnly ? ReadOnlyToolList : string.Empty,
                allowedTools: desiredReadOnly ? ReadOnlyToolList : null).ConfigureAwait(false);

            if (_disposed)
            {
                process.EventReceived -= OnClaudeEventReceived;
                process.Exited -= OnClaudeProcessExited;
                if (ReferenceEquals(_process, process))
                {
                    _process = null;
                }

                await process.StopAsync().ConfigureAwait(false);
                await process.DisposeAsync().ConfigureAwait(false);
                return null;
            }

            return process;
        }
        catch (Exception ex)
        {
            process.EventReceived -= OnClaudeEventReceived;
            process.Exited -= OnClaudeProcessExited;
            _process = null;
            await process.DisposeAsync().ConfigureAwait(false);
            _dispatchToUi(() =>
            {
                IsWorking = false;
                ErrorMessage = ex.Message;
            });
            return null;
        }
    }

    private void OnClaudeEventReceived(ClaudeEvent ev)
    {
        _dispatchToUi(() => HandleEventOnUi(ev));
    }

    private void HandleEventOnUi(ClaudeEvent ev)
    {
        switch (ev)
        {
            case AssistantTextDeltaEvent delta when delta.ParentToolUseId is null:
                AppendAssistantDelta(delta.DeltaText, delta.Timestamp);
                break;

            case AssistantTextEvent text when text.ParentToolUseId is null:
                SetOrAppendAssistantText(text.Text, text.Timestamp);
                break;

            case ToolUseEvent tool when tool.Entry.ParentToolUseId is null:
                AddToolEntry(tool.Entry, tool.Timestamp);
                break;

            case ToolResultEvent result when result.ParentToolUseId is null:
                _activeToolGroup?.MarkCompleted(result.ToolUseId, result.IsError, result.Preview);
                break;

            case PermissionControlRequestEvent perm:
                PendingPermission = perm.Prompt;
                ScrollToBottomRequested?.Invoke();
                break;

            case TurnResultEvent turn:
                if (_streamingAssistantItem is not null)
                {
                    _streamingAssistantItem.IsStreaming = false;
                    _streamingAssistantItem.LastUpdatedUtc = DateTimeOffset.UtcNow;
                }

                if (turn.IsError && !string.IsNullOrWhiteSpace(turn.ResultText))
                {
                    ErrorMessage = turn.ResultText;
                }

                PendingPermission = null;
                IsWorking = false;
                _streamingAssistantItem = null;
                _activeToolGroup = null;
                ScrollToBottomRequested?.Invoke();
                break;
        }
    }

    private void AppendAssistantDelta(string deltaText, DateTimeOffset timestamp)
    {
        if (string.IsNullOrEmpty(deltaText))
        {
            return;
        }

        if (_streamingAssistantItem is null)
        {
            _activeToolGroup = null;
            _streamingAssistantItem = new AssistantMessageItem
            {
                Markdown = deltaText,
                IsStreaming = true,
                IsLiveReveal = true,
                LastUpdatedUtc = DateTimeOffset.UtcNow,
                Timestamp = timestamp
            };
            Items.Add(_streamingAssistantItem);
        }
        else
        {
            _streamingAssistantItem.Markdown += deltaText;
            _streamingAssistantItem.LastUpdatedUtc = DateTimeOffset.UtcNow;
        }

        ScrollToBottomRequested?.Invoke();
    }

    private void SetOrAppendAssistantText(string fullText, DateTimeOffset timestamp)
    {
        if (string.IsNullOrWhiteSpace(fullText))
        {
            return;
        }

        if (_streamingAssistantItem is null)
        {
            _activeToolGroup = null;
            _streamingAssistantItem = new AssistantMessageItem
            {
                Markdown = fullText,
                IsStreaming = false,
                IsLiveReveal = false,
                LastUpdatedUtc = DateTimeOffset.UtcNow,
                Timestamp = timestamp
            };
            Items.Add(_streamingAssistantItem);
        }
        else if (fullText.Length >= _streamingAssistantItem.Markdown.Length)
        {
            _streamingAssistantItem.Markdown = fullText;
            _streamingAssistantItem.IsStreaming = false;
            _streamingAssistantItem.LastUpdatedUtc = DateTimeOffset.UtcNow;
        }

        ScrollToBottomRequested?.Invoke();
    }

    private void AddToolEntry(ToolCallEntry entry, DateTimeOffset timestamp)
    {
        if (_activeToolGroup is null)
        {
            _streamingAssistantItem = null;
            _activeToolGroup = new ToolActivityGroupItem
            {
                Timestamp = timestamp
            };
            Items.Add(_activeToolGroup);
        }

        _activeToolGroup.AddOrUpdateEntry(entry);
        ScrollToBottomRequested?.Invoke();
    }

    private void OnClaudeProcessExited(int exitCode, string? stderr)
    {
        _dispatchToUi(() =>
        {
            IsWorking = false;
            PendingPermission = null;
            if (_streamingAssistantItem is not null)
            {
                _streamingAssistantItem.IsStreaming = false;
            }

            if (exitCode != 0 && !string.IsNullOrWhiteSpace(stderr) && string.IsNullOrWhiteSpace(ErrorMessage))
            {
                ErrorMessage = stderr.Trim().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).LastOrDefault();
            }
        });
    }

    private void OnParentAgentPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AgentViewModel.Name))
        {
            OnPropertyChanged(nameof(ParentAgentName));
        }
        else if (e.PropertyName == nameof(AgentViewModel.SessionId))
        {
            OnPropertyChanged(nameof(ContextHint));
        }
    }

    public async Task StopProcessAsync()
    {
        var process = Interlocked.Exchange(ref _process, null);
        if (process is null)
        {
            return;
        }

        process.EventReceived -= OnClaudeEventReceived;
        process.Exited -= OnClaudeProcessExited;
        try
        {
            await process.DisposeAsync().ConfigureAwait(false);
        }
        catch
        {
        }
    }

    private static void DefaultDispatch(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
        {
            action();
        }
        else
        {
            Dispatcher.UIThread.Post(action);
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _parentAgent.PropertyChanged -= OnParentAgentPropertyChanged;
        await Voice.DisposeAsync().ConfigureAwait(false);
        await StopProcessAsync().ConfigureAwait(false);
    }
}
