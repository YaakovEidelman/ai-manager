using AiManager.Services;
using AiManager.ViewModels;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;

namespace AiManager.Views;

public sealed partial class SideChatWindow : Window
{
    private SideChatViewModel? _subscribedVm;
    private Func<KeybindRegistry>? _keybindsProvider;
    private bool _voiceHoldKeyDown;

    public SideChatWindow()
    {
        InitializeComponent();
        AddHandler(KeyDownEvent, OnPreviewKeyDown, RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent, OnPreviewKeyUp, RoutingStrategies.Tunnel);
        DataContextChanged += OnDataContextChanged;
        Deactivated += OnWindowDeactivated;
        Closing += OnWindowClosing;
    }

    public void SetKeybindsProvider(Func<KeybindRegistry> provider)
    {
        _keybindsProvider = provider;
        RefreshVoiceTooltip();
    }

    public void FocusInput()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SideChatInput.Focus();
            SideChatInput.CaretIndex = (SideChatInput.Text ?? string.Empty).Length;
        });
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_subscribedVm is not null)
        {
            _subscribedVm.ScrollToBottomRequested -= OnScrollToBottomRequested;
            _subscribedVm.InsertTranscriptRequested -= OnInsertTranscriptRequested;
            _subscribedVm.FocusInputRequested -= FocusInput;
            _subscribedVm = null;
        }

        if (DataContext is SideChatViewModel vm)
        {
            _subscribedVm = vm;
            _subscribedVm.ScrollToBottomRequested += OnScrollToBottomRequested;
            _subscribedVm.InsertTranscriptRequested += OnInsertTranscriptRequested;
            _subscribedVm.FocusInputRequested += FocusInput;
            RefreshVoiceTooltip();
            Title = $"Side Chat — {vm.ParentAgentName}";
            OnScrollToBottomRequested();
        }
    }

    private void RefreshVoiceTooltip()
    {
        if (_subscribedVm is null)
        {
            return;
        }

        var shortcut = _keybindsProvider?.Invoke().GetDisplayShortcut(AppAction.VoiceDictation) ?? string.Empty;
        _subscribedVm.RefreshVoiceTooltip(shortcut);
    }

    private void OnScrollToBottomRequested()
    {
        Dispatcher.UIThread.Post(() =>
        {
            SideChatScrollViewer.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private void OnInsertTranscriptRequested(string transcript)
    {
        var current = SideChatInput.Text ?? string.Empty;
        var caret = SideChatInput.CaretIndex;
        var (newText, newCaret) = VoiceDictationController.InsertTranscriptAtCaret(current, caret, transcript);
        SideChatInput.Text = newText;
        SideChatInput.CaretIndex = newCaret;
        SideChatInput.Focus();
    }

    private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
    {
        var vm = _subscribedVm;
        if (vm is null)
        {
            return;
        }

        var keybinds = _keybindsProvider?.Invoke();
        if (keybinds is not null && keybinds.TryMatch(e.Key, e.KeyModifiers, KeybindScope.Global, out var globalAction))
        {
            if (globalAction == AppAction.VoiceDictation)
            {
                if (vm.IsVoiceHoldMode())
                {
                    if (!_voiceHoldKeyDown)
                    {
                        _voiceHoldKeyDown = true;
                        _ = vm.Voice.StartAsync(vm.GetWhisperModelId(), vm.GetVoiceContextPrompt(), holdMode: true);
                    }
                }
                else
                {
                    _ = vm.ToggleVoiceCommand.ExecuteAsync(null);
                }

                e.Handled = true;
                return;
            }
        }

        if (e.Key == Key.Escape)
        {
            if (vm.Voice.IsActive)
            {
                _voiceHoldKeyDown = false;
                _ = vm.Voice.CancelAsync();
                e.Handled = true;
                return;
            }

            if (vm.IsWorking)
            {
                _ = vm.InterruptCommand.ExecuteAsync(null);
                e.Handled = true;
                return;
            }

            Close();
            e.Handled = true;
            return;
        }

        if (SideChatInput.IsFocused && e.Key == Key.Return && !e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _ = vm.SendMessageAsync();
            e.Handled = true;
        }
    }

    private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
    {
        var vm = _subscribedVm;
        if (vm is null || !_voiceHoldKeyDown)
        {
            return;
        }

        var keybinds = _keybindsProvider?.Invoke();
        if (keybinds is not null && MainWindow.ShouldReleaseVoiceHold(keybinds, e.Key, e.KeyModifiers))
        {
            _voiceHoldKeyDown = false;
            _ = vm.Voice.StopAndTranscribeAsync(OnInsertTranscriptRequested);
            e.Handled = true;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_voiceHoldKeyDown && _subscribedVm is not null)
        {
            _voiceHoldKeyDown = false;
            _ = _subscribedVm.Voice.StopAndTranscribeAsync(OnInsertTranscriptRequested);
        }
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        _voiceHoldKeyDown = false;
        if (_subscribedVm is not null && _subscribedVm.Voice.IsActive)
        {
            _ = _subscribedVm.Voice.CancelAsync();
        }
    }
}
