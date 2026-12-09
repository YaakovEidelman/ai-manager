using System.Text.Json;
using AiManager.Models;
using AiManager.Services;
using AiManager.ViewModels;
using Xunit;

namespace AiManager.Tests;

public sealed class AskUserQuestionTests
{
    private const string SampleAskUserQuestionLine = """
        {"type":"control_request","request_id":"req_q_1","request":{"subtype":"can_use_tool","tool_name":"AskUserQuestion","tool_use_id":"toolu_q_1","requires_user_interaction":true,"input":{"questions":[{"question":"Which database should we use?","header":"Database","multiSelect":false,"options":[{"label":"PostgreSQL (Recommended)","description":"Managed RDS Postgres","markdown":"```sql\nSELECT 1;\n```"},{"label":"SQLite","description":"Local embedded file"}]},{"question":"Which features should be enabled?","header":"Features","multiSelect":true,"options":[{"label":"Auth","description":"OAuth + sessions"},{"label":"Search","description":"Full text search"},{"label":"Audit log","description":"Append-only log"}]}]}}}
        """;

    [Fact]
    public void ParseControlRequest_AskUserQuestion_ProducesQuestionEventAndNotPermissionPrompt()
    {
        var events = ClaudeProtocol.ParseStreamLine(SampleAskUserQuestionLine);
        var qEv = Assert.IsType<AskUserQuestionEvent>(Assert.Single(events));
        Assert.DoesNotContain(events, e => e is PermissionControlRequestEvent);

        var prompt = qEv.Prompt;
        Assert.Equal("req_q_1", prompt.RequestId);
        Assert.Equal("toolu_q_1", prompt.ToolUseId);
        Assert.Equal(2, prompt.Questions.Count);
        Assert.True(prompt.HasMultipleQuestions);
        Assert.True(prompt.IsOnQuestionStep);
        Assert.False(prompt.IsOnReviewStep);
        Assert.Equal("1 / 2", prompt.StepCounterText);
        Assert.Equal("continue \u2192", prompt.PrimaryActionLabel);

        var q1 = prompt.Questions[0];
        Assert.Equal("Database", q1.Header);
        Assert.False(q1.MultiSelect);
        Assert.Equal(2, q1.Options.Count);
        Assert.True(q1.Options[0].HasMarkdownPreview);
        Assert.True(q1.HasActiveMarkdown);

        var q2 = prompt.Questions[1];
        Assert.Equal("Features", q2.Header);
        Assert.True(q2.MultiSelect);
        Assert.Equal(3, q2.Options.Count);
    }

    [Fact]
    public async Task AskUserQuestionPrompt_SupportsScreensCustomAnswersMultiSelectAndReview()
    {
        var qEv = Assert.IsType<AskUserQuestionEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(SampleAskUserQuestionLine)));
        var prompt = qEv.Prompt;
        Dictionary<string, string>? submittedAnswers = null;
        prompt.SubmitCallback = (_, map) =>
        {
            submittedAnswers = map;
            return Task.CompletedTask;
        };

        var q1 = prompt.CurrentQuestion!;
        prompt.SelectOptionByNumber(1);
        Assert.True(q1.Options[0].IsSelected);
        Assert.Equal("PostgreSQL (Recommended)", q1.EffectiveAnswer);

        q1.CustomAnswer = "DynamoDB";
        Assert.True(q1.IsCustomSelected);
        Assert.False(q1.Options[0].IsSelected);
        Assert.Equal("DynamoDB", q1.EffectiveAnswer);

        await prompt.ContinueOrSubmitAsync();
        Assert.Equal(1, prompt.CurrentStepIndex);
        Assert.Equal("2 / 2", prompt.StepCounterText);
        Assert.Equal("review \u2192", prompt.PrimaryActionLabel);
        Assert.True(prompt.CanGoPrevious);

        var q2 = prompt.CurrentQuestion!;
        prompt.SelectOptionByNumber(1);
        prompt.SelectOptionByNumber(3);
        q2.CustomAnswer = "Webhooks";
        Assert.Equal("Auth, Audit log, Webhooks", q2.EffectiveAnswer);

        await prompt.ContinueOrSubmitAsync();
        Assert.True(prompt.IsOnReviewStep);
        Assert.Equal("review & submit", prompt.StepCounterText);
        Assert.Equal("submit", prompt.PrimaryActionLabel);

        prompt.PreviousStep();
        Assert.Equal(1, prompt.CurrentStepIndex);
        Assert.True(prompt.IsOnQuestionStep);

        prompt.GoToReview();
        Assert.True(prompt.IsOnReviewStep);

        await prompt.ContinueOrSubmitAsync();
        Assert.NotNull(submittedAnswers);
        Assert.Equal("DynamoDB", submittedAnswers!["Which database should we use?"]);
        Assert.Equal("Auth, Audit log, Webhooks", submittedAnswers["Which features should be enabled?"]);
    }

    [Fact]
    public void BuildAskUserQuestionAllowResponse_PreservesOriginalInputAndWritesAnswersMap()
    {
        var qEv = Assert.IsType<AskUserQuestionEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(SampleAskUserQuestionLine)));
        var json = ClaudeProtocol.BuildAskUserQuestionAllowResponse(
            qEv.Prompt.RequestId,
            qEv.Prompt.RawInput,
            new Dictionary<string, string>
            {
                ["Which database should we use?"] = "SQLite",
                ["Which features should be enabled?"] = "Auth, Search"
            });

        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        Assert.Equal("control_response", root.GetProperty("type").GetString());
        var resp = root.GetProperty("response");
        Assert.Equal("success", resp.GetProperty("subtype").GetString());
        Assert.Equal("req_q_1", resp.GetProperty("request_id").GetString());
        var inner = resp.GetProperty("response");
        Assert.Equal("allow", inner.GetProperty("behavior").GetString());

        var updated = inner.GetProperty("updatedInput");
        Assert.Equal(2, updated.GetProperty("questions").GetArrayLength());
        var answers = updated.GetProperty("answers");
        Assert.Equal("SQLite", answers.GetProperty("Which database should we use?").GetString());
        Assert.Equal("Auth, Search", answers.GetProperty("Which features should be enabled?").GetString());
    }

    [Fact]
    public async Task AgentViewModel_AskUserQuestion_SetsQuestionStatusSymbolAndResolvesOnSubmitOrCancel()
    {
        var agent = new AgentViewModel(
            new AgentRecord { Id = "a1", Name = "worker", WorkingDirectory = "/tmp" },
            _ => { },
            _ => { },
            action => action());

        var qEv = Assert.IsType<AskUserQuestionEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(SampleAskUserQuestionLine)));
        agent.ApplyStreamEventForTesting(qEv);

        Assert.Equal(AgentStatus.NeedsYou, agent.Status);
        Assert.True(agent.HasPendingQuestion);
        Assert.Equal("?", agent.StatusSymbol);
        Assert.Same(qEv.Prompt, agent.PendingQuestion);
        Assert.Contains(qEv.Prompt, agent.Items);

        qEv.Prompt.SelectOptionByNumber(2);
        await qEv.Prompt.SubmitAsync();

        Assert.True(qEv.Prompt.IsResolved);
        Assert.False(agent.HasPendingQuestion);
        Assert.Null(agent.PendingQuestion);
        Assert.Equal(AgentStatus.Working, agent.Status);
        Assert.Equal("\u25d0", agent.StatusSymbol);
        Assert.Contains("Database: SQLite", qEv.Prompt.ResolutionSummary);

        var qEv2 = Assert.IsType<AskUserQuestionEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(SampleAskUserQuestionLine)));
        agent.ApplyStreamEventForTesting(qEv2);
        Assert.Equal("?", agent.StatusSymbol);

        await qEv2.Prompt.CancelAsync();
        Assert.True(qEv2.Prompt.IsResolved);
        Assert.Equal("cancelled", qEv2.Prompt.ResolutionSummary);
        Assert.Equal(AgentStatus.Working, agent.Status);
    }

    [Fact]
    public void ParseStreamLine_AskUserQuestionToolUse_ExtractsReadableTarget()
    {
        var line = """
            {"type":"assistant","uuid":"a1","message":{"role":"assistant","content":[{"type":"tool_use","id":"toolu_q1","name":"AskUserQuestion","input":{"questions":[{"question":"First?","header":"Call path","options":[]},{"question":"Second?","header":"Auth","options":[]}]}}]}}
            """;

        var toolEv = Assert.IsType<ToolUseEvent>(Assert.Single(ClaudeProtocol.ParseStreamLine(line)));
        Assert.Equal("AskUserQuestion", toolEv.Entry.ToolName);
        Assert.Equal("Call path (+1)", toolEv.Entry.Target);
    }
}
