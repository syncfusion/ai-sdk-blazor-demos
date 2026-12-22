using System.Text.Json;
using System.Text.Json.Nodes;
using Syncfusion.Blazor.InteractiveChat;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>A review card (confirmation or review) of one paused tool call. The card component reads it and repaints on <see cref="Changed"/>.</summary>
public sealed class ReviewCardState(string toolCallId, string toolName, string kind, JsonElement arguments, JsonElement view, DateTimeOffset expiresAt)
{
    public string ToolCallId { get; } = toolCallId;
    public string ToolName { get; } = toolName;
    /// <summary>transfer, contactChoice, contactAdd, contactEdit or contactDelete.</summary>
    public string Kind { get; } = kind;
    public JsonElement Arguments { get; } = arguments;
    public JsonElement View { get; } = view;
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
    /// <summary>open, approved, declined or expired.</summary>
    public string Status { get; private set; } = "open";
    public bool IsOpen => Status == "open";
    /// <summary>The chat has scrolled to this card once; a repaint does not pull the reader back.</summary>
    public bool Revealed { get; set; }

    public event Action? Changed;

    public void Settle(string status)
    {
        if (!IsOpen) return;
        Status = status;
        Changed?.Invoke();
    }
}

/// <summary>A result card (A2UI-style view of a tool result): its type (<c>bank-transactions</c> ...) and the bank's own data.</summary>
public sealed record ResultCardState(string Type, JsonElement Data);

/// <summary>
/// Everything one visit to the All functionalities sample keeps: the bank and assistant session, the AssistView conversation, the
/// execution summary and run timeline, and the Options values. One per circuit; a new visit (or New) starts fresh.
/// </summary>
public sealed class WorkflowHost
{
    public WorkflowSession Session { get; private set; } = new();
    public List<AssistViewPrompt> Prompts { get; } = [];
    public WorkflowRunState Run { get; } = new();
    public bool Busy { get; set; }
    public ReviewCardState? OpenReview { get; set; }

    public event Action? Changed;

    public void Notify() => Changed?.Invoke();

    /// <summary>
    /// The customer's answer to the open card. False when the card is not open (answered already, expired or never shown): a late or
    /// repeated answer never approves anything.
    /// </summary>
    public bool Decide(string toolCallId, string result, JsonObject? edits)
    {
        var answer = new ReviewAnswer(result == "approved" ? "approved" : "denied", edits);
        return Session.Waiting.TryRemove(toolCallId, out var waiting) && waiting.TrySetResult(answer);
    }

    /// <summary>Puts a typed account number in the vault and returns the reference the model and the transcript see. Null when it is not valid.</summary>
    public string? Vault(string accountNumber)
    {
        var digits = ContactRules.StripSeparators(accountNumber);
        return ContactRules.IsValidAccount(digits) ? Session.Vault.Put(digits) : null;
    }

    /// <summary>New chat (the bank stays) or, with <paramref name="fresh"/>, a new visit with a new bank.</summary>
    public void Reset(bool fresh)
    {
        if (fresh)
        {
            foreach (var waiting in Session.Waiting.Values) waiting.TrySetResult(new("denied", null));
            Session = new WorkflowSession();
        }
        else Session.Clear();
        Prompts.Clear();
        Run.Reset();
        OpenReview = null;
        Notify();
    }
}
