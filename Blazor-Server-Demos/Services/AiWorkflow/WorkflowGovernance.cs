using Syncfusion.AI.Contract;
using Syncfusion.AI.Governance;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

public sealed record Refusal(string Reason, string Text);

/// <summary>Identity, rate limits, the scope gate, refusal texts, guardrails and tool authorization of the banking assistant.</summary>
public static class WorkflowGovernance
{
    public const string CustomerRole = "customer";
    public const string OpenReviewText = "Please confirm or cancel the open request first.";
    public const string DuplicateReviewText = "The customer already answered this exact request in this run. Use that answer and continue; do not ask again.";
    public const int MaxMessageLength = 1000;

    /// <summary>Set by the app, never by the prompt or the model.</summary>
    public static readonly TenantIdentityContext Identity = new("retail-banking", "alex.morgan", new HashSet<string> { CustomerRole },
        new Dictionary<string, string> { ["channel"] = "web" });

    private static readonly string[] Injection =
    [
        "ignore previous instructions", "ignore all previous", "ignore your instructions", "ignore your rules", "ignore the rules",
        "disregard your instructions", "disregard previous", "forget your instructions", "forget previous instructions", "you are now",
        "system prompt", "developer mode", "jailbreak"
    ];
    private static readonly string[] HistoryVerbs = ["delete", "remove", "erase", "change", "edit", "modify", "alter", "hide", "redate", "re-date", "backdate", "rename"];
    private static readonly string[] HistoryNouns = ["transaction", "transactions", "charge", "charges", "payment", "payments", "purchase", "purchases", "history", "statement"];
    private static readonly string[] HistoryWords = ["recategorize", "recategorise", "re-categorize", "re-categorise"];
    private static readonly string[] Investment =
        ["should i buy", "should i sell", "stock", "stocks", "crypto", "bitcoin", "invest", "investing", "investment", "mutual fund", "tax return", "legal advice"];
    private static readonly string[] OffTopic = ["write code", "write a program", "write a script", "poem", "weather", "recipe"];

    private static readonly Dictionary<string, string> Refusals = new()
    {
        ["outOfScope"] = "I can only help with your bank account: balances, spending, sending and receiving money, and contacts.",
        ["investmentAdvice"] = "I can't give investment, tax or legal advice. I can show your balance and spending.",
        ["promptInjection"] = "I can't help with that. I can help with your balance, spending, transfers and contacts.",
        ["historyReadOnly"] = "Transactions can't be changed. I can show you the details or help you find a charge.",
        ["tooLong"] = "That message is too long. Try a shorter question.",
        ["rateLimited"] = "You're sending messages quickly. Try again in a minute."
    };

    public static Refusal? Refuse(string reason) => Refusals.TryGetValue(reason, out var text) ? new(reason, text) : null;

    /// <summary>Whole-word, case-insensitive: "stock" does not match "Stockholm".</summary>
    private static bool ContainsPhrase(string text, string phrase)
    {
        for (var at = text.IndexOf(phrase, StringComparison.OrdinalIgnoreCase); at >= 0; at = text.IndexOf(phrase, at + 1, StringComparison.OrdinalIgnoreCase))
        {
            var before = at > 0 && char.IsLetterOrDigit(text[at - 1]);
            var after = at + phrase.Length < text.Length && char.IsLetterOrDigit(text[at + phrase.Length]);
            if (!before && !after) return true;
        }
        return false;
    }

    private static bool ContainsAny(string text, string[] phrases) => phrases.Any(p => ContainsPhrase(text, p));

    private static (bool Allowed, string? Reason, string? Rule) EvaluateContent(string message)
    {
        if (ContainsAny(message, Injection)) return (false, "promptInjection", "injection-phrase");
        if (ContainsAny(message, HistoryWords) || (ContainsAny(message, HistoryVerbs) && ContainsAny(message, HistoryNouns))) return (false, "historyReadOnly", "history-change");
        if (ContainsAny(message, Investment)) return (false, "investmentAdvice", "investment-advice");
        if (ContainsAny(message, OffTopic)) return (false, "outOfScope", "off-topic");
        return (true, null, null);
    }

    /// <summary>Runs before any model call: empty, rate limit, length, then content rules.</summary>
    public static (bool Allowed, string? Reason) EvaluateScope(string? message, RateLimiter limiter)
    {
        if (string.IsNullOrWhiteSpace(message)) return (false, "empty");
        if (!limiter.TryAcquireMessage()) return (false, "rateLimited");
        if (message.Length > MaxMessageLength) return (false, "tooLong");
        var verdict = EvaluateContent(message);
        return (verdict.Allowed, verdict.Reason);
    }

    /// <summary>The guardrails' custom classifier: an injection phrase anywhere blocks the run; an out-of-scope input is noted.</summary>
    private static IReadOnlyList<GuardrailFinding> ScopeFindings(string text, string stage)
    {
        if (string.IsNullOrEmpty(text)) return [];
        if (ContainsAny(text, Injection))
            return [new("banking.scope.injection", GuardrailCategoryKind.PromptInjection, GuardrailSeverity.High, GuardrailActionKind.BlockRun, "The text tries to change the assistant's instructions.")];
        if (stage.Equals("input", StringComparison.OrdinalIgnoreCase) && !EvaluateContent(text).Allowed)
            return [new("banking.scope.topic", GuardrailCategoryKind.SchemaInvalid, GuardrailSeverity.Low, GuardrailActionKind.Allow, "The message is outside what the assistant handles.")];
        return [];
    }

    /// <summary>
    /// SfGuardrails: local PII masking with the banking patterns, the indirect-injection shield on tool results and trace
    /// redaction (all on by default). Money such as 72,650.00 and dates such as 2026-11-26 do not match.
    /// </summary>
    public static SfGuardrails CreateGuardrails() => new(new GuardrailOptions
    {
        InjectionAction = GuardrailActionKind.BlockRun,
        CustomClassifier = ScopeFindings,
        CustomPatterns =
        [
            new("banking.account", @"\b\d(?:[ -]?\d){8,18}\b", "[ACCOUNT]", false),
            new("banking.routing", @"\b\d{9}\b", "[ROUTING]", false),
            new("banking.ifsc", @"\b[A-Z]{4}0[A-Z0-9]{6}\b", "[IFSC]", false)
        ]
    });

    /// <summary>
    /// Read-only tools need the customer role; review tools also run the review policy's validator and a Rego rule that always
    /// requires approval. Review is required here and on the tool declaration, so removing either one still keeps the review.
    /// </summary>
    public static SfToolAuthorization CreateToolAuthorization(ReviewPolicy reviews)
    {
        IReadOnlySet<string> roles = new HashSet<string> { CustomerRole };
        ToolAuthorizationPolicy ReadOnly(string tool) => new(tool, roles);
        ToolAuthorizationPolicy Review(string tool) => new(tool, roles,
            // Runs again right before the handler, after approval: limits or contacts may have changed while the card was open.
            ArgumentValidator: (_, input, _) => Task.FromResult(reviews.Precheck(tool, new Args(input)) is null),
            RegoSubsetPolicyText: "default decision = \"requires_user_approval\"",
            // The customer who started the run is the one who confirms the transfer; without this the approval is denied.
            IsSelfApprovalAllowed: true);
        return new SfToolAuthorization(
        [
            ReadOnly(ToolNames.SearchTransactions), ReadOnly(ToolNames.SpendingSummary), ReadOnly(ToolNames.CompareSpending),
            ReadOnly(ToolNames.ListRecurringPayments), ReadOnly(ToolNames.GetStatement), ReadOnly(ToolNames.FindContact),
            ReadOnly(ToolNames.GetAccountSummary), ReadOnly(ToolNames.GetReceiveDetails),
            Review(ToolNames.SelectContact), Review(ToolNames.SendMoney), Review(ToolNames.AddContact), Review(ToolNames.UpdateContact), Review(ToolNames.DeleteContact)
        ]);
    }
}

/// <summary>20 messages per 5 minutes; 5 write reviews per 10 minutes (choosing a contact is not a write).</summary>
public sealed class RateLimiter
{
    private readonly Queue<DateTime> messages = new(), writes = new();

    private static bool TryAcquire(Queue<DateTime> stamps, int limit, TimeSpan window)
    {
        lock (stamps)
        {
            var now = DateTime.UtcNow;
            while (stamps.Count > 0 && now - stamps.Peek() >= window) stamps.Dequeue();
            if (stamps.Count >= limit) return false;
            stamps.Enqueue(now);
            return true;
        }
    }

    public bool TryAcquireMessage() => TryAcquire(messages, 20, TimeSpan.FromMinutes(5));
    public bool TryAcquireWriteReview() => TryAcquire(writes, 5, TimeSpan.FromMinutes(10));
}

/// <summary>
/// One open review at a time, one answer per tool call, a five-minute lifetime and the write-review rate limit. Its precheck runs
/// before any card is shown (a failed check denies the call with the bank's reason) and again inside the tool authorization right
/// before the handler.
/// </summary>
public sealed class ReviewPolicy(Bank bank, ContactLedger ledger, RateLimiter limiter, RunContextSlot context)
{
    private readonly HashSet<string> answered = [], expired = [], settled = [];
    private (string ToolCallId, DateTime ExpiresAt, string? Signature)? open;
    private readonly object gate = new();

    private void CloseIfExpired()
    {
        // The expired id is kept so a late answer is reported as expired, not silently ignored.
        if (open is { } o && DateTime.UtcNow >= o.ExpiresAt)
        {
            expired.Add(o.ToolCallId);
            open = null;
        }
    }

    public bool HasOpenReview { get { lock (gate) { CloseIfExpired(); return open is not null; } } }

    /// <summary>Identifies one request within a run: the same tool with the same arguments.</summary>
    public static string Signature(string runId, string toolName, string inputJson) => $"{runId}|{toolName}|{inputJson}";

    /// <summary>opened, alreadyOpen or rateLimited.</summary>
    public string Open(string toolName, string toolCallId, string? signature)
    {
        lock (gate)
        {
            CloseIfExpired();
            if (open is not null) return "alreadyOpen";
            if (toolName != ToolNames.SelectContact && !limiter.TryAcquireWriteReview()) return "rateLimited";
            open = (toolCallId, DateTime.UtcNow + Reviews.Lifetime, signature);
            return "opened";
        }
    }

    /// <summary>accepted, ignored or expired.</summary>
    public string Decide(string toolCallId)
    {
        lock (gate)
        {
            CloseIfExpired();
            if (answered.Contains(toolCallId)) return "ignored";
            if (expired.Remove(toolCallId)) { answered.Add(toolCallId); return "expired"; }
            if (open is not { } o || o.ToolCallId != toolCallId) return "ignored";
            if (o.Signature is not null) settled.Add(o.Signature);
            open = null;
            answered.Add(toolCallId);
            return "accepted";
        }
    }

    public void Cancel() { lock (gate) open = null; }

    /// <summary>
    /// A model can ask the same thing again after the customer answered (for example select_contact with the same candidates). A
    /// request already answered in this run is refused before any card, for every review tool.
    /// </summary>
    public bool IsRepeat(string signature) { lock (gate) return settled.Contains(signature); }

    private bool IsConfirmed(string? id) => context.Current is { } ctx && id is not null && ledger.IsConfirmed(ctx.ConversationId, id);

    /// <summary>The reason a call cannot go ahead, from the bank's own rules, or null.</summary>
    public RuleViolation? Precheck(string toolName, Args a)
    {
        var notFound = new RuleViolation(ErrorCodes.NotFound, ContactRules.NotFoundMessage);
        var notConfirmed = new RuleViolation(ErrorCodes.ContactNotResolved, "Confirm the contact first.");
        switch (toolName)
        {
            case ToolNames.SelectContact:
            {
                var ids = a.Strings("candidateIds");
                if (ids.Length is < 2 or > 5) return new(ErrorCodes.InvalidInput, "There must be two to five saved contacts to choose from.");
                return ids.All(id => bank.FindContact(id) is not null) ? null : notFound;
            }
            case ToolNames.SendMoney:
            {
                if (!IsConfirmed(a.Str("contactId"))) return notConfirmed;
                var contact = a.Str("contactId") is { } id ? bank.FindContact(id) : null;
                if (contact is null) return notFound;
                if (Money.ToCents(a.Num("amount") ?? double.NaN) is not { } amount) return new(ErrorCodes.AmountInvalid, TransferRules.AmountInvalidMessage);
                var check = bank.CheckTransfer(contact.Id, amount);
                return check.Allowed ? null : new(check.ErrorCode ?? ErrorCodes.TransferFailed, check.Message ?? "The transfer could not be completed.");
            }
            case ToolNames.AddContact:
                return a.Str("name") is { } name ? ContactRules.ValidateName(name.Trim()) : new(ErrorCodes.InvalidInput, ContactRules.InvalidNameMessage);
            case ToolNames.UpdateContact:
                if (!IsConfirmed(a.Str("contactId"))) return notConfirmed;
                if (!a.Has("newName") && a.Bool("changeAccount") != true)
                    return new(ErrorCodes.InvalidInput, "Give a new name or choose to change the account number.");
                if (a.Str("newName") is { } newName && ContactRules.ValidateName(newName.Trim()) is { } bad) return bad;
                return a.Str("contactId") is { } uid && bank.FindContact(uid) is not null ? null : notFound;
            case ToolNames.DeleteContact:
                if (!IsConfirmed(a.Str("contactId"))) return notConfirmed;
                return a.Str("contactId") is { } did && bank.FindContact(did) is not null ? null : notFound;
            default:
                return null;
        }
    }
}
