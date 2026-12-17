using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services.StructuredOutput;

/// <summary>One schema of the sample: the JSON Schema the model and the SDK validator use, and the instructions that go with it.</summary>
public sealed record SchemaDef(string Id, string Title, string SchemaJson, string Instructions)
{
    public IReadOnlyList<(string Key, string Label)> Properties()
    {
        var props = JsonNode.Parse(SchemaJson)!["properties"]!.AsObject();
        return props.Select(p => (p.Key, p.Value?["title"]?.GetValue<string>() ?? Humanize(p.Key))).ToList();
    }

    private static string Humanize(string key)
    {
        var spaced = Regex.Replace(key, "([A-Z])", " $1");
        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }
}

public sealed record Example(string Id, string Label, string SchemaId, string Prompt);

/// <summary>The four schemas, the example prompts and the chips of the TypeScript sample (<c>structured.ts</c>).</summary>
public static class StructuredCatalog
{
    private const string JsonOnly =
        "Reply with one JSON object and nothing else: no prose, no code fence. Use only facts in the text; never invent values or leave a key out with a guess. ";

    public static readonly IReadOnlyList<SchemaDef> Schemas =
    [
        new("invoice-extraction", "InvoiceExtractionSchema", """
            { "type": "object", "additionalProperties": false,
              "required": ["vendor", "invoiceNumber", "dueDate", "currency", "totalAmount"],
              "properties": {
                "vendor": { "type": "string", "minLength": 1, "title": "Vendor" },
                "invoiceNumber": { "type": "string", "pattern": "^INV-\\d{4}-\\d{3,}$", "title": "Invoice number" },
                "dueDate": { "type": "string", "format": "date", "title": "Due date" },
                "currency": { "type": "string", "pattern": "^[A-Z]{3}$", "title": "Currency" },
                "totalAmount": { "type": "number", "minimum": 0, "title": "Total amount" } } }
            """,
            JsonOnly + "Keys: vendor, invoiceNumber (INV-YYYY-NNN), dueDate (ISO date, YYYY-MM-DD), currency (three-letter ISO 4217 code such as USD), totalAmount (a number with no currency symbol or thousands separator)."),
        new("ticket", "SupportTicket", """
            { "type": "object", "additionalProperties": false,
              "required": ["customerName", "email", "requestType", "priority", "summary"],
              "properties": {
                "customerName": { "type": "string", "minLength": 1 },
                "email": { "type": "string", "pattern": "^[^@\\s]+@[^@\\s]+\\.[^@\\s]+$" },
                "requestType": { "type": "string", "enum": ["billing", "bug", "feature", "access", "other"] },
                "priority": { "type": "string", "enum": ["low", "medium", "high", "urgent"] },
                "summary": { "type": "string", "minLength": 1 } } }
            """,
            JsonOnly + "Keys: customerName, email, requestType (one of billing, bug, feature, access, other), priority (one of low, medium, high, urgent), summary."),
        new("booking", "Booking", """
            { "type": "object", "additionalProperties": false,
              "required": ["guestName", "destination", "checkIn", "checkOut", "travelers"],
              "properties": {
                "guestName": { "type": "string", "minLength": 1 },
                "destination": { "type": "string", "minLength": 1 },
                "checkIn": { "type": "string", "format": "date" },
                "checkOut": { "type": "string", "format": "date" },
                "travelers": { "type": "number", "minimum": 1 },
                "hotel": { "type": "string" } } }
            """,
            JsonOnly + "Keys: guestName, destination, checkIn (YYYY-MM-DD), checkOut (YYYY-MM-DD), travelers (number), hotel (optional)."),
        new("invoice-lines", "InvoiceLines", """
            { "type": "object", "additionalProperties": false,
              "required": ["invoiceNumber", "vendor", "currency", "lineItems", "total"],
              "properties": {
                "invoiceNumber": { "type": "string", "minLength": 1 },
                "vendor": { "type": "string", "minLength": 1 },
                "currency": { "type": "string", "pattern": "^[A-Z]{3}$" },
                "lineItems": { "type": "array", "minItems": 1, "items": { "type": "object", "additionalProperties": false,
                  "required": ["description", "quantity", "unitPrice"],
                  "properties": {
                    "description": { "type": "string", "minLength": 1 },
                    "quantity": { "type": "number", "minimum": 1 },
                    "unitPrice": { "type": "number", "minimum": 0 } } } },
                "total": { "type": "number", "minimum": 0 } } }
            """,
            JsonOnly + "Keys: invoiceNumber, vendor, currency (three-letter code), lineItems (array of {description, quantity, unitPrice}), total (number: sum of quantity x unitPrice).")
    ];

    public static readonly IReadOnlyList<Example> Examples =
    [
        new("invoice", "Invoice extraction", "invoice-extraction",
            "Extract vendor, invoice number, due date, and line-item total from: Northwind Traders INV-2026-409 due Dec 18, $1,420.00."),
        new("ticket", "Support ticket from an outage", "ticket",
            "Create a support ticket for Priya at priya@example.com. Checkout is failing for all customers since this morning. This is urgent."),
        new("booking", "Booking from an itinerary", "booking",
            "Extract the booking details from this itinerary: Maria Lopez and one colleague (2 travelers) arrive in Lisbon on 2026-03-14 and leave on 2026-03-18. They are staying at Hotel Avenida Palace."),
        new("invoice-lines", "Invoice line items", "invoice-lines",
            "Parse this invoice: Invoice INV-2041 from Northwind Supplies, currency USD. 3 x USB-C cable at 12.50 each, 1 x Docking station at 149.00, 2 x Laptop stand at 35.00 each. Total 256.50.")
    ];

    /// <summary>The prompt chips of the Demo tab, in order: title and example id.</summary>
    public static readonly IReadOnlyList<(string Title, string ExampleId)> Suggestions =
    [
        ("Extract vendor, number, due date and total from an invoice", "invoice"),
        ("List the line items of an invoice", "invoice-lines"),
        ("Pull booking details from an itinerary", "booking")
    ];

    public static SchemaDef Find(string id) => Schemas.FirstOrDefault(s => s.Id == id) ?? Schemas[0];
    public static Example? FindExample(string id) => Examples.FirstOrDefault(e => e.Id == id);
}

public enum Phase { Idle, Running, Complete, Failed, Stopped, Error }

/// <summary>What the panels show. <c>Partial</c> is untrusted and only drawn; <c>Value</c> is set by the validated complete update alone.</summary>
public sealed record RunState(Phase Phase, JsonObject Partial, IReadOnlyList<string> CompletePaths, int Attempt, JsonObject? Value,
    IReadOnlyList<string> Violations, string? Message = null, long? DurationMs = null)
{
    public static RunState Initial() => new(Phase.Idle, new JsonObject(), [], 1, null, []);
}

/// <summary>One update of a run as the UI sees it.</summary>
public sealed record StructuredEvent(string Type, JsonObject? Value = null, IReadOnlyList<string>? CompletePaths = null, int Attempt = 1,
    IReadOnlyList<string>? Violations = null, string? Reason = null, string? Message = null);

public sealed record Chip(string Tone, string Text);
public sealed record FieldRow(string Key, string Label, string Status, string Text, bool Strong);

public static class StructuredState
{
    public static string ReasonText(string? reason) => reason switch
    {
        "schema_invalid" => "The answer did not match the schema.",
        "timeout" => "The model took too long to answer.",
        { Length: > 0 } r => $"The run failed ({r}).",
        _ => "The run failed."
    };

    public static RunState Apply(RunState state, StructuredEvent e) => e.Type switch
    {
        // The snapshots of a repair turn restart from empty, so each one replaces the last.
        "partial" => state with { Phase = Phase.Running, Partial = e.Value ?? new JsonObject(), CompletePaths = e.CompletePaths ?? [], Attempt = Math.Max(state.Attempt, e.Attempt) },
        "element" => state with { Attempt = Math.Max(state.Attempt, e.Attempt) },
        "complete" => state with { Phase = Phase.Complete, Value = e.Value, Partial = e.Value ?? new JsonObject(), Violations = [] },
        "failed" when e.Reason == "cancelled" => state with { Phase = Phase.Stopped },
        "failed" when e.Violations is { Count: > 0 } => state with { Phase = Phase.Failed, Violations = e.Violations },
        "failed" => state with { Phase = Phase.Error, Message = ReasonText(e.Reason) },
        "error" => state with { Phase = Phase.Error, Message = e.Message },
        _ => state
    };

    /// <summary>The property a violation points at: <c>/dueDate must be date</c> gives <c>dueDate</c>.</summary>
    public static string? ViolationKey(string violation)
    {
        var m = Regex.Match(violation, @"^/([^/\s]+)");
        return m.Success ? m.Groups[1].Value.Replace("~1", "/").Replace("~0", "~") : null;
    }

    public static string FormatMoney(double amount, string currency) =>
        $"{amount.ToString("C", CurrencyCulture(currency))} {currency}";

    private static CultureInfo CurrencyCulture(string currency)
    {
        var culture = (CultureInfo)CultureInfo.GetCultureInfo("en-US").Clone();
        culture.NumberFormat.CurrencySymbol = currency switch { "USD" => "$", "EUR" => "€", "GBP" => "£", "JPY" => "¥", "INR" => "₹", _ => currency + "\u00a0" };
        return culture;
    }

    private static readonly string[] MoneyKeys = ["totalAmount", "total"];

    private static string FormatValue(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonArray array => string.Join("\n", array.Select(item => item is JsonObject o && o.ContainsKey("description") && o.ContainsKey("quantity")
            ? $"{o["quantity"]} \u00d7 {o["description"]} @ {o["unitPrice"]}" : item?.ToJsonString() ?? "")),
        _ => node?.ToJsonString() ?? ""
    };

    /// <summary>
    /// One row per schema property, in schema order. While partial updates arrive only the paths the SDK reports complete are shown; the rest
    /// are pending. The amount and its currency share one row.
    /// </summary>
    public static IReadOnlyList<FieldRow> FieldRows(SchemaDef def, RunState state)
    {
        var props = def.Properties();
        var keys = props.Select(p => p.Key).ToList();
        var merged = keys.Contains("currency") ? MoneyKeys.FirstOrDefault(keys.Contains) : null;
        var invalid = state.Violations.Select(ViolationKey).ToHashSet();
        var source = state.Phase == Phase.Complete && state.Value is not null ? state.Value : state.Partial;
        bool Done(string key) => state.Phase == Phase.Complete || state.CompletePaths.Contains($"/{key}");
        var rows = new List<FieldRow>();
        foreach (var (key, label) in props)
        {
            if (merged is not null && key == "currency") continue;
            var group = key == merged ? new[] { key, "currency" } : [key];
            string status = group.Any(invalid.Contains) ? "invalid"
                : group.All(k => Done(k) && source[k] is not null) ? "filled"
                : state.Phase == Phase.Running ? "pending" : "missing";
            if (status != "filled")
            {
                rows.Add(new(key, label, status, status == "pending" ? "" : "\u2014", false));
                continue;
            }
            var text = key == merged && source[key] is JsonValue amount && amount.TryGetValue<double>(out var n) && source["currency"] is JsonValue cur && cur.TryGetValue<string>(out var code)
                ? FormatMoney(n, code) : FormatValue(source[key]);
            rows.Add(new(key, label, status, text, key == merged || key == "vendor"));
        }
        return rows;
    }

    public static Chip? StatusChip(RunState state)
    {
        var retry = state.Attempt >= 2 ? " after 1 retry" : "";
        return state.Phase switch
        {
            Phase.Running => new("info", state.Attempt >= 2 ? "Retrying…" : "Generating…"),
            Phase.Complete => new("success", $"Matches schema{retry}"),
            Phase.Failed => new("error", $"Doesn\u2019t match schema ({state.Violations.Count} {(state.Violations.Count == 1 ? "issue" : "issues")}){retry}"),
            Phase.Stopped => new("neutral", "Stopped"),
            Phase.Error => new("error", "Error"),
            _ => null
        };
    }
}

public sealed record LineItemRow(string Description, double Quantity, string UnitPrice, string LineTotal);

/// <summary>The view model of a validated value, one per schema (TypeScript <c>toViewModel</c>). The Razor result card draws it.</summary>
public sealed record ViewModel(string Component, IReadOnlyDictionary<string, string> Fields, IReadOnlyList<LineItemRow>? Rows = null);

public static class StructuredView
{
    private static string Str(JsonNode? n) => n switch { null => "", JsonValue v when v.TryGetValue<string>(out var s) => s, _ => n.ToString() };
    private static double Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) && double.IsFinite(d) ? d : 0;

    public static ViewModel? ToViewModel(string schemaId, JsonObject v)
    {
        switch (schemaId)
        {
            case "invoice-extraction":
                return new("InvoiceSummary", new Dictionary<string, string>
                {
                    ["invoiceNumber"] = Str(v["invoiceNumber"]), ["vendor"] = Str(v["vendor"]), ["dueDate"] = Str(v["dueDate"]),
                    ["amount"] = StructuredState.FormatMoney(Num(v["totalAmount"]), Str(v["currency"]))
                });
            case "ticket":
                return new("TicketSummary", new Dictionary<string, string>
                {
                    ["customerName"] = Str(v["customerName"]), ["email"] = Str(v["email"]), ["requestType"] = Str(v["requestType"]),
                    ["priority"] = Str(v["priority"]), ["summary"] = Str(v["summary"])
                });
            case "booking":
                return new("BookingSummary", new Dictionary<string, string>
                {
                    ["guestName"] = Str(v["guestName"]), ["destination"] = Str(v["destination"]), ["checkIn"] = Str(v["checkIn"]),
                    ["checkOut"] = Str(v["checkOut"]), ["travelers"] = Num(v["travelers"]).ToString("0.##", CultureInfo.InvariantCulture), ["hotel"] = Str(v["hotel"])
                });
            case "invoice-lines":
                var currency = Str(v["currency"]);
                var rows = (v["lineItems"] as JsonArray ?? []).OfType<JsonObject>().Select(i => new LineItemRow(Str(i["description"]), Num(i["quantity"]),
                    StructuredState.FormatMoney(Num(i["unitPrice"]), currency), StructuredState.FormatMoney(Num(i["quantity"]) * Num(i["unitPrice"]), currency))).ToList();
                return new("InvoiceLineItems", new Dictionary<string, string>
                {
                    ["invoiceNumber"] = Str(v["invoiceNumber"]), ["vendor"] = Str(v["vendor"]), ["currency"] = currency,
                    ["total"] = StructuredState.FormatMoney(Num(v["total"]), currency)
                }, rows);
            default:
                return null;
        }
    }
}
