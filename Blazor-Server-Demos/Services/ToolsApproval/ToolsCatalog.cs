using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using Syncfusion.AI.Contract;

namespace Blazor.SampleBrowser.Services.ToolsApproval;

/// <summary>Which business operations really ran. A denied or invalid call never appears here.</summary>
public sealed class ToolLog
{
    private readonly List<string> invoked = [];
    public int Count { get { lock (invoked) return invoked.Count; } }
    public void Add(string tool) { lock (invoked) invoked.Add(tool); }
}

/// <summary>The six tools with their JSON schemas. The SDK checks the arguments against the schema before any policy or approval.</summary>
public static class ToolsCatalog
{
    public const int MaxToolRounds = 4;
    public const string UserId = "dispatcher-01";

    public const string Instructions =
        "You are a logistics and billing support agent. Rules: " +
        "0) To refund an order, call process_order_refund with the order id (ORD-12345), the amount in US dollars and a short reason, in the same turn, with no other text. After the result, confirm the refund in one sentence. " +
        "1) Never write any text in a turn where you call lookup_order; call it silently. " +
        "2) To change an address, first call lookup_order, then in the next turn write one short sentence such as \"I found order #N. Review the address change before I apply it.\" and call update_shipping_address in that same turn. " +
        "3) Use only values the user gave. If a required value such as the postal code is missing, still call the tool with what you have; never invent or guess a value. " +
        "4) Never ask for approval in text: the system asks. 5) If a tool reports a failure, tell the user plainly and do not retry it. " +
        "6) For a plain lookup, after the result summarize it in one or two sentences. " +
        "7) If the user wants to update a delivery address but gives no new address, ask only \"What would you like to change?\" and call no tool. " +
        "8) Use track_shipment for shipment status, lookup_ticket for tickets and lookup_employee for employees. Never claim to cancel, expedite, assign or close anything: those actions are not available yet, say so.";

    private const string OrderIdSchema = """{ "type": "string", "pattern": "^[0-9]{5}$", "description": "Order number without #" }""";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>A failure the model is told about: the SDK reads this envelope and marks the tool result as failed.</summary>
    private static string Failure(string text) => JsonSerializer.Serialize(new { __sfToolEnvelope = true, text, failed = true }, Json);

    private static string Arg(string input, string name)
    {
        using var doc = JsonDocument.Parse(input);
        return doc.RootElement.TryGetProperty(name, out var value) ? value.ToString() : "";
    }

    public static IReadOnlyList<RunnerTool> Create(ToolsData data, ToolLog log)
    {
        RunnerTool Tool(string name, string description, string schema, Func<string, string> run,
            ToolReversibilityKind? reversibility = null, string? compensating = null) =>
            new(new ToolDeclaration(name, description, schema, Reversibility: reversibility, CompensatingToolName: compensating),
                (input, _) =>
                {
                    log.Add(name);
                    return Task.FromResult(run(input));
                });

        return
        [
            Tool("process_order_refund", "Refund part or all of a paid order and post a note to the billing channel.",
                """
                { "type": "object", "additionalProperties": false, "required": ["orderId", "amountUsd", "reason"],
                  "properties": {
                    "orderId": { "type": "string", "pattern": "^ORD-\\d{5}$", "description": "Billing order id, such as ORD-88421" },
                    "amountUsd": { "type": "number", "exclusiveMinimum": 0, "maximum": 500 },
                    "reason": { "type": "string", "minLength": 5 } } }
                """,
                input =>
                {
                    var id = Arg(input, "orderId");
                    if (!data.Billing.TryGetValue(id, out var order)) return Failure($"Order {id} was not found.");
                    var amount = decimal.Parse(Arg(input, "amountUsd"), CultureInfo.InvariantCulture);
                    if (order.RefundedUsd + amount > order.PaidUsd) return Failure($"Refund exceeds the amount paid (${order.PaidUsd}).");
                    order.RefundedUsd += amount;
                    // Notifying the billing channel is simulated; the result says so.
                    return JsonSerializer.Serialize(new
                    {
                        orderId = order.Id, refundedUsd = amount, totalRefundedUsd = order.RefundedUsd, billingChannel = "notified (simulated)"
                    }, Json);
                }, ToolReversibilityKind.IrreversibleExternal),
            Tool("lookup_order", "Find an order by its five-digit number.",
                $$"""{ "type": "object", "properties": { "orderId": {{OrderIdSchema}} }, "required": ["orderId"] }""",
                input =>
                {
                    var id = Arg(input, "orderId");
                    return data.Orders.TryGetValue(id, out var o)
                        ? JsonSerializer.Serialize(new { o.Id, o.Customer, o.Service, o.Status, o.Items, o.DeliveryDate, o.Address, o.Hub }, Json)
                        : Failure($"Order {id} was not found.");
                }),
            Tool("track_shipment", "Show the shipment status of an order.",
                $$"""{ "type": "object", "properties": { "orderId": {{OrderIdSchema}} }, "required": ["orderId"] }""",
                input => data.Orders.TryGetValue(Arg(input, "orderId"), out var o)
                    ? JsonSerializer.Serialize(new { orderId = o.Id, o.Status, o.Hub, o.DeliveryDate }, Json)
                    : Failure("Order not found.")),
            Tool("lookup_ticket", "Find an IT support ticket by its id, such as SR-4567.",
                """{ "type": "object", "properties": { "ticketId": { "type": "string", "pattern": "^SR-[0-9]{4}$" } }, "required": ["ticketId"] }""",
                input => ToolsData.Tickets.FirstOrDefault(t => t.Id == Arg(input, "ticketId")) is { } t
                    ? JsonSerializer.Serialize(t, Json)
                    : Failure($"Ticket {Arg(input, "ticketId")} was not found.")),
            Tool("lookup_employee", "Find an employee by id, such as E1042.",
                """{ "type": "object", "properties": { "employeeId": { "type": "string", "pattern": "^E[0-9]{4}$" } }, "required": ["employeeId"] }""",
                input => ToolsData.Employees.FirstOrDefault(e => e.Id == Arg(input, "employeeId")) is { } e
                    ? JsonSerializer.Serialize(e, Json)
                    : Failure($"Employee {Arg(input, "employeeId")} was not found.")),
            Tool("update_shipping_address", "Change the delivery address of an order. Look the order up first.",
                $$"""
                { "type": "object", "required": ["orderId", "line1", "city", "region", "postal"],
                  "properties": {
                    "orderId": {{OrderIdSchema}},
                    "line1": { "type": "string", "minLength": 3 },
                    "city": { "type": "string", "minLength": 2 },
                    "region": { "type": "string", "pattern": "^[A-Z]{2}$", "description": "Two-letter state code" },
                    "postal": { "type": "string", "pattern": "^[0-9]{5}$" } } }
                """,
                input =>
                {
                    if (!data.Orders.TryGetValue(Arg(input, "orderId"), out var o)) return Failure("Order not found.");
                    var before = new Address { Line1 = o.Address.Line1, Line2 = o.Address.Line2, City = o.Address.City, Region = o.Address.Region, Postal = o.Address.Postal };
                    o.Address = new Address { Line1 = Arg(input, "line1"), City = Arg(input, "city"), Region = Arg(input, "region"), Postal = Arg(input, "postal") };
                    return JsonSerializer.Serialize(new { orderId = o.Id, before, after = o.Address }, Json);
                }, ToolReversibilityKind.Compensatable, "update_shipping_address")
        ];
    }
}

/// <summary>
/// Trusted application policy. The tenant and the scopes come from the signed-in identity, never from the prompt or the
/// model: a call without the scope, or for another tenant's order, is denied before the handler or any approval runs.
/// The identity carries the scopes as its roles (the SDK's identity has roles, not scopes). `Reasons` keeps the readable
/// reason by tool call id, because the SDK records only a generic "not authorized" text.
/// </summary>
public sealed class ToolsAuthorization(ToolsData data) : IToolAuthorizationEnforcer
{
    public static readonly HashSet<string> Gated = ["process_order_refund", "update_shipping_address"];

    /// <summary>The scope a signed-in user needs before a tool may run at all.</summary>
    public static readonly Dictionary<string, string> ToolScopes = new()
    {
        ["process_order_refund"] = "billing.refund",
        ["update_shipping_address"] = "orders.write"
    };

    public ConcurrentDictionary<string, string> Reasons { get; } = new();

    public Task<IReadOnlyList<ToolDeclaration>> FilterVisibleToolsAsync(IReadOnlyList<ToolDeclaration> declaredTools, TenantIdentityContext identity, CancellationToken ct = default) =>
        Task.FromResult(declaredTools);

    public Task<bool> AuthorizeExecutionAsync(ToolCall call, TenantIdentityContext identity, CancellationToken ct = default) =>
        Task.FromResult(Decide(call, identity) != ToolAuthorizationDecisionKind.Denied);

    // Explicit, so an SDK signature change fails the build instead of falling back to the approve-all default.
    Task<ToolAuthorizationDecisionKind> IToolAuthorizationEnforcer.EvaluatePolicyAsync(ToolCall call, TenantIdentityContext identity, CancellationToken ct) =>
        Task.FromResult(Decide(call, identity));

    private ToolAuthorizationDecisionKind Decide(ToolCall call, TenantIdentityContext identity)
    {
        if (ToolScopes.TryGetValue(call.Name, out var need) && !identity.Roles.Contains(need))
        {
            Reasons[call.Id] = $"Missing {need} scope.";
            return ToolAuthorizationDecisionKind.Denied;
        }
        if (TenantOf(call.InputJson) is { } tenant && tenant != identity.TenantId)
        {
            Reasons[call.Id] = "The order belongs to another tenant.";
            return ToolAuthorizationDecisionKind.Denied;
        }
        return Gated.Contains(call.Name) ? ToolAuthorizationDecisionKind.RequiresUserApproval : ToolAuthorizationDecisionKind.Approved;
    }

    private string? TenantOf(string inputJson)
    {
        try
        {
            using var doc = JsonDocument.Parse(inputJson);
            if (!doc.RootElement.TryGetProperty("orderId", out var id) || id.ValueKind != JsonValueKind.String) return null;
            var key = id.GetString()!;
            return data.Orders.TryGetValue(key, out var order) ? order.Tenant : data.Billing.TryGetValue(key, out var billing) ? billing.Tenant : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

public enum SettleStatus { Ok, Stale, Forbidden }

/// <summary>
/// Binds an approval to the run, tool call, arguments, user and tenant it was requested for. It runs in trusted
/// application code, so a second click, a replayed decision or another tenant's approver cannot cause a write.
/// </summary>
public sealed class ApprovalLedger(TenantIdentityContext initiator)
{
    private readonly HashSet<string> open = [];

    private static string KeyOf(string runId, string toolCallId, string inputJson) => $"{runId}:{toolCallId}:{inputJson}";

    public void Open(string runId, string toolCallId, string inputJson)
    {
        lock (open) open.Add(KeyOf(runId, toolCallId, inputJson));
    }

    /// <summary>One decision per pause: the first call settles it, any later call for the same pause is stale and never approves.</summary>
    public (bool Approved, SettleStatus Status) Settle(string runId, string toolCallId, string inputJson, TenantIdentityContext approver, bool wanted)
    {
        if (approver.TenantId != initiator.TenantId || approver.UserId != initiator.UserId) return (false, SettleStatus.Forbidden);
        bool removed;
        lock (open) removed = open.Remove(KeyOf(runId, toolCallId, inputJson));
        var status = removed ? SettleStatus.Ok : SettleStatus.Stale;
        return (wanted && status == SettleStatus.Ok, status);
    }
}
