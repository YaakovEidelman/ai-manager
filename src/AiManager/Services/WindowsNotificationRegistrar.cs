using System.Runtime.InteropServices;
using System.Text;
using Avalonia.Platform;

namespace AiManager.Services;

public interface IWindowsRegistryAccess
{
    bool KeyExists(string subKeyPath);
    string? ReadStringValue(string subKeyPath, string valueName);
    void WriteStringValue(string subKeyPath, string valueName, string value);
    void WriteDwordValue(string subKeyPath, string valueName, int value);
}

public static class WindowsNotificationRegistrar
{
    public const string AppUserModelId = "ai-manager";
    public const string DisplayName = "ai-manager";
    public const string AppUserModelKeyPath = @"Software\Classes\AppUserModelId\ai-manager";
    public const string NotificationSettingsKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings\ai-manager";

    public static string GetDefaultIconPath() =>
        Path.Combine(PlatformPaths.GetDataDirectory(), "app-icon.png");

    public static void SetProcessAppUserModelId()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        try
        {
            SetCurrentProcessExplicitAppUserModelID(AppUserModelId);
        }
        catch
        {
        }
    }

    public static bool EnsureRegistered(Action<string>? extractIcon = null)
    {
        try
        {
            return EnsureRegistered(
                OperatingSystem.IsWindows(),
                Win32CurrentUserRegistryAccess.Instance,
                GetDefaultIconPath(),
                File.Exists,
                extractIcon ?? TryExtractBundledIcon);
        }
        catch
        {
            return false;
        }
    }

    public static bool EnsureRegistered(
        bool isWindows,
        IWindowsRegistryAccess registry,
        string iconFilePath,
        Func<string, bool> fileExists,
        Action<string>? extractIcon)
    {
        if (!isWindows)
        {
            return false;
        }

        var existingDisplayName = registry.ReadStringValue(AppUserModelKeyPath, "DisplayName");
        var existingIconUri = registry.ReadStringValue(AppUserModelKeyPath, "IconUri");
        var hasIconFile = !string.IsNullOrWhiteSpace(iconFilePath) && fileExists(iconFilePath);
        var hasSettingsKey = registry.KeyExists(NotificationSettingsKeyPath);

        if (string.Equals(existingDisplayName, DisplayName, StringComparison.Ordinal) &&
            hasIconFile &&
            string.Equals(existingIconUri, iconFilePath, StringComparison.Ordinal) &&
            hasSettingsKey)
        {
            return false;
        }

        if (!hasIconFile && extractIcon is not null && !string.IsNullOrWhiteSpace(iconFilePath))
        {
            try
            {
                extractIcon(iconFilePath);
            }
            catch
            {
            }

            hasIconFile = fileExists(iconFilePath);
        }

        if (string.Equals(existingDisplayName, DisplayName, StringComparison.Ordinal) &&
            (!hasIconFile || string.Equals(existingIconUri, iconFilePath, StringComparison.Ordinal)) &&
            hasSettingsKey)
        {
            return false;
        }

        if (!string.Equals(existingDisplayName, DisplayName, StringComparison.Ordinal))
        {
            registry.WriteStringValue(AppUserModelKeyPath, "DisplayName", DisplayName);
        }

        if (hasIconFile && !string.Equals(existingIconUri, iconFilePath, StringComparison.Ordinal))
        {
            registry.WriteStringValue(AppUserModelKeyPath, "IconUri", iconFilePath);
        }

        if (!hasSettingsKey)
        {
            registry.WriteDwordValue(NotificationSettingsKeyPath, "ShowInActionCenter", 1);
        }

        return true;
    }

    private static void TryExtractBundledIcon(string destinationPath)
    {
        try
        {
            var dir = Path.GetDirectoryName(destinationPath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            using var source = AssetLoader.Open(new Uri("avares://ai-manager/Assets/app-icon.png"));
            using var target = File.Create(destinationPath);
            source.CopyTo(target);
        }
        catch
        {
        }
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);

    private sealed class Win32CurrentUserRegistryAccess : IWindowsRegistryAccess
    {
        public static readonly Win32CurrentUserRegistryAccess Instance = new();

        private static readonly IntPtr HkeyCurrentUser = new(unchecked((int)0x80000001));
        private const uint KeyQueryValue = 0x0001;
        private const uint KeySetValue = 0x0002;
        private const uint RegSz = 1;
        private const uint RegDword = 4;

        public bool KeyExists(string subKeyPath)
        {
            var rc = RegOpenKeyExW(HkeyCurrentUser, subKeyPath, 0, KeyQueryValue, out var hKey);
            if (rc != 0)
            {
                return false;
            }

            try
            {
                return true;
            }
            finally
            {
                RegCloseKey(hKey);
            }
        }

        public string? ReadStringValue(string subKeyPath, string valueName)
        {
            var rc = RegOpenKeyExW(HkeyCurrentUser, subKeyPath, 0, KeyQueryValue, out var hKey);
            if (rc != 0)
            {
                return null;
            }

            try
            {
                uint type = 0;
                uint size = 0;
                rc = RegQueryValueExW(hKey, valueName, IntPtr.Zero, ref type, null, ref size);
                if (rc != 0 || type != RegSz || size == 0)
                {
                    return null;
                }

                var buffer = new byte[size];
                rc = RegQueryValueExW(hKey, valueName, IntPtr.Zero, ref type, buffer, ref size);
                if (rc != 0 || type != RegSz || size == 0)
                {
                    return null;
                }

                return Encoding.Unicode.GetString(buffer, 0, (int)size).TrimEnd('\0');
            }
            finally
            {
                RegCloseKey(hKey);
            }
        }

        public void WriteStringValue(string subKeyPath, string valueName, string value)
        {
            var rc = RegCreateKeyExW(HkeyCurrentUser, subKeyPath, 0, null, 0, KeySetValue, IntPtr.Zero, out var hKey, out _);
            if (rc != 0)
            {
                return;
            }

            try
            {
                var bytes = Encoding.Unicode.GetBytes(value + "\0");
                RegSetValueExW(hKey, valueName, 0, RegSz, bytes, (uint)bytes.Length);
            }
            finally
            {
                RegCloseKey(hKey);
            }
        }

        public void WriteDwordValue(string subKeyPath, string valueName, int value)
        {
            var rc = RegCreateKeyExW(HkeyCurrentUser, subKeyPath, 0, null, 0, KeySetValue, IntPtr.Zero, out var hKey, out _);
            if (rc != 0)
            {
                return;
            }

            try
            {
                var bytes = BitConverter.GetBytes(value);
                RegSetValueExW(hKey, valueName, 0, RegDword, bytes, (uint)bytes.Length);
            }
            finally
            {
                RegCloseKey(hKey);
            }
        }

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegOpenKeyExW(
            IntPtr hKey,
            string lpSubKey,
            uint ulOptions,
            uint samDesired,
            out IntPtr phkResult);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegCreateKeyExW(
            IntPtr hKey,
            string lpSubKey,
            uint reserved,
            string? lpClass,
            uint dwOptions,
            uint samDesired,
            IntPtr lpSecurityAttributes,
            out IntPtr phkResult,
            out uint lpdwDisposition);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegQueryValueExW(
            IntPtr hKey,
            string lpValueName,
            IntPtr lpReserved,
            ref uint lpType,
            byte[]? lpData,
            ref uint lpcbData);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
        private static extern int RegSetValueExW(
            IntPtr hKey,
            string lpValueName,
            uint reserved,
            uint dwType,
            byte[] lpData,
            uint cbData);

        [DllImport("advapi32.dll")]
        private static extern int RegCloseKey(IntPtr hKey);
    }
}
