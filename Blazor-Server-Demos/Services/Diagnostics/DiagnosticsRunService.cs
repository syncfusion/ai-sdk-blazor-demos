using System.Diagnostics;
using System.Text.Json;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;

namespace Blazor.SampleBrowser.Services.Diagnostics;

public enum ObsStatus { Running, Completed, Failed, Stopped }

/// <summary>Everything the panels show for one run. Memory only.</summary>
public sealed class ObsRun
{
    public string Id { get; init; } = "";
    public string TraceId { get; set; } = "";
    public string Prompt { get; init; } = "";
    public string Answer { get; set; } = "";
    public DateTimeOffset At { get; init; } = DateTimeOffset.UtcNow;
    public ObsStatus Status { get; set; } = ObsStatus.Running;
    public EvalCase Case { get; init; } = EvalCases.For("");
    public RunRecord? Record { get; set; }
    public double? DurationMs { get; set; }
    public double? TtftMs { get; set; }
    public int? InputTokens { get; set; }
    public int? OutputTokens { get; set; }
    public decimal? CostUsd { get; set; }
    public string? Error { get; set; }
    public EvalReport? Eval { get; set; }
    /// <summary>How many times "Re-run evaluation" scored this run again; 0 for the first result.</summary>
    public int Reruns { get; set; }
    public int? TotalTokens => InputTokens is null && OutputTokens is null ? null : (InputTokens ?? 0) + (OutputTokens ?? 0);
}

/// <summary>
/// Diagnostics (TypeScript <c>diagnostics</c> sample), one instance per circuit: runs a prompt with spans on, keeps the last
/// <see cref="MaxRuns"/> runs (newest first) and evaluates each finished run after a short pause.
/// </summary>
public sealed class DiagnosticsRunService(ProviderSession session, RunLimiter limiter, ModelOptions options)
{
    public const int MaxRuns = 20;
    public static readonly TimeSpan EvalPause = TimeSpan.FromMilliseconds(250);
    public const string Instructions = "You are a concise engineering assistant. Answer in Markdown. Use the get_service_status tool when asked about a service status.";

    private readonly List<ObsRun> runs = [];
    private int counter;

    public IReadOnlyList<ObsRun> Runs => runs;
    public ObsRun? Selected { get; set; }
    public event Action? Changed;

    public void Notify() => Changed?.Invoke();

    public void Clear()
    {
        runs.Clear();
        Selected = null;
        Notify();
    }

    /// <summary>No run may stay on "Running": whatever ended the request, a run still open is closed as Stopped.</summary>
    public void Settle(ObsRun? run)
    {
        if (run is null || run.Status != ObsStatus.Running) return;
        run.Status = ObsStatus.Stopped;
        Notify();
    }

    public void Add(ObsRun run)
    {
        runs.Insert(0, run);
        if (runs.Count > MaxRuns) runs.RemoveRange(MaxRuns, runs.Count - MaxRuns);
        Selected = run;
        Notify();
    }

    public static RunnerTool StatusTool() => new(new ToolDeclaration(EvalCases.StatusTool, "Report the status of a named service.",
        """{ "type": "object", "properties": { "service": { "type": "string" } }, "required": ["service"] }"""),
        (input, _) =>
        {
            using var doc = JsonDocument.Parse(input);
            var service = doc.RootElement.TryGetProperty("service", out var v) ? v.ToString() : "unknown";
            return Task.FromResult(JsonSerializer.Serialize(new { service, status = "healthy" }));
        });

    /// <summary>One prompt: streams the answer through <paramref name="onText"/> and returns the finished run (not yet evaluated).</summary>
    public async Task<ObsRun> RunAsync(string prompt, Func<string, Task> onText, CancellationToken cancellationToken)
    {
        var run = new ObsRun { Id = $"run-{++counter}", Prompt = prompt, Case = EvalCases.For(prompt) };
        Add(run);
        if (session.Current is not { } access)
        {
            run.Status = ObsStatus.Failed;
            run.Error = "Connect an AI provider to run this sample.";
            Notify();
            return run;
        }
        if (await session.OnlineLimitAsync(cancellationToken) is { } limit)
        {
            run.Status = ObsStatus.Failed;
            run.Error = limit;
            Notify();
            return run;
        }
        using var lease = limiter.TryStart(out var denied);
        if (lease is null)
        {
            run.Status = ObsStatus.Failed;
            run.Error = denied;
            Notify();
            return run;
        }
        var runner = new SfRunner(access.Provider)
        {
            Tools = [StatusTool()],
            Instructions = Instructions,
            IsSpanTimingEnabled = true,
            DefaultCallSettings = access.CallSettings(options.Current.Temperature, options.Current.MaxOutputTokens)
        };
        var watch = Stopwatch.StartNew();
        RunRecord? record = null;
        try
        {
            await foreach (var update in runner.RunStreamingAsync(prompt, new RunOptions { IsEphemeral = true }, cancellationToken))
            {
                switch (update.EventKind)
                {
                    case RunUpdateEventKinds.TextDelta when update.Payload.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } delta:
                        run.TtftMs ??= watch.Elapsed.TotalMilliseconds;
                        run.Answer += delta;
                        await onText(delta);
                        break;
                    case RunUpdateEventKinds.RunCompleted or RunUpdateEventKinds.RunFailed or RunUpdateEventKinds.RunCancelled:
                        record = JsonSerializer.Deserialize<RunRecord>(update.Payload.GetProperty("record").GetRawText(), JsonWireFormat.Options);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception exception) { run.Error = ErrorText.Describe(exception.Message); }
        var wall = watch.Elapsed.TotalMilliseconds;
        if (record is null)
        {
            run.Status = cancellationToken.IsCancellationRequested ? ObsStatus.Stopped : ObsStatus.Failed;
            run.Error ??= run.Status == ObsStatus.Failed ? "The request failed. Please try again." : null;
            run.DurationMs = wall;
            Notify();
            return run;
        }
        run.Record = record;
        run.TraceId = record.Id;
        run.DurationMs = record.Spans.Where(s => s.DurationMs is not null).Select(s => (s.StartMs ?? 0) + s.DurationMs!.Value).DefaultIfEmpty(wall).Max();
        run.Status = record.Status == RunStatus.Cancelled || cancellationToken.IsCancellationRequested ? ObsStatus.Stopped
            : record.Status == RunStatus.Completed ? ObsStatus.Completed : ObsStatus.Failed;
        if (run.Status == ObsStatus.Failed)
            run.Error = ErrorText.Describe($"{record.FailureReason} {string.Join(' ', record.Spans.Select(s => s.Attributes?.GetValueOrDefault("sf.ai.error.message")).Where(m => m is not null))}");
        var models = record.Spans.Where(s => s.Kind == RunSpanKind.Model && s.TokenCounts is not null).ToList();
        if (models.Count > 0)
        {
            run.InputTokens = models.Sum(s => s.TokenCounts!.Input);
            run.OutputTokens = models.Sum(s => s.TokenCounts!.Output);
        }
        run.CostUsd = ObsCost.OfRun(record, access.Info.Model);
        Notify();
        return run;
    }

    /// <summary>Evaluates a finished run after a short pause, so the panel shows progress. Only a completed run is evaluated.</summary>
    public async Task EvaluateAsync(ObsRun run, CancellationToken cancellationToken = default)
    {
        if (run.Record is null || run.Status != ObsStatus.Completed) return;
        // The same answer scores the same, so a re-run clears the old report and is numbered to show that it ran.
        if (run.Eval is not null)
        {
            run.Eval = null;
            run.Reruns++;
            Notify();
        }
        await Task.Delay(EvalPause, cancellationToken);
        run.Eval = DiagnosticsEval.RunSuite(run.Case, new(run.Record, run.Answer, run.DurationMs ?? 0));
        Notify();
    }
}
