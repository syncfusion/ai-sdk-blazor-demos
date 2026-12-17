using System.Text.Json;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>The JSON schemas of the thirteen banking tools. The SDK checks every call's arguments against them before approval or the handler.</summary>
public static class ToolSchemas
{
    public static readonly string[] Periods =
        ["today", "yesterday", "this_week", "last_week", "last_7_days", "last_30_days", "this_month", "last_month", "year_to_date"];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static Dictionary<string, object> Obj(Dictionary<string, object> properties, string[]? required = null, string? description = null)
    {
        var o = new Dictionary<string, object> { ["type"] = "object" };
        if (description is not null) o["description"] = description;
        o["properties"] = properties;
        if (required is { Length: > 0 }) o["required"] = required;
        o["additionalProperties"] = false;
        return o;
    }

    private static Dictionary<string, object> Text(int? min = null, int? max = null, string? description = null)
    {
        var o = new Dictionary<string, object> { ["type"] = "string" };
        if (min is not null) o["minLength"] = min;
        if (max is not null) o["maxLength"] = max;
        if (description is not null) o["description"] = description;
        return o;
    }

    private static Dictionary<string, object> Choice(string[] values, string? description = null)
    {
        var o = new Dictionary<string, object> { ["type"] = "string", ["enum"] = values };
        if (description is not null) o["description"] = description;
        return o;
    }

    private static Dictionary<string, object> Date(string? description = null) => Text(10, 10, description);
    private static Dictionary<string, object> ContactId(string? description = null) => Text(null, 12, description);
    private static Dictionary<string, object> Period() => Choice(Periods, "A named period such as last_month. Use it instead of fromDate and toDate.");
    private const string SetByCard = "Set by the review card. Leave empty.";

    private static Dictionary<string, object> Which(string key) => key == "category"
        ? Text(null, 40, "Only this category, for example Coffee or Groceries.")
        : Text(null, 60, "Only this merchant, for example Netflix.");

    private static Dictionary<string, object> Range() => new()
    {
        ["period"] = Period(), ["fromDate"] = Date("YYYY-MM-DD. Default: 30 days ago."), ["toDate"] = Date("YYYY-MM-DD. Default: today.")
    };

    private static string S(Dictionary<string, object> schema) => JsonSerializer.Serialize(schema, Json);

    public static string SearchTransactions() => S(Obj(new(Range())
    {
        ["category"] = Which("category"), ["merchant"] = Which("merchant"),
        ["kind"] = Choice(["any", "purchase", "transfer", "credit", "refund"]),
        ["status"] = Choice(["any", "settled", "pending"]),
        ["minAmount"] = new Dictionary<string, object> { ["type"] = "number", ["minimum"] = 0 },
        ["maxAmount"] = new Dictionary<string, object> { ["type"] = "number", ["minimum"] = 0 },
        ["sortBy"] = Choice(["date", "amount"], "date: newest first (default). amount: largest first."),
        ["limit"] = new Dictionary<string, object> { ["type"] = "integer", ["minimum"] = 1, ["maximum"] = 50 }
    }, null, "Find transactions. All filters are optional. History is read-only."));

    public static string SpendingSummary() => S(Obj(new(Range())
    {
        ["category"] = Which("category"), ["merchant"] = Which("merchant"), ["groupBy"] = Choice(["category", "merchant", "day"])
    }));

    public static string CompareSpending() => S(Obj(new()
    {
        ["period"] = Period(), ["category"] = Which("category"), ["merchant"] = Which("merchant")
    }, ["period"], "Compare spending in a period with the period before it."));

    public static string ListRecurringPayments() => S(Obj(new()
    {
        ["cadence"] = Choice(["any", "weekly", "biweekly", "monthly"], "Only payments that repeat this often. Default: any."),
        ["merchant"] = Which("merchant")
    }));

    public static string GetStatement() => S(Obj(Range()));

    public static string FindContact() => S(Obj(new()
    {
        ["name"] = Text(1, 80, "Full or partial name. Omit to list contacts."),
        ["status"] = Choice(["any", "ready", "blocked", "bankUnavailable", "accountClosed", "verificationRequired"])
    }));

    public static string SelectContact() => S(Obj(new()
    {
        ["candidateIds"] = new Dictionary<string, object> { ["type"] = "array", ["items"] = ContactId(), ["minItems"] = 2, ["maxItems"] = 5 },
        ["purpose"] = Choice(["sendMoney", "editContact", "deleteContact"]),
        ["selectedContactId"] = ContactId("Set by the customer on the review card. Leave empty.")
    }, ["candidateIds", "purpose"]));

    public static string SendMoney() => S(Obj(new()
    {
        ["contactId"] = ContactId("From a unique find_contact match or from select_contact."),
        ["amount"] = new Dictionary<string, object> { ["type"] = "number", ["minimum"] = 0.01, ["maximum"] = 10000 },
        ["note"] = Text(null, 60)
    }, ["contactId", "amount"]));

    public static string AddContact() => S(Obj(new()
    {
        ["name"] = Text(2, 80), ["accountRef"] = Text(null, 40, SetByCard)
    }, ["name"]));

    public static string UpdateContact() => S(Obj(new()
    {
        ["contactId"] = ContactId(), ["newName"] = Text(2, 80),
        ["changeAccount"] = new Dictionary<string, object> { ["type"] = "boolean", ["description"] = "true when the customer wants to change the account number." },
        ["accountRef"] = Text(null, 40, SetByCard)
    }, ["contactId"]));

    public static string DeleteContact() => S(Obj(new() { ["contactId"] = ContactId() }, ["contactId"]));

    public static string Empty() => S(Obj(new()));
}
