using System.Text.Json;
using System.Text.Json.Nodes;
using static Blazor.SampleBrowser.Services.AiWorkflow.Money;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>
/// What the page needs to draw a review card, taken from the bank on the server (the page has no bank): the contact with its status,
/// the amount, the balance and limit after a transfer. Account numbers are never part of it, only their last four digits.
/// </summary>
public static class ReviewViews
{
    private static object? ContactView(Bank bank, string? id)
    {
        if (id is null || bank.FindContact(id) is not { } c) return null;
        return new
        {
            id = c.Id, name = c.Name, last4 = Last4(ContactRules.StripSeparators(c.AccountNumber)), status = c.Status,
            statusText = StatusText[c.Status], coolingOff = TransferRules.IsCoolingOff(c, bank.Now)
        };
    }

    public static object Build(Bank bank, string kind, JsonElement input)
    {
        var a = new Args(input);
        var amount = ToCents(a.Num("amount") ?? double.NaN) ?? 0;
        var limit = bank.DailyLimit();
        return new
        {
            contact = ContactView(bank, a.Str("contactId")),
            candidates = a.Strings("candidateIds").Select(id => ContactView(bank, id)).Where(c => c is not null).ToList(),
            amount, note = a.Str("note") ?? "", newName = a.Str("newName") ?? "", changeAccount = a.Bool("changeAccount") == true,
            balanceAfter = bank.Account.Balance - amount,
            limit = new { limit = limit.Limit, remainingAfter = Math.Max(0, limit.Remaining - amount) },
            coolingOffLimit = TransferRules.CoolingOffDailyLimit
        };
    }

    /// <summary>
    /// Edits a card may send back. Anything else, or a changed fixed field, denies the call. Returns the arguments to run with, or
    /// null when the answer is not acceptable.
    /// </summary>
    public static JsonObject? ValidateEdits(string kind, JsonObject original, JsonObject? edits)
    {
        if (edits is null || edits.Count == 0)
            return kind == "contactChoice" || (kind == "contactAdd" && !original.ContainsKey("accountRef")) ? null : (JsonObject)original.DeepClone();
        var keys = edits.Select(p => p.Key).ToList();
        bool Only(params string[] allowed) => keys.All(allowed.Contains);
        static bool IsRef(JsonNode? v) => v is JsonValue value && value.TryGetValue<string>(out var s) && s.StartsWith(Reviews.AccountRefPrefix, StringComparison.Ordinal);
        JsonObject Merge()
        {
            var merged = (JsonObject)original.DeepClone();
            foreach (var (key, value) in edits) merged[key] = value?.DeepClone();
            return merged;
        }
        switch (kind)
        {
            case "contactChoice":
            {
                var ids = original["candidateIds"] is JsonArray arr ? arr.Select(n => n?.ToString()).ToList() : [];
                return Only("selectedContactId") && ids.Contains(edits["selectedContactId"]?.ToString()) ? Merge() : null;
            }
            case "contactAdd":
                return Only("name", "accountRef") && IsRef(edits["accountRef"]) ? Merge() : null;
            case "contactEdit":
            {
                if (!Only("newName", "accountRef")) return null;
                var changeAccount = original["changeAccount"] is JsonValue v && v.TryGetValue<bool>(out var b) && b;
                return changeAccount != IsRef(edits["accountRef"]) ? null : Merge();
            }
            default:
                return null;
        }
    }

    /// <summary>
    /// The result card of a finished tool call, or null. Data is the bank's own tool result; the account and receive cards are read
    /// from the bank, so the full account number appears only on the receive card.
    /// </summary>
    public static (string Type, object Data)? ResultCard(Bank bank, string toolName, JsonElement input, string text)
    {
        if (Envelope.Parse(text) is not { Ok: true } env) return null;
        var d = env.Data;
        long Count() => d.ValueKind == JsonValueKind.Object && d.TryGetProperty("count", out var c) && c.TryGetInt64(out var n) ? n : 0;
        object WithAction(string action)
        {
            var o = new JsonObject { ["action"] = action };
            foreach (var p in d.EnumerateObject()) o[p.Name] = JsonNode.Parse(p.Value.GetRawText());
            return o;
        }
        switch (toolName)
        {
            case ToolNames.SearchTransactions: return Count() > 0 ? ("bank-transactions", d) : null;
            case ToolNames.SpendingSummary: return ("bank-spending", d);
            case ToolNames.CompareSpending: return ("bank-spending-compare", d);
            case ToolNames.ListRecurringPayments: return Count() > 0 ? ("bank-recurring", d) : null;
            case ToolNames.GetStatement: return ("bank-statement", d);
            // A contact lookup on its way to a transfer or a change needs no card; a listing does.
            case ToolNames.FindContact:
                return !new Args(input).Has("name") && d.TryGetProperty("matches", out var m) && m.GetArrayLength() > 0 ? ("bank-contacts", d) : null;
            case ToolNames.GetAccountSummary:
            {
                var limit = bank.DailyLimit();
                return ("bank-account", new
                {
                    balance = bank.Account.Balance, account = Last4(ContactRules.StripSeparators(bank.Account.AccountNumber)),
                    limit = limit.Limit, remaining = limit.Remaining
                });
            }
            case ToolNames.GetReceiveDetails:
            {
                var a = bank.Account;
                return ("bank-receive", new
                {
                    name = a.HolderName, bank = a.BankName, accountNumber = a.AccountNumber, routingNumber = a.RoutingNumber, ifsc = a.Ifsc,
                    qr = $"bank:{a.BankName};name:{a.HolderName};account:{a.AccountNumber};routing:{a.RoutingNumber}"
                });
            }
            case ToolNames.SendMoney: return ("bank-transfer-result", d);
            case ToolNames.AddContact: return ("bank-contact-result", WithAction("added"));
            case ToolNames.UpdateContact: return ("bank-contact-result", WithAction("updated"));
            case ToolNames.DeleteContact: return ("bank-contact-result", WithAction("deleted"));
            default: return null;
        }
    }
}
