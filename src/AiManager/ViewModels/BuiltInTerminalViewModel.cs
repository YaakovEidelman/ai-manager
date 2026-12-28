using AiManager.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace AiManager.ViewModels;

public sealed partial class BuiltInTerminalViewModel : ObservableObject
{
    private readonly string _workingDirectory;
    private readonly Action<Action> _dispatch;
    private readonly object _ptyLock = new();
    private PtySession? _pty;
    private int _cols = 80;
    private int _rows = 24;

    public BuiltInTerminalViewModel(string initialWorkingDirectory, Action<Action> dispatch)
    {
        _workingDirectory = initialWorkingDirectory;
        _dispatch = dispatch;
        _shellName = LocalShellRunner.GetShellDisplayName();
        Buffer = new TerminalScreenBuffer(_rows, _cols);
    }

    public TerminalScreenBuffer Buffer { get; }
    public string DisplayDirectory => PromptInspectorService.FormatDisplayPath(_workingDirectory);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _isRunning;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private bool _hasExited;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private int _exitCode;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    private string _shellName;

    [ObservableProperty]
    private string? _errorMessage;

    public string StatusText => IsRunning
        ? ShellName
        : HasExited ? $"exited ({ExitCode})" : "ready";

    public event Action? ScreenUpdated;

    public void EnsureStarted(IReadOnlyDictionary<string, string>? mergedEnvironment, int cols = 0, int rows = 0)
    {
        if (cols >= 2 && rows >= 2)
        {
            Resize(cols, rows);
        }

        lock (_ptyLock)
        {
            if (_pty is { IsRunning: true })
            {
                return;
            }
        }

        StartFresh(mergedEnvironment);
    }

    public void Restart(IReadOnlyDictionary<string, string>? mergedEnvironment, int cols = 0, int rows = 0)
    {
        if (cols >= 2 && rows >= 2)
        {
            _cols = Math.Clamp(cols, 2, 500);
            _rows = Math.Clamp(rows, 2, 200);
        }

        StopRunning();
        Buffer.ClearScrollbackAndScreen();
        ScreenUpdated?.Invoke();
        StartFresh(mergedEnvironment);
    }

    public void SendInput(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return;
        }

        PtySession? active;
        lock (_ptyLock)
        {
            active = _pty;
        }

        active?.Write(text);
    }

    public void SendBytes(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return;
        }

        PtySession? active;
        lock (_ptyLock)
        {
            active = _pty;
        }

        active?.Write(bytes);
    }

    public void Resize(int cols, int rows)
    {
        var c = Math.Clamp(cols, 2, 500);
        var r = Math.Clamp(rows, 2, 200);
        if (c == _cols && r == _rows)
        {
            return;
        }

        _cols = c;
        _rows = r;
        Buffer.Resize(r, c);

        PtySession? active;
        lock (_ptyLock)
        {
            active = _pty;
        }

        active?.Resize(c, r);
        ScreenUpdated?.Invoke();
    }

    [RelayCommand]
    public void Clear()
    {
        Buffer.ClearScrollbackAndScreen();
        ScreenUpdated?.Invoke();
    }

    [RelayCommand]
    public void StopRunning()
    {
        PtySession? active;
        lock (_ptyLock)
        {
            active = _pty;
            _pty = null;
        }

        if (active is null)
        {
            return;
        }

        Buffer.WriteBack = null;
        active.Dispose();
        _dispatch(() =>
        {
            IsRunning = false;
        });
    }

    private void StartFresh(IReadOnlyDictionary<string, string>? mergedEnvironment)
    {
        PtySession session;
        try
        {
            session = PtySession.Start(_workingDirectory, mergedEnvironment, _cols, _rows);
        }
        catch (Exception ex)
        {
            _dispatch(() =>
            {
                ErrorMessage = ex.Message;
                IsRunning = false;
            });
            Buffer.FeedText($"\r\n[terminal failed to start: {ex.Message}]\r\n");
            ScreenUpdated?.Invoke();
            return;
        }

        lock (_ptyLock)
        {
            _pty?.Dispose();
            _pty = session;
        }

        Buffer.WriteBack = reply => session.Write(reply);

        session.DataReceived += bytes =>
        {
            lock (_ptyLock)
            {
                if (!ReferenceEquals(_pty, session))
                {
                    return;
                }
            }

            Buffer.Feed(bytes);
            ScreenUpdated?.Invoke();
        };

        session.Exited += code =>
        {
            lock (_ptyLock)
            {
                if (!ReferenceEquals(_pty, session))
                {
                    return;
                }
            }

            Buffer.FeedText($"\r\n[process exited with code {code}]\r\n");
            ScreenUpdated?.Invoke();
            _dispatch(() =>
            {
                lock (_ptyLock)
                {
                    if (!ReferenceEquals(_pty, session))
                    {
                        return;
                    }

                    _pty = null;
                }

                ExitCode = code;
                HasExited = true;
                IsRunning = false;
            });
        };

        _dispatch(() =>
        {
            ErrorMessage = null;
            ShellName = session.ShellName;
            HasExited = false;
            ExitCode = 0;
            IsRunning = true;
        });
    }
}
