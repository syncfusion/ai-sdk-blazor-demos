using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;

namespace Blazor.SampleBrowser.Services.ModelsFallback;

public enum FailureMode { Fail503, Fail429, Recover429, Slow, Midstream, ToolStarted, LocalCloud }

/// <summary>One option of the "Failure to simulate" select. <c>Tag</c> follows a simulated provider's name, for example "OpenAI (503)".</summary>
public sealed record FailureScenario(FailureMode Mode, string Value, string Label, string Tag);

/// <summary>
/// One entry of the primary and fallback selects. <c>BaseId</c> is the router's provider id. A simulated entry is a provider of the dialog
/// that is not connected: it has no credentials and always fails.
/// </summary>
public sealed record ModelChoice(string Id, string BaseId, string ProviderLabel, string ModelId, bool Simulate)
{
    public string Name => Simulate || string.IsNullOrEmpty(ModelId) ? ProviderLabel : $"{ProviderLabel} \u00b7 {ModelId}";
}

/// <summary>The Options tab values (TypeScript <c>DEFAULTS</c> and field limits).</summary>
public sealed class FallbackSettings
{
    public const int RetryMin = 1, RetryMax = 5, BackoffMin = 0, BackoffMax = 5000;

    public int Retry { get; set; } = 1;
    public int BackoffMs { get; set; } = 450;
    public string Scenario { get; set; } = "fail503";

    public FailureMode Mode => FallbackPolicy.Scenarios.FirstOrDefault(s => s.Value == Scenario)?.Mode ?? FailureMode.Fail503;

    public static string? Check(int retry, int backoff) =>
        retry is < RetryMin or > RetryMax ? $"Retry attempts must be from {RetryMin} to {RetryMax}."
        : backoff is < BackoffMin or > BackoffMax ? $"Backoff must be from {BackoffMin} to {BackoffMax} milliseconds."
        : null;
}

/// <summary>One row of "Attempt outcomes". Tone is failed, ok or skipped.</summary>
public sealed record AttemptRow(int Index, string Name, string Tone, string Status, string Detail, string? Reason = null);

public sealed record Outcome(IReadOnlyList<AttemptRow> Rows, string? Served, bool Failed);

public sealed record OutcomeContext(IReadOnlyList<string> Ids, IReadOnlyList<string> Names, IReadOnlyDictionary<string, FailureMode> Simulated,
    FailureMode Mode, string? Stop, int MaxAttempts, int InitialDelayMs, int MaxDelayMs, int ThresholdMs);

/// <summary>The logic with no UI: model lists, scenarios and the reading of a run record into attempt rows (TypeScript <c>fallback.ts</c>).</summary>
public static class FallbackPolicy
{
    public const string Prompt = "Draft a polite reply to a customer whose order arrived late, and offer a refund or a replacement.";
    public const string FallbackTag = "503";
    public const string ConnectedId = "session";
    public const string FallbackModelChoiceId = "fallback";
    public const string StatusTool = "check_service_status";
    public const int MaxDelayMs = 2000;
    public const int SwitchThresholdMs = 15000;
    public const string Instructions = "You are a helpful assistant. Answer in two short sentences, in plain words.";

    public static readonly IReadOnlyList<FailureScenario> Scenarios =
    [
        new(FailureMode.Fail503, "fail503", "503 (primary returns 503, simulated)", "503"),
        new(FailureMode.Fail429, "fail429", "429 (primary is throttled, simulated)", "429"),
        new(FailureMode.Recover429, "recover429", "429 then success (429 until the last attempt, simulated)", "429, then recovers"),
        new(FailureMode.Slow, "slow", "Slow primary (exceeds the switch threshold, simulated)", "slow response"),
        new(FailureMode.Midstream, "midstream", "Fails after partial text (no failover, simulated)", "fails after text"),
        new(FailureMode.ToolStarted, "toolStarted", "Fails after a tool call (no failover, simulated)", "fails after a tool call"),
        new(FailureMode.LocalCloud, "localCloud", "Local primary fails; cloud fallback needs permission (simulated)", "503, local")
    ];

    public static string Tag(FailureMode mode) => Scenarios.FirstOrDefault(s => s.Mode == mode)?.Tag ?? "503";

    public static string Label(ModelChoice choice, string tag) => choice.Simulate ? $"{choice.Name} ({tag})" : choice.Name;

    public static string StopExplanation(string stop) => stop == "text"
        ? "Visible text had already started, so fallback was not allowed. Switching models now would repeat text the user has already seen."
        : "A tool call had already started, so fallback was not allowed. Switching models now would repeat tool work.";

    /// <summary>The connected provider first, then every other provider of the dialog as a simulated 503. Empty until a provider is connected.</summary>
    public static IReadOnlyList<ModelChoice> Choices(ProviderSession session)
    {
        if (session.Current is not { } access) return [];
        var info = access.Info;
        var list = new List<ModelChoice> { new(ConnectedId, ConnectedId, info.Provider, string.IsNullOrEmpty(info.Model) ? "model" : info.Model, false) };
        if (access.FallbackModelId is { } fb) list.Add(new(FallbackModelChoiceId, FallbackModelChoiceId, info.Provider, fb, false));
        list.AddRange(session.Catalog().Where(p => p.Id != info.Kind)
            .Select(p => new ModelChoice($"{p.Id}#503", p.Id, p.Label, "503", true)));
        return list;
    }

    public static ModelChoice? DefaultPrimary(IReadOnlyList<ModelChoice> all) => all.FirstOrDefault(c => c.Simulate) ?? all.FirstOrDefault();

    public static ModelChoice? DefaultFallback(IReadOnlyList<ModelChoice> all) => all.FirstOrDefault(c => c.Id == FallbackModelChoiceId) ?? all.FirstOrDefault(c => !c.Simulate) ?? all.FirstOrDefault();

    /// <summary>The failure class the SDK recorded, as a sentence a person understands.</summary>
    public static string ReasonText(string errorClass, double? ms = null) => errorClass switch
    {
        "Timeout" => ms is { } m ? $"Timeout after {m:0}ms" : "Timeout",
        "RateLimited" => "Rate limit exceeded",
        "Upstream5xx" => "Service unavailable",
        "Auth" or "Unauthorized" or "Forbidden" or "AuthenticationFailed" or "AuthFailed" => "Authentication failed",
        "CircuitOpen" => "Circuit breaker opened",
        _ => Humanize(errorClass)
    };

    private static string Humanize(string errorClass)
    {
        var spaced = System.Text.RegularExpressions.Regex.Replace(errorClass, "([a-z])([A-Z])", "$1 $2");
        return spaced.Length > 0 ? char.ToUpperInvariant(spaced[0]) + spaced[1..] : spaced;
    }

    private static string SimulatedClass(FailureMode mode) =>
        mode == FailureMode.Slow ? "Timeout" : mode is FailureMode.Fail429 or FailureMode.Recover429 ? "RateLimited" : "Upstream5xx";

    private static string SimulatedNote(FailureMode mode) =>
        mode == FailureMode.Slow ? "simulated slow response" : mode is FailureMode.Fail429 or FailureMode.Recover429 ? "simulated 429" : "simulated 503";

    private static string? Attr(RunSpan span, string key) => span.Attributes is { } a && a.TryGetValue(key, out var v) ? v : null;

    private static double Num(string? text) =>
        double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : 0;

    private static bool IsModel(RunSpan s) => s.Kind == RunSpanKind.Model && Attr(s, "sf.ai.purpose") != "follow_up_suggestions";

    /// <summary>
    /// One row per attempt (TypeScript <c>buildOutcome</c>): a retried attempt has its own failed model span; the last attempt on a provider the
    /// router left is stood for by the router span's <c>hop.n.error</c>; the serving model is the last ok model span; a primary that was never called
    /// (open circuit breaker) is "Not used".
    /// </summary>
    public static Outcome BuildOutcome(RunRecord record, OutcomeContext ctx)
    {
        var spans = record.Spans.Where(IsModel).ToList();
        var router = record.Spans.LastOrDefault(s => s.Kind == RunSpanKind.Router);
        var hopCount = (int)Num(router is null ? null : Attr(router, "sf.ai.router.fallback_hops"));
        var hops = Enumerable.Range(0, hopCount)
            .Select(i => (Provider: Attr(router!, $"sf.ai.router.hop.{i}.provider") ?? "", Error: Attr(router!, $"sf.ai.router.hop.{i}.error"))).ToList();
        var completed = record.Status == RunStatus.Completed;
        var ok = completed ? spans.LastOrDefault(s => s.State == RunSpanState.Ok) : null;
        string NameOf(string? id) { var i = ctx.Ids.ToList().IndexOf(id ?? ""); return i >= 0 ? ctx.Names[i] : id ?? "model"; }
        var servedId = ok?.Provider ?? (completed ? router?.Provider : null);
        var lastRouted = router?.Provider ?? ctx.Ids[0];
        string OwnerOf(RunSpan s) => s.Provider ?? lastRouted;
        bool Stopped(string id) => ctx.Stop is not null && !completed && id == lastRouted && !hops.Any(h => h.Provider == id);
        string FailedStatus(string id, string? cls)
        {
            if (Stopped(id)) return $"Failed ({(ctx.Stop == "text" ? "after text started" : "after a tool call started")})";
            ctx.Simulated.TryGetValue(id, out var sim);
            var simulated = ctx.Simulated.ContainsKey(id);
            return $"Failed ({cls ?? (simulated ? SimulatedClass(sim) : "ModelError")}{(simulated ? $", {SimulatedNote(sim)}" : "")})";
        }
        string? FailedReason(string id, string? cls, double? ms)
        {
            if (Stopped(id)) return null;
            return ReasonText(cls ?? (ctx.Simulated.TryGetValue(id, out var sim) ? SimulatedClass(sim) : "ModelError"), ms);
        }

        var rows = new List<(string Name, string Tone, string Status, string Detail, string? Reason)>();
        for (var position = 0; position < ctx.Ids.Count; position++)
        {
            var id = ctx.Ids[position];
            var own = spans.Where(s => s.State == RunSpanState.Error && OwnerOf(s) == id).ToList();
            var hop = hops.Cast<(string Provider, string? Error)?>().FirstOrDefault(h => h!.Value.Provider == id);
            foreach (var s in own)
            {
                var attempt = (int)Math.Max(1, Num(Attr(s, "sf.ai.attempt")));
                var wait = Num(Attr(s, "sf.ai.retry_delay_ms"));
                var parts = new List<string>();
                if (s.DurationMs is { } d) parts.Add($"after {d:0} ms{(wait > 0 ? $" (incl. {wait:0} ms backoff)" : "")}");
                if (attempt > 1) parts.Add($"retry {attempt - 1}");
                rows.Add((NameOf(id), "failed", FailedStatus(id, hop?.Error), string.Join(" \u00b7 ", parts),
                    FailedReason(id, hop?.Error, ctx.Mode == FailureMode.Slow ? ctx.ThresholdMs : s.DurationMs)));
            }
            if (hop is { } h)
                rows.Add((NameOf(id), "failed", FailedStatus(id, h.Error), h.Error == "Timeout" ? $"exceeded the {ctx.ThresholdMs} ms switch threshold" : "",
                    FailedReason(id, h.Error, ctx.ThresholdMs)));
            if (ok is not null && id == servedId)
            {
                var previous = spans.Where(s => s.State == RunSpanState.Error).Select(s => (s.StartMs ?? 0) + (s.DurationMs ?? 0)).DefaultIfEmpty(0).Max();
                double unspanned = hops.Count > 0 && ctx.MaxAttempts > 1
                    ? Math.Min(ctx.MaxDelayMs, ctx.InitialDelayMs * Math.Pow(2, ctx.MaxAttempts - 2)) : 0;
                var timedOut = hops.Any(x => x.Error == "Timeout") ? ctx.ThresholdMs : 0;
                double? ms = ok.StartMs is { } start
                    ? Math.Max(0, Math.Round(start - previous - Num(Attr(ok, "sf.ai.retry_delay_ms")) - unspanned - timedOut))
                    : ok.DurationMs;
                rows.Add((NameOf(id), "ok", "Succeeded", ms is { } v ? $"Completed in {v:0} ms" : "", null));
            }
            else if (servedId is not null && position < ctx.Ids.ToList().IndexOf(servedId) && own.Count == 0 && hop is null)
                rows.Add((NameOf(id), "skipped", "Not used", "circuit breaker open", ReasonText("CircuitOpen")));
            else if (ctx.Stop is not null && !completed && position > ctx.Ids.ToList().IndexOf(lastRouted) && own.Count == 0)
                rows.Add((NameOf(id), "skipped", "Not used", "fallback blocked by the stop condition", null));
        }
        return new(rows.Select((r, i) => new AttemptRow(i + 1, r.Name, r.Tone, r.Status, r.Detail, r.Reason)).ToList(),
            servedId is not null && completed ? NameOf(servedId) : null, !completed);
    }
}
