using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace SoftwareWorker.BYO.SDK.Acp
{
    /// <summary>
    /// Measures one agent run from what the agent reports over ACP: its turns, the tokens it used, what it cost, and
    /// how long the run took. Each number is read where agents report it: tokens from the <c>usage</c> of the
    /// <c>session/prompt</c> response (or the <c>_meta.quota</c> that Claude and Codex adapters add to it), cost from
    /// <c>usage_update</c> notifications (or, for a tool that has a cost command such as Copilot's <c>/usage</c>, from
    /// its answer when the prompt ends; see <see cref="ReportCost"/>), and turns from <c>usage_update</c> when the agent counts them itself, as BYO's
    /// local agent does. For an agent that does not, the meter counts a turn each time the agent answers again after
    /// its tool calls have finished. Elapsed time is BYO's own clock. The meter also checks the run's
    /// <see cref="AgentRunBudget"/>, and records why the run went over it.
    /// </summary>
    internal sealed partial class AgentRunMeter
    {
        /// <summary>
        /// The <c>_meta</c> key of a <c>usage_update</c> (or of the prompt response) that carries the number of turns
        /// the agent has started in the session. BYO's local agent sends it; other agents may.
        /// </summary>
        public const string TurnsMetaKey = "_byo/turns";

        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();
        private readonly HashSet<string> _runningToolCalls = new(StringComparer.Ordinal);
        private bool _turnsReported;
        private bool _toolCallFinishedInTurn;

        public AgentRunMeter(AgentRunBudget? budget = null)
        {
            Budget = budget ?? new AgentRunBudget();
        }

        public AgentRunBudget Budget { get; }

        /// <summary>The turns the agent took. A turn the budget stopped as it began is not counted.</summary>
        public int Turns { get; private set; }

        /// <summary>The tokens the agent reported for the run, or null when it reported none.</summary>
        public AgentTokenUsage? Tokens { get; private set; }

        /// <summary>The run's cost as the agent last reported it, or null when it reported none.</summary>
        public AgentCost? Cost { get; private set; }

        /// <summary>How long the run has taken, or took once <see cref="Stop"/> is called.</summary>
        public TimeSpan Elapsed => _stopwatch.Elapsed;

        /// <summary>Why the run went over its budget, as a clause that names the setting, or null while it is within it.</summary>
        public string? OverBudget { get; private set; }

        /// <summary>True once the agent has started work or reported usage; a run that failed before that has nothing to show.</summary>
        public bool HasReadings => Turns > 0 || Tokens != null || Cost != null;

        /// <summary>Stops the clock when the run ends.</summary>
        public void Stop() => _stopwatch.Stop();

        /// <summary>Takes in one <c>session/update</c> notification's <c>update</c> object.</summary>
        public void Observe(JsonElement update)
        {
            var kind = GetString(update, "sessionUpdate");
            switch (kind)
            {
                case "usage_update":
                    ReadReportedTurns(update);
                    if (update.TryGetProperty("cost", out var cost) && cost.ValueKind == JsonValueKind.Object
                        && TryGetDecimal(cost, "amount", out var amount) && GetString(cost, "currency") is { Length: > 0 } currency)
                    {
                        Cost = new AgentCost(amount, currency.Trim());
                        CheckCost();
                    }
                    break;
                case "agent_message_chunk":
                case "agent_thought_chunk":
                    CountOutput();
                    break;
                case "tool_call":
                    CountOutput();
                    TrackToolCall(update, announced: true);
                    break;
                case "tool_call_update":
                    TrackToolCall(update, announced: false);
                    break;
            }
        }

        /// <summary>Takes in the response to <c>session/prompt</c>, which carries the tokens the turn used.</summary>
        public void ObservePromptResult(JsonElement result)
        {
            if (result.ValueKind != JsonValueKind.Object)
            {
                return;
            }

            ReadReportedTurns(result);
            if (result.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object
                && ReadTokens(usage, "inputTokens", "outputTokens", "thoughtTokens", "cachedReadTokens", "cachedWriteTokens") is { } reported)
            {
                Tokens = reported;
            }
            else if (GetObject(GetObject(GetObject(result, "_meta"), "quota"), "token_count") is { } quota
                && ReadTokens(quota, "inputTokens", "outputTokens", "reasoningOutputTokens", "cachedInputTokens", "cachedWriteTokens") is { } fromQuota)
            {
                // Claude's and Codex's adapters report the same counts as `_meta.quota.token_count`.
                Tokens = fromQuota;
            }
        }

        /// <summary>
        /// Takes in the session's cost as the agent reported it when BYO asked, for an agent whose ACP updates carry no
        /// cost (see <see cref="Model.AgentTool.CostCommand"/>). It is checked against the budget like a reported one.
        /// </summary>
        public void ReportCost(AgentCost cost)
        {
            ArgumentNullException.ThrowIfNull(cost);
            Cost = cost;
            CheckCost();
        }

        /// <summary>
        /// Reads the session's cost from a cost command's answer, or returns null when it states none. GitHub Copilot's
        /// <c>/usage</c> states it on a line such as <c>Requests: 0.18 AI Credits (35s)</c>: an amount, its unit, and
        /// how long the requests took, which is left out. The amount is taken as written.
        /// </summary>
        internal static AgentCost? ReadCostReport(string text)
        {
            ArgumentNullException.ThrowIfNull(text);
            var match = CostReportPattern().Match(text);
            return match.Success && decimal.TryParse(match.Groups["amount"].Value.Replace(",", string.Empty, StringComparison.Ordinal),
                    NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
                ? new AgentCost(amount, match.Groups["unit"].Value.Trim())
                : null;
        }

        [GeneratedRegex(@"^[ \t]*Requests:[ \t]*(?<amount>\d[\d,]*(?:\.\d+)?)[ \t]+(?<unit>[A-Za-z][A-Za-z \t]{0,39}?)[ \t]*(?:\([^)\r\n]*\))?[ \t]*\r?$",
            RegexOptions.Multiline | RegexOptions.CultureInvariant)]
        private static partial Regex CostReportPattern();

        /// <summary>One line for the run output: turns, tokens, cost and elapsed time, saying which ones the agent did not report.</summary>
        public string Summarize()
        {
            var parts = new List<string> { Turns == 1 ? "1 turn" : $"{Count(Turns)} turns" };
            if (Tokens is { } tokens)
            {
                var detail = new List<string>();
                if (tokens.Input is { } input)
                {
                    detail.Add($"{Count(input)} in");
                }

                if (tokens.Output is { } output)
                {
                    detail.Add($"{Count(output)} out");
                }

                if (tokens.Thought is > 0 and var thought)
                {
                    detail.Add($"{Count(thought)} reasoning");
                }

                var cached = (tokens.CachedRead ?? 0) + (tokens.CachedWrite ?? 0);
                if (cached > 0)
                {
                    detail.Add($"{Count(cached)} cached");
                }

                parts.Add($"{Count(tokens.Total)} tokens" + (detail.Count > 0 ? $" ({string.Join(", ", detail)})" : string.Empty));
            }
            else
            {
                parts.Add("tokens not reported");
            }

            parts.Add(Cost is { } cost ? FormatCost(cost) : "cost not reported");
            parts.Add(FormatElapsed(Elapsed));
            return string.Join(" · ", parts);
        }

        /// <summary>The budgets the run set but the meter could not check, because the agent did not report what they limit.</summary>
        public IReadOnlyList<string> GetUncheckedBudgets()
        {
            if (Budget.MaxCostUsd == null)
            {
                return [];
            }

            return Cost switch
            {
                null => [$"'{Budget.MaxCostUsdSetting}' was not checked: the agent reported no cost."],
                { IsUsd: false } cost => [$"'{Budget.MaxCostUsdSetting}' was not checked: the agent reports its cost in {cost.Currency}, not USD."],
                _ => []
            };
        }

        internal static string FormatCost(AgentCost cost) => cost.IsUsd
            ? "$" + cost.Amount.ToString(cost.Amount is > 0 and < 1 ? "0.00##" : "#,0.00", CultureInfo.InvariantCulture)
            : $"{cost.Amount.ToString("#,0.####", CultureInfo.InvariantCulture)} {cost.Currency}";

        internal static string FormatElapsed(TimeSpan elapsed) => elapsed.TotalSeconds < 60
            ? string.Create(CultureInfo.InvariantCulture, $"{Math.Floor(elapsed.TotalSeconds * 10) / 10:0.0}s")
            : elapsed.TotalHours < 1
                ? $"{elapsed.Minutes}m {elapsed.Seconds}s"
                : $"{(int)elapsed.TotalHours}h {elapsed.Minutes}m {elapsed.Seconds}s";

        private static string Count(long value) => value.ToString("N0", CultureInfo.InvariantCulture);

        /// <summary>
        /// Counts turns for an agent that does not report them: its first output starts the first turn, and output
        /// after its tool calls have all finished means the model was asked again, so a new turn has begun.
        /// </summary>
        private void CountOutput()
        {
            if (_turnsReported)
            {
                return;
            }

            if (Turns == 0 || (_toolCallFinishedInTurn && _runningToolCalls.Count == 0))
            {
                _toolCallFinishedInTurn = false;
                StartTurn(Turns + 1);
            }
        }

        private void TrackToolCall(JsonElement update, bool announced)
        {
            if (GetString(update, "toolCallId") is not { } id)
            {
                return;
            }

            var status = GetString(update, "status");
            if (status is "completed" or "failed")
            {
                _runningToolCalls.Remove(id);
                _toolCallFinishedInTurn = true;
            }
            else if (announced || status is "pending" or "in_progress")
            {
                _runningToolCalls.Add(id);
            }
        }

        private void ReadReportedTurns(JsonElement element)
        {
            if (GetObject(element, "_meta") is { } meta && meta.TryGetProperty(TurnsMetaKey, out var value)
                && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var turns) && turns >= 0)
            {
                _turnsReported = true;
                if (turns > Turns)
                {
                    StartTurn(turns);
                }
            }
        }

        private void StartTurn(int turn)
        {
            if (Budget.MaxTurns is { } maximum && turn > maximum)
            {
                OverBudget ??= $"turn {turn} began and '{Budget.MaxTurnsSetting}' allows {(maximum == 1 ? "1 turn" : $"{maximum} turns")}";
                Turns = Math.Max(Turns, maximum);
                return;
            }

            Turns = turn;
        }

        private void CheckCost()
        {
            if (Cost is { IsUsd: true } cost && Budget.MaxCostUsd is { } maximum && cost.Amount > maximum)
            {
                OverBudget ??= $"the agent reported a cost of {FormatCost(cost)} and '{Budget.MaxCostUsdSetting}' allows {FormatCost(new AgentCost(maximum, AgentCost.Usd))}";
            }
        }

        /// <summary>Reads a token count object, or null when it holds no counts. A missing total is the sum of the rest.</summary>
        private static AgentTokenUsage? ReadTokens(JsonElement usage, string input, string output, string thought, string cachedRead, string cachedWrite)
        {
            var counts = new[] { GetCount(usage, input), GetCount(usage, output), GetCount(usage, thought), GetCount(usage, cachedRead), GetCount(usage, cachedWrite) };
            var total = GetCount(usage, "totalTokens");
            if (total == null && counts.All(count => count == null))
            {
                return null;
            }

            // Thought tokens are part of the output, so they are not added to a total the agent left out.
            total ??= (counts[0] ?? 0) + (counts[1] ?? 0) + (counts[3] ?? 0) + (counts[4] ?? 0);
            return new AgentTokenUsage(total.Value, counts[0], counts[1], counts[2], counts[3], counts[4]);
        }

        private static long? GetCount(JsonElement element, string property) =>
            element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var count) && count >= 0
                ? count
                : null;

        private static bool TryGetDecimal(JsonElement element, string property, out decimal value)
        {
            value = 0;
            return element.TryGetProperty(property, out var number) && number.ValueKind == JsonValueKind.Number
                && number.TryGetDecimal(out value) && value >= 0;
        }

        private static JsonElement? GetObject(JsonElement? element, string property) =>
            element is { ValueKind: JsonValueKind.Object } parent && parent.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.Object
                ? value
                : null;

        private static string? GetString(JsonElement element, string property) =>
            element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String
                ? value.GetString()
                : null;
    }

    /// <summary>
    /// The limits of one agent run; null means no limit. The setting names are the keys the limits came from, so that
    /// messages about them name the key to change.
    /// </summary>
    /// <param name="MaxTurns">The most turns the agent may take. BYO stops the agent when it begins one more.</param>
    /// <param name="MaxCostUsd">The most the run may cost in US dollars, as the agent reports it. BYO stops the agent when it reports more.</param>
    internal sealed record AgentRunBudget(int? MaxTurns = null, decimal? MaxCostUsd = null,
        string MaxTurnsSetting = "MaxTurns", string MaxCostUsdSetting = "MaxCostUsd");

    /// <summary>Token counts as an agent reports them. A null count was not reported.</summary>
    /// <param name="Total">All tokens, including cached ones.</param>
    /// <param name="Thought">Reasoning tokens, which the output count already includes.</param>
    internal sealed record AgentTokenUsage(long Total, long? Input, long? Output, long? Thought, long? CachedRead, long? CachedWrite);

    /// <summary>A cost as an agent reports it: an amount in a unit, which is an ISO 4217 currency code such as USD or another unit such as credits.</summary>
    internal sealed record AgentCost(decimal Amount, string Currency)
    {
        public const string Usd = "USD";

        public bool IsUsd => Currency.Equals(Usd, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The run went over its <see cref="AgentRunBudget"/>, so BYO stopped the agent before it finished.</summary>
    internal sealed class AgentBudgetExceededException(string message) : InvalidOperationException(message);
}
