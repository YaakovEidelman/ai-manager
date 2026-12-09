using AiManager.Controls;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class CopyAndSubagentCollapseTests
{
    [Fact]
    public void CommandDetector_IdentifiesCommandsAndNormalizesPrompt()
    {
        Assert.True(CommandDetector.LooksLikeCommand("dotnet test -c Release"));
        Assert.True(CommandDetector.LooksLikeCommand("git status"));
        Assert.True(CommandDetector.LooksLikeCommand("npm run build"));
        Assert.True(CommandDetector.LooksLikeCommand("$ cargo test"));
        Assert.True(CommandDetector.LooksLikeCommand("AWS_REGION=us-east-2 aws s3 ls"));
        Assert.True(CommandDetector.LooksLikeCommand("./scripts/deploy.sh"));
        Assert.True(CommandDetector.LooksLikeCommand("cat foo.txt | grep bar"));
        Assert.True(CommandDetector.LooksLikeCommand("ls"));
        Assert.True(CommandDetector.LooksLikeCommand("claude --resume abc"));

        Assert.Equal("cargo test", CommandDetector.NormalizeForCopy("  $ cargo test  "));
        Assert.Equal("git status", CommandDetector.NormalizeForCopy("git status"));

        Assert.False(CommandDetector.LooksLikeCommand("MainViewModel"));
        Assert.False(CommandDetector.LooksLikeCommand("src/AiManager/App.axaml"));
        Assert.False(CommandDetector.LooksLikeCommand("true"));
        Assert.False(CommandDetector.LooksLikeCommand("x"));
        Assert.False(CommandDetector.LooksLikeCommand("https://example.com"));
        Assert.False(CommandDetector.LooksLikeCommand("{\"a\": 1}"));
    }

    [Fact]
    public void ToolCallEntry_IsCommand_MatchesExecutedCommands()
    {
        var cmdEntry = new ToolCallEntry
        {
            ToolUseId = "tu1",
            ToolName = "Bash",
            Category = ToolCategory.Command,
            Target = "dotnet build"
        };
        Assert.True(cmdEntry.IsCommand);

        var readEntry = new ToolCallEntry
        {
            ToolUseId = "tu2",
            ToolName = "Read",
            Category = ToolCategory.Read,
            Target = "Program.cs"
        };
        Assert.False(readEntry.IsCommand);

        var emptyCmd = new ToolCallEntry
        {
            ToolUseId = "tu3",
            ToolName = "Bash",
            Category = ToolCategory.Command,
            Target = string.Empty
        };
        Assert.False(emptyCmd.IsCommand);
    }

    [Fact]
    public void CopyIconButton_InitializesAndStoresCopyText()
    {
        var btn = new CopyIconButton
        {
            CopyText = "git status",
            IsCompact = true
        };

        Assert.Equal("git status", btn.CopyText);
        Assert.True(btn.IsCompact);
        Assert.Contains("copy-icon-btn", btn.Classes);
        Assert.Contains("compact", btn.Classes);
    }

    [Fact]
    public void AgentViewModel_SubagentsRemainCollapsedUntilUserExpands()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "main", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent(
            "t1", "tu_1", "Research docs", "Explore", null, 1, false, DateTimeOffset.UtcNow));

        Assert.True(agent.HasSubagents);
        Assert.False(agent.IsSubagentsExpanded);
        Assert.Equal("1 subagent", agent.SubagentsHeaderText);
        Assert.True(agent.HasWorkingSubagent);
        Assert.False(agent.HasNeedsYouSubagent);

        agent.ApplyStreamEventForTesting(new SubagentStartedEvent(
            "t2", "tu_2", "Run tests", "Test", null, 1, false, DateTimeOffset.UtcNow));

        Assert.False(agent.IsSubagentsExpanded);
        Assert.Equal("2 subagents", agent.SubagentsHeaderText);

        agent.ToggleSubagentsExpanded();
        Assert.True(agent.IsSubagentsExpanded);

        agent.ToggleSubagentsExpanded();
        Assert.False(agent.IsSubagentsExpanded);

        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("t1", "tu_1", "completed", "Done"));
        agent.ApplyStreamEventForTesting(new SubagentUpdatedEvent("t2", "tu_2", "completed", "Done"));
        Assert.False(agent.HasWorkingSubagent);
    }
}
