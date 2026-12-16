using System.Text.RegularExpressions;
using Syncfusion.AI.Contract;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>One tool call of a run; `Approval` says the SDK paused it for the customer first.</summary>
public sealed record ToolCallInfo(string Name, string State, double? DurationMs, string? Approval);

public sealed record AssistantFailure(string Code, string Text, bool OpenSettings = false);

/// <summary>
/// Maps a failure to a fixed, readable message from keywords and the HTTP status only. Provider text is never shown, so nothing
/// a provider echoes back (a key fragment, a prompt) reaches the screen.
/// </summary>
public static partial class WorkflowFailures
{
    private static readonly AssistantFailure Timeout = new("timeout", "That took too long. Please try again.");
    private static readonly AssistantFailure Budget = new("token_budget_exceeded", "That request was too big. Try asking one thing at a time.");
    private static readonly AssistantFailure KeyRejected = new("key_rejected", "The AI provider rejected the key. Connect a different AI provider.", true);
    private static readonly AssistantFailure NoModel = new("model_not_found", "The selected model wasn't found. Open the provider connection and check the model name.", true);
    private static readonly AssistantFailure Busy = new("rate_limited", "Your AI provider is busy or your quota is used up. Try again in a moment.");
    private static readonly AssistantFailure Unreachable = new("endpoint_unreachable", "The assistant can't reach your AI provider right now. Check the provider connection and try again.");
    private static readonly AssistantFailure Rejected = new("model_request_rejected", "The AI provider couldn't complete the chat request. Check the model and its tool-calling support.", true);
    private static readonly AssistantFailure Unknown = new("unknown_error", "The assistant couldn't finish this response.");

    public static AssistantFailure Classify(string hint)
    {
        var lower = hint.ToLowerInvariant();
        var status = int.TryParse((HttpStatus().Match(lower) is { Success: true } m ? m : BareStatus().Match(lower)).Groups[1].Value, out var s) ? s : 0;
        if (lower.Contains("guardrail") || lower.Contains("policy_blocked"))
            return new("guardrail_blocked", WorkflowGovernance.Refuse("promptInjection")!.Text);
        if (Regex.IsMatch(lower, "token_budget|input_too_long|context_length|token budget|quota_exceeded")) return Budget;
        if (Regex.IsMatch(lower, "timeout|timed out")) return Timeout;
        if (status is 401 or 403 || Regex.IsMatch(lower, "auth_rejected|unauthorized|forbidden|key_rejected")) return KeyRejected;
        if (status == 404 || lower.Contains("model_not_found")) return NoModel;
        if (status == 429 || Regex.IsMatch(lower, "rate_limit|rate limit|quota")) return Busy;
        if (status == 400 || lower.Contains("stream_malformed")) return Rejected;
        if (Regex.IsMatch(lower, "unreachable|network|failed to fetch") || status is >= 500 and <= 599) return Unreachable;
        return Unknown;
    }

    /// <summary>The failure reason and the provider's own message from the run's spans, to choose a fixed sentence from.</summary>
    public static string Hint(RunRecord? record) =>
        record is null ? "" : $"{record.FailureReason} {string.Join(' ', record.Spans.Select(s => s.Attributes?.GetValueOrDefault("sf.ai.error.message")).Where(m => m is not null))}";

    [GeneratedRegex(@"http[ /]*(\d{3})")] private static partial Regex HttpStatus();
    [GeneratedRegex(@"\b([45]\d\d)\b")] private static partial Regex BareStatus();
}

/// <summary>What each run did, without private data: tool names, a date range, times, tokens, cost and contract facts. No message text, arguments or results.</summary>
public static class WorkflowInsights
{
    private static string PlainDate(string iso) => DateTime.Parse(iso, System.Globalization.CultureInfo.InvariantCulture).ToString("MMM d", System.Globalization.CultureInfo.InvariantCulture);
    private static bool Priced(string? id) => ObsCost.Estimate(id ?? "", new ModelTokenCounts(1, 1)) is not null;

    public static (int? Input, int? Output) Tokens(RunRecord? record)
    {
        var models = record?.Spans.Where(s => s.Kind == RunSpanKind.Model).ToList() ?? [];
        return models.Any(s => s.TokenCounts is not null)
            ? (models.Sum(s => s.TokenCounts?.Input ?? 0), models.Sum(s => s.TokenCounts?.Output ?? 0))
            : (null, null);
    }

    /// <summary>
    /// Built from the run record. A run that paused for an approval records only the part after the pause, so the spans seen at the
    /// pause (`earlier`) are merged in.
    /// </summary>
    public static object Build(RunRecord record, IReadOnlyList<RunSpan> earlier, string? agent, double durationMs, string modelDescription,
        IEnumerable<string> dateRanges, string modelName)
    {
        var spans = earlier.Concat(record.Spans).GroupBy(s => (s.Kind, s.StartMs, s.DurationMs, s.ToolName)).Select(g => g.First()).ToList();
        var tools = spans.Where(s => s.Kind == RunSpanKind.Tool && s.ToolName is not null).ToList();
        var modelCalls = spans.Where(s => s.Kind == RunSpanKind.Model).Select(s => new
        {
            provider = s.Provider, modelId = Priced(s.ModelId) ? s.ModelId : (string.IsNullOrEmpty(modelName) ? s.ModelId : modelName),
            durationMs = s.DurationMs, inputTokens = s.TokenCounts?.Input, outputTokens = s.TokenCounts?.Output
        }).ToList();
        var approvals = record.Approvals ?? [];
        var toolCalls = tools.Select(s => new ToolCallInfo(s.ToolName!, s.State.ToString().ToLowerInvariant(), s.DurationMs,
            approvals.FirstOrDefault(a => a.ToolName == s.ToolName)?.Result.ToString().ToLowerInvariant())).ToList();
        // A tool the customer declined never ran, so it has no tool span; the approval record still shows the call.
        foreach (var a in approvals.Where(a => toolCalls.All(t => t.Name != a.ToolName)))
            toolCalls.Add(new(a.ToolName, a.Result == ApprovalResultKind.Denied ? "not run" : "approved", null, a.Result.ToString().ToLowerInvariant()));
        decimal? cost = null;
        foreach (var c in modelCalls)
            if (c.inputTokens is { } i && ObsCost.Estimate(string.IsNullOrEmpty(c.modelId) ? modelName : c.modelId, new ModelTokenCounts(i, c.outputTokens ?? 0)) is { } part)
                cost = (cost ?? 0) + part;
        var counted = modelCalls.Where(c => c.inputTokens is not null).ToList();
        var kinds = spans.GroupBy(s => s.Kind.ToString().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Count());
        var range = dateRanges.LastOrDefault();
        return new
        {
            runId = record.Id, agent, toolNames = tools.Select(t => t.ToolName!).Distinct().ToList(), dateRange = range,
            durationMs = Math.Round(durationMs),
            inputTokens = counted.Count > 0 ? counted.Sum(c => c.inputTokens) : (int?)null,
            outputTokens = counted.Count > 0 ? counted.Sum(c => c.outputTokens ?? 0) : (int?)null,
            costUsd = cost, modelDescription, usedApproval = approvals.Count > 0, status = record.Status.ToString().ToLowerInvariant(),
            guardrailFindings = record.GuardrailFindings?.Select(f => f.RuleId).Distinct().ToList() ?? [],
            at = DateTimeOffset.UtcNow, modelCalls, toolCalls,
            contract = new
            {
                schemaVersion = record.SchemaVersion, runnerId = record.Runner.Id, runnerKind = record.Runner.Kind.ToString().ToLowerInvariant(),
                scope = record.Scope, tenantId = record.TenantId, threadId = record.ThreadId,
                spanKinds = kinds, 
                failureReason = record.FailureReason?.ToString(), contextTokens = record.ContextReport?.TotalTokensUsed,
                trimmedTokens = record.ContextReport?.TrimmedItems.Count, maskedCount = record.ContextReport?.MaskedItems.Count
            }
        };
    }

    /// <summary>The date range a tool call asked for, read from the tool.call input (the record leaves inputs out).</summary>
    public static string? RangeOf(System.Text.Json.JsonElement input) =>
        input.ValueKind == System.Text.Json.JsonValueKind.Object && input.TryGetProperty("fromDate", out var from) && input.TryGetProperty("toDate", out var to)
            && from.ValueKind == System.Text.Json.JsonValueKind.String && to.ValueKind == System.Text.Json.JsonValueKind.String
            ? $"{PlainDate(from.GetString()!)} to {PlainDate(to.GetString()!)}" : null;
}
