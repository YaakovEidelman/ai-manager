using System.Net;
using System.Text;
using AiManager.Services;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;

namespace AiManager.Controls;

public sealed class InAppWebViewHost : Border
{
    private NativeWebView? _webView;
    private bool _initFailed;
    private string? _initFailureMessage;

    public event Action<Uri?>? NavigatedUriChanged;
    public event Action? NavigationStateChanged;

    public bool CanGoBack => _webView?.CanGoBack ?? false;
    public bool CanGoForward => _webView?.CanGoForward ?? false;
    public Uri? CurrentUri => _webView?.Source;

    public void SetWebViewVisibility(bool visible)
    {
        if (_webView is not null)
        {
            _webView.IsVisible = visible;
        }
    }

    public void NavigateToUri(Uri uri)
    {
        if (!EnsureInitialized())
        {
            return;
        }

        try
        {
            _webView!.Navigate(uri);
            NavigatedUriChanged?.Invoke(uri);
            NavigationStateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ShowFallback($"Unable to load {uri}: {ex.Message}");
        }
    }

    public void NavigateToHtml(string html, Uri? baseUri = null)
    {
        if (!EnsureInitialized())
        {
            return;
        }

        try
        {
            var effectiveBase = baseUri ?? new Uri("about:blank");
            _webView!.NavigateToString(html, effectiveBase);
            NavigationStateChanged?.Invoke();
        }
        catch (Exception ex)
        {
            ShowFallback($"Unable to render HTML inside the app: {ex.Message}");
        }
    }

    public void NavigateToSvg(string svgContent, string title = "svg")
    {
        var html = BuildSvgDocumentHtml(svgContent, title);
        NavigateToHtml(html);
    }

    public void NavigateToFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            ShowFallback("This file is no longer available on disk.");
            return;
        }

        var fullPath = Path.GetFullPath(filePath);
        var ext = Path.GetExtension(fullPath);

        if (string.Equals(ext, ".svg", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                var svg = File.ReadAllText(fullPath, Encoding.UTF8);
                var html = BuildSvgDocumentHtml(svg, Path.GetFileName(fullPath));
                var baseUri = new Uri(Path.GetDirectoryName(fullPath)!.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar);
                NavigateToHtml(html, baseUri);
                return;
            }
            catch (Exception ex)
            {
                ShowFallback($"Unable to render SVG file: {ex.Message}");
                return;
            }
        }

        try
        {
            NavigateToUri(new Uri(fullPath));
        }
        catch (Exception ex)
        {
            ShowFallback($"Unable to load file: {ex.Message}");
        }
    }

    public void GoBack()
    {
        if (_webView is { CanGoBack: true })
        {
            _webView.GoBack();
            NavigationStateChanged?.Invoke();
        }
    }

    public void GoForward()
    {
        if (_webView is { CanGoForward: true })
        {
            _webView.GoForward();
            NavigationStateChanged?.Invoke();
        }
    }

    public void Reload()
    {
        if (_webView is not null)
        {
            _webView.Refresh();
            NavigationStateChanged?.Invoke();
        }
    }

    private bool EnsureInitialized()
    {
        if (_webView is not null)
        {
            return true;
        }

        if (_initFailed)
        {
            ShowFallback(_initFailureMessage ?? "In-app web renderer is unavailable on this machine.");
            return false;
        }

        try
        {
            var view = new NativeWebView
            {
                Background = Brushes.White
            };
            view.EnvironmentRequested += OnEnvironmentRequested;
            view.NewWindowRequested += OnNewWindowRequested;
            view.NavigationStarted += OnNavigationStarted;
            view.NavigationCompleted += OnNavigationCompleted;
            view.ProcessTerminated += OnProcessTerminated;

            _webView = view;
            Child = view;
            return true;
        }
        catch (Exception ex)
        {
            _initFailed = true;
            _initFailureMessage = $"In-app web renderer could not start: {ex.Message}";
            ShowFallback(_initFailureMessage);
            return false;
        }
    }

    private void OnEnvironmentRequested(object? sender, WebViewEnvironmentRequestedEventArgs e)
    {
        var dataRoot = Path.Combine(PlatformPaths.GetDataDirectory(), "webview");
        var cacheRoot = Path.Combine(dataRoot, "cache");
        try
        {
            Directory.CreateDirectory(dataRoot);
            Directory.CreateDirectory(cacheRoot);
        }
        catch
        {
        }

        switch (e)
        {
            case WindowsWebView2EnvironmentRequestedEventArgs winArgs:
                winArgs.UserDataFolder = dataRoot;
                winArgs.ProfileName = "AiManager";
                break;

            case GtkWebViewEnvironmentRequestedEventArgs gtkArgs:
                gtkArgs.BaseDataDirectory = dataRoot;
                gtkArgs.BaseCacheDirectory = cacheRoot;
                break;

            case LinuxWpeWebViewEnvironmentRequestedEventArgs wpeArgs:
                wpeArgs.DataDirectory = dataRoot;
                wpeArgs.CacheDirectory = cacheRoot;
                break;
        }
    }

    private void OnNewWindowRequested(object? sender, WebViewNewWindowRequestedEventArgs e)
    {
        e.Handled = true;
        if (_webView is not null && e.Request is not null)
        {
            _webView.Navigate(e.Request);
            NavigatedUriChanged?.Invoke(e.Request);
            NavigationStateChanged?.Invoke();
        }
    }

    private void OnNavigationStarted(object? sender, WebViewNavigationStartingEventArgs e)
    {
        if (e.Request is not null && !string.Equals(e.Request.Scheme, "about", StringComparison.OrdinalIgnoreCase))
        {
            NavigatedUriChanged?.Invoke(e.Request);
        }

        NavigationStateChanged?.Invoke();
    }

    private void OnNavigationCompleted(object? sender, WebViewNavigationCompletedEventArgs e)
    {
        var effectiveUri = e.Request ?? _webView?.Source;
        if (effectiveUri is not null && !string.Equals(effectiveUri.Scheme, "about", StringComparison.OrdinalIgnoreCase))
        {
            NavigatedUriChanged?.Invoke(effectiveUri);
        }

        NavigationStateChanged?.Invoke();
    }

    private void OnProcessTerminated(object? sender, WebViewProcessTerminatedEventArgs e)
    {
        ShowFallback($"Web renderer stopped: {e.Reason}");
        _webView = null;
    }

    private void ShowFallback(string message)
    {
        var bg = ResolveBrush("BgCode", "#F6F8FA");
        var border = ResolveBrush("BorderSubtle", "#E2E8F0");
        var fg = ResolveBrush("TextDim", "#475569");
        Child = new Border
        {
            Background = bg,
            BorderBrush = border,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Margin = new Thickness(24),
            Padding = new Thickness(16, 14),
            VerticalAlignment = Avalonia.Layout.VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = message,
                FontSize = 13,
                Foreground = fg,
                TextWrapping = TextWrapping.Wrap
            }
        };
    }

    private static string BuildSvgDocumentHtml(string svgContent, string title)
    {
        var encodedTitle = WebUtility.HtmlEncode(title);
        return $$"""
            <!doctype html>
            <html>
            <head>
              <meta charset="utf-8" />
              <title>{{encodedTitle}}</title>
              <style>
                html, body {
                  margin: 0;
                  min-height: 100vh;
                  background: #ffffff;
                  display: flex;
                  align-items: center;
                  justify-content: center;
                  padding: 24px;
                  box-sizing: border-box;
                }
                svg {
                  max-width: 100%;
                  max-height: calc(100vh - 48px);
                  height: auto;
                  width: auto;
                }
              </style>
            </head>
            <body>
              {{svgContent}}
            </body>
            </html>
            """;
    }

    private IBrush ResolveBrush(string key, string fallbackHex)
    {
        if (Application.Current is not null &&
            Application.Current.TryFindResource(key, ActualThemeVariant, out var resource) &&
            resource is IBrush brush)
        {
            return brush;
        }

        return Brush.Parse(fallbackHex);
    }
}
