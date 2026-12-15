using SoftwareWorker.BYO.SDK.Acp;
using System.Text.Json;

namespace SoftwareWorker.BYO.Tests;

/// <summary>
/// The run meter reads each number where ACP agents report it, counts turns for agents that do not, and checks the
/// run's budget.
/// </summary>
public sealed class AgentRunMeterTests
{
    [Fact]
    public void Turns_ShouldBeCountedEachTimeTheAgentAnswersAfterItsToolCallsFinish()
    {
        var meter = new AgentRunMeter();
        Observe(meter, """{"sessionUpdate":"agent_thought_chunk","content":{"type":"text","text":"Plan."}}""");
        Observe(meter, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Reading."}}""");
        Assert.Equal(1, meter.Turns);

        // Two calls asked for together belong to the turn that asked for them, however their results arrive.
        Observe(meter, """{"sessionUpdate":"tool_call","toolCallId":"a","status":"pending"}""");
        Observe(meter, """{"sessionUpdate":"tool_call","toolCallId":"b","status":"pending"}""");
        Observe(meter, """{"sessionUpdate":"tool_call_update","toolCallId":"a","status":"completed"}""");
        Observe(meter, """{"sessionUpdate":"tool_call_update","toolCallId":"b","status":"in_progress"}""");
        Observe(meter, """{"sessionUpdate":"tool_call_update","toolCallId":"b","status":"failed"}""");
        Assert.Equal(1, meter.Turns);

        // With every result back, whatever the agent says or asks for next comes from the model again.
        Observe(meter, """{"sessionUpdate":"tool_call","toolCallId":"c","status":"pending"}""");
        Assert.Equal(2, meter.Turns);
        Observe(meter, """{"sessionUpdate":"tool_call_update","toolCallId":"c","status":"completed"}""");
        Observe(meter, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Done."}}""");
        Observe(meter, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":" Really."}}""");
        Assert.Equal(3, meter.Turns);

        // Updates that are not the agent working do not count.
        Observe(meter, """{"sessionUpdate":"plan","entries":[]}""");
        Observe(meter, """{"sessionUpdate":"usage_update","used":10,"size":100}""");
        Assert.Equal(3, meter.Turns);
    }

    [Fact]
    public void Turns_ShouldBeTheAgentsOwnCountOnceItReportsThem()
    {
        var meter = new AgentRunMeter();
        Observe(meter, """{"sessionUpdate":"usage_update","used":0,"size":4096,"_meta":{"_byo/turns":1}}""");
        Observe(meter, """{"sessionUpdate":"tool_call","toolCallId":"a","status":"in_progress"}""");
        Observe(meter, """{"sessionUpdate":"tool_call_update","toolCallId":"a","status":"completed"}""");
        Observe(meter, """{"sessionUpdate":"tool_call","toolCallId":"b","status":"in_progress"}""");
        // A call announced after another one finished is not taken for a new turn when the agent counts its own.
        Assert.Equal(1, meter.Turns);

        Observe(meter, """{"sessionUpdate":"usage_update","used":900,"size":4096,"_meta":{"_byo/turns":2}}""");
        Assert.Equal(2, meter.Turns);
        meter.ObservePromptResult(Parse("""{"stopReason":"end_turn","_meta":{"_byo/turns":2}}"""));
        Assert.Equal(2, meter.Turns);
    }

    [Fact]
    public void TokensAndCost_ShouldComeFromWhereTheAgentReportsThem()
    {
        var meter = new AgentRunMeter();
        Assert.False(meter.HasReadings);
        Assert.StartsWith("0 turns · tokens not reported · cost not reported · ", meter.Summarize());

        // Cost is cumulative, so the latest report is the run's cost.
        Observe(meter, """{"sessionUpdate":"usage_update","used":5000,"size":200000,"cost":{"amount":0.0412,"currency":"USD"}}""");
        Observe(meter, """{"sessionUpdate":"usage_update","used":9000,"size":200000,"cost":{"amount":0.3812,"currency":"USD"}}""");
        Observe(meter, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Hi."}}""");
        meter.ObservePromptResult(Parse("""
            {"stopReason":"end_turn","usage":{"totalTokens":45210,"inputTokens":1002,"outputTokens":4208,"cachedReadTokens":38000,"cachedWriteTokens":2000}}
            """));

        Assert.Equal(new AgentCost(0.3812m, "USD"), meter.Cost);
        Assert.Equal(new AgentTokenUsage(45210, 1002, 4208, null, 38000, 2000), meter.Tokens);
        Assert.True(meter.HasReadings);
        Assert.StartsWith("1 turn · 45,210 tokens (1,002 in, 4,208 out, 40,000 cached) · $0.3812 · ", meter.Summarize());
        Assert.Empty(meter.GetUncheckedBudgets());
    }

    [Fact]
    public void Tokens_ShouldFallBackToTheQuotaThatClaudeAndCodexAdaptersReport()
    {
        var meter = new AgentRunMeter();
        meter.ObservePromptResult(Parse("""
            {"stopReason":"end_turn","_meta":{"quota":{"token_count":{"inputTokens":120,"cachedInputTokens":80,"outputTokens":40,"reasoningOutputTokens":15}}}}
            """));

        // Without a total, it is the sum of the counts; reasoning is already part of the output.
        Assert.Equal(new AgentTokenUsage(240, 120, 40, 15, 80, null), meter.Tokens);
        Assert.Contains("240 tokens (120 in, 40 out, 15 reasoning, 80 cached)", meter.Summarize());

        // The ACP usage field wins when both are there, and nonsense is not taken for a count.
        meter.ObservePromptResult(Parse("""{"stopReason":"end_turn","usage":{"totalTokens":10},"_meta":{"quota":{"token_count":{"inputTokens":99}}}}"""));
        Assert.Equal(new AgentTokenUsage(10, null, null, null, null, null), meter.Tokens);
        Assert.Contains("10 tokens ·", meter.Summarize());
        meter.ObservePromptResult(Parse("""{"stopReason":"end_turn","usage":{"inputTokens":"many"}}"""));
        Assert.Equal(10, meter.Tokens!.Total);
    }

    [Fact]
    public void MaxTurns_ShouldStopTheTurnAfterTheLimitAsItBegins()
    {
        var meter = new AgentRunMeter(new AgentRunBudget(MaxTurns: 2, MaxTurnsSetting: "System:Agents:MaxTurns"));
        Observe(meter, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"One."}}""");
        Observe(meter, """{"sessionUpdate":"tool_call","toolCallId":"a","status":"pending"}""");
        Observe(meter, """{"sessionUpdate":"tool_call_update","toolCallId":"a","status":"completed"}""");
        Observe(meter, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Two."}}""");
        Assert.Null(meter.OverBudget);
        Observe(meter, """{"sessionUpdate":"tool_call","toolCallId":"b","status":"pending"}""");
        Observe(meter, """{"sessionUpdate":"tool_call_update","toolCallId":"b","status":"completed"}""");
        Observe(meter, """{"sessionUpdate":"agent_message_chunk","content":{"type":"text","text":"Three."}}""");

        Assert.Equal("turn 3 began and 'System:Agents:MaxTurns' allows 2 turns", meter.OverBudget);
        Assert.Equal(2, meter.Turns);

        // An agent that counts its own turns is held to the same limit, and the first reason to stop is kept.
        var reported = new AgentRunMeter(new AgentRunBudget(MaxTurns: 1));
        Observe(reported, """{"sessionUpdate":"usage_update","used":0,"size":1,"_meta":{"_byo/turns":1}}""");
        Assert.Null(reported.OverBudget);
        Observe(reported, """{"sessionUpdate":"usage_update","used":0,"size":1,"_meta":{"_byo/turns":4}}""");
        Assert.Equal("turn 4 began and 'MaxTurns' allows 1 turn", reported.OverBudget);
        Assert.Equal(1, reported.Turns);
    }

    [Fact]
    public void MaxCostUsd_ShouldBeCheckedAgainstTheCostInUsdAndSayWhenItCannotBe()
    {
        var meter = new AgentRunMeter(new AgentRunBudget(MaxCostUsd: 0.50m, MaxCostUsdSetting: "System:Agents:reviewer:MaxCostUsd"));
        Observe(meter, """{"sessionUpdate":"usage_update","used":1,"size":2,"cost":{"amount":0.5,"currency":"usd"}}""");
        Assert.Null(meter.OverBudget);
        Observe(meter, """{"sessionUpdate":"usage_update","used":1,"size":2,"cost":{"amount":0.7512,"currency":"USD"}}""");
        Assert.Equal("the agent reported a cost of $0.7512 and 'System:Agents:reviewer:MaxCostUsd' allows $0.50", meter.OverBudget);

        var silent = new AgentRunMeter(new AgentRunBudget(MaxCostUsd: 1m));
        Observe(silent, """{"sessionUpdate":"usage_update","used":1,"size":2}""");
        Assert.Equal(["'MaxCostUsd' was not checked: the agent reported no cost."], silent.GetUncheckedBudgets());

        var credits = new AgentRunMeter(new AgentRunBudget(MaxCostUsd: 1m));
        Observe(credits, """{"sessionUpdate":"usage_update","used":1,"size":2,"cost":{"amount":250,"currency":"credits"}}""");
        Assert.Null(credits.OverBudget);
        Assert.Equal(["'MaxCostUsd' was not checked: the agent reports its cost in credits, not USD."], credits.GetUncheckedBudgets());
        Assert.Contains("· 250 credits ·", credits.Summarize());
    }

    [Theory]
    [InlineData("Session Usage\n\nChanges: +0 -0\nRequests: 0.18 AI Credits (35s)\nTokens: input 114.9k, output 38", "0.18", "AI Credits")]
    [InlineData("Requests: 1,234.5 AI Credits\r\nTokens: input 1.0m", "1234.5", "AI Credits")]
    [InlineData("  Requests: 3 Premium requests (1m 2s)", "3", "Premium requests")]
    public void CostReport_ShouldBeReadAsTheToolStatesIt(string answer, string amount, string unit) =>
        Assert.Equal(new AgentCost(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), unit), AgentRunMeter.ReadCostReport(answer));

    [Theory]
    [InlineData("")]
    [InlineData("Session Usage\n\nTokens: input 114.9k, output 38")]
    [InlineData("Requests: 12 (35s)")]
    [InlineData("Requests: many AI Credits")]
    [InlineData("Total requests: 0.18 AI Credits")]
    public void CostReport_ShouldBeNullWhenTheAnswerStatesNoCost(string answer) => Assert.Null(AgentRunMeter.ReadCostReport(answer));

    [Fact]
    public void ReportedCost_ShouldBeShownAndCheckedLikeAnUpdatesCost()
    {
        var credits = new AgentRunMeter(new AgentRunBudget(MaxCostUsd: 1m));
        credits.ReportCost(new AgentCost(0.18m, "AI Credits"));
        Assert.Contains("· 0.18 AI Credits ·", credits.Summarize());
        Assert.Null(credits.OverBudget);
        Assert.Equal(["'MaxCostUsd' was not checked: the agent reports its cost in AI Credits, not USD."], credits.GetUncheckedBudgets());

        var dollars = new AgentRunMeter(new AgentRunBudget(MaxCostUsd: 0.10m));
        dollars.ReportCost(new AgentCost(0.25m, "USD"));
        Assert.Equal("the agent reported a cost of $0.25 and 'MaxCostUsd' allows $0.10", dollars.OverBudget);
    }

    [Theory]
    [InlineData("0", "USD", "$0.00")]
    [InlineData("0.05", "USD", "$0.05")]
    [InlineData("0.00123", "USD", "$0.0012")]
    [InlineData("1234.5", "usd", "$1,234.50")]
    [InlineData("12.5", "credits", "12.5 credits")]
    public void Cost_ShouldShowSmallAmountsToTheCent(string amount, string currency, string expected) =>
        Assert.Equal(expected, AgentRunMeter.FormatCost(new AgentCost(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture), currency)));

    [Theory]
    [InlineData(0.04, "0.0s")]
    [InlineData(12.39, "12.3s")]
    [InlineData(83, "1m 23s")]
    [InlineData(3723, "1h 2m 3s")]
    public void Elapsed_ShouldReadLikeAClock(double seconds, string expected) =>
        Assert.Equal(expected, AgentRunMeter.FormatElapsed(TimeSpan.FromSeconds(seconds)));

    private static void Observe(AgentRunMeter meter, string update) => meter.Observe(Parse(update));

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement.Clone();
}
