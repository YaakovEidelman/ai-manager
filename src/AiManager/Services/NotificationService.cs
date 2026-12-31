using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;

namespace AiManager.Services;

public enum AgentNotificationKind
{
    Done,
    NeedsYou,
    Error
}

public sealed record NotificationPreferences(
    bool NotifyOnAgentDone = true,
    bool NotifyOnAgentNeedsYou = true,
    bool NotifySoundEnabled = true,
    bool NotifyOnlyWhenUnfocused = true);

public interface INotificationService
{
    void NotifyAgent(
        string agentId,
        string agentName,
        AgentNotificationKind kind,
        string? detail,
        bool isWindowActive,
        bool isSelectedAgent,
        NotificationPreferences prefs);

    void SendTestNotification(NotificationPreferences prefs);
}

public sealed class DesktopNotificationService : INotificationService
{
    private static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(2);
    private static int _windowsRegistrationChecked;
    private readonly Func<IntPtr>? _getWindowHandle;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<bool> _isAppForeground;
    private readonly Action<string, string, AgentNotificationKind, bool, bool>? _dispatchOverride;
    private readonly object _cooldownLock = new();
    private readonly Dictionary<(string AgentId, AgentNotificationKind Kind), DateTimeOffset> _lastSent = [];

    public DesktopNotificationService(
        Func<IntPtr>? getWindowHandle = null,
        Func<DateTimeOffset>? utcNow = null,
        Func<bool>? isAppForeground = null,
        Action<string, string, AgentNotificationKind, bool, bool>? dispatchOverride = null)
    {
        _getWindowHandle = getWindowHandle;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _isAppForeground = isAppForeground ?? IsCurrentProcessForegroundOnWindows;
        _dispatchOverride = dispatchOverride;
    }

    public static bool ShouldNotify(
        AgentNotificationKind kind,
        bool isWindowActive,
        bool isSelectedAgent,
        NotificationPreferences prefs)
    {
        if (kind == AgentNotificationKind.Done && !prefs.NotifyOnAgentDone)
        {
            return false;
        }

        if (kind is AgentNotificationKind.NeedsYou or AgentNotificationKind.Error && !prefs.NotifyOnAgentNeedsYou)
        {
            return false;
        }

        if (prefs.NotifyOnlyWhenUnfocused && isWindowActive)
        {
            return false;
        }

        return true;
    }

    public static (string Title, string Body) BuildMessage(
        string agentName,
        AgentNotificationKind kind,
        string? detail)
    {
        var safeName = string.IsNullOrWhiteSpace(agentName) ? "Agent" : agentName.Trim();
        var title = kind switch
        {
            AgentNotificationKind.Done => $"{safeName} finished",
            AgentNotificationKind.Error => $"{safeName} hit an error",
            _ => $"{safeName} needs you"
        };

        var body = !string.IsNullOrWhiteSpace(detail)
            ? detail.Trim()
            : kind switch
            {
                AgentNotificationKind.Done => "Response is ready.",
                AgentNotificationKind.Error => "Open the chat to review the error.",
                _ => "Waiting for your approval or answer."
            };

        if (body.Length > 180)
        {
            body = body[..177] + "...";
        }

        return (title, body);
    }

    public void NotifyAgent(
        string agentId,
        string agentName,
        AgentNotificationKind kind,
        string? detail,
        bool isWindowActive,
        bool isSelectedAgent,
        NotificationPreferences prefs)
    {
        var effectiveWindowActive = isWindowActive || _isAppForeground();
        if (!ShouldNotify(kind, effectiveWindowActive, isSelectedAgent, prefs))
        {
            return;
        }

        if (!TryAcquireCooldownSlot(agentId, kind))
        {
            return;
        }

        var (title, body) = BuildMessage(agentName, kind, detail);
        if (_dispatchOverride is not null)
        {
            _dispatchOverride(title, body, kind, prefs.NotifySoundEnabled, !effectiveWindowActive);
            return;
        }

        DispatchNative(title, body, kind, prefs.NotifySoundEnabled, flashTaskbar: !effectiveWindowActive);
    }

    public void SendTestNotification(NotificationPreferences prefs)
    {
        DispatchNative(
            "ai-manager",
            "Notifications are working.",
            AgentNotificationKind.Done,
            prefs.NotifySoundEnabled,
            flashTaskbar: false);
    }

    private bool TryAcquireCooldownSlot(string agentId, AgentNotificationKind kind)
    {
        var now = _utcNow();
        var key = (agentId ?? string.Empty, kind);
        lock (_cooldownLock)
        {
            if (_lastSent.TryGetValue(key, out var previous) && now - previous < Cooldown)
            {
                return false;
            }

            _lastSent[key] = now;
            return true;
        }
    }

    private void DispatchNative(
        string title,
        string body,
        AgentNotificationKind kind,
        bool playSound,
        bool flashTaskbar)
    {
        if (playSound)
        {
            PlaySystemSound(kind);
        }

        if (flashTaskbar && OperatingSystem.IsWindows())
        {
            TryFlashWindow();
        }

        _ = Task.Run(() => TryShowOsToast(title, body));
    }

    private static void PlaySystemSound(AgentNotificationKind kind)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                const uint mbIconAsterisk = 0x00000040;
                const uint mbIconExclamation = 0x00000030;
                MessageBeep(kind == AgentNotificationKind.Done ? mbIconAsterisk : mbIconExclamation);
            }
        }
        catch
        {
        }
    }

    private void TryFlashWindow()
    {
        try
        {
            var hwnd = _getWindowHandle?.Invoke() ?? IntPtr.Zero;
            if (hwnd == IntPtr.Zero)
            {
                return;
            }

            const uint flashwTray = 2;
            const uint flashwTimerNoFg = 12;
            var info = new FLASHWINFO
            {
                cbSize = (uint)Marshal.SizeOf<FLASHWINFO>(),
                hwnd = hwnd,
                dwFlags = flashwTray | flashwTimerNoFg,
                uCount = 3,
                dwTimeout = 0
            };
            FlashWindowEx(ref info);
        }
        catch
        {
        }
    }

    private static void TryShowOsToast(string title, string body)
    {
        try
        {
            if (OperatingSystem.IsWindows())
            {
                ShowWindowsToast(title, body);
            }
            else if (OperatingSystem.IsMacOS())
            {
                var safeTitle = EscapeAppleScript(title);
                var safeBody = EscapeAppleScript(body);
                RunHiddenProcess("osascript", ["-e", $"display notification \"{safeBody}\" with title \"{safeTitle}\""]);
            }
            else if (OperatingSystem.IsLinux())
            {
                RunHiddenProcess("notify-send", [title, body]);
            }
        }
        catch
        {
        }
    }

    public static string BuildWindowsToastPowerShellScript(
        string title,
        string body,
        string appUserModelId = WindowsNotificationRegistrar.AppUserModelId)
    {
        var xmlTitle = (SecurityElement.Escape(title) ?? string.Empty).Replace("'", "''");
        var xmlBody = (SecurityElement.Escape(body) ?? string.Empty).Replace("'", "''");
        var safeAppId = appUserModelId.Replace("'", "''");
        return
            "[Windows.UI.Notifications.ToastNotificationManager, Windows.UI.Notifications, ContentType = WindowsRuntime] > $null; " +
            "[Windows.Data.Xml.Dom.XmlDocument, Windows.Data.Xml.Dom.XmlDocument, ContentType = WindowsRuntime] > $null; " +
            "$xml = New-Object Windows.Data.Xml.Dom.XmlDocument; " +
            $"$xml.LoadXml('<toast><visual><binding template=\"ToastGeneric\"><text>{xmlTitle}</text><text>{xmlBody}</text></binding></visual></toast>'); " +
            "$toast = [Windows.UI.Notifications.ToastNotification]::new($xml); " +
            $"[Windows.UI.Notifications.ToastNotificationManager]::CreateToastNotifier('{safeAppId}').Show($toast)";
    }

    private static void ShowWindowsToast(string title, string body)
    {
        if (Interlocked.Exchange(ref _windowsRegistrationChecked, 1) == 0)
        {
            WindowsNotificationRegistrar.EnsureRegistered();
        }

        var script = BuildWindowsToastPowerShellScript(title, body);
        var encoded = Convert.ToBase64String(Encoding.Unicode.GetBytes(script));
        RunHiddenProcess("powershell.exe", ["-NoProfile", "-NonInteractive", "-WindowStyle", "Hidden", "-EncodedCommand", encoded]);
    }

    private static string EscapeAppleScript(string text) =>
        text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", " ").Replace("\n", " ");

    private static void RunHiddenProcess(string fileName, IReadOnlyList<string> args)
    {
        var psi = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
        foreach (var arg in args)
        {
            psi.ArgumentList.Add(arg);
        }

        using var process = Process.Start(psi);
        if (process is null)
        {
            return;
        }

        if (!process.WaitForExit(10000))
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        }
    }

    private static bool IsCurrentProcessForegroundOnWindows()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero)
            {
                return false;
            }

            GetWindowThreadProcessId(hwnd, out var pid);
            return pid == (uint)Environment.ProcessId;
        }
        catch
        {
            return false;
        }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    private static extern bool MessageBeep(uint uType);

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO pwfi);

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        public uint cbSize;
        public IntPtr hwnd;
        public uint dwFlags;
        public uint uCount;
        public uint dwTimeout;
    }
}
