using AiManager.Models;
using AiManager.Services;
using Xunit;

namespace AiManager.Tests;

public sealed class AgentStoreTests
{
    [Fact]
    public void RoundTripsAgentsAndConfig()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(
                Path.Combine(tempDir, "agents.json"),
                Path.Combine(tempDir, "config.json"));

            var records = new List<AgentRecord>
            {
                new()
                {
                    Id = "a1",
                    Name = "fix-auth",
                    WorkingDirectory = "/home/alice/app",
                    SessionId = "s1",
                    Status = AgentStatus.NeedsYou,
                    ParentToolUseId = "p1"
                }
            };

            store.SaveAgents(records);
            store.SaveConfig(new AppConfig { Terminal = "kitty", LastFolder = "/home/alice/app" });

            var loadedAgents = store.LoadAgents();
            var loadedConfig = store.LoadConfig();

            Assert.Single(loadedAgents);
            Assert.Equal("fix-auth", loadedAgents[0].Name);
            Assert.Equal(AgentStatus.NeedsYou, loadedAgents[0].Status);
            Assert.Equal("p1", loadedAgents[0].ParentToolUseId);
            Assert.Equal("kitty", loadedConfig.Terminal);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
