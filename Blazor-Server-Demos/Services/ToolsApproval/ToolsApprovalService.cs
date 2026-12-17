using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;

namespace Blazor.SampleBrowser.Services.ToolsApproval;

/// <summary>One check: the prompt and the Settings values (model options).</summary>
public sealed record ToolsRunRequest(string Prompt, double? Temperature, int? MaxOutputTokens);

/// <summary>
/// One update of a check. <c>Type</c> is status, text, approval, outcome or done. An approval carries the pause key
/// (<c>RunId</c>, <c>ToolCallId</c>), the arguments, the policy line and the moment it expires.
/// </summary>
public sealed record ToolsUpdate(string Type, string? Text = null, string? Status = null, string? RunId = null, string? ToolCallId = null,
    string? ToolName = null, string? InputJson = null, string? PolicyLabel = null, string? Scope = null, DateTimeOffset? ExpiresAt = null,
    string? Kind = null);

/// <summary>
/// Tool calling, authorization and approval (TypeScript <c>tools-approval</c> sample), one instance per circuit. The SDK checks the
/// arguments, asks <see cref="ToolsAuthorization"/>, then pauses a gated call. The run waits for <see cref="Decide"/> (or the 5-minute
/// lifetime, which declines) and resumes. Identity is set here, never by the model.
/// </summary>
public sealed class ToolsApprovalService(ProviderSession session, RunLimiter limiter)
{
    /// <summary>How long an approval card stays open before it expires and the call is declined.</summary>
    public static readonly TimeSpan ApprovalLifetime = TimeSpan.FromMinutes(5);

    private static readonly string[] DefaultScopes = ["billing.refund", "orders.write"];

    private static readonly Dictionary<string, string> NotDone = new()
    {
        ["process_order_refund"] = "No refund was issued.",
        ["update_shipping_address"] = "The address was not changed."
    };

    private readonly ConcurrentDictionary<string, TaskCompletionSource<string>> waiting = new();
    private ToolsData data = new();

    /// <summary>A revisit of the sample starts from fresh records.</summary>
    public void Reset() => data = new ToolsData();

    /// <summary>One decision per pause. False when the pause is settled already or was never opened (the ledger would refuse it too).</summary>
    public bool Decide(string runId, string toolCallId, string decision)
    {
        var value = decision is "approved" or "declined" or "cancelled" ? decision : "declined";
        return waiting.TryRemove($"{runId}:{toolCallId}", out var pending) && pending.TrySetResult(value);
    }

    public async IAsyncEnumerable<ToolsUpdate> RunAsync(ToolsRunRequest body, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (session.Current is not { } access)
        {
            yield return new("done", Status: "failed", Text: "Connect an AI provider to run this sample.");
            yield break;
        }
        if (await session.OnlineLimitAsync(cancellationToken) is { } limit)
        {
            yield return new("done", Status: "failed", Text: limit);
            yield break;
        }
        using var lease = limiter.TryStart(out var denied);
        if (lease is null)
        {
            yield return new("done", Status: "failed", Text: denied);
            yield break;
        }
        var identity = new TenantIdentityContext(ToolsData.Tenants[0].Id, ToolsCatalog.UserId, DefaultScopes.ToHashSet(), new Dictionary<string, string>());
        var log = new ToolLog();
        var authorization = new ToolsAuthorization(data);
        var ledger = new ApprovalLedger(identity);
        var runner = new SfRunner(access.Provider)
        {
            Tools = ToolsCatalog.Create(data, log),
            Identity = identity,
            Authorization = authorization,
            Instructions = ToolsCatalog.Instructions,
            StopWhen = [StopConditions.IsStepCount(ToolsCatalog.MaxToolRounds)],
            IsSpanTimingEnabled = true,
            DefaultCallSettings = access.CallSettings(body.Temperature, body.MaxOutputTokens)
        };

        var seen = new Dictionary<string, string>();
        var decisions = new Dictionary<string, string>();
        var reported = new HashSet<string>();
        var handlersSeen = 0;
        RunRecord? record = null;
        string? error = null;

        yield return new("status", Text: "Checking permissions…");
        IAsyncEnumerable<RunUpdate>? stream = runner.RunStreamingAsync(body.Prompt, new RunOptions { IsEphemeral = true }, cancellationToken);
        while (stream is not null)
        {
            IAsyncEnumerable<RunUpdate>? next = null;
            await using var updates = stream.GetAsyncEnumerator(cancellationToken);
            while (true)
            {
                try { if (!await updates.MoveNextAsync()) break; }
                catch (Exception exception) when (exception is not OperationCanceledException) { error = exception.Message; break; }
                var update = updates.Current;
                var payload = update.Payload;
                switch (update.EventKind)
                {
                    case RunUpdateEventKinds.TextDelta when payload.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } delta:
                        yield return new("text", Text: delta);
                        break;
                    case RunUpdateEventKinds.ToolCall:
                        seen[Str(payload, "toolCallId")] = Str(payload, "toolName");
                        yield return new("status", Text: "Evaluating scopes…");
                        break;
                    case RunUpdateEventKinds.ToolResult:
                    {
                        var id = Str(payload, "toolCallId");
                        var handlerRan = log.Count > handlersSeen;
                        handlersSeen = log.Count;
                        var failed = payload.TryGetProperty("failed", out var f) && f.ValueKind == JsonValueKind.True;
                        if (Outcome(id, Str(payload, "toolName"), Str(payload, "text"), failed, handlerRan, authorization, decisions, reported) is { } outcome)
                            yield return outcome;
                        break;
                    }
                    case RunUpdateEventKinds.ApprovalRequested:
                    {
                        var toolCallId = Str(payload, "toolCallId");
                        var toolName = Str(payload, "toolName");
                        var inputJson = payload.TryGetProperty("input", out var i) ? i.GetRawText() : "{}";
                        ledger.Open(update.RunId, toolCallId, inputJson);
                        yield return new("status", Text: "Awaiting approval…");
                        ToolsAuthorization.ToolScopes.TryGetValue(toolName, out var scope);
                        var key = $"{update.RunId}:{toolCallId}";
                        var pending = waiting[key] = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                        yield return new("approval", RunId: update.RunId, ToolCallId: toolCallId, ToolName: toolName, InputJson: inputJson,
                            PolicyLabel: "Requires explicit user approval", Scope: scope, ExpiresAt: DateTimeOffset.UtcNow + ApprovalLifetime);
                        string decision;
                        try { decision = await pending.Task.WaitAsync(ApprovalLifetime, cancellationToken); }
                        catch (TimeoutException) { decision = "expired"; }
                        finally { waiting.TryRemove(key, out _); }
                        var settled = ledger.Settle(update.RunId, toolCallId, inputJson, identity, decision == "approved");
                        decisions[toolCallId] = settled.Approved ? "approved" : decision == "approved" ? "declined" : decision;
                        yield return new("status", Text: settled.Approved ? "Running the tool…" : "Stopping, nothing was changed…");
                        var reason = settled.Approved ? null : decision switch
                        {
                            "cancelled" => "Stopped by the reviewer.",
                            "expired" => "The approval expired.",
                            _ => "Declined by the reviewer."
                        };
                        next = runner.ResumeStream(
                            new ResumeRequest(update.RunId, toolCallId, settled.Approved, reason, identity), cancellationToken: cancellationToken).Updates;
                        break;
                    }
                    case RunUpdateEventKinds.RunCompleted or RunUpdateEventKinds.RunFailed or RunUpdateEventKinds.RunCancelled:
                        record = JsonSerializer.Deserialize<RunRecord>(payload.GetProperty("record").GetRawText(), JsonWireFormat.Options);
                        break;
                }
            }
            stream = error is null ? next : null;
        }

        foreach (var (id, toolName) in seen)
            if (Outcome(id, toolName, "", true, false, authorization, decisions, reported, onlyKnown: true) is { } late)
                yield return late;

        if (record is null || record.Status == RunStatus.Failed)
        {
            var detail = record is null ? error ?? "failed"
                : $"{record.FailureReason} {string.Join(' ', record.Spans.Select(s => s.Attributes?.GetValueOrDefault("sf.ai.error.message")).Where(m => m is not null))}";
            yield return new("done", Status: "failed", Text: ErrorText.Describe(detail));
        }
        else
            yield return new("done", Status: record.Status.ToString().ToLowerInvariant());
    }

    /// <summary>What happened to one tool call, told once: blocked, declined, expired or stopped, ran, invalid arguments, or handler failure.</summary>
    private static ToolsUpdate? Outcome(string id, string toolName, string text, bool failed, bool handlerRan, ToolsAuthorization authorization,
        Dictionary<string, string> decisions, HashSet<string> reported, bool onlyKnown = false)
    {
        if (reported.Contains(id)) return null;
        decisions.TryGetValue(id, out var decision);
        string kind, outcomeText;
        if (authorization.Reasons.TryGetValue(id, out var reason)) (kind, outcomeText) = ("blocked", reason);
        else if (decision is "declined" or "cancelled" or "expired")
        {
            var lead = decision switch { "declined" => "Declined", "expired" => "Expired", _ => "Stopped" };
            (kind, outcomeText) = (decision, $"{lead}. {NotDone.GetValueOrDefault(toolName, "The tool did not run.")}");
        }
        else if (onlyKnown) return null;
        else if (!failed) (kind, outcomeText) = ("ran", text);
        else (kind, outcomeText) = (handlerRan ? "failed" : "invalid", text);
        reported.Add(id);
        return new ToolsUpdate("outcome", Text: ToolsMasking.Mask(outcomeText), Kind: kind, ToolName: toolName);
    }

    private static string Str(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";
}

/// <summary>Credential-like keys and key-shaped values never reach the screen (TypeScript <c>redactedJson</c>).</summary>
public static partial class ToolsMasking
{
    [System.Text.RegularExpressions.GeneratedRegex(@"sk-[A-Za-z0-9_\-]{16,}|Bearer\s+[A-Za-z0-9._\-]{16,}|AKIA[0-9A-Z]{16}")]
    private static partial System.Text.RegularExpressions.Regex SecretValue();

    public static string Mask(string text) => SecretValue().Replace(text, "[redacted]");
}
