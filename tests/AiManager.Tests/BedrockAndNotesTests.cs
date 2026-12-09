using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class BedrockAndNotesTests
{
    [Fact]
    public void BedrockHelper_DetectsBedrockAcrossEnvLayers()
    {
        Assert.False(BedrockHelper.IsBedrockEnabled(null, null, null, _ => null));
        Assert.True(BedrockHelper.IsBedrockEnabled(null, null, null, k => k == "CLAUDE_CODE_USE_BEDROCK" ? "1" : null));

        var settingsEnv = new Dictionary<string, string> { ["CLAUDE_CODE_USE_BEDROCK"] = "1" };
        var globalEnv = new Dictionary<string, string> { ["CLAUDE_CODE_USE_BEDROCK"] = "true" };
        var agentOverrideOff = new Dictionary<string, string> { ["CLAUDE_CODE_USE_BEDROCK"] = "0" };

        Assert.True(BedrockHelper.IsBedrockEnabled(null, null, settingsEnv, _ => null));
        Assert.True(BedrockHelper.IsBedrockEnabled(null, globalEnv, null, _ => null));
        Assert.False(BedrockHelper.IsBedrockEnabled(agentOverrideOff, globalEnv, settingsEnv, _ => "1"));
    }

    [Fact]
    public void BedrockHelper_ResolvesAwsRegionAndBuildsBedrockEnv()
    {
        var tempHome = Path.Combine(Path.GetTempPath(), $"ai-manager-aws-{Guid.NewGuid():N}");
        try
        {
            var awsDir = Path.Combine(tempHome, ".aws");
            Directory.CreateDirectory(awsDir);
            File.WriteAllText(Path.Combine(awsDir, "config"), "[default]\nregion = US-East-2\n");

            var region = BedrockHelper.GetEffectiveAwsRegion(null, null, null, _ => null, tempHome);
            Assert.Equal("us-east-2", region);

            var customEnv = new Dictionary<string, string>
            {
                ["AWS_PROFILE"] = "dev-sso",
                ["ANTHROPIC_API_KEY"] = "should-be-stripped"
            };
            var built = BedrockHelper.BuildBedrockEnvironment(customEnv, tempHome, _ => null);

            Assert.Equal("1", built["CLAUDE_CODE_USE_BEDROCK"]);
            Assert.Equal("us-east-2", built["AWS_REGION"]);
            Assert.Equal("dev-sso", built["AWS_PROFILE"]);
            Assert.False(built.ContainsKey("ANTHROPIC_API_KEY"));
        }
        finally
        {
            if (Directory.Exists(tempHome))
            {
                Directory.Delete(tempHome, recursive: true);
            }
        }
    }

    [Fact]
    public void ClaudeSettingsReader_ReadsGlobalAndProjectOverrides()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-settings-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(tempDir, ".claude");
        var projectDir = Path.Combine(tempDir, "repo");
        var projectClaude = Path.Combine(projectDir, ".claude");
        try
        {
            Directory.CreateDirectory(claudeRoot);
            Directory.CreateDirectory(projectClaude);

            File.WriteAllText(Path.Combine(claudeRoot, "settings.json"), """
            {
              "model": "opus",
              "permissions": { "defaultMode": "auto" },
              "env": { "CLAUDE_CODE_USE_BEDROCK": "0", "FOO": "1" }
            }
            """);

            File.WriteAllText(Path.Combine(projectClaude, "settings.local.json"), """
            {
              "model": "sonnet",
              "env": { "CLAUDE_CODE_USE_BEDROCK": "1", "AWS_REGION": "us-west-2", "ANTHROPIC_API_KEY": "bad" }
            }
            """);

            var parsed = ClaudeSettingsReader.Read(projectDir, claudeRoot);
            Assert.Equal("sonnet", parsed.DefaultModel);
            Assert.Equal("auto", parsed.DefaultPermissionMode);
            Assert.Equal("1", parsed.Env["CLAUDE_CODE_USE_BEDROCK"]);
            Assert.Equal("us-west-2", parsed.Env["AWS_REGION"]);
            Assert.Equal("1", parsed.Env["FOO"]);
            Assert.False(parsed.Env.ContainsKey("ANTHROPIC_API_KEY"));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void AgentViewModel_ApplyStartupInfo_ShowsModelBedrockAndContextBeforeFirstMessage()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-startup-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(tempDir, ".claude");
        var projectDir = Path.Combine(tempDir, "proj");
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(projectDir);
        try
        {
            File.WriteAllText(Path.Combine(claudeRoot, "settings.json"), """
            {
              "model": "opus",
              "permissions": { "defaultMode": "auto" }
            }
            """);

            var models = new List<ModelOptionInfo>
            {
                new("opus", "claude-opus-5-5", "Opus 5.5", "Complex work")
            };

            var agent = new AgentViewModel(
                new AgentRecord
                {
                    Id = "a1",
                    Name = "bedrock-agent",
                    WorkingDirectory = projectDir,
                    Environment = new Dictionary<string, string>
                    {
                        ["CLAUDE_CODE_USE_BEDROCK"] = "1",
                        ["AWS_REGION"] = "us-east-2"
                    }
                },
                _ => { },
                _ => { },
                action => action());

            agent.ApplyStartupInfo(null, null, models, claudeRoot, tempDir, _ => null);

            Assert.True(agent.IsBedrock);
            Assert.Equal("us-east-2", agent.BedrockRegion);
            Assert.Equal("bedrock \u00b7 us-east-2", agent.BedrockLabel);
            Assert.Equal("opus 5.5", agent.ShortModelLabel);
            Assert.Equal(1_000_000, agent.ContextWindowTokens);
            Assert.Equal("mode: auto", agent.PermissionModeLabel);

            agent.ApplyStreamEventForTesting(new ModelChangedEvent("us.anthropic.claude-opus-5-5-v1:0"));
            Assert.Equal("opus 5.5", agent.ShortModelLabel);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public async Task AgentNotesAndNewAgentBedrock_PersistCorrectly()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-manager-notes-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "work");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);
        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));

            var catalog = new ClaudeSessionCatalog(claudeRoot, archiveDir, metaPath, cachePath);
            var vm = new MainViewModel(store, catalog);

            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "bedrock-session";
            vm.SetNewAgentBedrock("true");
            Assert.True(vm.NewAgentUseBedrock);
            Assert.Contains("CLAUDE_CODE_USE_BEDROCK=1", vm.NewAgentBedrockEnvText);

            await vm.CreateAgentAsync();

            var created = Assert.Single(vm.DoneAgents);
            Assert.True(created.IsBedrock);
            Assert.NotNull(created.Record.Environment);
            Assert.Equal("1", created.Record.Environment!["CLAUDE_CODE_USE_BEDROCK"]);

            var originalUpdated = created.Record.UpdatedAtUtc;
            Assert.False(created.HasNotes);
            Assert.Equal("notes", created.NotesButtonLabel);

            created.ToggleNotes();
            Assert.True(created.IsNotesOpen);
            created.Notes = "Remember to verify IAM policy.";
            Assert.True(created.HasNotes);
            Assert.Equal("notes \u25cf", created.NotesButtonLabel);
            Assert.Equal(originalUpdated, created.Record.UpdatedAtUtc);

            await vm.ShutdownAllAsync();

            var reloadedVm = new MainViewModel(store, catalog);
            var reloaded = Assert.Single(reloadedVm.DoneAgents);
            Assert.Equal("Remember to verify IAM policy.", reloaded.Notes);
            Assert.True(reloaded.HasNotes);
            Assert.True(reloaded.IsBedrock);
            await reloadedVm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            Directory.Delete(root, recursive: true);
        }
    }
}
