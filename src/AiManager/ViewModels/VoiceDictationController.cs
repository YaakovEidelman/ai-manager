using AiManager.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.ViewModels;

public sealed partial class VoiceDictationController : ObservableObject, IAsyncDisposable
{
    private readonly IMicrophoneRecorder _recorder;
    private readonly IVoiceTranscriptionService _transcriber;
    private readonly Action<Action> _dispatchToUi;
    private readonly TimeSpan _errorClearDelay;
    private readonly object _opLock = new();

    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _errorClearCts;
    private DispatcherTimer? _elapsedTimer;
    private DateTimeOffset _recordingStartedUtc;
    private string _activeModelId = WhisperVoiceService.DefaultModelId;
    private string? _activeContextPrompt;
    private bool _disposed;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(IsVoiceBannerVisible))]
    [NotifyPropertyChangedFor(nameof(ShowLevelBars))]
    private bool _isRecording;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(IsVoiceBannerVisible))]
    private bool _isTranscribing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsActive))]
    [NotifyPropertyChangedFor(nameof(IsVoiceBannerVisible))]
    private bool _isDownloadingModel;

    [ObservableProperty]
    private double _downloadProgress;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasError))]
    [NotifyPropertyChangedFor(nameof(IsVoiceBannerVisible))]
    private string? _errorText;

    [ObservableProperty]
    private string _elapsedText = "0:00";

    [ObservableProperty]
    private bool _isHoldMode;

    [ObservableProperty]
    private double _voiceBar1Height = 4;

    [ObservableProperty]
    private double _voiceBar2Height = 4;

    [ObservableProperty]
    private double _voiceBar3Height = 4;

    [ObservableProperty]
    private double _voiceBar4Height = 4;

    [ObservableProperty]
    private double _voiceBar5Height = 4;

    public VoiceDictationController(
        IMicrophoneRecorder recorder,
        IVoiceTranscriptionService transcriber,
        Action<Action>? dispatchToUi = null,
        TimeSpan? errorClearDelay = null)
    {
        _recorder = recorder;
        _transcriber = transcriber;
        _dispatchToUi = dispatchToUi ?? DefaultDispatch;
        _errorClearDelay = errorClearDelay ?? TimeSpan.FromSeconds(4);
        _recorder.LevelChanged += OnRecorderLevelChanged;
    }

    public bool IsActive => IsRecording || IsTranscribing || IsDownloadingModel;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool IsVoiceBannerVisible => IsActive || HasError;

    public bool ShowLevelBars => IsRecording;

    public static (string NewText, int NewCaretIndex) InsertTranscriptAtCaret(
        string currentText,
        int caretIndex,
        string transcript)
    {
        var clean = transcript?.Trim() ?? string.Empty;
        if (clean.Length == 0)
        {
            var safe = Math.Clamp(caretIndex, 0, currentText?.Length ?? 0);
            return (currentText ?? string.Empty, safe);
        }

        var existing = currentText ?? string.Empty;
        var pos = Math.Clamp(caretIndex, 0, existing.Length);
        var before = existing[..pos];
        var after = existing[pos..];

        var needsLeadingSpace = before.Length > 0 && !char.IsWhiteSpace(before[^1]);
        var needsTrailingSpace = after.Length > 0 && !char.IsWhiteSpace(after[0]);

        var insert = (needsLeadingSpace ? " " : string.Empty) + clean + (needsTrailingSpace ? " " : string.Empty);
        var newText = before + insert + after;
        var newCaret = before.Length + insert.Length - (needsTrailingSpace ? 1 : 0);
        return (newText, newCaret);
    }

    public async Task ToggleAsync(string modelId, string? contextPrompt, Action<string> onTranscribed)
    {
        if (IsRecording)
        {
            await StopAndTranscribeAsync(onTranscribed).ConfigureAwait(false);
            return;
        }

        if (IsTranscribing || IsDownloadingModel)
        {
            await CancelAsync().ConfigureAwait(false);
            return;
        }

        await StartAsync(modelId, contextPrompt, holdMode: false).ConfigureAwait(false);
    }

    public async Task StartAsync(string modelId, string? contextPrompt, bool holdMode)
    {
        if (_disposed || IsRecording || IsTranscribing || IsDownloadingModel)
        {
            return;
        }

        CancelErrorTimer();
        var cts = new CancellationTokenSource();
        lock (_opLock)
        {
            _activeCts?.Dispose();
            _activeCts = cts;
            _activeModelId = WhisperVoiceService.ResolveModel(modelId).Id;
            _activeContextPrompt = contextPrompt;
        }

        _dispatchToUi(() =>
        {
            ErrorText = null;
            IsHoldMode = holdMode;
            DownloadProgress = 0;
            ElapsedText = "0:00";
            ResetBars();
        });

        try
        {
            await _recorder.StartAsync(cts.Token).ConfigureAwait(false);
            _recordingStartedUtc = DateTimeOffset.UtcNow;
            _dispatchToUi(() =>
            {
                IsRecording = true;
                StatusText = holdMode ? "listening... release to transcribe" : "listening... click mic to stop";
                StartElapsedTimer();
            });
        }
        catch (OperationCanceledException)
        {
            _dispatchToUi(() =>
            {
                IsRecording = false;
                StatusText = string.Empty;
                StopElapsedTimer();
                ResetBars();
            });
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            _dispatchToUi(() =>
            {
                IsRecording = false;
                StatusText = string.Empty;
                StopElapsedTimer();
                ResetBars();
            });
        }
    }

    public async Task StopAndTranscribeAsync(Action<string> onTranscribed)
    {
        if (_disposed || !IsRecording)
        {
            return;
        }

        CancellationTokenSource? cts;
        string modelId;
        string? contextPrompt;
        lock (_opLock)
        {
            cts = _activeCts;
            modelId = _activeModelId;
            contextPrompt = _activeContextPrompt;
        }

        if (cts is null)
        {
            return;
        }

        _dispatchToUi(() =>
        {
            IsRecording = false;
            StopElapsedTimer();
            ResetBars();
            IsTranscribing = true;
            StatusText = "finishing audio...";
        });

        try
        {
            var pcm = await _recorder.StopAsync(cts.Token).ConfigureAwait(false);
            if (cts.IsCancellationRequested || pcm.Length == 0)
            {
                ClearActiveState();
                return;
            }

            if (!_transcriber.IsModelDownloaded(modelId))
            {
                var option = WhisperVoiceService.ResolveModel(modelId);
                _dispatchToUi(() =>
                {
                    IsTranscribing = false;
                    IsDownloadingModel = true;
                    DownloadProgress = 0;
                    StatusText = $"downloading speech model ({option.SizeLabel})...";
                });

                var progress = new Progress<double>(pct =>
                {
                    _dispatchToUi(() =>
                    {
                        DownloadProgress = pct;
                        StatusText = $"downloading {option.Id} ({pct:0}%)...";
                    });
                });

                await _transcriber.EnsureModelDownloadedAsync(modelId, progress, cts.Token).ConfigureAwait(false);
            }

            if (cts.IsCancellationRequested)
            {
                ClearActiveState();
                return;
            }

            _dispatchToUi(() =>
            {
                IsDownloadingModel = false;
                IsTranscribing = true;
                StatusText = "transcribing...";
            });

            var text = await _transcriber.TranscribeAsync(pcm, modelId, contextPrompt, cts.Token).ConfigureAwait(false);
            ClearActiveState();

            if (!string.IsNullOrWhiteSpace(text))
            {
                _dispatchToUi(() => onTranscribed(text));
            }
        }
        catch (OperationCanceledException)
        {
            ClearActiveState();
        }
        catch (Exception ex)
        {
            ClearActiveState();
            ShowError(ex.Message);
        }
    }

    public async Task CancelAsync()
    {
        CancellationTokenSource? cts;
        lock (_opLock)
        {
            cts = _activeCts;
            _activeCts = null;
        }

        if (cts is not null)
        {
            try
            {
                cts.Cancel();
            }
            catch
            {
            }
        }

        try
        {
            if (_recorder.IsRecording)
            {
                _ = await _recorder.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch
        {
        }

        cts?.Dispose();
        ClearActiveState();
    }

    private void ClearActiveState()
    {
        _dispatchToUi(() =>
        {
            IsRecording = false;
            IsTranscribing = false;
            IsDownloadingModel = false;
            IsHoldMode = false;
            DownloadProgress = 0;
            StatusText = string.Empty;
            StopElapsedTimer();
            ResetBars();
        });
    }

    private void ShowError(string message)
    {
        CancelErrorTimer();
        var clearCts = new CancellationTokenSource();
        _errorClearCts = clearCts;

        _dispatchToUi(() => ErrorText = string.IsNullOrWhiteSpace(message) ? "voice error" : message.Trim());

        if (_errorClearDelay <= TimeSpan.Zero)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_errorClearDelay, clearCts.Token).ConfigureAwait(false);
                _dispatchToUi(() =>
                {
                    if (!clearCts.IsCancellationRequested)
                    {
                        ErrorText = null;
                    }
                });
            }
            catch (OperationCanceledException)
            {
            }
        });
    }

    private void CancelErrorTimer()
    {
        var old = Interlocked.Exchange(ref _errorClearCts, null);
        if (old is not null)
        {
            try
            {
                old.Cancel();
            }
            catch
            {
            }

            old.Dispose();
        }
    }

    private void OnRecorderLevelChanged(float level)
    {
        if (!IsRecording)
        {
            return;
        }

        var clamped = Math.Clamp(level, 0f, 1f);
        var b1 = 4 + (clamped * 9.0);
        var b2 = 4 + (clamped * 13.0);
        var b3 = 4 + (clamped * 16.0);
        var b4 = 4 + (clamped * 12.0);
        var b5 = 4 + (clamped * 8.0);

        _dispatchToUi(() =>
        {
            VoiceBar1Height = b1;
            VoiceBar2Height = b2;
            VoiceBar3Height = b3;
            VoiceBar4Height = b4;
            VoiceBar5Height = b5;
        });
    }

    private void ResetBars()
    {
        VoiceBar1Height = 4;
        VoiceBar2Height = 4;
        VoiceBar3Height = 4;
        VoiceBar4Height = 4;
        VoiceBar5Height = 4;
    }

    private void StartElapsedTimer()
    {
        StopElapsedTimer();
        try
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
            timer.Tick += (_, _) =>
            {
                if (!IsRecording)
                {
                    StopElapsedTimer();
                    return;
                }

                var elapsed = DateTimeOffset.UtcNow - _recordingStartedUtc;
                var totalSeconds = Math.Max(0, (int)elapsed.TotalSeconds);
                ElapsedText = $"{totalSeconds / 60}:{totalSeconds % 60:D2}";
            };
            _elapsedTimer = timer;
            timer.Start();
        }
        catch
        {
        }
    }

    private void StopElapsedTimer()
    {
        if (_elapsedTimer is not null)
        {
            _elapsedTimer.Stop();
            _elapsedTimer = null;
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
        _recorder.LevelChanged -= OnRecorderLevelChanged;
        CancelErrorTimer();
        await CancelAsync().ConfigureAwait(false);
        await _recorder.DisposeAsync().ConfigureAwait(false);
    }
}
