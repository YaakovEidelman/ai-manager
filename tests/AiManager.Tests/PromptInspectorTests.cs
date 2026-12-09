using System.Text.Json;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class PromptInspectorTests
{
    [Fact]
    public void CollectSources_OrdersAllLayersAndMasksSecretsAndParsesTranscriptSnapshot()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-manager-prompt-{Guid.NewGuid():N}");
        var managedDir = Path.Combine(root, "managed");
        var claudeRoot = Path.Combine(root, "user-claude");
        var projectsDir = Path.Combine(claudeRoot, "projects");
        var workspaceParent = Path.Combine(root, "workspace");
        var repoDir = Path.Combine(workspaceParent, "my-app");
        var docsDir = Path.Combine(repoDir, "docs");
        var subDir = Path.Combine(repoDir, "src", "api");
        var projectRulesDir = Path.Combine(repoDir, ".claude", "rules");
        var userRulesDir = Path.Combine(claudeRoot, "rules");

        try
        {
            Directory.CreateDirectory(managedDir);
            Directory.CreateDirectory(userRulesDir);
            Directory.CreateDirectory(docsDir);
            Directory.CreateDirectory(subDir);
            Directory.CreateDirectory(projectRulesDir);
            Directory.CreateDirectory(Path.Combine(repoDir, ".claude"));

            File.WriteAllText(Path.Combine(managedDir, "CLAUDE.md"), "Managed policy rule.");
            File.WriteAllText(Path.Combine(claudeRoot, "CLAUDE.md"), "User global instructions.\nSee @user-guide.md for details.");
            File.WriteAllText(Path.Combine(claudeRoot, "user-guide.md"), "Imported user guide.");
            File.WriteAllText(Path.Combine(userRulesDir, "coding.md"), "Global coding standard.");

            File.WriteAllText(Path.Combine(workspaceParent, "CLAUDE.md"), "Workspace parent rule.");
            File.WriteAllText(Path.Combine(repoDir, "CLAUDE.md"), "Project root instructions.\nRead @docs/arch.md.");
            File.WriteAllText(Path.Combine(docsDir, "arch.md"), "Architecture overview.");
            File.WriteAllText(Path.Combine(repoDir, ".claude", "CLAUDE.md"), "Hidden project .claude instructions.");
            File.WriteAllText(Path.Combine(repoDir, "CLAUDE.local.md"), "Local personal repo instructions.");
            File.WriteAllText(
                Path.Combine(projectRulesDir, "backend.md"),
                "---\npaths:\n  - \"src/api/**\"\n---\nValidate all inputs.");
            File.WriteAllText(Path.Combine(subDir, "CLAUDE.md"), "API directory instructions.");

            var encodedRepo = PlatformPaths.EncodeClaudeProjectPath(repoDir);
            var memoryDir = Path.Combine(projectsDir, encodedRepo, "memory");
            Directory.CreateDirectory(memoryDir);
            File.WriteAllText(Path.Combine(memoryDir, "MEMORY.md"), "# Memory Index\n- user_prefs.md");
            File.WriteAllText(Path.Combine(memoryDir, "user_prefs.md"), "Prefers concise answers.");

            var sessionId = "11111111-2222-3333-4444-555555555555";
            var transcriptPath = Path.Combine(projectsDir, encodedRepo, $"{sessionId}.jsonl");
            var snapshotLine = JsonSerializer.Serialize(new
            {
                type = "attachment",
                attachment = new
                {
                    type = "prompt_snapshot",
                    systemPrompt = new[]
                    {
                        "Static Claude identity header.",
                        "__SYSTEM_PROMPT_DYNAMIC_BOUNDARY__",
                        "Dynamic workspace details."
                    }
                }
            });
            File.WriteAllText(transcriptPath, snapshotLine + Environment.NewLine);

            var env = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["AWS_REGION"] = "us-east-1",
                ["MY_SECRET_TOKEN"] = "super-secret-value"
            };

            var sources = PromptInspectorService.CollectSources(
                repoDir,
                sessionId: sessionId,
                modelName: "claude-opus-5-5",
                permissionMode: "auto",
                isBedrock: true,
                bedrockRegion: "us-east-1",
                mergedEnvironment: env,
                sessionNotes: "Check PR comments tomorrow.",
                claudeRootOverride: claudeRoot,
                managedPolicyRootOverride: managedDir,
                claudeProjectsDirOverride: projectsDir);

            var scopes = sources.Select(s => (s.Title, s.Scope)).ToList();

            var managedIdx = scopes.FindIndex(x => x.Title == "managed CLAUDE.md" && x.Scope == "managed policy");
            var userGlobalIdx = scopes.FindIndex(x => x.Title == "CLAUDE.md" && x.Scope == "user global");
            var userImportIdx = scopes.FindIndex(x => x.Title == "@user-guide.md" && x.Scope == "user @import");
            var userRuleIdx = scopes.FindIndex(x => x.Title == "rules/coding.md" && x.Scope == "user rule");
            var ancestorIdx = scopes.FindIndex(x => x.Scope == "ancestor");
            var projectIdx = scopes.FindIndex(x => x.Title == "CLAUDE.md" && x.Scope == "project");
            var projectImportIdx = scopes.FindIndex(x => x.Title == "@docs/arch.md" && x.Scope == "project @import");
            var dotClaudeIdx = scopes.FindIndex(x => x.Title == ".claude/CLAUDE.md" && x.Scope == "project");
            var localIdx = scopes.FindIndex(x => x.Title == "CLAUDE.local.md" && x.Scope == "project local");
            var projectRuleIdx = scopes.FindIndex(x => x.Title == "rules/backend.md" && x.Scope == "project rule");
            var subdirIdx = scopes.FindIndex(x => x.Title == "src/api/CLAUDE.md" && x.Scope == "subdir on-demand");
            var memoryIdx = scopes.FindIndex(x => x.Title == "MEMORY.md" && x.Scope == "auto-memory");
            var topicIdx = scopes.FindIndex(x => x.Title == "user_prefs.md" && x.Scope == "auto-memory topic");
            var snapshotIdx = scopes.FindIndex(x => x.Title == "system prompt (snapshot)" && x.Scope == "claude runtime");
            var runtimeIdx = scopes.FindIndex(x => x.Title == "session runtime" && x.Scope == "runtime config");
            var notesIdx = scopes.FindIndex(x => x.Title == "ai-manager notes" && x.Scope == "scratchpad");

            Assert.True(managedIdx >= 0);
            Assert.True(managedIdx < userGlobalIdx);
            Assert.True(userGlobalIdx < userImportIdx);
            Assert.True(userImportIdx < userRuleIdx);
            Assert.True(userRuleIdx < ancestorIdx);
            Assert.True(ancestorIdx < projectIdx);
            Assert.True(projectIdx < projectImportIdx);
            Assert.True(projectImportIdx < dotClaudeIdx);
            Assert.True(dotClaudeIdx < localIdx);
            Assert.True(localIdx < projectRuleIdx);
            Assert.True(projectRuleIdx < subdirIdx);
            Assert.True(subdirIdx < memoryIdx);
            Assert.True(memoryIdx < topicIdx);
            Assert.True(topicIdx < snapshotIdx);
            Assert.True(snapshotIdx < runtimeIdx);
            Assert.True(runtimeIdx < notesIdx);

            Assert.Contains("when matching src/api/**", sources[projectRuleIdx].LoadBehavior);
            Assert.Contains("Static Claude identity header.", sources[snapshotIdx].Content);
            Assert.Contains("Dynamic workspace details.", sources[snapshotIdx].Content);
            Assert.DoesNotContain("__SYSTEM_PROMPT_DYNAMIC_BOUNDARY__", sources[snapshotIdx].Content);

            Assert.Contains("MY_SECRET_TOKEN=***", sources[runtimeIdx].Content);
            Assert.DoesNotContain("super-secret-value", sources[runtimeIdx].Content);
            Assert.Contains("AWS_REGION=us-east-1", sources[runtimeIdx].Content);
            Assert.Equal("personal only · not sent to claude", sources[notesIdx].LoadBehavior);

            for (var i = 0; i < sources.Count; i++)
            {
                Assert.Equal(i + 1, sources[i].Order);
            }
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void CollectSources_GuardsImportCyclesAndSkipsEmailAndFencedMentions()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-manager-cycles-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "user-claude");
        var repoDir = Path.Combine(root, "repo");

        try
        {
            Directory.CreateDirectory(claudeRoot);
            Directory.CreateDirectory(repoDir);

            File.WriteAllText(
                Path.Combine(repoDir, "CLAUDE.md"),
                "Contact dev@example.com for help.\n```\n@ignored.md\n```\nLoad @a.md.\n");
            File.WriteAllText(Path.Combine(repoDir, "ignored.md"), "Should not be imported from fence.");
            File.WriteAllText(Path.Combine(repoDir, "a.md"), "File A references @b.md.");
            File.WriteAllText(Path.Combine(repoDir, "b.md"), "File B cycles back to @a.md.");

            var sources = PromptInspectorService.CollectSources(
                repoDir,
                claudeRootOverride: claudeRoot,
                managedPolicyRootOverride: Path.Combine(root, "missing-managed"),
                claudeProjectsDirOverride: Path.Combine(root, "missing-projects"));

            Assert.Contains(sources, s => s.Title == "@a.md");
            Assert.Contains(sources, s => s.Title == "@b.md");
            Assert.DoesNotContain(sources, s => s.Title == "@ignored.md");
            Assert.Equal(1, sources.Count(s => s.Title == "@a.md"));
            Assert.Equal(1, sources.Count(s => s.Title == "@b.md"));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task MainViewModel_PromptInspectorModalOpensNavigatesRefreshesAndCloses()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-manager-vm-prompt-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, ".claude");
        var archiveDir = Path.Combine(root, "archive");
        var metaPath = Path.Combine(root, "meta.json");
        var cachePath = Path.Combine(root, "cache.json");
        var workDir = Path.Combine(root, "work");

        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(workDir);
        File.WriteAllText(Path.Combine(workDir, "CLAUDE.md"), "Project instructions for VM test.");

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
            vm.NewAgentName = "prompt-vm-agent";
            await vm.CreateAgentAsync();

            var agent = Assert.Single(vm.DoneAgents);
            agent.Notes = "Private note for user only.";

            vm.OpenPromptInspector(agent);

            Assert.True(vm.IsPromptModalOpen);
            Assert.Same(agent, vm.PromptModalAgent);
            Assert.True(vm.PromptSources.Count >= 3);
            Assert.NotNull(vm.SelectedPromptSource);
            Assert.True(vm.SelectedPromptSource!.IsSelected);

            var first = vm.SelectedPromptSource;
            vm.SelectAdjacentPromptSource(1);
            Assert.NotSame(first, vm.SelectedPromptSource);
            Assert.True(vm.SelectedPromptSource!.IsSelected);
            Assert.False(first.IsSelected);

            File.WriteAllText(Path.Combine(workDir, "CLAUDE.local.md"), "Added after modal opened.");
            vm.RefreshPromptInspector();
            Assert.Contains(vm.PromptSources, s => s.Title == "CLAUDE.local.md");

            vm.ClosePromptModal();
            Assert.False(vm.IsPromptModalOpen);

            await vm.ShutdownAllAsync();
        }
        finally
        {
            await Task.Delay(50);
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
