using System.Buffers.Binary;
using Xunit;

namespace AiManager.Tests;

public sealed class AppIconTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AiManager.sln")))
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate AiManager.sln");
    }

    [Fact]
    public void AppIconAssets_ExistAndHaveValidFormats()
    {
        var root = FindRepoRoot();
        var pngAsset = Path.Combine(root, "src", "AiManager", "Assets", "app-icon.png");
        var icoAsset = Path.Combine(root, "src", "AiManager", "Assets", "app-icon.ico");
        var pngPackaging = Path.Combine(root, "packaging", "ai-manager.png");
        var svgPackaging = Path.Combine(root, "packaging", "ai-manager.svg");
        var desktopPackaging = Path.Combine(root, "packaging", "ai-manager.desktop");

        Assert.True(File.Exists(pngAsset));
        Assert.True(File.Exists(icoAsset));
        Assert.True(File.Exists(pngPackaging));
        Assert.True(File.Exists(svgPackaging));
        Assert.True(File.Exists(desktopPackaging));

        var pngBytes = File.ReadAllBytes(pngAsset);
        Assert.True(pngBytes.Length > 24);
        Assert.Equal([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A], pngBytes[..8]);
        var width = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(16, 4));
        var height = BinaryPrimitives.ReadInt32BigEndian(pngBytes.AsSpan(20, 4));
        Assert.Equal(256, width);
        Assert.Equal(256, height);

        var icoBytes = File.ReadAllBytes(icoAsset);
        Assert.True(icoBytes.Length > 6);
        Assert.Equal([0x00, 0x00, 0x01, 0x00], icoBytes[..4]);
        var entryCount = BinaryPrimitives.ReadUInt16LittleEndian(icoBytes.AsSpan(4, 2));
        Assert.True(entryCount >= 5);

        var svgText = File.ReadAllText(svgPackaging);
        Assert.Contains("<svg", svgText, StringComparison.Ordinal);

        var desktopText = File.ReadAllText(desktopPackaging);
        Assert.Contains("Icon=ai-manager", desktopText, StringComparison.Ordinal);
    }
}
