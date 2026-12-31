using AiManager.ViewModels;
using AiManager.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Threading;

namespace AiManager;

public sealed class App : Application
{
    private MainViewModel? _mainViewModel;
    private int _shutDownOnce;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _mainViewModel = new MainViewModel();
            _mainViewModel.RequestAppExit += () => Dispatcher.UIThread.Post(() => desktop.Shutdown());
            desktop.MainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.ShutdownRequested += (_, _) => ShutdownSync();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => ShutdownSync();
            try
            {
                Console.CancelKeyPress += (_, _) => ShutdownSync();
            }
            catch
            {
            }
            Dispatcher.UIThread.Post(() =>
            {
                if (OperatingSystem.IsWindows())
                {
                    _ = Task.Run(() => AiManager.Services.WindowsNotificationRegistrar.EnsureRegistered());
                }

                _ = _mainViewModel.InitializeBackgroundStartupAsync();
                _ = _mainViewModel.InitializeHostAsync();
                _ = _mainViewModel.RefreshAvailableModelsAsync();
            }, DispatcherPriority.Background);
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ShutdownSync()
    {
        if (Interlocked.Exchange(ref _shutDownOnce, 1) != 0)
        {
            return;
        }

        if (_mainViewModel is null)
        {
            return;
        }

        try
        {
            Task.Run(() => _mainViewModel.DisconnectWindowAsync()).GetAwaiter().GetResult();
        }
        catch
        {
        }
    }
}
