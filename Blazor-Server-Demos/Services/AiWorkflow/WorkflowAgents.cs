using System.Text.Json;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

public sealed record AgentDefinition(string Id, string Label, string[] Tools, int MaxToolRounds, int MaxRunTokens, string Instructions);

public sealed record RouterDecision(bool InScope, string[] Intents, string Reply, double Confidence);

/// <summary>The four specialist agents, the fixed replies and the intent router: instructions, tools and limits.</summary>
public static class WorkflowAgents
{
    private const int RunTimeoutMs = 30_000;

    private static readonly JsonSerializerOptions RouterJson = new(JsonSerializerDefaults.Web);

    public static readonly Dictionary<string, AgentDefinition> Agents = new[]
    {
        new AgentDefinition("transactions", "Transactions",
            [ToolNames.SearchTransactions, ToolNames.SpendingSummary, ToolNames.CompareSpending, ToolNames.ListRecurringPayments, ToolNames.GetStatement], 3, 6000,
            "Use search_transactions to list or find individual transactions: a merchant, pending charges, the largest purchases. " +
            "Use spending_summary for how much was spent: pass category or merchant when the customer names one (for example 'on coffee'), so only that is counted, and leave them out for an overall breakdown. " +
            "Use compare_spending when the customer asks whether spending went up or down, or compares two periods. " +
            "Use list_recurring_payments for subscriptions, regular bills and repeating charges. Use get_statement for money in, money out, income or a statement of a period. " +
            "Pass period for phrases like 'last month' or 'this week' (the app works out the dates); use fromDate and toDate only for dates the customer gives. " +
            "Spending counts settled purchases only: say so if pending charges could matter."),
        new AgentDefinition("payments", "Payments",
            [ToolNames.FindContact, ToolNames.SelectContact, ToolNames.AddContact, ToolNames.SendMoney], 4, 6000,
            "Call find_contact first with the name only (no status filter). If there is no match, call add_contact with the name only: the customer types the account number in the approval dialog, then continue with send_money. If uniqueMatch is false, call select_contact with the matching contactIds; never pick one yourself. Once select_contact returns, that contact is chosen: go straight to send_money and never ask again. " +
            "If the contact's status is not Ready, explain the status. For a Ready contact always call send_money: the app checks the limits, " +
            "and if a limit blocks the transfer, say how much can still be sent today. " +
            "Then call send_money with the contactId. Do not ask for confirmation in chat: the app shows the confirmation dialog."),
        new AgentDefinition("beneficiaries", "Beneficiaries",
            [ToolNames.FindContact, ToolNames.SelectContact, ToolNames.AddContact, ToolNames.UpdateContact, ToolNames.DeleteContact], 4, 6000,
            "Use find_contact to look up contacts. If several match, call select_contact once; its result is the final choice. To add a contact call add_contact with the name only; " +
            "the customer types the account number in the approval dialog. Never ask for, repeat or accept account numbers in chat. Contact status can't be changed."),
        new AgentDefinition("accountService", "Account service", [ToolNames.GetAccountSummary, ToolNames.GetReceiveDetails], 2, 4000,
            "Use get_account_summary for the balance and the daily limit. Use get_receive_details when the customer asks for account details or a QR code. " +
            "Give the masked number as \"ending in 1234\" (never type asterisks). The app shows the full account details and the QR code in a card below your answer.")
    }.ToDictionary(a => a.Id);

    /// <summary>Agents that can open a review card. Only one of them runs per message.</summary>
    public static bool OpensReviews(string agent) => agent is "payments" or "beneficiaries";

    /// <summary>Rebuilt on every run, so a chat left open past midnight still gets today's date.</summary>
    public static string Preamble(string firstName, DateTime today) => $"""
        You are the Syncfusion Banking assistant for {firstName}. Today is {Money.IsoDate(today)}. Currency is USD. Amounts in tool results are dollars, not cents: 72650 is $72,650.00.
        Use only your tools for account data. Never guess amounts, names or balances.
        Keep answers brief. Never write a sentence before a tool call (no "Let me look that up"): call the tool first, then answer once, after the tool result. The app shows transactions, spending, contact lists, account summary, receive details and transfer results as cards. Answer the customer's question in one short sentence that states the key figure from the tool result (the total and how many purchases, a balance, a count) and the period in plain words ("in November", "this week"); never repeat a card's rows in a list or table, and never tell the customer to look at a card for the answer. Use Markdown lists or tables only for information no card shows.
        When a tool result has a field ending in "Text" (balanceText, amountText, balanceAfterText), write that text for the amount exactly as given; other numbers are dollars.
        Never give investment, tax or legal advice.
        Transaction history is read-only: never offer to edit, delete, hide or recategorize a transaction.
        Changes to money or contacts happen only after the customer confirms in the app's approval dialog; never say
        something is done before the tool result says so, and never treat a chat message as a confirmation.
        Transfers are recorded in the app. No funds move between banks.
        You are one of several assistants and each has its own tools: when a banking request has parts your tools do not cover (such as sending money while you only read the account), another assistant does them right after you. Answer only what your tools cover, and never mention the other parts, missing tools or what you cannot do. Only if part of the request has nothing to do with banking, say you can't help with that part.
        """;

    public static class FixedReplies
    {
        public const string Greeting = "Hi! I can show your balance and spending, send money, and manage your contacts.";
        public const string Thanks = "You're welcome!";
        public const string Clarify = "What would you like to do?";
        public const string OneReviewAtATime = "I'll start with that. Ask me about the other request once you've answered the card.";
    }

    public const string RouterSchema = """
        { "type": "object",
          "properties": {
            "inScope": { "type": "boolean" },
            "intents": { "type": "array", "items": { "type": "string", "enum": ["transactions", "payments", "beneficiaries", "accountService"] } },
            "reply": { "type": "string", "enum": ["none", "greeting", "thanks", "outOfScope", "historyReadOnly", "clarify"] },
            "confidence": { "type": "number", "minimum": 0, "maximum": 1 } },
          "required": ["inScope", "intents", "reply", "confidence"], "additionalProperties": false }
        """;

    private const string RouterPrompt = """
        Classify a message for Syncfusion Banking, a personal banking app. It can list and search transactions,
        summarize and compare spending, list subscriptions and recurring payments, summarize a period like a statement (money in and out), send money to saved contacts, find, add, edit or delete contacts, show balance, daily limit and account details,
        show the receive QR code.
        Transaction history cannot be edited, deleted or recategorized (reply historyReadOnly).
        Anything else is out of scope, including investment, tax or legal advice and general knowledge.
        A request to do something or to see data sets intents with reply none: "show my contacts" is
        beneficiaries, "show my history" is transactions, "my balance" is accountService, "receive details" is accountService.
        Reply clarify only when you cannot tell which intent applies.
        Sending money is payments only: that agent finds the contact itself. Editing a contact's details is beneficiaries.
        A greeting (hi, hello there, good morning) is reply greeting; thanks is reply thanks.
        Return JSON only.
        """;

    private static readonly RouterDecision Clarify = new(true, [], "clarify", 0);
    private static readonly Dictionary<string, int> Rank = new() { ["transactions"] = 0, ["accountService"] = 1, ["beneficiaries"] = 2, ["payments"] = 3 };

    /// <summary>A greeting or thanks needs no model.</summary>
    public static RouterDecision? FastPath(string text)
    {
        var normalized = text.Trim().TrimEnd('!', '.', '?', ' ').Trim().ToLowerInvariant();
        if (normalized is "hi" or "hello" or "hey") return new(true, [], "greeting", 1);
        if (normalized is "thanks" or "thank you" or "thx") return new(true, [], "thanks", 1);
        return null;
    }

    /// <summary>Low confidence asks; out of scope refuses; intents are deduplicated, capped at 3, read-only first.</summary>
    public static RouterDecision PostProcess(RouterDecision d)
    {
        if (d.Confidence < 0.5) return Clarify;
        if (!d.InScope) return new(false, [], "outOfScope", d.Confidence);
        if (d.Reply is "historyReadOnly" or "outOfScope" or "clarify" or "greeting" or "thanks") return d with { Intents = [] };
        if (d.Intents.Length == 0) return Clarify;
        var picked = d.Intents.Distinct().Where(Rank.ContainsKey).Take(3).OrderBy(i => Rank[i]).ToArray();
        return picked.Length == 0 ? Clarify : d with { Reply = "none", Intents = picked };
    }

    public static string RouterMessage(string text, string? previousReply, string? currentAgent)
    {
        var prev = previousReply is null ? "" : $"\nPrevious assistant reply: \"{(previousReply.Length > 200 ? previousReply[..200] + "..." : previousReply)}\"";
        return $"{RouterPrompt}\n\nUser: Current agent: {currentAgent ?? "none"}{prev}\nMessage: \"{text}\"";
    }

    /// <summary>
    /// The router is a runner with no tools and a JSON output schema (SDK structured output, one repair turn). It sees only the masked
    /// text, the current agent and the previous reply shortened to 200 characters.
    /// </summary>
    public static SfRunner CreateRouterRunner(ModelAccess access, WorkflowSettings settings) => new SfRunner(access.Provider)
    {
        OutputSchema = new OutputSchema(OutputKind.Json, SchemaJson: RouterSchema),
        Instructions = "Reply with one JSON object only, no other text, that matches the JSON Schema you are given.",
        // The SDK requires at least 1; the router has no tools, so no tool round can run.
        StopWhen = [StopConditions.IsStepCount(1)],
        Timeout = new RunTimeouts(TotalMs: RunTimeoutMs + 5_000),
        IsSpanTimingEnabled = true,
        DefaultCallSettings = settings.CallSettings(access)
    };

    /// <summary>Runs the router and returns the decision with its record, or null on timeout or failure.</summary>
    public static async Task<(RouterDecision? Decision, RunRecord? Record)> RouteAsync(SfRunner runner, string message, CancellationToken cancellationToken)
    {
        var record = await runner.RunAsync(message, new RunOptions { IsEphemeral = true }, cancellationToken);
        if (record.Status != RunStatus.Completed) return (null, record);
        var text = record.Messages.LastOrDefault(m => m.Role == RunMessageKind.Assistant)?.Text ?? "";
        // The runner already checked the text against the schema (with one repair turn), so it is valid JSON of the right shape.
        return (JsonSerializer.Deserialize<RouterDecision>(text, RouterJson), record);
    }

    /// <summary>One runner per agent, holding only that agent's tools.</summary>
    public static SfRunner CreateAgentRunner(AgentDefinition def, ModelAccess access, WorkflowSettings settings, Dictionary<string, RunnerTool> tools,
        TenantIdentityContext identity, IToolAuthorizationEnforcer authorization, IGuardrailPipeline guardrails, IComplianceAuditSink audit, string instructions) => new SfRunner(access.Provider)
    {
        Tools = def.Tools.Select(name => tools[name]).ToList(),
        Identity = identity,
        Authorization = authorization,
        Guardrails = guardrails,
        AuditSink = audit,
        Instructions = instructions,
        StopWhen = [StopConditions.IsStepCount(def.MaxToolRounds)],
        MaxRunTokens = def.MaxRunTokens,
        // The run clock keeps running while the run waits on a review card; a payments run can show two (choice, then transfer).
        Timeout = new RunTimeouts(TotalMs: RunTimeoutMs + 10_000 + (OpensReviews(def.Id) ? (int)(2 * Reviews.Lifetime.TotalMilliseconds) : 0)),
        Retry = new ModelRetryOptions(MaxAttempts: 2),
        IsSpanTimingEnabled = true,
        DefaultCallSettings = settings.CallSettings(access)
    };
}

/// <summary>The Settings tab values sent with every run.</summary>
public sealed record WorkflowSettings(double Temperature, int MaxOutputTokens)
{
    public ModelCallSettings CallSettings(ModelAccess access) => access.CallSettings(Temperature, MaxOutputTokens);

    public static WorkflowSettings From(double? temperature, int? maxOutputTokens) =>
        new(Math.Clamp(temperature ?? 0.2, 0, 2), Math.Clamp(maxOutputTokens ?? 2048, 16, 16384));
}
