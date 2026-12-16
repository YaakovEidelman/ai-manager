using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SessionArtifactsTests
{
    [Fact]
    public void CollectArtifacts_GathersCreatedEditedSubagentFilesAndFallbacks()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-artifacts-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "repo");
        var claudeRoot = Path.Combine(root, "claude");
        var projectsDir = Path.Combine(claudeRoot, "projects");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(projectsDir);

        try
        {
            var readmePath = Path.Combine(workDir, "docs", "report.md");
            Directory.CreateDirectory(Path.GetDirectoryName(readmePath)!);
            File.WriteAllText(readmePath, "# Summary\n\nAll good.");

            var helperPath = Path.Combine(workDir, "src", "Helper.cs");
            Directory.CreateDirectory(Path.GetDirectoryName(helperPath)!);
            File.WriteAllText(helperPath, "public class Helper {}");

            var imagePath = Path.Combine(workDir, "chart.png");
            File.WriteAllBytes(imagePath, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);

            var deletedPath = Path.Combine(workDir, "notes-deleted.md");

            var mainGroup = new ToolActivityGroupItem();
            mainGroup.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "t1",
                ToolName = "Write",
                Category = ToolCategory.Edit,
                Target = "docs/report.md",
                FilePath = "docs/report.md",
                WrittenContent = "initial draft"
            });
            mainGroup.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "t2",
                ToolName = "Edit",
                Category = ToolCategory.Edit,
                Target = "docs/report.md",
                FilePath = readmePath
            });
            mainGroup.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "t3",
                ToolName = "Write",
                Category = ToolCategory.Edit,
                Target = "notes-deleted.md",
                FilePath = deletedPath,
                WrittenContent = "# Snapshot\n\nStill visible."
            });
            mainGroup.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "t4",
                ToolName = "Write",
                Category = ToolCategory.Edit,
                Target = "chart.png",
                FilePath = imagePath
            });

            var subGroup = new ToolActivityGroupItem();
            subGroup.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "s1",
                ToolName = "Edit",
                Category = ToolCategory.Edit,
                Target = "src/Helper.cs",
                FilePath = helperPath
            });

            var artifacts = SessionArtifactsService.CollectArtifacts(
                workDir,
                sessionId: null,
                mainItems: [mainGroup],
                subagentStreams: [("Code Writer", new ConversationItem[] { subGroup })],
                claudeRootOverride: claudeRoot,
                claudeProjectsDirOverride: projectsDir);

            Assert.Equal(4, artifacts.Count);

            var md = Assert.Single(artifacts, a => string.Equals(a.Title, "report.md", StringComparison.Ordinal));
            Assert.Equal(ArtifactKind.Markdown, md.Kind);
            Assert.Equal("created", md.SourceLabel);
            Assert.Equal("docs/report.md", md.DisplayPath);
            Assert.Contains("# Summary", md.Content);
            Assert.True(md.IsMarkdownRenderable);
            Assert.True(md.ExistsOnDisk);

            var img = Assert.Single(artifacts, a => string.Equals(a.Title, "chart.png", StringComparison.Ordinal));
            Assert.Equal(ArtifactKind.Image, img.Kind);
            Assert.True(img.IsImageArtifact);
            Assert.Equal("image/png", img.MediaType);

            var deleted = Assert.Single(artifacts, a => string.Equals(a.Title, "notes-deleted.md", StringComparison.Ordinal));
            Assert.False(deleted.ExistsOnDisk);
            Assert.Equal("created · snapshot", deleted.SourceLabel);
            Assert.Contains("Still visible.", deleted.Content);

            var subEdited = Assert.Single(artifacts, a => string.Equals(a.Title, "Helper.cs", StringComparison.Ordinal));
            Assert.Equal(ArtifactKind.Code, subEdited.Kind);
            Assert.Equal("Code Writer · edited", subEdited.SourceLabel);
            Assert.Equal("src/Helper.cs", subEdited.DisplayPath);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CollectArtifacts_FindsPlanFromTranscriptSlugAndInlinePlan()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-plans-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "repo");
        var claudeRoot = Path.Combine(root, "claude");
        var plansDir = Path.Combine(claudeRoot, "plans");
        var projectsDir = Path.Combine(claudeRoot, "projects");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(plansDir);
        Directory.CreateDirectory(projectsDir);

        try
        {
            var planFile = Path.Combine(plansDir, "breezy-otter.md");
            File.WriteAllText(planFile, "# Build Artifacts Viewer\n\n1. Step one");

            var sessionId = "sess-plan-123";
            var encodedProject = PlatformPaths.EncodeClaudeProjectPath(workDir);
            var projectSessionDir = Path.Combine(projectsDir, encodedProject);
            Directory.CreateDirectory(projectSessionDir);
            File.WriteAllText(
                Path.Combine(projectSessionDir, $"{sessionId}.jsonl"),
                "{\"type\":\"assistant\",\"slug\":\"breezy-otter\"}\n");

            var diskPlanResult = SessionArtifactsService.CollectArtifacts(
                workDir,
                sessionId,
                mainItems: [],
                subagentStreams: null,
                claudeRootOverride: claudeRoot,
                claudeProjectsDirOverride: projectsDir);

            var diskPlan = Assert.Single(diskPlanResult);
            Assert.Equal(ArtifactKind.Plan, diskPlan.Kind);
            Assert.Equal("Build Artifacts Viewer", diskPlan.Title);
            Assert.Equal("claude plan", diskPlan.SourceLabel);
            Assert.True(diskPlan.IsMarkdownRenderable);
            Assert.True(diskPlan.ExistsOnDisk);

            var inlineSessionId = "sess-inline-456";
            File.WriteAllText(
                Path.Combine(projectSessionDir, $"{inlineSessionId}.jsonl"),
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"ExitPlanMode\",\"input\":{\"plan\":\"# Inline Plan\\n\\nDetails\"}}]}}\n");

            var inlineResult = SessionArtifactsService.CollectArtifacts(
                workDir,
                inlineSessionId,
                mainItems: [],
                subagentStreams: null,
                claudeRootOverride: claudeRoot,
                claudeProjectsDirOverride: projectsDir);

            var inlinePlan = Assert.Single(inlineResult);
            Assert.Equal(ArtifactKind.Plan, inlinePlan.Kind);
            Assert.Equal("Inline Plan", inlinePlan.Title);
            Assert.Equal("session transcript", inlinePlan.DisplayPath);
            Assert.False(inlinePlan.ExistsOnDisk);
            Assert.Contains("Details", inlinePlan.Content);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CollectArtifacts_IncludesAttachmentsAndLinkedFilesAndSkipsThinking()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-links-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "repo");
        Directory.CreateDirectory(workDir);

        try
        {
            var linkedPath = Path.Combine(workDir, "output.json");
            File.WriteAllText(linkedPath, "{\"ok\":true}");
            var fileUri = new Uri(linkedPath).AbsoluteUri;

            var items = new ConversationItem[]
            {
                new AssistantAttachmentItem
                {
                    Kind = "thinking",
                    Title = "thought",
                    TextContent = "internal reasoning"
                },
                new AssistantAttachmentItem
                {
                    Kind = "image",
                    Title = "screenshot",
                    MediaType = "image/png",
                    Base64Data = "iVBORw0KGgo="
                },
                new AssistantAttachmentItem
                {
                    Kind = "search_results",
                    Title = "Web results",
                    TextContent = "- Item 1"
                },
                new AssistantMessageItem
                {
                    Markdown = $"See [output.json]({fileUri}) for details."
                }
            };

            var artifacts = SessionArtifactsService.CollectArtifacts(
                workDir,
                sessionId: null,
                mainItems: items,
                claudeRootOverride: Path.Combine(root, "claude"),
                claudeProjectsDirOverride: Path.Combine(root, "projects"));

            Assert.Equal(3, artifacts.Count);
            Assert.DoesNotContain(artifacts, a => a.Title == "thought");
            Assert.Contains(artifacts, a => a.Title == "screenshot" && a.IsImageArtifact);
            Assert.Contains(artifacts, a => a.Title == "Web results" && a.Kind == ArtifactKind.Markdown);
            Assert.Contains(artifacts, a => a.Title == "output.json" && a.Kind == ArtifactKind.Data && a.SourceLabel == "linked in chat");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MainViewModel_ArtifactsModal_OpensFiltersNavigatesAndCloses()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-vm-artifacts-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var workDir = Path.Combine(root, "work");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);
        Directory.CreateDirectory(workDir);

        try
        {
            var docPath = Path.Combine(workDir, "notes.md");
            var codePath = Path.Combine(workDir, "Program.cs");
            File.WriteAllText(docPath, "# Notes\n\nHello");
            File.WriteAllText(codePath, "Console.WriteLine(1);");

            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            var record = new AgentRecord
            {
                Id = "a1",
                Name = "Test Agent",
                WorkingDirectory = workDir
            };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());
            var group = new ToolActivityGroupItem();
            group.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "e1",
                ToolName = "Write",
                Category = ToolCategory.Edit,
                Target = "notes.md",
                FilePath = docPath
            });
            group.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "e2",
                ToolName = "Edit",
                Category = ToolCategory.Edit,
                Target = "Program.cs",
                FilePath = codePath
            });
            agent.Items.Add(group);

            vm.OpenArtifactsModal(agent);

            Assert.True(vm.IsArtifactsModalOpen);
            Assert.Equal(2, vm.FilteredArtifacts.Count);
            Assert.NotNull(vm.SelectedArtifact);
            Assert.Equal("notes.md", vm.SelectedArtifact!.Title);
            Assert.True(vm.CanToggleSelectedArtifactRaw);

            vm.ToggleArtifactRawSource();
            Assert.True(vm.ShowArtifactRawSource);
            Assert.Equal("Rendered", vm.ArtifactRawToggleLabel);

            vm.SelectAdjacentArtifact(1);
            Assert.Equal("Program.cs", vm.SelectedArtifact!.Title);
            Assert.False(vm.ShowArtifactRawSource);
            Assert.False(vm.CanToggleSelectedArtifactRaw);

            vm.SetArtifactsCategoryFilter("docs");
            Assert.Single(vm.FilteredArtifacts);
            Assert.Equal("notes.md", vm.FilteredArtifacts[0].Title);

            vm.SetArtifactsCategoryFilter("all");
            vm.ArtifactsSearchText = "Program";
            Assert.Single(vm.FilteredArtifacts);
            Assert.Equal("Program.cs", vm.FilteredArtifacts[0].Title);

            vm.CloseArtifactsModal();
            Assert.False(vm.IsArtifactsModalOpen);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CollectArtifacts_ScansUnloadedSubagentTranscriptsAndTeamArtifacts()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-team-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "repo");
        var claudeRoot = Path.Combine(root, "claude");
        var projectsDir = Path.Combine(claudeRoot, "projects");
        var teamsDir = Path.Combine(claudeRoot, "teams");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(projectsDir);
        Directory.CreateDirectory(teamsDir);

        try
        {
            var sessionId = "lead-sess-123";
            var encodedProject = PlatformPaths.EncodeClaudeProjectPath(workDir);
            var projectDir = Path.Combine(projectsDir, encodedProject);
            var subagentsDir = Path.Combine(projectDir, sessionId, "subagents");
            Directory.CreateDirectory(subagentsDir);

            File.WriteAllText(
                Path.Combine(projectDir, $"{sessionId}.jsonl"),
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"Main turn.\"}]}}\n");

            var subFile = Path.Combine(workDir, "ui.html");
            File.WriteAllText(subFile, "<h1>Subagent HTML</h1>");
            File.WriteAllText(
                Path.Combine(subagentsDir, "agent-abc.meta.json"),
                "{\"description\":\"UI Builder\",\"agentType\":\"frontend\"}");
            File.WriteAllText(
                Path.Combine(subagentsDir, "agent-abc.jsonl"),
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"Write\",\"input\":{\"file_path\":\"ui.html\",\"content\":\"<h1>Subagent HTML</h1>\"}},{\"type\":\"text\",\"text\":\"Published https://claude.ai/artifacts/sub-111\"}]}}\n");

            var teamDir = Path.Combine(teamsDir, "alpha-team");
            var inboxesDir = Path.Combine(teamDir, "inboxes");
            Directory.CreateDirectory(inboxesDir);

            var mateSessionId = "mate-sess-999";
            var mateScript = Path.Combine(workDir, "diagram.svg");
            File.WriteAllText(mateScript, "<svg xmlns=\"http://www.w3.org/2000/svg\"></svg>");
            File.WriteAllText(
                Path.Combine(projectDir, $"{mateSessionId}.jsonl"),
                "{\"type\":\"assistant\",\"message\":{\"content\":[{\"type\":\"tool_use\",\"name\":\"Write\",\"input\":{\"file_path\":\"diagram.svg\",\"content\":\"<svg></svg>\"}}]}}\n");

            var escapedMateTranscript = Path.Combine(projectDir, $"{mateSessionId}.jsonl").Replace("\\", "\\\\");
            var escapedWorkDir = workDir.Replace("\\", "\\\\");
            File.WriteAllText(
                Path.Combine(teamDir, "config.json"),
                "{\"name\":\"alpha-team\",\"leadSessionId\":\"" + sessionId + "\",\"members\":[{\"name\":\"architect\",\"agentType\":\"designer\",\"cwd\":\"" + escapedWorkDir + "\",\"sessionId\":\"" + mateSessionId + "\",\"transcriptPath\":\"" + escapedMateTranscript + "\"}]}");

            File.WriteAllText(
                Path.Combine(inboxesDir, "reviewer.json"),
                "[{\"text\":\"Check this https://claude.ai/public/artifacts/team-222\"}]");

            var artifacts = SessionArtifactsService.CollectArtifacts(
                workDir,
                sessionId,
                mainItems: [],
                subagentStreams: null,
                claudeRootOverride: claudeRoot,
                claudeProjectsDirOverride: projectsDir);

            var htmlArtifact = Assert.Single(artifacts, a => string.Equals(a.Title, "ui.html", StringComparison.Ordinal));
            Assert.Equal(ArtifactKind.Html, htmlArtifact.Kind);
            Assert.Equal("web", htmlArtifact.FilterGroup);
            Assert.True(htmlArtifact.IsWebRenderable);
            Assert.True(htmlArtifact.CanToggleRawView);
            Assert.Equal("UI Builder · created", htmlArtifact.SourceLabel);

            var svgArtifact = Assert.Single(artifacts, a => string.Equals(a.Title, "diagram.svg", StringComparison.Ordinal));
            Assert.Equal(ArtifactKind.Html, svgArtifact.Kind);
            Assert.True(svgArtifact.IsWebRenderable);
            Assert.Equal("teammate · architect · created", svgArtifact.SourceLabel);

            var subWeb = Assert.Single(artifacts, a => string.Equals(a.Url, "https://claude.ai/artifacts/sub-111", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ArtifactKind.WebArtifact, subWeb.Kind);
            Assert.Equal("web", subWeb.FilterGroup);
            Assert.True(subWeb.IsWebRenderable);
            Assert.Contains("UI Builder", subWeb.SourceLabel);

            var teamWeb = Assert.Single(artifacts, a => string.Equals(a.Url, "https://claude.ai/public/artifacts/team-222", StringComparison.OrdinalIgnoreCase));
            Assert.Equal(ArtifactKind.WebArtifact, teamWeb.Kind);
            Assert.True(teamWeb.IsWebRenderable);
            Assert.Contains("teammate · reviewer", teamWeb.SourceLabel);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void MainViewModel_ArtifactsWorkspace_ReplacesChatAndGuardsWebViewUnderOverlays()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-vm-full-{Guid.NewGuid():N}");
        var claudeRoot = Path.Combine(root, "claude");
        var archiveDir = Path.Combine(root, "archive");
        var workDir = Path.Combine(root, "work");
        Directory.CreateDirectory(root);
        Directory.CreateDirectory(claudeRoot);
        Directory.CreateDirectory(archiveDir);
        Directory.CreateDirectory(workDir);

        try
        {
            var htmlPath = Path.Combine(workDir, "dashboard.html");
            File.WriteAllText(htmlPath, "<html><body>Hi</body></html>");

            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                archiveDir,
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            Assert.True(vm.IsEmptyWorkspaceVisible);
            Assert.False(vm.IsChatWorkspaceVisible);

            var record = new AgentRecord
            {
                Id = "a1",
                Name = "Web Agent",
                WorkingDirectory = workDir
            };
            var agent = new AgentViewModel(record, _ => { }, _ => { }, a => a());
            var group = new ToolActivityGroupItem();
            group.AddOrUpdateEntry(new ToolCallEntry
            {
                ToolUseId = "w1",
                ToolName = "Write",
                Category = ToolCategory.Edit,
                Target = "dashboard.html",
                FilePath = htmlPath
            });
            agent.Items.Add(group);

            vm.SelectAgent(agent);
            Assert.False(vm.IsEmptyWorkspaceVisible);
            Assert.True(vm.IsChatWorkspaceVisible);

            vm.OpenArtifactsModal(agent);
            Assert.True(vm.IsArtifactsModalOpen);
            Assert.False(vm.IsChatWorkspaceVisible);
            Assert.False(vm.IsEmptyWorkspaceVisible);
            Assert.True(vm.IsArtifactsTabSession);
            Assert.True(vm.IsArtifactsWebViewAllowed);
            Assert.True(vm.IsSessionWebArtifactVisible);
            Assert.False(vm.IsTeamWebViewVisible);

            vm.OpenPalette();
            Assert.True(vm.HasAnyOverlayModalOpen);
            Assert.False(vm.IsArtifactsWebViewAllowed);
            Assert.False(vm.IsSessionWebArtifactVisible);

            vm.ClosePalette();
            Assert.False(vm.HasAnyOverlayModalOpen);
            Assert.True(vm.IsArtifactsWebViewAllowed);
            Assert.True(vm.IsSessionWebArtifactVisible);

            vm.ToggleArtifactRawSource();
            Assert.False(vm.IsSessionWebArtifactVisible);
            vm.ToggleArtifactRawSource();
            Assert.True(vm.IsSessionWebArtifactVisible);

            vm.SetArtifactsTab("team");
            Assert.True(vm.IsArtifactsTabTeam);
            Assert.False(vm.IsSessionWebArtifactVisible);
            Assert.True(vm.IsTeamWebViewVisible);

            vm.SelectAgent(agent);
            Assert.False(vm.IsArtifactsModalOpen);
            Assert.True(vm.IsChatWorkspaceVisible);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
