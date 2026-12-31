using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class WindowsNotificationRegistrationTests
{
    private sealed class FakeRegistryAccess : IWindowsRegistryAccess
    {
        public Dictionary<string, Dictionary<string, object>> Keys { get; } = new(StringComparer.OrdinalIgnoreCase);
        public int ReadCount { get; private set; }
        public int WriteCount { get; private set; }
        public List<(string KeyPath, string ValueName, object Value)> Writes { get; } = [];

        public bool KeyExists(string subKeyPath)
        {
            ReadCount++;
            return Keys.ContainsKey(subKeyPath);
        }

        public string? ReadStringValue(string subKeyPath, string valueName)
        {
            ReadCount++;
            if (Keys.TryGetValue(subKeyPath, out var values) &&
                values.TryGetValue(valueName, out var value) &&
                value is string s)
            {
                return s;
            }

            return null;
        }

        public void WriteStringValue(string subKeyPath, string valueName, string value)
        {
            WriteCount++;
            Writes.Add((subKeyPath, valueName, value));
            if (!Keys.TryGetValue(subKeyPath, out var values))
            {
                values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                Keys[subKeyPath] = values;
            }

            values[valueName] = value;
        }

        public void WriteDwordValue(string subKeyPath, string valueName, int value)
        {
            WriteCount++;
            Writes.Add((subKeyPath, valueName, value));
            if (!Keys.TryGetValue(subKeyPath, out var values))
            {
                values = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                Keys[subKeyPath] = values;
            }

            values[valueName] = value;
        }
    }

    [Fact]
    public void EnsureRegistered_RegistersAumidIconAndSettingsOnFirstRun()
    {
        var registry = new FakeRegistryAccess();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var iconPath = @"C:\Users\Test\AppData\Roaming\ai-manager\app-icon.png";
        var extracted = false;

        var changed = WindowsNotificationRegistrar.EnsureRegistered(
            isWindows: true,
            registry,
            iconPath,
            files.Contains,
            path =>
            {
                extracted = true;
                files.Add(path);
            });

        Assert.True(changed);
        Assert.True(extracted);
        Assert.Equal("ai-manager", registry.ReadStringValue(WindowsNotificationRegistrar.AppUserModelKeyPath, "DisplayName"));
        Assert.Equal(iconPath, registry.ReadStringValue(WindowsNotificationRegistrar.AppUserModelKeyPath, "IconUri"));
        Assert.True(registry.KeyExists(WindowsNotificationRegistrar.NotificationSettingsKeyPath));
        Assert.Equal(1, registry.Keys[WindowsNotificationRegistrar.NotificationSettingsKeyPath]["ShowInActionCenter"]);
    }

    [Fact]
    public void EnsureRegistered_SkipsAllWritesWhenAlreadyRegistered()
    {
        var registry = new FakeRegistryAccess();
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var iconPath = @"C:\Users\Test\AppData\Roaming\ai-manager\app-icon.png";

        WindowsNotificationRegistrar.EnsureRegistered(
            isWindows: true,
            registry,
            iconPath,
            files.Contains,
            path => files.Add(path));

        var writesAfterFirst = registry.WriteCount;
        var extractedAgain = false;

        var changed = WindowsNotificationRegistrar.EnsureRegistered(
            isWindows: true,
            registry,
            iconPath,
            files.Contains,
            _ => extractedAgain = true);

        Assert.False(changed);
        Assert.False(extractedAgain);
        Assert.Equal(writesAfterFirst, registry.WriteCount);
    }

    [Fact]
    public void EnsureRegistered_UpdatesIconUriWithoutOverwritingExistingSettingsKey()
    {
        var registry = new FakeRegistryAccess();
        var oldIcon = @"C:\Old\app-icon.png";
        var newIcon = @"C:\New\app-icon.png";
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { newIcon };

        registry.WriteStringValue(WindowsNotificationRegistrar.AppUserModelKeyPath, "DisplayName", "ai-manager");
        registry.WriteStringValue(WindowsNotificationRegistrar.AppUserModelKeyPath, "IconUri", oldIcon);
        registry.WriteDwordValue(WindowsNotificationRegistrar.NotificationSettingsKeyPath, "Enabled", 0);
        registry.Writes.Clear();

        var changed = WindowsNotificationRegistrar.EnsureRegistered(
            isWindows: true,
            registry,
            newIcon,
            files.Contains,
            null);

        Assert.True(changed);
        var singleWrite = Assert.Single(registry.Writes);
        Assert.Equal(WindowsNotificationRegistrar.AppUserModelKeyPath, singleWrite.KeyPath);
        Assert.Equal("IconUri", singleWrite.ValueName);
        Assert.Equal(newIcon, singleWrite.Value);
        Assert.Equal(0, registry.Keys[WindowsNotificationRegistrar.NotificationSettingsKeyPath]["Enabled"]);
    }

    [Fact]
    public void EnsureRegistered_DoesNothingOnNonWindows()
    {
        var registry = new FakeRegistryAccess();
        var extractCalled = false;

        var changed = WindowsNotificationRegistrar.EnsureRegistered(
            isWindows: false,
            registry,
            "/tmp/app-icon.png",
            _ => false,
            _ => extractCalled = true);

        Assert.False(changed);
        Assert.False(extractCalled);
        Assert.Equal(0, registry.ReadCount);
        Assert.Equal(0, registry.WriteCount);
    }

    [Fact]
    public void BuildWindowsToastPowerShellScript_UsesRegisteredAppIdAndEscapesXmlAndQuotes()
    {
        var script = DesktopNotificationService.BuildWindowsToastPowerShellScript(
            "Bob's <Agent> & Co",
            "Say \"hi\" to 'world'");

        Assert.Contains("CreateToastNotifier('ai-manager').Show($toast)", script);
        Assert.Contains("Bob&apos;s &lt;Agent&gt; &amp; Co", script);
        Assert.Contains("Say &quot;hi&quot; to &apos;world&apos;", script);
    }
}
