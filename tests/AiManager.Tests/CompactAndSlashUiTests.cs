using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class CompactAndSlashUiTests
{
    [Fact]
    public void ParseAndBuild_CompactBoundaryAndSummary_AlwaysFoldsWithZeroDots()
    {
        var boundaryLine = """
            {"type":"system","subtype":"compact_boundary","uuid":"b1","timestamp":"2026-12-10T17:41:20.555Z","compactMetadata":{"trigger":"manual","preTokens":296728,"durationMs":71739}}
            """;
        var summaryLine = """
            {"type":"user","uuid":"u1","isCompactSummary":true,"isVisibleInTranscriptOnly":true,"message":{"role":"user","content":"This session is being continued from a previous conversation that ran out of context. The summary below covers the earlier portion of the conversation.\n\nSummary:\n1. Everything important"}}
            """;
        var localCmdOutLine = """
            {"type":"user","uuid":"u2","message":{"role":"user","content":"<local-command-stdout>Compacted </local-command-stdout>"}}
            """;

        var builder = new ConversationBuilder();
        var items = new ObservableCollection<ConversationItem>();

        foreach (var line in new[] { boundaryLine, summaryLine, localCmdOutLine })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                builder.Apply(items, ev);
            }
        }

        var compact = Assert.IsType<CompactSummaryItem>(Assert.Single(items));
        Assert.False(compact.IsExpanded);
        Assert.Equal("manual", compact.Trigger);
        Assert.Equal(296728, compact.PreTokens);
        Assert.True(compact.HasSummaryContent);
        Assert.Contains("Summary:", compact.SummaryContent);
        Assert.StartsWith("\u25b8 conversation compacted \u00b7 from 296.7k tokens", compact.SummaryLine);

        compact.ToggleExpanded();
        Assert.True(compact.IsExpanded);
        Assert.StartsWith("\u25be conversation compacted \u00b7 from 296.7k tokens", compact.SummaryLine);
    }

    [Fact]
    public void ParseStreamLine_CompactSummaryWithoutFlagsOrWithSynthetic_FoldsInsteadOfUserOrSkill()
    {
        var syntheticCompactLine = """
            {"type":"user","uuid":"u-syn","isSynthetic":true,"message":{"role":"user","content":[{"type":"text","text":"This session is being continued from a previous conversation that ran out of context. The summary below covers the earlier portion of the conversation.\n\nSummary text"}]}}
            """;

        var events = ClaudeProtocol.ParseStreamLine(syntheticCompactLine);
        var summaryEv = Assert.IsType<CompactSummaryEvent>(Assert.Single(events));
        Assert.Contains("Summary text", summaryEv.SummaryContent);
        Assert.DoesNotContain(events, e => e is UserTextEvent);
        Assert.DoesNotContain(events, e => e is SkillPromptEvent);

        var otherTranscriptOnlyLine = """
            {"type":"user","uuid":"u-vis","isVisibleInTranscriptOnly":true,"message":{"role":"user","content":"internal transcript note"}}
            """;
        Assert.Empty(ClaudeProtocol.ParseStreamLine(otherTranscriptOnlyLine));

        var snakeBoundaryLine = """
            {"type":"system","subtype":"microcompact_boundary","uuid":"b2","compact_metadata":{"pre_tokens":150000,"duration_ms":2500}}
            """;
        var boundaryEv = Assert.IsType<CompactBoundaryEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(snakeBoundaryLine)));
        Assert.Equal("auto", boundaryEv.Trigger);
        Assert.Equal(150000, boundaryEv.PreTokens);
        Assert.Equal(2500, boundaryEv.DurationMs);
    }

    [Fact]
    public void AgentViewModel_CompactingStatusAndSetAllExpanded_UpdateCorrectly()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-cmp", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var compactStatusOn = """{"type":"system","subtype":"status","status":"compacting"}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(compactStatusOn))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        Assert.True(agent.IsCompacting);
        Assert.Equal(AgentStatus.Working, agent.Status);
        Assert.Equal("compacting conversation...", agent.WorkingStatusText);

        var boundary = """{"type":"system","subtype":"compact_boundary","uuid":"b-live","compactMetadata":{"trigger":"auto","preTokens":180000}}""";
        var summary = """{"type":"user","uuid":"u-live","isCompactSummary":true,"isVisibleInTranscriptOnly":true,"message":{"role":"user","content":"This session is being continued from a previous conversation.\n\nSummary body"}}""";
        foreach (var line in new[] { boundary, summary })
        {
            foreach (var ev in ClaudeProtocol.ParseStreamLine(line))
            {
                agent.ApplyStreamEventForTesting(ev);
            }
        }

        Assert.False(agent.IsCompacting);
        var item = Assert.IsType<CompactSummaryItem>(Assert.Single(agent.Items));
        Assert.False(item.IsExpanded);
        Assert.Empty(agent.UserMessageDots);

        agent.SetAllToolGroupsExpanded(true);
        Assert.True(item.IsExpanded);

        agent.SetAllToolGroupsExpanded(false);
        Assert.False(item.IsExpanded);
    }

    [Fact]
    public void TryParseSlashCommand_ValidatesCommandsAndRejectsFilePaths()
    {
        Assert.True(AgentViewModel.TryParseSlashCommand("/compact", out var cmd1, out var args1));
        Assert.Equal("/compact", cmd1);
        Assert.Equal(string.Empty, args1);

        Assert.True(AgentViewModel.TryParseSlashCommand("  /compact focus on tests ", out var cmd2, out var args2));
        Assert.Equal("/compact", cmd2);
        Assert.Equal("focus on tests", args2);

        Assert.True(AgentViewModel.TryParseSlashCommand("/plugin:skill arg1", out var cmd3, out var args3));
        Assert.Equal("/plugin:skill", cmd3);
        Assert.Equal("arg1", args3);

        Assert.False(AgentViewModel.TryParseSlashCommand("/usr/bin/env", out _, out _));
        Assert.False(AgentViewModel.TryParseSlashCommand("/", out _, out _));
        Assert.False(AgentViewModel.TryParseSlashCommand("/123", out _, out _));
        Assert.False(AgentViewModel.TryParseSlashCommand("hello world", out _, out _));
    }

    [Fact]
    public async Task AgentViewModel_SlashCommandTurn_TracksRunningStatusOutputFailureAndNoDots()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a-slash", Name = "worker", WorkingDirectory = Directory.GetCurrentDirectory() },
            _ => { },
            _ => { },
            action => action());

        var item = agent.StartSlashCommandForTesting("/cost", description: "Show session cost and usage");

        Assert.Equal("/cost", item.CommandName);
        Assert.Equal("Show session cost and usage", item.Description);
        Assert.True(item.IsRunning);
        Assert.Equal("running...", item.StatusBadgeText);
        Assert.Equal("running /cost...", agent.WorkingStatusText);
        Assert.Empty(agent.UserMessageDots);

        var outLine = """{"type":"user","uuid":"u-out-1","message":{"role":"user","content":"<local-command-stdout>Total cost: $0.12</local-command-stdout>"}}""";
        foreach (var ev in ClaudeProtocol.ParseStreamLine(outLine))
        {
            agent.ApplyStreamEventForTesting(ev);
        }

        Assert.Equal("Total cost: $0.12", item.Output);
        Assert.True(item.HasOutput);

        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "end_turn", null));

        Assert.False(item.IsRunning);
        Assert.False(item.IsError);
        Assert.Equal("done", item.StatusBadgeText);
        Assert.Null(agent.ActiveSlashCommand);
        Assert.Equal("working", agent.WorkingStatusText);

        var compactSlash = agent.StartSlashCommandForTesting("/compact");
        Assert.True(agent.IsCompacting);
        Assert.Equal("compacting...", compactSlash.StatusBadgeText);
        agent.ApplyStreamEventForTesting(new CompactBoundaryEvent("b-c1", "manual", 95000, 1200, null, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new CompactSummaryEvent("s-c1", "This session is being continued.\n\nSummary:", null, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new SlashCommandOutputEvent("o-c1", "Compacted", false, null, DateTimeOffset.UtcNow));
        agent.ApplyStreamEventForTesting(new TurnResultEvent("s1", false, "success", "end_turn", null));

        Assert.False(compactSlash.IsRunning);
        Assert.Equal("compacted", compactSlash.StatusBadgeText);
        Assert.False(compactSlash.HasOutput);
        Assert.Single(agent.Items.OfType<CompactSummaryItem>());
        Assert.False(agent.Items.OfType<CompactSummaryItem>().Single().IsExpanded);

        await agent.SendMessageAsync("/context", "/nonexistent/claude", slashDescription: "Show current context usage");
        var failedItem = agent.Items.OfType<SlashCommandItem>().Last();
        Assert.False(failedItem.IsRunning);
        Assert.True(failedItem.IsError);
        Assert.Equal("failed", failedItem.StatusBadgeText);
        Assert.Empty(agent.UserMessageDots);
    }

    [Fact]
    public async Task MainViewModel_ComposerInputMode_DetectsShellSlashAndPlainModes()
    {
        var root = Path.Combine(Path.GetTempPath(), $"ai-mgr-mode-{Guid.NewGuid():N}");
        var workDir = Path.Combine(root, "my-repo");
        var claudeRoot = Path.Combine(root, ".claude");
        Directory.CreateDirectory(workDir);
        Directory.CreateDirectory(claudeRoot);

        try
        {
            var store = new AgentStore(
                Path.Combine(root, "agents.json"),
                Path.Combine(root, "config.json"),
                Path.Combine(root, "slash.json"),
                Path.Combine(root, "models.json"));
            var catalog = new ClaudeSessionCatalog(
                claudeRoot,
                Path.Combine(root, "archive"),
                Path.Combine(root, "meta.json"),
                Path.Combine(root, "cache.json"));

            var vm = new MainViewModel(store, catalog);
            vm.OpenNewAgent();
            vm.NewAgentFolder = workDir;
            vm.NewAgentName = "demo";
            await vm.CreateAgentAsync();

            Assert.False(vm.IsSpecialInputMode);
            Assert.False(vm.IsShellInputMode);
            Assert.False(vm.IsSlashInputMode);
            Assert.Equal(string.Empty, vm.InputModeBadgeText);

            vm.InputText = "!git status";
            Assert.True(vm.IsSpecialInputMode);
            Assert.True(vm.IsShellInputMode);
            Assert.False(vm.IsSlashInputMode);
            Assert.Equal("! shell", vm.InputModeBadgeText);
            Assert.Contains("my-repo", vm.InputModeHintText);
            Assert.Equal("enter to run", vm.InputModeActionHint);

            vm.InputText = "/compact";
            Assert.True(vm.IsSpecialInputMode);
            Assert.False(vm.IsShellInputMode);
            Assert.True(vm.IsSlashInputMode);
            Assert.Equal("/compact \u00b7 claude", vm.InputModeBadgeText);
            Assert.Contains("Summarize conversation", vm.InputModeHintText);

            vm.InputText = "/fork";
            Assert.Equal("/fork \u00b7 app", vm.InputModeBadgeText);

            vm.InputText = "/etc/hosts";
            Assert.False(vm.IsSlashInputMode);
            Assert.False(vm.IsSpecialInputMode);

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
