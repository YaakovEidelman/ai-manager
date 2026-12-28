using AiManager.Services;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;

namespace AiManager.ViewModels;

public readonly record struct LiveDictationAnchor(string BeforeCaret, string AfterCaret)
{
    public static LiveDictationAnchor FromTextAndSelection(string? text, int selectionStart, int selectionEnd)
    {
        var existing = text ?? string.Empty;
        var start = Math.Clamp(Math.Min(selectionStart, selectionEnd), 0, existing.Length);
        var end = Math.Clamp(Math.Max(selectionStart, selectionEnd), start, existing.Length);
        return new LiveDictationAnchor(existing[..start], existing[end..]);
    }
}

public sealed partial class VoiceDictationController : ObservableObject, IAsyncDisposable
{
    private const int MinNewSamplesForLivePass = 4800;
    private const int MinLiveWindowSamples = 6400;
    private const int SoftSplitWindowSamples = 160000;
    private const int HardSplitWindowSamples = 224000;

    private readonly IMicrophoneRecorder _recorder;
    private readonly IVoiceTranscriptionService _transcriber;
    private readonly Action<Action> _dispatchToUi;
    private readonly TimeSpan _errorClearDelay;
    private readonly TimeSpan _livePollInterval;
    private readonly object _opLock = new();

    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _liveLoopCts;
    private Task? _liveLoopTask;
    private CancellationTokenSource? _errorClearCts;
    private DispatcherTimer? _elapsedTimer;
    private DateTimeOffset _recordingStartedUtc;
    private string _activeModelId = WhisperVoiceService.DefaultModelId;
    private string? _activeContextPrompt;
    private int _committedSampleOffset;
    private string _committedPrefix = string.Empty;
    private string _lastEmittedTranscript = string.Empty;
    private Action<string>? _activeLiveCallback;
    private Action? _activeCancelledCallback;
    private bool _isStarting;
    private bool _stopRequestedWhileStarting;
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
        TimeSpan? errorClearDelay = null,
        TimeSpan? livePollInterval = null)
    {
        _recorder = recorder;
        _transcriber = transcriber;
        _dispatchToUi = dispatchToUi ?? DefaultDispatch;
        _errorClearDelay = errorClearDelay ?? TimeSpan.FromSeconds(4);
        _livePollInterval = livePollInterval ?? TimeSpan.FromMilliseconds(260);
        _recorder.LevelChanged += OnRecorderLevelChanged;
    }

    public bool IsActive => IsRecording || IsTranscribing || IsDownloadingModel;

    public bool HasError => !string.IsNullOrWhiteSpace(ErrorText);

    public bool IsVoiceBannerVisible => IsActive || HasError;

    public bool ShowLevelBars => IsRecording;

    public static (string NewText, int NewCaretIndex) ApplyLiveTranscript(
        LiveDictationAnchor anchor,
        string transcript)
    {
        var before = anchor.BeforeCaret ?? string.Empty;
        var after = anchor.AfterCaret ?? string.Empty;
        var clean = transcript?.Trim() ?? string.Empty;
        if (clean.Length == 0)
        {
            return (before + after, before.Length);
        }

        var needsLeadingSpace = before.Length > 0 && !char.IsWhiteSpace(before[^1]);
        var needsTrailingSpace = after.Length > 0 && !char.IsWhiteSpace(after[0]);

        var insert = (needsLeadingSpace ? " " : string.Empty) + clean + (needsTrailingSpace ? " " : string.Empty);
        var newText = before + insert + after;
        var newCaret = before.Length + insert.Length - (needsTrailingSpace ? 1 : 0);
        return (newText, newCaret);
    }

    public static (string NewText, int NewCaretIndex) InsertTranscriptAtCaret(
        string currentText,
        int caretIndex,
        string transcript)
    {
        var existing = currentText ?? string.Empty;
        var pos = Math.Clamp(caretIndex, 0, existing.Length);
        var anchor = new LiveDictationAnchor(existing[..pos], existing[pos..]);
        return ApplyLiveTranscript(anchor, transcript);
    }

    public static string CombineTranscriptParts(string prefix, string active)
    {
        var left = prefix?.Trim() ?? string.Empty;
        var right = active?.Trim() ?? string.Empty;
        if (left.Length == 0)
        {
            return right;
        }

        if (right.Length == 0)
        {
            return left;
        }

        return left + " " + right;
    }

    public Task ToggleAsync(string modelId, string? contextPrompt, Action<string> onTranscribed)
    {
        return ToggleAsync(modelId, contextPrompt, onTranscribed, onTranscribed, onCancelled: null);
    }

    public async Task ToggleAsync(
        string modelId,
        string? contextPrompt,
        Action<string> onLiveTranscript,
        Action<string> onFinalTranscript,
        Action? onCancelled = null)
    {
        if (IsRecording)
        {
            await StopAndTranscribeAsync(onFinalTranscript).ConfigureAwait(false);
            return;
        }

        if (IsTranscribing || IsDownloadingModel)
        {
            await CancelAsync(onCancelled).ConfigureAwait(false);
            return;
        }

        await StartAsync(modelId, contextPrompt, holdMode: false, onLiveTranscript, onCancelled).ConfigureAwait(false);
    }

    public async Task StartAsync(
        string modelId,
        string? contextPrompt,
        bool holdMode,
        Action<string>? onLiveTranscript = null,
        Action? onCancelled = null)
    {
        if (_disposed || IsRecording || IsTranscribing || IsDownloadingModel)
        {
            return;
        }

        CancelErrorTimer();
        var resolvedModelId = WhisperVoiceService.ResolveModel(modelId).Id;
        var cts = new CancellationTokenSource();
        var liveCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);

        lock (_opLock)
        {
            if (_isStarting)
            {
                return;
            }

            _isStarting = true;
            _stopRequestedWhileStarting = false;
            _activeCts?.Dispose();
            _liveLoopCts?.Dispose();
            _activeCts = cts;
            _liveLoopCts = liveCts;
            _liveLoopTask = null;
            _activeModelId = resolvedModelId;
            _activeContextPrompt = contextPrompt;
            _committedSampleOffset = 0;
            _committedPrefix = string.Empty;
            _lastEmittedTranscript = string.Empty;
            _activeLiveCallback = onLiveTranscript;
            _activeCancelledCallback = onCancelled;
        }

        _dispatchToUi(() =>
        {
            ErrorText = null;
            IsHoldMode = holdMode;
            DownloadProgress = 0;
            ElapsedText = "0:00";
            ResetBars();
        });

        var token = cts.Token;
        var liveToken = liveCts.Token;
        Action? cancelCallback;
        lock (_opLock)
        {
            cancelCallback = _activeCancelledCallback;
        }

        try
        {
            if (!_transcriber.IsModelDownloaded(resolvedModelId))
            {
                var option = WhisperVoiceService.ResolveModel(resolvedModelId);
                _dispatchToUi(() =>
                {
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

                await _transcriber.EnsureModelDownloadedAsync(resolvedModelId, progress, token).ConfigureAwait(false);
                _dispatchToUi(() =>
                {
                    IsDownloadingModel = false;
                    DownloadProgress = 0;
                });
            }

            if (token.IsCancellationRequested)
            {
                ClearActiveState();
                if (cancelCallback is not null)
                {
                    _dispatchToUi(cancelCallback);
                }
                return;
            }

            var warmUpTask = Task.Run(() => _transcriber.WarmUpModelAsync(resolvedModelId, token), token);
            await _recorder.StartAsync(token).ConfigureAwait(false);
            _ = warmUpTask.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

            bool abortedEarly;
            lock (_opLock)
            {
                abortedEarly = _stopRequestedWhileStarting || token.IsCancellationRequested;
            }

            if (abortedEarly)
            {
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

                ClearActiveState();
                if (cancelCallback is not null)
                {
                    _dispatchToUi(cancelCallback);
                }
                return;
            }

            _recordingStartedUtc = DateTimeOffset.UtcNow;
            _dispatchToUi(() =>
            {
                IsRecording = true;
                StatusText = holdMode ? "listening..." : "listening...";
                StartElapsedTimer();
            });

            if (onLiveTranscript is not null)
            {
                var loopTask = Task.Run(() => RunLiveStreamingLoopAsync(resolvedModelId, contextPrompt, liveToken));
                lock (_opLock)
                {
                    _liveLoopTask = loopTask;
                }
            }
        }
        catch (OperationCanceledException)
        {
            ClearActiveState();
            if (cancelCallback is not null)
            {
                _dispatchToUi(cancelCallback);
            }
        }
        catch (Exception ex)
        {
            ShowError(ex.Message);
            ClearActiveState();
            if (cancelCallback is not null)
            {
                _dispatchToUi(cancelCallback);
            }
        }
        finally
        {
            lock (_opLock)
            {
                _isStarting = false;
                _stopRequestedWhileStarting = false;
            }
        }
    }

    private async Task RunLiveStreamingLoopAsync(string modelId, string? contextPrompt, CancellationToken ct)
    {
        var lastProcessedTotalSamples = 0;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                await Task.Delay(_livePollInterval, ct).ConfigureAwait(false);
                if (ct.IsCancellationRequested || !IsRecording)
                {
                    break;
                }

                var snapshot = _recorder.GetSamplesSnapshot();
                if (snapshot.Length - lastProcessedTotalSamples < MinNewSamplesForLivePass)
                {
                    continue;
                }

                int offset;
                string prefix;
                Action<string>? liveCallback;
                lock (_opLock)
                {
                    offset = _committedSampleOffset;
                    prefix = _committedPrefix;
                    liveCallback = _activeLiveCallback;
                }

                if (snapshot.Length <= offset)
                {
                    continue;
                }

                var activeLength = snapshot.Length - offset;
                if (activeLength < MinLiveWindowSamples)
                {
                    continue;
                }

                var activeSlice = new short[activeLength];
                Array.Copy(snapshot, offset, activeSlice, 0, activeLength);
                if (!WhisperVoiceService.HasSpeechEnergy(activeSlice, MinLiveWindowSamples))
                {
                    lastProcessedTotalSamples = snapshot.Length;
                    continue;
                }

                lastProcessedTotalSamples = snapshot.Length;
                var activeText = await _transcriber.TranscribeAsync(
                    activeSlice,
                    modelId,
                    contextPrompt,
                    ct,
                    fastLivePass: true).ConfigureAwait(false);

                if (ct.IsCancellationRequested)
                {
                    break;
                }

                var combined = CombineTranscriptParts(prefix, activeText);
                var shouldEmit = false;
                lock (_opLock)
                {
                    if (!string.IsNullOrEmpty(combined) &&
                        !string.Equals(combined, _lastEmittedTranscript, StringComparison.Ordinal))
                    {
                        _lastEmittedTranscript = combined;
                        shouldEmit = true;
                    }
                }

                if (shouldEmit && liveCallback is not null)
                {
                    var textToEmit = combined;
                    _dispatchToUi(() => liveCallback(textToEmit));
                }

                if (!string.IsNullOrWhiteSpace(activeText) && activeLength >= SoftSplitWindowSamples)
                {
                    var splitIdx = WhisperVoiceService.FindTailSilenceSplitIndex(
                        snapshot,
                        offset,
                        SoftSplitWindowSamples,
                        HardSplitWindowSamples);
                    if (splitIdx > offset)
                    {
                        var segmentLength = splitIdx - offset;
                        var commitSlice = new short[segmentLength];
                        Array.Copy(snapshot, offset, commitSlice, 0, segmentLength);
                        var committedSegment = await _transcriber.TranscribeAsync(
                            commitSlice,
                            modelId,
                            contextPrompt,
                            ct,
                            fastLivePass: false).ConfigureAwait(false);
                        if (!ct.IsCancellationRequested && !string.IsNullOrWhiteSpace(committedSegment))
                        {
                            lock (_opLock)
                            {
                                _committedPrefix = CombineTranscriptParts(_committedPrefix, committedSegment);
                                _committedSampleOffset = splitIdx;
                            }
                        }
                    }
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    public async Task StopAndTranscribeAsync(Action<string> onFinalTranscript)
    {
        if (_disposed)
        {
            return;
        }

        if (!IsRecording)
        {
            CancellationTokenSource? pendingStartCts = null;
            lock (_opLock)
            {
                if (_isStarting)
                {
                    _stopRequestedWhileStarting = true;
                    pendingStartCts = _activeCts;
                }
            }

            if (pendingStartCts is not null)
            {
                try
                {
                    pendingStartCts.Cancel();
                }
                catch
                {
                }
            }

            return;
        }

        CancellationTokenSource? cts;
        CancellationTokenSource? liveCts;
        Task? liveTask;
        string modelId;
        string? contextPrompt;
        string alreadyEmitted;

        Action? cancelCallback;
        lock (_opLock)
        {
            cts = _activeCts;
            liveCts = _liveLoopCts;
            liveTask = _liveLoopTask;
            _liveLoopCts = null;
            _liveLoopTask = null;
            modelId = _activeModelId;
            contextPrompt = _activeContextPrompt;
            alreadyEmitted = _lastEmittedTranscript;
            cancelCallback = _activeCancelledCallback;
        }

        if (cts is null)
        {
            return;
        }

        CancellationToken stopToken;
        try
        {
            stopToken = cts.Token;
        }
        catch (ObjectDisposedException)
        {
            ClearActiveState();
            if (cancelCallback is not null)
            {
                _dispatchToUi(cancelCallback);
            }
            return;
        }

        if (liveCts is not null)
        {
            try
            {
                liveCts.Cancel();
            }
            catch
            {
            }
        }

        _dispatchToUi(() =>
        {
            IsRecording = false;
            StopElapsedTimer();
            ResetBars();
            IsTranscribing = true;
            StatusText = string.IsNullOrEmpty(alreadyEmitted) ? "transcribing..." : "finalizing...";
        });

        try
        {
            var pcm = await _recorder.StopAsync(stopToken).ConfigureAwait(false);
            if (liveTask is not null)
            {
                try
                {
                    await liveTask.WaitAsync(TimeSpan.FromSeconds(5), stopToken).ConfigureAwait(false);
                }
                catch
                {
                }
            }

            if (stopToken.IsCancellationRequested || pcm.Length == 0)
            {
                ClearActiveState();
                if (cancelCallback is not null)
                {
                    _dispatchToUi(cancelCallback);
                }
                return;
            }

            int offset;
            string prefix;
            lock (_opLock)
            {
                offset = Math.Clamp(_committedSampleOffset, 0, pcm.Length);
                prefix = _committedPrefix;
            }

            var tailLength = pcm.Length - offset;
            string tailText = string.Empty;
            if (tailLength > 0)
            {
                var tailSlice = offset == 0 ? pcm : new short[tailLength];
                if (offset > 0)
                {
                    Array.Copy(pcm, offset, tailSlice, 0, tailLength);
                }

                tailText = await _transcriber.TranscribeAsync(
                    tailSlice,
                    modelId,
                    contextPrompt,
                    stopToken,
                    fastLivePass: false).ConfigureAwait(false);
            }

            var finalText = CombineTranscriptParts(prefix, tailText);
            if (string.IsNullOrWhiteSpace(finalText) && !string.IsNullOrWhiteSpace(alreadyEmitted))
            {
                finalText = alreadyEmitted;
            }

            ClearActiveState();

            if (!string.IsNullOrWhiteSpace(finalText))
            {
                _dispatchToUi(() => onFinalTranscript(finalText));
            }
            else if (cancelCallback is not null)
            {
                _dispatchToUi(cancelCallback);
            }
        }
        catch (OperationCanceledException)
        {
            ClearActiveState();
            if (cancelCallback is not null)
            {
                _dispatchToUi(cancelCallback);
            }
        }
        catch (Exception ex)
        {
            ClearActiveState();
            if (cancelCallback is not null)
            {
                _dispatchToUi(cancelCallback);
            }
            ShowError(ex.Message);
        }
    }

    public async Task CancelAsync(Action? onCancelled = null)
    {
        CancellationTokenSource? cts;
        CancellationTokenSource? liveCts;
        Action? storedCancel;
        lock (_opLock)
        {
            cts = _activeCts;
            liveCts = _liveLoopCts;
            storedCancel = onCancelled ?? _activeCancelledCallback;
            _activeCts = null;
            _liveLoopCts = null;
            _liveLoopTask = null;
            _activeLiveCallback = null;
            _activeCancelledCallback = null;
            _stopRequestedWhileStarting = true;
        }

        if (liveCts is not null)
        {
            try
            {
                liveCts.Cancel();
            }
            catch
            {
            }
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

        ClearActiveState();
        if (storedCancel is not null)
        {
            _dispatchToUi(storedCancel);
        }
    }

    private void ClearActiveState()
    {
        lock (_opLock)
        {
            _activeLiveCallback = null;
            _activeCancelledCallback = null;
            _committedSampleOffset = 0;
            _committedPrefix = string.Empty;
            _lastEmittedTranscript = string.Empty;
        }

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

        var clearToken = clearCts.Token;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(_errorClearDelay, clearToken).ConfigureAwait(false);
                _dispatchToUi(() =>
                {
                    if (!clearToken.IsCancellationRequested)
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
