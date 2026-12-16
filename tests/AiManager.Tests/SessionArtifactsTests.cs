using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SessionArtifactsTests
{
    [Fact]
    public void OpenArtifactsInBrowser_LaunchesClaudeArtifactsUrl()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-art-browser-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var launchedUrls = new List<string>();
            var vm = new MainViewModel(store, catalog)
            {
                ExternalUrlLauncher = url =>
                {
                    launchedUrls.Add(url);
                    return true;
                }
            };

            vm.OpenArtifactsInBrowser();

            var launched = Assert.Single(launchedUrls);
            Assert.Equal(MainViewModel.DefaultClaudeArtifactsUrl, launched);
            Assert.Equal("https://claude.ai/artifacts", launched);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
