using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;
using static Blazor.SampleBrowser.Services.AiWorkflow.WorkflowAgents;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>
/// The banking assistant: scope gate, input guardrails, intent routing, then one runner per planned agent. Every review card is
/// opened, validated and closed here, on the same response that carries the run: the page gets a `reviewOpened` event, posts the
/// customer's answer to `/decide`, and the paused run resumes and keeps streaming.
/// </summary>
public sealed class WorkflowOrchestrator(WorkflowSession session, ModelAccess access, WorkflowSettings settings)
{
    private sealed class RunState(string agent)
    {
        public string Agent { get; } = agent;
        public string Text { get; set; } = "";
        public string? DeniedReason { get; set; }
        public bool Opened { get; set; }
        public bool Stopped { get; set; }
        public readonly Stopwatch Clock = Stopwatch.StartNew();
        public readonly List<string> Ranges = [];
        public readonly List<RunSpan> Earlier = [];
    }

    private static object Update(string agent, string eventKind, string runId, object payload) =>
        new { kind = "update", agent, update = new { eventKind, runId, payload } };

    private string ModelDescription => $"{access.Info.Provider} · {access.Info.Model}";

    public async IAsyncEnumerable<object> Send(string userText, [EnumeratorCancellation] CancellationToken ct)
    {
        try
        {
            await foreach (var e in SendCore(userText, ct)) yield return e;
        }
        finally
        {
            // Stop or a closed page: nothing may stay open on a run that no longer exists.
            session.Reviews.Cancel();
        }
    }

    private async IAsyncEnumerable<object> SendCore(string userText, [EnumeratorCancellation] CancellationToken ct)
    {
        // 1. Scope gate: empty, rate limit, length, off-topic and history changes. Deterministic, no model call.
        var verdict = WorkflowGovernance.EvaluateScope(userText, session.Limiter);
        if (!verdict.Allowed)
        {
            if (WorkflowGovernance.Refuse(verdict.Reason ?? "outOfScope") is { } notice) yield return new { kind = "refusal", reason = notice.Reason, text = notice.Text };
            yield break;
        }
        // 2. One approval card at a time: answer it before anything new starts.
        if (session.Reviews.HasOpenReview)
        {
            yield return new { kind = "fixedReply", text = WorkflowGovernance.OpenReviewText };
            yield break;
        }
        // 3. Input guardrails (SDK): mask account numbers and block prompt injection.
        var guardClock = Stopwatch.StartNew();
        var inspection = await session.Guardrails.InspectInputAsync(userText, WorkflowGovernance.Identity, ct);
        var guardMs = (int)guardClock.ElapsedMilliseconds;
        if (!inspection.IsAllowed)
        {
            yield return new { kind = "refusal", reason = "promptInjection", text = WorkflowGovernance.Refuse("promptInjection")!.Text };
            yield break;
        }
        // Everything after this point, including the router, sees only the masked text.
        var text = inspection.ProcessedContent;
        var history = session.Memory.History();

        // 4. Route: a greeting or thanks needs no model; anything else goes to the router runner.
        var decision = FastPath(text);
        var fast = decision is not null;
        var routing = Stopwatch.StartNew();
        (int? Input, int? Output) routerTokens = (null, null);
        decimal? routerCost = null;
        if (decision is null)
        {
            var (routed, record, error) = await TryRoute(text, ct);
            var ms = routing.Elapsed.TotalMilliseconds;
            routerTokens = WorkflowInsights.Tokens(record);
            routerCost = record is null ? null : ObsCost.OfRun(record, access.Info.Model);
            session.Spans.RecordRouter(routed, ms, routerTokens.Input, routerTokens.Output, routerCost);
            if (routed is null)
            {
                var hint = record is null ? error ?? "timeout" : WorkflowFailures.Hint(record);
                yield return new { kind = "routerFailed", failure = WorkflowFailures.Classify(hint) };
                yield break;
            }
            decision = PostProcess(routed);
        }
        session.Memory.AddUser(text);
        yield return new
        {
            kind = "routed", decision, source = fast ? "fast" : "model", guardMs, ms = (int)routing.ElapsedMilliseconds,
            inputTokens = routerTokens.Input, outputTokens = routerTokens.Output, costUsd = routerCost,
            findings = inspection.Findings.Select(f => $"{f.RuleId} ({f.ActionTaken})").ToList()
        };

        // 5. Some decisions are answered without an agent: greeting, thanks, refusal, clarify.
        if (decision.Reply != "none" || decision.Intents.Length == 0)
        {
            switch (decision.Reply)
            {
                case "greeting":
                    session.Memory.AddAssistant(FixedReplies.Greeting);
                    yield return new { kind = "fixedReply", text = FixedReplies.Greeting };
                    break;
                case "thanks":
                    session.Memory.AddAssistant(FixedReplies.Thanks);
                    yield return new { kind = "fixedReply", text = FixedReplies.Thanks };
                    break;
                case "historyReadOnly":
                    yield return new { kind = "refusal", reason = "historyReadOnly", text = WorkflowGovernance.Refuse("historyReadOnly")!.Text };
                    break;
                case "outOfScope":
                    yield return new { kind = "refusal", reason = "outOfScope", text = WorkflowGovernance.Refuse("outOfScope")!.Text };
                    break;
                default:
                    yield return new { kind = "fixedReply", text = FixedReplies.Clarify };
                    break;
            }
            yield break;
        }

        // 6. Read-only agents run first (the router sorted them). Only one agent that opens a review runs per message.
        var hasReview = false;
        var droppedReview = false;
        var plan = new List<string>();
        foreach (var agent in decision.Intents)
        {
            if (OpensReviews(agent))
            {
                if (hasReview) { droppedReview = true; continue; }
                hasReview = true;
            }
            plan.Add(agent);
        }
        foreach (var agent in plan)
        {
            var state = new RunState(agent);
            await foreach (var e in RunAgent(state, text, history, ct)) yield return e;
            if (state.Opened || state.Stopped) yield break;
        }
        if (droppedReview) yield return new { kind = "fixedReply", text = FixedReplies.OneReviewAtATime };
    }

    private async Task<(RouterDecision? Decision, RunRecord? Record, string? Error)> TryRoute(string text, CancellationToken ct)
    {
        try
        {
            var runner = CreateRouterRunner(access, settings);
            var (decision, record) = await RouteAsync(runner, RouterMessage(text, session.Memory.LastAssistantText, session.Memory.CurrentAgent), ct);
            return (decision, record, null);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return (null, null, exception.Message);
        }
    }

    private async IAsyncEnumerable<object> RunAgent(RunState state, string text, IReadOnlyList<RunMessage> history, [EnumeratorCancellation] CancellationToken ct)
    {
        var agent = state.Agent;
        var def = Agents[agent];
        var identity = WorkflowGovernance.Identity;
        var instructions = $"{Preamble(session.Bank.Account.HolderName.Split(' ')[0], session.Bank.Now)}\n\n{def.Instructions}";
        var runner = CreateAgentRunner(def, access, settings, session.Tools, identity, session.Authorization, session.Guardrails, session.Audit, instructions);
        var runId = WorkflowSession.NewId("run");
        yield return new { kind = "agentStarted", agent, runId };
        session.Context.Current = new RunContext(session.ConversationId, runId);

        var conversation = session.ConversationId;
        IAsyncEnumerable<RunUpdate>? stream = runner.RunStreamingAsync(
            [.. history, new RunMessage(RunMessageKind.User, text)],
            new RunOptions { RunId = runId, ThreadId = conversation, Scope = $"tenant:{identity.TenantId}", IsEphemeral = true }, ct);
        while (stream is not null)
        {
            IAsyncEnumerable<RunUpdate>? next = null;
            string? error = null;
            await using var updates = stream.GetAsyncEnumerator(ct);
            while (true)
            {
                try
                {
                    if (!await updates.MoveNextAsync()) break;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    error = exception.Message;
                    break;
                }
                var update = updates.Current;
                var p = update.Payload;
                switch (update.EventKind)
                {
                    case RunUpdateEventKinds.TextDelta when p.TryGetProperty("text", out var t) && t.GetString() is { Length: > 0 } delta:
                        state.Text += delta;
                        yield return Update(agent, update.EventKind, update.RunId, new { text = delta });
                        break;
                    case RunUpdateEventKinds.ToolCall:
                    {
                        var input = p.TryGetProperty("input", out var i) ? i.Clone() : JsonDocument.Parse("{}").RootElement;
                        if (WorkflowInsights.RangeOf(input) is { } range) state.Ranges.Add(range);
                        ToolInputs[Str(p, "toolCallId")] = input;
                        yield return Update(agent, update.EventKind, update.RunId, new { toolCallId = Str(p, "toolCallId"), toolName = Str(p, "toolName"), input });
                        break;
                    }
                    case RunUpdateEventKinds.ToolResult:
                    {
                        var toolName = Str(p, "toolName");
                        var result = Str(p, "text");
                        var failed = p.TryGetProperty("failed", out var f) && f.ValueKind == JsonValueKind.True;
                        yield return Update(agent, update.EventKind, update.RunId, new { toolCallId = Str(p, "toolCallId"), toolName, text = result, failed });
                        if (!failed && ToolInputs.TryGetValue(Str(p, "toolCallId"), out var calledWith) && ReviewViews.ResultCard(session.Bank, toolName, calledWith, result) is { } card)
                            yield return new { kind = "card", toolCallId = Str(p, "toolCallId"), type = card.Type, data = card.Data };
                        break;
                    }
                    case RunUpdateEventKinds.ApprovalRequested:
                    {
                        var toolCallId = Str(p, "toolCallId");
                        var toolName = Str(p, "toolName");
                        var input = p.TryGetProperty("input", out var i) ? i.Clone() : JsonDocument.Parse("{}").RootElement;
                        // The bank's own check runs before any card: a transfer over the limit never asks for a confirmation.
                        var signature = ReviewPolicy.Signature(update.RunId, toolName, input.GetRawText());
                        var repeat = session.Reviews.IsRepeat(signature);
                        var violation = repeat ? null : session.Reviews.Precheck(toolName, new Args(input));
                        var opened = violation is not null || repeat ? null : session.Reviews.Open(toolName, toolCallId, signature);
                        var kind = Reviews.KindOf(toolName);
                        if (repeat || violation is not null || opened != "opened" || kind is null)
                        {
                            var reason = repeat ? WorkflowGovernance.DuplicateReviewText
                                : violation?.Message ?? (opened == "rateLimited" ? "rate_limited" : "review_already_open");
                            if (violation is not null) state.DeniedReason = violation.Message;
                            yield return Update(agent, update.EventKind, update.RunId, new { toolCallId, toolName, input });
                            yield return new
                            {
                                kind = "precheckDenied", agent, toolName,
                                message = repeat ? WorkflowGovernance.DuplicateReviewText
                                    : violation?.Message ?? (opened == "rateLimited"
                                        ? "You've opened several requests in a short time. Try again in a few minutes."
                                        : WorkflowGovernance.OpenReviewText)
                            };
                            // The card could not open: deny the pause.
                            session.Context.Current = new RunContext(conversation, update.RunId);
                            next = runner.ResumeStream(new ResumeRequest(update.RunId, toolCallId, false, reason, identity), cancellationToken: ct).Updates;
                            break;
                        }
                        var expiresAt = DateTimeOffset.UtcNow + Reviews.Lifetime;
                        yield return Update(agent, update.EventKind, update.RunId, new { toolCallId, toolName, input });
                        yield return new
                        {
                            kind = "reviewOpened",
                            review = new
                            {
                                runId = update.RunId, toolCallId, toolName, kind, toolArguments = input, expiresAt = expiresAt.ToUnixTimeMilliseconds(),
                                view = ReviewViews.Build(session.Bank, kind, input)
                            }
                        };
                        state.Opened = true;

                        var waiting = session.Waiting[toolCallId] = new TaskCompletionSource<ReviewAnswer>(TaskCreationOptions.RunContinuationsAsynchronously);
                        ReviewAnswer answer;
                        try { answer = await waiting.Task.WaitAsync(expiresAt - DateTimeOffset.UtcNow + TimeSpan.FromMilliseconds(250), ct); }
                        catch (TimeoutException) { answer = new("denied", null); }
                        finally { session.Waiting.TryRemove(toolCallId, out _); }

                        var outcome = session.Reviews.Decide(toolCallId);
                        var approved = answer.Result == "approved" && outcome == "accepted";
                        JsonObject? edited = null;
                        string? denialReason = null;
                        if (outcome == "expired") denialReason = ErrorCodes.ReviewExpired;
                        else if (approved)
                        {
                            edited = ReviewViews.ValidateEdits(kind, JsonNode.Parse(input.GetRawText()) as JsonObject ?? [], answer.EditedArguments);
                            if (edited is null) { approved = false; denialReason = "invalid_review_edits"; }
                        }
                        else denialReason = "denied by customer";
                        yield return new { kind = "reviewClosed", toolCallId, outcome = outcome == "expired" ? "expired" : approved ? "approved" : "denied" };
                        if (!approved) state.DeniedReason = outcome == "expired" ? "This request expired. Nothing was changed." : "Cancelled. Nothing was changed.";
                        else state.DeniedReason = null;
                        session.Context.Current = new RunContext(conversation, update.RunId, approved ? toolCallId : null);
                        ToolInputs[toolCallId] = edited is null ? input : JsonDocument.Parse(edited.ToJsonString()).RootElement.Clone();
                        next = runner.ResumeStream(
                            new ResumeRequest(update.RunId, toolCallId, approved, denialReason, identity,
                                approved && edited is not null ? JsonDocument.Parse(edited.ToJsonString()).RootElement.Clone() : null),
                            cancellationToken: ct).Updates;
                        break;
                    }
                    case RunUpdateEventKinds.RunPaused:
                        state.Earlier.AddRange(Record(p)?.Spans ?? []);
                        break;
                    case RunUpdateEventKinds.RunCompleted or RunUpdateEventKinds.RunFailed or RunUpdateEventKinds.RunCancelled:
                    {
                        var record = Record(p)!;
                        session.Reviews.Cancel();
                        if (update.EventKind == RunUpdateEventKinds.RunCompleted)
                        {
                            // A run whose only tool call was denied ends without a model reply; the bank's reason becomes the answer.
                            if (string.IsNullOrWhiteSpace(state.Text) && state.DeniedReason is not null) state.Text = state.DeniedReason;
                            if (!string.IsNullOrWhiteSpace(state.Text)) session.Memory.AddAssistant(state.Text, agent);
                        }
                        else state.Stopped = true;
                        yield return Update(agent, update.EventKind, update.RunId, new { status = record.Status.ToString().ToLowerInvariant() });
                        if (update.EventKind == RunUpdateEventKinds.RunFailed)
                            yield return new { kind = "runFailed", agent, failure = WorkflowFailures.Classify(WorkflowFailures.Hint(record)) };
                        yield return new
                        {
                            kind = "insights",
                            insights = WorkflowInsights.Build(record, state.Earlier, agent, state.Clock.Elapsed.TotalMilliseconds, ModelDescription, state.Ranges, access.Info.Model)
                        };
                        break;
                    }
                }
            }
            if (error is not null)
            {
                state.Stopped = true;
                yield return new { kind = "runFailed", agent, failure = WorkflowFailures.Classify(error) };
                yield break;
            }
            stream = next;
        }
    }

    /// <summary>The input each tool call of this response was made with, by call id (the result card of a call reads it).</summary>
    private Dictionary<string, JsonElement> ToolInputs { get; } = [];

    private static RunRecord? Record(JsonElement payload) =>
        payload.TryGetProperty("record", out var r) ? JsonSerializer.Deserialize<RunRecord>(r.GetRawText(), JsonWireFormat.Options) : null;

    private static string Str(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value.ToString() : "";
}
