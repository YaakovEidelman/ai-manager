using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class MentionsAndModelSwitcherTests
{
    [Fact]
    public void TryFindActiveMention_DetectsValidMentionsAndIgnoresEmails()
    {
        Assert.True(FileMentionService.TryFindActiveMention("@", 1, out var span1));
        Assert.Equal(0, span1.StartIndex);
        Assert.Equal(1, span1.Length);
        Assert.Equal(string.Empty, span1.Query);

        Assert.True(FileMentionService.TryFindActiveMention("please check @App.cs and @Other", 20, out var span2));
        Assert.Equal(13, span2.StartIndex);
        Assert.Equal(7, span2.Length);
        Assert.Equal("App.cs", span2.Query);

        Assert.True(FileMentionService.TryFindActiveMention("(@src/Main", 10, out var span3));
        Assert.Equal(1, span3.StartIndex);
        Assert.Equal("src/Main", span3.Query);

        Assert.False(FileMentionService.TryFindActiveMention("email me@example.com", 20, out _));
        Assert.False(FileMentionService.TryFindActiveMention("@ foo", 5, out _));
        Assert.False(FileMentionService.TryFindActiveMention("check @file ", 12, out _));
    }

    [Fact]
    public void ApplyMention_HandlesFilesDirectoriesAndSpaces()
    {
        var fileItem = new FileMentionItem("src/MainViewModel.cs", false);
        Assert.True(FileMentionService.TryFindActiveMention("read @main soon", 10, out var span1));
        var (text1, caret1) = FileMentionService.ApplyMention("read @main soon", span1, fileItem);
        Assert.Equal("read @src/MainViewModel.cs soon", text1);
        Assert.Equal("read @src/MainViewModel.cs".Length, caret1);

        var (text2, caret2) = FileMentionService.ApplyMention("read @main", new MentionSpan(5, 5, "main"), fileItem);
        Assert.Equal("read @src/MainViewModel.cs ", text2);
        Assert.Equal(text2.Length, caret2);

        var dirItem = new FileMentionItem("src/Services", true);
        var (text3, caret3) = FileMentionService.ApplyMention("check @src", new MentionSpan(6, 4, "src"), dirItem);
        Assert.Equal("check @src/Services/", text3);
        Assert.Equal(text3.Length, caret3);

        var spacedFile = new FileMentionItem("docs/my notes.md", false);
        var (text4, _) = FileMentionService.ApplyMention("@my", new MentionSpan(0, 3, "my"), spacedFile);
        Assert.Equal("@\"docs/my notes.md\" ", text4);
    }

    [Fact]
    public void ListWorkspaceEntriesAndFilterEntries_SkipBuildDirsAndRankMatches()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-mentions-{Guid.NewGuid():N}");
        try
        {
            var srcDir = Path.Combine(tempDir, "src");
            var binDir = Path.Combine(tempDir, "bin", "Release");
            var gitDir = Path.Combine(tempDir, ".git");
            Directory.CreateDirectory(srcDir);
            Directory.CreateDirectory(binDir);
            Directory.CreateDirectory(gitDir);

            File.WriteAllText(Path.Combine(tempDir, "README.md"), "hi");
            File.WriteAllText(Path.Combine(srcDir, "MainViewModel.cs"), "class MainViewModel {}");
            File.WriteAllText(Path.Combine(srcDir, "AgentViewModel.cs"), "class AgentViewModel {}");
            File.WriteAllText(Path.Combine(binDir, "app.dll"), "binary");
            File.WriteAllText(Path.Combine(gitDir, "config"), "git");

            var entries = FileMentionService.ListWorkspaceEntries(tempDir);
            Assert.Contains(entries, e => e.RelativePath == "src" && e.IsDirectory);
            Assert.Contains(entries, e => e.RelativePath == "src/MainViewModel.cs" && !e.IsDirectory);
            Assert.Contains(entries, e => e.RelativePath == "README.md" && !e.IsDirectory);
            Assert.DoesNotContain(entries, e => e.RelativePath.Contains("bin/") || e.RelativePath == "bin");
            Assert.DoesNotContain(entries, e => e.RelativePath.Contains(".git"));

            var prefixMatches = FileMentionService.FilterEntries(entries, "main");
            Assert.NotEmpty(prefixMatches);
            Assert.Equal("src/MainViewModel.cs", prefixMatches[0].RelativePath);

            var fuzzyMatches = FileMentionService.FilterEntries(entries, "mvm");
            Assert.Contains(fuzzyMatches, e => e.RelativePath == "src/MainViewModel.cs");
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
    public void ClaudeProtocol_ParsesModelsAndSetModelRequest()
    {
        var req = ClaudeProtocol.BuildSetModelRequest("mdl_1", "sonnet");
        Assert.Contains("\"subtype\":\"set_model\"", req);
        Assert.Contains("\"model\":\"sonnet\"", req);

        var initJson = """
        {"type":"control_response","response":{"subtype":"success","request_id":"i1","response":{"models":[{"value":"opus","resolvedModel":"claude-opus-5-5","displayName":"Opus 5.5","description":"For complex work"},{"value":"claude-haiku-4-5-20251001","resolvedModel":"claude-haiku-4-5-20251001","displayName":"Haiku 4.5","description":"Fastest","overflow":true}]}}}
        """;

        var initEvents = ClaudeProtocol.ParseStreamLine(initJson);
        var modelsEv = Assert.Single(initEvents.OfType<AvailableModelsEvent>());
        Assert.Equal(2, modelsEv.Models.Count);
        Assert.Equal("claude-opus-5-5", modelsEv.Models[0].ResolvedModel);
        Assert.False(modelsEv.Models[0].IsOverflow);
        Assert.True(modelsEv.Models[1].IsOverflow);

        var setRespJson = """
        {"type":"control_response","response":{"subtype":"success","request_id":"m1","response":{"model":"claude-sonnet-5-5"}}}
        """;
        var setEvents = ClaudeProtocol.ParseStreamLine(setRespJson);
        var modelChanged = Assert.Single(setEvents.OfType<ModelChangedEvent>());
        Assert.Equal("claude-sonnet-5-5", modelChanged.Model);
    }

    [Fact]
    public async Task AgentViewModel_FormatsShortModelAndSwitchesModel()
    {
        var changes = 0;
        var vm = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "agent", WorkingDirectory = "/tmp" },
            _ => changes++,
            _ => { },
            action => action());

        Assert.Equal("model: default", vm.ShortModelLabel);

        vm.ApplyStreamEventForTesting(new SessionInitEvent("s1", "claude-opus-5-5", "/tmp"));
        Assert.Equal("opus 5.5", vm.ShortModelLabel);

        await vm.SetModelAsync("sonnet", "claude-sonnet-5-5");
        Assert.Equal("sonnet", vm.Record.Model);
        Assert.Equal("sonnet 5.5", vm.ShortModelLabel);

        vm.ApplyStreamEventForTesting(new ModelChangedEvent("claude-haiku-4-5-20251001"));
        Assert.Equal("haiku 4.5", vm.ShortModelLabel);

        await vm.SetModelAsync("default", "claude-opus-5-5");
        Assert.Null(vm.Record.Model);
        Assert.Equal("opus 5.5", vm.ShortModelLabel);
        Assert.True(changes > 0);
    }

    [Fact]
    public void AgentStore_RoundTripsCachedModelsAndAgentModel()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"ai-manager-mdlstore-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new AgentStore(
                Path.Combine(tempDir, "agents.json"),
                Path.Combine(tempDir, "config.json"),
                Path.Combine(tempDir, "slash.json"),
                Path.Combine(tempDir, "models.json"));

            store.SaveAgents(
            [
                new AgentRecord
                {
                    Id = "a1",
                    Name = "test",
                    WorkingDirectory = "/tmp",
                    Model = "fable"
                }
            ]);

            store.SaveCachedModels(
            [
                new ModelOptionInfo("opus", "claude-opus-5-5", "Opus 5.5", "Complex work", false)
            ]);

            var loadedAgent = Assert.Single(store.LoadAgents());
            Assert.Equal("fable", loadedAgent.Model);

            var loadedModels = Assert.Single(store.LoadCachedModels());
            Assert.Equal("opus", loadedModels.Value);
            Assert.Equal("Opus 5.5", loadedModels.DisplayName);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
