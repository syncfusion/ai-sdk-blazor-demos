using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Governance;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>The customer's answer to a review card: `approved` or `denied`, with the edits the card allows.</summary>
public sealed record ReviewAnswer(string Result, JsonObject? EditedArguments);

/// <summary>Masked user text and final answers only. The last six turns are sent; the window always starts with the customer.</summary>
public sealed class ConversationMemory(int maxTurns = 6)
{
    private readonly List<RunMessage> messages = [];

    public string? CurrentAgent { get; private set; }
    public string? LastAssistantText { get; private set; }

    public void AddUser(string text) => messages.Add(new(RunMessageKind.User, text));

    public void AddAssistant(string text, string? agent = null)
    {
        messages.Add(new(RunMessageKind.Assistant, text));
        LastAssistantText = text;
        if (agent is not null) CurrentAgent = agent;
    }

    public IReadOnlyList<RunMessage> History()
    {
        var start = Math.Max(0, messages.Count - maxTurns * 2);
        if (start < messages.Count && messages[start].Role != RunMessageKind.User) start++;
        return messages.Skip(start).ToList();
    }

    public void Clear()
    {
        messages.Clear();
        CurrentAgent = null;
        LastAssistantText = null;
    }
}

/// <summary>Router spans, kept as metadata only (no message text, names or amounts), so the diagnostics can show router time and cost.</summary>
public sealed class SpanLog
{
    private readonly List<object> spans = [];
    private double routerCost;

    public void RecordRouter(RouterDecision? decision, double latencyMs, int? inputTokens, int? outputTokens, decimal? cost)
    {
        lock (spans)
        {
            routerCost += (double)(cost ?? 0);
            spans.Add(new
            {
                name = "banking.router", durationMs = Math.Round(latencyMs), status = decision is null ? "error" : "ok",
                attributes = new Dictionary<string, object?>
                {
                    ["banking.router.intents"] = decision is null ? "" : string.Join(',', decision.Intents),
                    ["banking.router.in_scope"] = decision?.InScope ?? false,
                    ["banking.router.confidence"] = decision?.Confidence ?? 0,
                    ["banking.router.reply"] = decision?.Reply ?? "failed",
                    ["banking.router.latency_ms"] = Math.Round(latencyMs),
                    ["banking.router.input_tokens"] = inputTokens,
                    ["banking.router.output_tokens"] = inputTokens is null ? null : outputTokens ?? 0,
                    ["banking.router.cost_usd"] = cost
                }.Where(p => p.Value is not null).ToDictionary(p => p.Key, p => p.Value)
            });
            if (spans.Count > 200) spans.RemoveAt(0);
        }
    }

    public (double RouterCostUsd, List<object> Spans) Snapshot()
    {
        lock (spans) return (routerCost, [.. spans]);
    }
}

/// <summary>Everything one browser's banking assistant keeps on the server: the bank, the chat memory, the review state and the audit log.</summary>
public sealed class WorkflowSession
{
    public WorkflowSession()
    {
        Bank = Bank.Create();
        Reviews = new ReviewPolicy(Bank, Ledger, Limiter, Context);
        Authorization = WorkflowGovernance.CreateToolAuthorization(Reviews);
        Tools = BankingTools.Create(new ToolDeps(Bank, Ledger, Vault, Context));
    }

    public Bank Bank { get; }
    public ContactLedger Ledger { get; } = new();
    public SecureInputVault Vault { get; } = new();
    public RunContextSlot Context { get; } = new();
    public RateLimiter Limiter { get; } = new();
    public ReviewPolicy Reviews { get; }
    public SfToolAuthorization Authorization { get; }
    public SfGuardrails Guardrails { get; } = WorkflowGovernance.CreateGuardrails();
    public ComplianceAuditInMemorySink Audit { get; } = new();
    public SpanLog Spans { get; } = new();
    public ConversationMemory Memory { get; } = new();
    public Dictionary<string, Syncfusion.AI.Contract.RunnerTool> Tools { get; }
    public string ConversationId { get; private set; } = NewId("chat");

    /// <summary>Review cards waiting for the customer, by tool call id.</summary>
    public ConcurrentDictionary<string, TaskCompletionSource<ReviewAnswer>> Waiting { get; } = new();

    public static string NewId(string prefix) => $"{prefix}-{Guid.NewGuid():N}";

    /// <summary>New chat: drop memory, the open review and the contact ledger; start a new conversation. The bank stays.</summary>
    public void Clear()
    {
        Memory.Clear();
        Reviews.Cancel();
        foreach (var waiting in Waiting.Values) waiting.TrySetResult(new("denied", null));
        Ledger.Clear(ConversationId);
        ConversationId = NewId("chat");
    }
}
