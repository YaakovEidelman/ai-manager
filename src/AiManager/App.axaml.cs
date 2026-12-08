using AiManager.ViewModels;
using AiManager.Views;
using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;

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
            desktop.MainWindow = new MainWindow
            {
                DataContext = _mainViewModel
            };

            desktop.ShutdownRequested += (_, _) => ShutdownSync();
            AppDomain.CurrentDomain.ProcessExit += (_, _) => ShutdownSync();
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
            Task.Run(() => _mainViewModel.ShutdownAllAsync()).GetAwaiter().GetResult();
        }
        catch
        {
        }
    }
}
