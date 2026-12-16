using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

public static class ToolNames
{
    public const string SearchTransactions = "search_transactions", SpendingSummary = "spending_summary", CompareSpending = "compare_spending",
        ListRecurringPayments = "list_recurring_payments", GetStatement = "get_statement", FindContact = "find_contact",
        SelectContact = "select_contact", SendMoney = "send_money", AddContact = "add_contact", UpdateContact = "update_contact",
        DeleteContact = "delete_contact", GetAccountSummary = "get_account_summary", GetReceiveDetails = "get_receive_details";
}

/// <summary>What a review card is about, and how long it stays open.</summary>
public static class Reviews
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);
    public const string AccountRefPrefix = "sec_";

    public static string? KindOf(string toolName) => toolName switch
    {
        ToolNames.SelectContact => "contactChoice",
        ToolNames.SendMoney => "transfer",
        ToolNames.AddContact => "contactAdd",
        ToolNames.UpdateContact => "contactEdit",
        ToolNames.DeleteContact => "contactDelete",
        _ => null
    };
}

/// <summary>
/// What a tool handler needs that the model must not supply: the conversation, the run and, after a review, the approved
/// tool call. One mutable slot per conversation is safe because a conversation runs one agent at a time.
/// </summary>
public sealed record RunContext(string ConversationId, string RunId, string? ApprovedToolCallId = null);

public sealed class RunContextSlot
{
    public RunContext? Current { get; set; }
}

/// <summary>Every tool returns `{ok, data}` or `{ok:false, error:{code, message}}` and never throws.</summary>
public static class Envelope
{
    private const int MaxMessage = 200;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };
    private static readonly Regex Untrusted = new(@"^\s*<untrusted_data_[^>]*>([\s\S]*)</untrusted_data_[^>]*>\s*$", RegexOptions.Compiled);

    public static string Success(object data) => JsonSerializer.Serialize(new { ok = true, data }, Json);

    /// <summary>A failure the model is told about: the SDK reads this envelope and marks the tool result as failed.</summary>
    public static string Failure(string code, string message) => JsonSerializer.Serialize(new
    {
        __sfToolEnvelope = true,
        text = JsonSerializer.Serialize(new { ok = false, error = new { code, message = message.Length > MaxMessage ? message[..MaxMessage] : message } }, Json),
        failed = true
    }, Json);

    /// <summary>Reads a tool result, with or without the injection shield's `&lt;untrusted_data_…&gt;` wrapper. Null when it is not an envelope.</summary>
    public static (bool Ok, JsonElement Data, string? Message)? Parse(string? text)
    {
        if (text is null) return null;
        var inner = Untrusted.Match(text) is { Success: true } m ? m.Groups[1].Value : text;
        try
        {
            using var doc = JsonDocument.Parse(inner);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("ok", out var ok)) return null;
            var data = root.TryGetProperty("data", out var d) ? d.Clone() : default;
            var message = root.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var msg) ? msg.GetString() : null;
            return (ok.ValueKind == JsonValueKind.True, data, message);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}

/// <summary>Contacts the customer has pinned down in this conversation (unique match, card choice or a new contact).</summary>
public sealed class ContactLedger
{
    private readonly Dictionary<string, HashSet<string>> confirmed = [];

    public void Confirm(string conversationId, string contactId)
    {
        lock (confirmed)
        {
            if (!confirmed.TryGetValue(conversationId, out var set)) confirmed[conversationId] = set = [];
            set.Add(contactId);
        }
    }

    public bool IsConfirmed(string conversationId, string contactId)
    {
        lock (confirmed) return confirmed.TryGetValue(conversationId, out var set) && set.Contains(contactId);
    }

    public void Remove(string conversationId, string contactId)
    {
        lock (confirmed)
            if (confirmed.TryGetValue(conversationId, out var set) && set.Remove(contactId) && set.Count == 0) confirmed.Remove(conversationId);
    }

    public void Clear(string conversationId)
    {
        lock (confirmed) confirmed.Remove(conversationId);
    }
}

/// <summary>
/// Account numbers typed on a review card. The model and the transcript only ever see the `sec_…` reference; the number is
/// read once by the tool and then dropped.
/// </summary>
public sealed class SecureInputVault
{
    private readonly Dictionary<string, (string Value, DateTime ExpiresAt)> entries = [];

    private void Sweep()
    {
        var now = DateTime.UtcNow;
        foreach (var key in entries.Where(e => now >= e.Value.ExpiresAt).Select(e => e.Key).ToList()) entries.Remove(key);
    }

    public string Put(string accountNumber, TimeSpan? lifetime = null)
    {
        lock (entries)
        {
            Sweep();
            var reference = Reviews.AccountRefPrefix + Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
            entries[reference] = (accountNumber, DateTime.UtcNow + (lifetime ?? Reviews.Lifetime));
            return reference;
        }
    }

    public string? Take(string reference)
    {
        lock (entries)
        {
            Sweep();
            var found = entries.Remove(reference, out var entry);
            return found ? entry.Value : null;
        }
    }
}
