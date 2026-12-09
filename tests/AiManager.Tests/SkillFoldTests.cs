using System.Collections.ObjectModel;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class SkillFoldTests
{
    [Fact]
    public void ParseStreamLine_LiveSyntheticSkillPrompt_EmitsSkillPromptEventWithBaseDirName()
    {
        var winLine = """
            {"type":"user","isSynthetic":true,"uuid":"u-win","message":{"role":"user","content":[{"type":"text","text":"Base directory for this skill: C:\\Users\\me\\.claude\\skills\\claude-api\n\n# Building LLM-Powered Applications\n\nInstructions"}]}}
            """;

        var winEvents = ClaudeProtocol.ParseStreamLine(winLine);
        var winSkill = Assert.IsType<SkillPromptEvent>(Assert.Single(winEvents));
        Assert.Equal("claude-api", winSkill.SkillName);
        Assert.Contains("# Building LLM-Powered Applications", winSkill.Content);

        var linuxLine = """
            {"type":"user","isSynthetic":true,"uuid":"u-lin","message":{"role":"user","content":"Base directory for this skill: /home/me/.claude/skills/create-pr/\n\nBody"}}
            """;

        var linuxEvents = ClaudeProtocol.ParseStreamLine(linuxLine);
        var linuxSkill = Assert.IsType<SkillPromptEvent>(Assert.Single(linuxEvents));
        Assert.Equal("create-pr", linuxSkill.SkillName);
        Assert.DoesNotContain(linuxEvents, e => e is UserTextEvent);
    }

    [Fact]
    public void ParseStreamLine_SyntheticSkillWithoutBaseDir_InfersHeadingOrFallback()
    {
        var headingLine = """
            {"type":"user","isSynthetic":true,"uuid":"u-h","message":{"role":"user","content":[{"type":"text","text":"\n## My Custom Skill\n\nDetails"}]}}
            """;

        var headingSkill = Assert.IsType<SkillPromptEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(headingLine)));
        Assert.Equal("My Custom Skill", headingSkill.SkillName);

        var plainLine = """
            {"type":"user","isSynthetic":true,"uuid":"u-p","message":{"role":"user","content":"Just plain skill instructions"}}
            """;

        var plainSkill = Assert.IsType<SkillPromptEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(plainLine)));
        Assert.Equal("skill", plainSkill.SkillName);
    }

    [Fact]
    public void ParseStreamLine_TranscriptIsMetaWithSourceToolOrBaseDir_EmitsSkillAndIgnoresOtherMeta()
    {
        var transcriptSkillLine = """
            {"type":"user","isMeta":true,"sourceToolUseID":"toolu_123","uuid":"u-t","message":{"role":"user","content":[{"type":"text","text":"Base directory for this skill: /tmp/skills/review-pr\n\n# Review PR"}]}}
            """;

        var skillEv = Assert.IsType<SkillPromptEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(transcriptSkillLine)));
        Assert.Equal("review-pr", skillEv.SkillName);

        var caveatLine = """
            {"type":"user","isMeta":true,"uuid":"u-cav","message":{"role":"user","content":"<local-command-caveat>Caveat: local command output</local-command-caveat>"}}
            """;
        Assert.Empty(ClaudeProtocol.ParseStreamLine(caveatLine));

        var plainMetaLine = """
            {"type":"user","isMeta":true,"uuid":"u-meta","message":{"role":"user","content":"internal metadata without skill"}}
            """;
        Assert.Empty(ClaudeProtocol.ParseStreamLine(plainMetaLine));
    }

    [Fact]
    public void ConversationBuilder_SkillPromptEvent_DefaultsFoldedAndToggles()
    {
        var builder = new ConversationBuilder();
        var items = new ObservableCollection<ConversationItem>();
        var ts = DateTimeOffset.UtcNow;

        builder.Apply(items, new SkillPromptEvent("u1", "claude-api", "Full prompt text", null, ts));

        var item = Assert.IsType<SkillPromptItem>(Assert.Single(items));
        Assert.Equal("claude-api", item.SkillName);
        Assert.Equal("Full prompt text", item.Content);
        Assert.False(item.IsExpanded);
        Assert.Equal("\u25b8 skill: claude-api", item.SummaryLine);

        item.ToggleExpanded();
        Assert.True(item.IsExpanded);
        Assert.Equal("\u25be skill: claude-api", item.SummaryLine);
    }

    [Fact]
    public void AgentViewModel_SkillPromptEvent_FoldsWithoutAddingUserDotAndRespondsToExpandAll()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var ts = DateTimeOffset.UtcNow;
        agent.ApplyStreamEventForTesting(new UserTextEvent("u1", "run skill", null, ts));
        agent.ApplyStreamEventForTesting(new SkillPromptEvent("u2", "rex", "Skill instructions", null, ts));

        Assert.Single(agent.UserMessageDots);
        var skillItem = Assert.Single(agent.Items.OfType<SkillPromptItem>());
        Assert.False(skillItem.IsExpanded);
        Assert.Equal("rex", skillItem.SkillName);

        agent.SetAllToolGroupsExpanded(true);
        Assert.True(skillItem.IsExpanded);

        agent.SetAllToolGroupsExpanded(false);
        Assert.False(skillItem.IsExpanded);
    }

    [Fact]
    public void ParseStreamLine_SkillToolUse_ExtractsSkillAndArgsTarget()
    {
        var line = """
            {"type":"assistant","uuid":"a1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_1","name":"Skill","input":{"skill":"claude-api","args":"pricing tokens"}}]}}
            """;

        var ev = Assert.IsType<ToolUseEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(line)));
        Assert.Equal("Skill", ev.Entry.ToolName);
        Assert.Equal("claude-api pricing tokens", ev.Entry.Target);
    }
}
