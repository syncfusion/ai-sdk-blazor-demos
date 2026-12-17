using System.Globalization;
using System.Text.Json;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

public enum SummaryStatus { Idle, Running, Awaiting, Completed, Failed, Stopped }

public enum StepState { Pending, Active, Done, Declined, Skipped }

public sealed record SummaryStep(string Label, StepState State = StepState.Pending, string Detail = "", double? DurationMs = null);

/// <summary>One bar of the Run Timeline: a stage, the router, an agent, its model calls, tool calls and approval waits. Metadata only.</summary>
public sealed class TraceSpan
{
    public required string Id { get; init; }
    public string? ParentId { get; init; }
    public required string Name { get; set; }
    /// <summary>Stage, Handoff, Agent, Model, Tool or Approval.</summary>
    public required string Kind { get; init; }
    /// <summary>Running, Waiting, Completed, Failed or Cancelled.</summary>
    public string Status { get; set; } = "Running";
    public double StartMs { get; init; }
    public double? EndMs { get; set; }
    public string? Agent { get; init; }
    public string? Target { get; init; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public decimal? Cost { get; set; }
    public string? Model { get; set; }
    public string? Approval { get; set; }
    public string? Error { get; set; }
    public Dictionary<string, string> Attributes { get; } = [];
}

/// <summary>One agent run of the visit, as the run list shows it. A run that paused for an approval and resumed is one row (one run id).</summary>
public sealed record RunRow(string RunId, string Agent, string Status, double DurationMs, int? InputTokens, int? OutputTokens, decimal? CostUsd,
    IReadOnlyList<string> Tools, bool UsedApproval, string Model, DateTimeOffset At);

/// <summary>
/// What the Assistant tab's execution summary and the Run Timeline show, built from the orchestrator's event stream (TypeScript
/// <c>summary.ts</c> and <c>run-trace.ts</c>). It reads the stream and never changes it. No message text, tool arguments or results are kept.
/// </summary>
public sealed class WorkflowRunState(Func<double>? clock = null)
{
    private static readonly Dictionary<string, string> ReplyLabel = new()
    {
        ["greeting"] = "Greeting", ["thanks"] = "Thanks", ["outOfScope"] = "Out of scope", ["historyReadOnly"] = "History is read-only", ["clarify"] = "Needs clarification"
    };

    private readonly Func<double> clock = clock ?? (() => Environment.TickCount64);
    private double t0, heldMs, reviewOpenAt, endedAt;
    private int seq;
    private TraceSpan? agentSpan, modelSpan;
    private bool sawReview;

    public event Action? Changed;

    public SummaryStatus Status { get; private set; }
    public string Activity { get; private set; } = "Waiting for a prompt";
    public string RunId { get; private set; } = "";
    public int ToolRuns { get; private set; }
    public int Approved { get; private set; }
    public int Declined { get; private set; }
    public int Expired { get; private set; }
    public int? InputTokens { get; private set; }
    public int? OutputTokens { get; private set; }
    /// <summary>How the last prompt was decided: "fast path (no model)", "model", or null.</summary>
    public string? Origin { get; private set; }
    public List<SummaryStep> Steps { get; private set; } = NewSteps();
    public List<TraceSpan> Spans { get; } = [];
    public List<RunRow> Runs { get; } = [];
    /// <summary>Over the whole visit, not one prompt.</summary>
    public int GuardrailFindings { get; private set; }
    public int FastPathAnswers { get; private set; }
    public int ModelRouted { get; private set; }

    private static List<SummaryStep> NewSteps() =>
        [new("Prompt parsed & routed"), new("Tool approved by user"), new("Final response generated")];

    public double ElapsedMs
    {
        get
        {
            if (Status == SummaryStatus.Idle) return 0;
            var now = Status is SummaryStatus.Running or SummaryStatus.Awaiting ? clock() : endedAt;
            var waiting = Status == SummaryStatus.Awaiting && reviewOpenAt > 0 ? clock() - reviewOpenAt : 0;
            return Math.Max(0, now - t0 - heldMs - waiting);
        }
    }

    private double At => clock() - t0;
    private void Notify() => Changed?.Invoke();

    /// <summary>A new prompt: clears the previous run and starts the clock.</summary>
    public void Begin()
    {
        ClearRun();
        t0 = clock();
        Activity = "Checking your request";
        Status = SummaryStatus.Running;
        Notify();
    }

    /// <summary>New chat: back to the empty state, run list and counts included.</summary>
    public void Reset()
    {
        ClearRun();
        Spans.Clear();
        Runs.Clear();
        GuardrailFindings = FastPathAnswers = ModelRouted = 0;
        Origin = null;
        Status = SummaryStatus.Idle;
        Notify();
    }

    private void ClearRun()
    {
        Spans.Clear();
        seq = 0;
        agentSpan = modelSpan = null;
        heldMs = reviewOpenAt = endedAt = 0;
        ToolRuns = Approved = Declined = Expired = 0;
        InputTokens = OutputTokens = null;
        sawReview = false;
        RunId = "";
        Activity = "Waiting for a prompt";
        Steps = NewSteps();
    }

    private void SetStep(int index, StepState state, string detail = "")
    {
        Steps[index] = Steps[index] with { State = state, Detail = detail };
    }

    private void AddTokens(int? input, int? output)
    {
        if (input is null && output is null) return;
        InputTokens = (InputTokens ?? 0) + (input ?? 0);
        OutputTokens = (OutputTokens ?? 0) + (output ?? 0);
    }

    private TraceSpan Push(TraceSpan span)
    {
        Spans.Add(span);
        return span;
    }

    private string Id(string prefix) => $"{prefix}-{++seq}";

    private void Stage(string name, string status, string note)
    {
        var t = At;
        var span = Push(new TraceSpan { Id = Id("stage"), Name = name, Kind = "Stage", Status = status, StartMs = t, EndMs = t });
        span.Attributes["note"] = note;
    }

    private void CloseModel()
    {
        if (modelSpan is null) return;
        modelSpan.EndMs = At;
        modelSpan.Status = "Completed";
        modelSpan = null;
    }

    private void OpenModel()
    {
        CloseModel();
        if (agentSpan is null) return;
        modelSpan = Push(new TraceSpan { Id = Id("model"), ParentId = agentSpan.Id, Name = "Model call", Kind = "Model", StartMs = At, Agent = agentSpan.Agent });
        modelSpan.Attributes["api"] = "SfRunner.RunStreamingAsync";
    }

    private TraceSpan? Find(string id) => Spans.FirstOrDefault(s => s.Id == id);

    private static string Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind != JsonValueKind.Null ? v.ToString() : "";

    private static int? Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : null;

    private static string AgentLabel(string id) => WorkflowAgents.Agents.TryGetValue(id, out var def) ? def.Label : id;

    /// <summary>Takes one orchestrator event (serialized as JSON) and updates the summary and the timeline.</summary>
    public void Event(JsonElement e)
    {
        switch (Str(e, "kind"))
        {
            case "refusal":
                Stage("Prompt refused", "Completed", "Prompt guard stopped the request before any model ran");
                break;
            case "fixedReply":
                Stage("Fixed reply", "Completed", "Answered without a model call");
                break;
            case "routerFailed":
                Stage("Router failed", "Failed", Str(e.GetProperty("failure"), "code"));
                break;
            case "routed":
                Routed(e);
                break;
            case "agentStarted":
            {
                var agent = Str(e, "agent");
                RunId = Str(e, "runId");
                Activity = $"{AgentLabel(agent)} is working";
                // Resuming after an approval keeps the run id: continue its span, do not start another.
                if (Find($"agent-{RunId}") is { } existing)
                {
                    agentSpan = existing;
                    existing.Status = "Running";
                    existing.EndMs = null;
                }
                else
                {
                    agentSpan = Push(new TraceSpan { Id = $"agent-{RunId}", Name = AgentLabel(agent), Kind = "Agent", StartMs = At, Agent = AgentLabel(agent) });
                    agentSpan.Attributes["api"] = "SfRunner.RunStreamingAsync";
                }
                OpenModel();
                break;
            }
            case "update":
                Update(e.GetProperty("update"));
                break;
            case "reviewOpened":
            {
                var review = e.GetProperty("review");
                sawReview = true;
                reviewOpenAt = clock();
                Activity = $"Waiting for you to review {Str(review, "toolName")}";
                SetStep(1, StepState.Active, "Waiting for you");
                Status = SummaryStatus.Awaiting;
                break;
            }
            case "reviewClosed":
                ReviewClosed(e);
                break;
            case "precheckDenied":
            {
                var pending = Spans.LastOrDefault(s => s.Kind == "Approval" && s.Approval == "Pending");
                if (pending is not null)
                {
                    pending.EndMs = At;
                    pending.Approval = "Rejected";
                    pending.Status = "Cancelled";
                    pending.Attributes["outcome"] = "denied by the bank's own check before any card opened";
                }
                else Stage("Tool denied by pre-check", "Completed", Str(e, "toolName"));
                break;
            }
            case "runFailed":
                CloseModel();
                if (agentSpan is not null)
                {
                    agentSpan.Status = "Failed";
                    agentSpan.EndMs = At;
                    agentSpan.Error = Str(e.GetProperty("failure"), "code");
                }
                break;
            case "insights":
                Insights(e.GetProperty("insights"));
                break;
        }
        Notify();
    }

    private void Routed(JsonElement e)
    {
        var decision = e.GetProperty("decision");
        var intents = decision.GetProperty("intents").EnumerateArray().Select(i => i.GetString() ?? "").ToList();
        var reply = Str(decision, "reply");
        var fast = Str(e, "source") == "fast";
        var ms = e.TryGetProperty("ms", out var m) ? m.GetDouble() : 0;
        var guardMs = e.TryGetProperty("guardMs", out var g) ? g.GetDouble() : 0;
        var findings = e.TryGetProperty("findings", out var f) ? f.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
        var target = intents.Count > 0 ? string.Join(" + ", intents.Select(AgentLabel)) : ReplyLabel.GetValueOrDefault(reply, "Reply");
        var start = Math.Max(0, At - ms - guardMs);
        Activity = "Routing the request";
        Origin = fast ? "fast path (no model)" : "model";
        GuardrailFindings += findings.Count;
        if (fast) FastPathAnswers++; else ModelRouted++;
        var guard = Push(new TraceSpan { Id = Id("guard"), Name = "Prompt guard", Kind = "Stage", StartMs = start, EndMs = start + guardMs, Status = "Completed" });
        guard.Attributes["api"] = "SfGuardrails.InspectInputAsync";
        guard.Attributes["findings"] = findings.Count > 0 ? string.Join(", ", findings) : "none";
        var router = Push(new TraceSpan
        {
            Id = Id("router"), Name = "Router", Kind = "Handoff", Status = "Completed", StartMs = start + guardMs, EndMs = start + guardMs + ms,
            Agent = "Router", Target = target, InputTokens = Int(e, "inputTokens"), OutputTokens = Int(e, "outputTokens")
        });
        router.Attributes["api"] = "SfRunner.RunAsync";
        router.Attributes["decidedBy"] = Origin;
        router.Attributes["confidence"] = decision.TryGetProperty("confidence", out var c) ? c.GetDouble().ToString("0.##", CultureInfo.InvariantCulture) : "";
        SetStep(0, StepState.Done, target);
        AddTokens(Int(e, "inputTokens"), Int(e, "outputTokens"));
    }

    private void Update(JsonElement update)
    {
        var kind = Str(update, "eventKind");
        var p = update.TryGetProperty("payload", out var payload) ? payload : default;
        switch (kind)
        {
            case "tool.call":
                Activity = $"Calling {Str(p, "toolName")}";
                if (agentSpan is not null)
                {
                    CloseModel();
                    var tool = Push(new TraceSpan { Id = $"tool-{Str(p, "toolCallId")}", ParentId = agentSpan.Id, Name = Str(p, "toolName"), Kind = "Tool", StartMs = At, Agent = agentSpan.Agent });
                    tool.Attributes["api"] = "tool() handler";
                }
                break;
            case "tool.result":
            {
                ToolRuns++;
                Activity = "Reading the tool result";
                var id = Str(p, "toolCallId");
                // After an approval the tool continues as a second segment, so the customer's wait is not counted as tool time.
                if (agentSpan is not null && (Find($"tool-{id}-after") ?? Find($"tool-{id}")) is { } tool)
                {
                    tool.EndMs = At;
                    tool.Status = p.TryGetProperty("failed", out var failed) && failed.ValueKind == JsonValueKind.True ? "Failed" : "Completed";
                    OpenModel();
                }
                break;
            }
            case "approval.requested" when agentSpan is not null:
            {
                CloseModel();
                var id = Str(p, "toolCallId");
                if (Find($"tool-{id}") is { } tool) { tool.EndMs = At; tool.Status = "Completed"; }
                var approval = Push(new TraceSpan
                {
                    Id = $"approval-{id}", ParentId = agentSpan.Id, Name = $"Approval: {Str(p, "toolName")}", Kind = "Approval",
                    Status = "Waiting", Approval = "Pending", StartMs = At
                });
                approval.Attributes["api"] = "SfRunner.ResumeStream";
                break;
            }
            case "run.completed" or "run.failed" or "run.cancelled":
                CloseModel();
                break;
        }
    }

    private void ReviewClosed(JsonElement e)
    {
        var id = Str(e, "toolCallId");
        var outcome = Str(e, "outcome");
        // Time on the card is the customer's, not the assistant's: it stays out of the duration.
        if (reviewOpenAt > 0) heldMs += clock() - reviewOpenAt;
        reviewOpenAt = 0;
        if (Find($"approval-{id}") is { } a)
        {
            a.EndMs = At;
            a.Approval = outcome == "approved" ? "Approved" : "Rejected";
            a.Status = outcome == "approved" ? "Completed" : "Cancelled";
            a.Attributes["outcome"] = outcome;
            if (agentSpan is not null && a.EndMs is { } end)
            {
                agentSpan.Attributes.TryGetValue("waitingForCustomerMs", out var prior);
                var total = (double.TryParse(prior, CultureInfo.InvariantCulture, out var p) ? p : 0) + (end - a.StartMs);
                agentSpan.Attributes["waitingForCustomerMs"] = Math.Round(total).ToString(CultureInfo.InvariantCulture);
            }
            if (Find($"tool-{id}") is { } tool)
            {
                if (outcome == "approved")
                {
                    var after = Push(new TraceSpan { Id = $"tool-{id}-after", ParentId = a.ParentId, Name = $"{tool.Name} (after approval)", Kind = "Tool", StartMs = At, Agent = tool.Agent });
                    after.Attributes["api"] = "tool() handler";
                }
                else tool.Status = "Cancelled";
            }
        }
        if (outcome == "approved") { Approved++; SetStep(1, StepState.Done, "Approved"); }
        else
        {
            if (outcome == "expired") Expired++; else Declined++;
            SetStep(1, StepState.Declined, outcome == "expired" ? "Expired" : "Declined");
        }
        Status = SummaryStatus.Running;
    }

    private void Insights(JsonElement i)
    {
        CloseModel();
        var runId = Str(i, "runId");
        var input = Int(i, "inputTokens");
        var output = Int(i, "outputTokens");
        var status = Str(i, "status");
        decimal? cost = i.TryGetProperty("costUsd", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDecimal() : null;
        var model = Str(i, "modelDescription");
        AddTokens(input, output);
        if (Find($"agent-{runId}") is { } agent)
        {
            agent.EndMs = At;
            agent.Status = status == "completed" ? "Completed" : agent.Status == "Failed" || status == "failed" ? "Failed" : status == "cancelled" ? "Cancelled" : "Completed";
            agent.InputTokens = input;
            agent.OutputTokens = output;
            agent.Cost = cost;
            agent.Model = model;
            var models = Spans.Where(s => s.Kind == "Model" && s.ParentId == agent.Id).ToList();
            var n = 0;
            foreach (var call in i.GetProperty("modelCalls").EnumerateArray())
            {
                if (n >= models.Count) break;
                models[n].Model = Str(call, "modelId");
                models[n].InputTokens = Int(call, "inputTokens");
                models[n].OutputTokens = Int(call, "outputTokens");
                n++;
            }
        }
        var tools = i.TryGetProperty("toolNames", out var t) ? t.EnumerateArray().Select(x => x.GetString() ?? "").ToList() : [];
        var row = new RunRow(runId, Str(i, "agent"), status, i.TryGetProperty("durationMs", out var d) ? d.GetDouble() : 0, input, output, cost, tools,
            i.TryGetProperty("usedApproval", out var u) && u.ValueKind == JsonValueKind.True, model, DateTimeOffset.UtcNow);
        var existing = Runs.FindIndex(r => r.RunId == runId);
        if (existing >= 0) Runs[existing] = row; else Runs.Add(row);
    }

    /// <summary>The prompt's answer is complete, failed or was stopped: close every open span and settle the summary.</summary>
    public void Finish(SummaryStatus result, bool answered)
    {
        CloseModel();
        var t = At;
        foreach (var s in Spans.Where(s => s.EndMs is null))
        {
            s.EndMs = t;
            s.Status = result == SummaryStatus.Completed ? "Completed" : result == SummaryStatus.Failed ? "Failed" : "Cancelled";
            if (s.Approval == "Pending") s.Approval = "Rejected";
        }
        Activity = result switch { SummaryStatus.Completed => "Done", SummaryStatus.Failed => "Stopped by an error", _ => "Stopped by you" };
        if (reviewOpenAt > 0) { heldMs += clock() - reviewOpenAt; reviewOpenAt = 0; }
        endedAt = clock();
        if (!sawReview) SetStep(1, StepState.Skipped, "Not needed");
        else if (Steps[1].State == StepState.Active) SetStep(1, StepState.Declined, "Stopped");
        if (result == SummaryStatus.Completed && answered) SetStep(2, StepState.Done);
        else if (result == SummaryStatus.Failed) SetStep(2, StepState.Declined);
        else if (result == SummaryStatus.Stopped) SetStep(2, StepState.Skipped, "Stopped");
        else SetStep(2, StepState.Pending);
        Status = result;
        Notify();
    }
}
