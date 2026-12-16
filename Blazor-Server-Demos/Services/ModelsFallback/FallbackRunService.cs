using System.Net;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;

namespace Blazor.SampleBrowser.Services.ModelsFallback;

using ModelFn = Func<IReadOnlyList<RunMessage>, IReadOnlyList<ToolDeclaration>, CancellationToken, Task<ModelTurn>>;
using StreamFn = Func<IReadOnlyList<RunMessage>, IReadOnlyList<ToolDeclaration>, CancellationToken, IAsyncEnumerable<ModelChunk>>;

/// <summary>What one Start click runs with. Every value comes from the form and the Options tab.</summary>
public sealed record FallbackRunConfig(ModelChoice Primary, ModelChoice? Fallback, FailureMode Mode, int MaxAttempts, int BackoffMs,
    double Temperature, int MaxOutputTokens);

/// <summary>Per-run state the simulated failures and the stop-condition guard share: from the first text or tool call on, no fallback is allowed.</summary>
public sealed class FallbackRunState
{
    private int primaryCalls;
    public int PrimaryCalls => primaryCalls;
    public string? Stop { get; set; }
    public void CountPrimaryCall() => Interlocked.Increment(ref primaryCalls);
}

public sealed record FallbackRunResult(Outcome? Outcome, string? Stop, string? Failure, bool Cancelled);

/// <summary>
/// Providers, model switching and fallback (TypeScript <c>models-fallback</c> sample). The chain <c>[primary, fallback]</c> goes into a
/// <see cref="RouteInProcessEngine"/>; the runner retries, then fails over. A simulated provider is failure injection in front of the connected
/// provider, as in the source; the answer always comes from the real connected provider.
/// </summary>
public sealed class FallbackRunService(ProviderSession session, RunLimiter limiter)
{
    public async Task<FallbackRunResult> RunOnceAsync(FallbackRunConfig config, Action<string> onText, Action<string> progress, CancellationToken cancellationToken)
    {
        if (session.Current is not { } access)
            return new(null, null, "Connect an AI provider to run this sample.", false);
        if (await session.OnlineLimitAsync(cancellationToken) is { } limit)
            return new(null, null, limit, false);
        using var lease = limiter.TryStart(out var denied);
        if (lease is null) return new(null, null, denied, false);

        var (runner, chain, state) = Create(config, access);
        var names = chain.Select((_, i) => (i == 0 || config.Fallback is null ? config.Primary : config.Fallback).Name).ToList();
        var simulated = new Dictionary<string, FailureMode>();
        if (config.Primary.Simulate) simulated[config.Primary.BaseId] = config.Mode;
        if (config.Fallback?.Simulate == true) simulated[config.Fallback.BaseId] = FailureMode.Fail503;

        RunRecord? record = null;
        string? error = null;
        try
        {
            await foreach (var update in runner.RunStreamingAsync(FallbackPolicy.Prompt, new RunOptions { IsEphemeral = true }, cancellationToken))
            {
                switch (update.EventKind)
                {
                    case RunUpdateEventKinds.TextDelta when update.Payload.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } delta:
                        state.Stop ??= "text";
                        onText(delta);
                        break;
                    case RunUpdateEventKinds.ToolCall:
                        state.Stop = "tool";
                        break;
                    case RunUpdateEventKinds.SpanRecorded:
                        ReportSpan(update.Payload, names, progress);
                        break;
                    case RunUpdateEventKinds.RunCompleted or RunUpdateEventKinds.RunFailed or RunUpdateEventKinds.RunCancelled:
                        record = JsonSerializer.Deserialize<RunRecord>(update.Payload.GetProperty("record").GetRawText(), JsonWireFormat.Options);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { return new(null, state.Stop, null, true); }
        catch (Exception exception) { error = exception.Message; }

        if (cancellationToken.IsCancellationRequested || record?.Status == RunStatus.Cancelled) return new(null, state.Stop, null, true);
        if (record is null) return new(null, state.Stop, ErrorText.Describe(error ?? "failed"), false);
        var outcome = FallbackPolicy.BuildOutcome(record, new(chain.Select(c => c.ProviderId).ToList(), names, simulated, config.Mode, state.Stop,
            config.MaxAttempts, config.BackoffMs, Math.Max(FallbackPolicy.MaxDelayMs, config.BackoffMs), FallbackPolicy.SwitchThresholdMs));
        var reason = record.Status == RunStatus.Failed
            ? ErrorText.Describe($"{record.FailureReason} {string.Join(' ', record.Spans.Select(s => s.Attributes?.GetValueOrDefault("sf.ai.error.message")).Where(m => m is not null))}")
            : null;
        return new(outcome, state.Stop, reason, false);
    }

    private static void ReportSpan(JsonElement payload, List<string> names, Action<string> progress)
    {
        var span = payload.TryGetProperty("span", out var s) ? s : payload;
        var kind = span.TryGetProperty("kind", out var k) ? k.GetString() : null;
        var state = span.TryGetProperty("state", out var st) ? st.GetString() : null;
        if (kind == "router" && span.TryGetProperty("attributes", out var attrs)
            && attrs.TryGetProperty("sf.ai.router.fallback_hops", out var hops) && int.TryParse(hops.GetString(), out var n) && n > 0)
            progress($"{names[0]} failed. Attempting {(names.Count > 1 ? names[1] : "the fallback")}…");
        else if (kind == "model" && state == "error")
            progress($"{names[0]} failed. Retrying or switching…");
    }

    /// <summary>Chain of two, <c>[primary, fallback]</c>; a router over them; a runner that retries, then fails over.</summary>
    public static (SfRunner Runner, IReadOnlyList<RouteProvider> Chain, FallbackRunState State) Create(FallbackRunConfig config, ModelAccess access) =>
        Create(config, access.Provider, access.CallSettings(config.Temperature, config.MaxOutputTokens), access.FallbackProvider);

    public static (SfRunner Runner, IReadOnlyList<RouteProvider> Chain, FallbackRunState State) Create(FallbackRunConfig config, IAIProvider connected,
        ModelCallSettings settings, IAIProvider? fallback = null)
    {
        ModelFn connectedModel = connected.CompleteAsync;
        StreamFn? connectedStream = connected is IStreamingAIProvider connectedStreaming ? connectedStreaming.StreamAsync : null;
        ModelFn? fallbackModel = fallback is null ? null : fallback.CompleteAsync;
        StreamFn? fallbackStream = fallback is IStreamingAIProvider fallbackStreaming ? fallbackStreaming.StreamAsync : null;
        var local = config.Mode == FailureMode.LocalCloud && config.Primary.Simulate;
        var entries = local || config.Fallback is null ? new[] { config.Primary } : new[] { config.Primary, config.Fallback };
        var chain = entries.Select((c, i) => new RouteProvider(c.BaseId, c.ModelId, IsLocalOrOnPrem: local && i == 0)).ToList();
        var state = new FallbackRunState();
        const int thresholdMs = FallbackPolicy.SwitchThresholdMs;
        var models = new Dictionary<string, ModelFn>();
        var streams = new Dictionary<string, StreamFn>();
        for (var i = 0; i < entries.Length; i++)
        {
            var c = entries[i];
            var useFallbackModel = c.Id == FallbackPolicy.FallbackModelChoiceId && fallbackModel is not null;
            var inner = useFallbackModel ? fallbackModel! : connectedModel;
            var innerStream = useFallbackModel ? fallbackStream : connectedStream;
            if (i == 0 && c.Simulate)
            {
                models[c.BaseId] = FailingPrimary(inner, config.Mode, state, config.MaxAttempts);
                streams[c.BaseId] = FailingPrimaryStream(inner, innerStream, config.Mode, state, config.MaxAttempts, thresholdMs);
            }
            else if (c.Simulate)
            {
                models[c.BaseId] = [DebuggerNonUserCode] (_, _, _) => throw Unavailable();
                streams[c.BaseId] = Unavailable;
            }
            else
            {
                models[c.BaseId] = i == 0 ? inner : Guarded(inner, state);
                streams[c.BaseId] = i == 0 ? innerStream ?? Wrap(inner) : GuardedStream(innerStream ?? Wrap(inner), state);
            }
        }
        var tool = new RunnerTool(new ToolDeclaration(FallbackPolicy.StatusTool, "Report the status of a named service.",
            """{ "type": "object", "properties": { "service": { "type": "string" } }, "required": ["service"] }"""),
            (input, _) =>
            {
                using var doc = JsonDocument.Parse(input);
                var service = doc.RootElement.TryGetProperty("service", out var v) ? v.ToString() : "unknown";
                return Task.FromResult(JsonSerializer.Serialize(new { service, status = "healthy" }));
            });
        // Each chain entry becomes a provider of its own, named by the id the router uses.
        var providers = chain
            .Select(r => (IAIProvider)new DelegateProvider
            {
                Name = r.ProviderId,
                ModelId = r.ModelId,
                IsLocalOrOnPrem = r.IsLocalOrOnPrem,
                Complete = models[r.ProviderId],
                Stream = streams[r.ProviderId]
            })
            .ToList();
        var runner = new SfRunner(providers)
        {
            Tools = [tool],
            Router = new RouteInProcessEngine(chain),
            Retry = new ModelRetryOptions(config.MaxAttempts, config.BackoffMs, Math.Max(FallbackPolicy.MaxDelayMs, config.BackoffMs), "none"),
            ModelCallTimeoutMs = thresholdMs,
            Instructions = FallbackPolicy.Instructions,
            IsSpanTimingEnabled = true,
            DefaultCallSettings = settings
        };
        return (runner, chain, state);
    }

    private static HttpRequestException Fail(FailureMode mode)
    {
        var status = mode is FailureMode.Fail429 or FailureMode.Recover429 ? HttpStatusCode.TooManyRequests : HttpStatusCode.ServiceUnavailable;
        return new HttpRequestException($"HTTP {(int)status} {(status == HttpStatusCode.TooManyRequests ? "Too Many Requests" : "Service Unavailable")} (simulated)", null, status);
    }

    private static HttpRequestException Unavailable() => new("HTTP 503 Service Unavailable (simulated)", null, HttpStatusCode.ServiceUnavailable);

    [DebuggerNonUserCode]
    private static IAsyncEnumerable<ModelChunk> Unavailable(IReadOnlyList<RunMessage> _, IReadOnlyList<ToolDeclaration> __, CancellationToken ___) =>
        throw Unavailable();

    private static bool Broken(FailureMode mode, FallbackRunState state, int maxAttempts) =>
        mode == FailureMode.Recover429 ? state.PrimaryCalls < maxAttempts : mode is FailureMode.Fail503 or FailureMode.Fail429 or FailureMode.LocalCloud;

    private static ModelTurn? ToolRequest(FailureMode mode, IReadOnlyList<RunMessage> messages) =>
        mode == FailureMode.ToolStarted && !messages.Any(m => m.Role == RunMessageKind.Tool)
            ? new ModelTurn([new ToolCall("status-1", FallbackPolicy.StatusTool, """{"service":"edge-proxy"}""")], "")
            : null;

    // The simulated failures below throw on purpose and the SDK catches them to retry and fail over. [DebuggerNonUserCode] keeps Visual Studio
    // from breaking on them as user-unhandled exceptions; the thrown exception types and the retry and fail-over behavior are unchanged.
    private static ModelFn FailingPrimary(ModelFn inner, FailureMode mode, FallbackRunState state, int maxAttempts) => [DebuggerNonUserCode] async (messages, tools, ct) =>
    {
        state.CountPrimaryCall();
        if (ToolRequest(mode, messages) is { } first) return first;
        if (Broken(mode, state, maxAttempts) || mode is FailureMode.ToolStarted or FailureMode.Midstream) throw Fail(mode);
        return await inner(messages, tools, ct);
    };

    private static StreamFn Wrap(ModelFn model) => (messages, tools, ct) => WrapAsync(model, messages, tools, ct);

    private static async IAsyncEnumerable<ModelChunk> WrapAsync(ModelFn model, IReadOnlyList<RunMessage> messages, IReadOnlyList<ToolDeclaration> tools,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var turn = await model(messages, tools, ct);
        yield return new ModelChunk(Turn: turn);
    }

    private static StreamFn FailingPrimaryStream(ModelFn inner, StreamFn? innerStream, FailureMode mode, FallbackRunState state, int maxAttempts, int thresholdMs) =>
        (messages, tools, ct) => FailingStream(innerStream ?? Wrap(inner), mode, state, maxAttempts, thresholdMs, messages, tools, ct);

    [DebuggerNonUserCode]
    private static async IAsyncEnumerable<ModelChunk> FailingStream(StreamFn inner, FailureMode mode, FallbackRunState state, int maxAttempts, int thresholdMs,
        IReadOnlyList<RunMessage> messages, IReadOnlyList<ToolDeclaration> tools, [EnumeratorCancellation] CancellationToken ct)
    {
        state.CountPrimaryCall();
        if (ToolRequest(mode, messages) is { } first)
        {
            yield return new ModelChunk(Turn: first);
            yield break;
        }
        if (mode == FailureMode.ToolStarted) throw Fail(mode); // the tool already ran: this call fails after it
        if (Broken(mode, state, maxAttempts)) throw Fail(mode); // before any chunk, so the runner may retry and fail over
        if (mode == FailureMode.Midstream)
        {
            yield return new ModelChunk(Text: "Cloud computing means ");
            throw Fail(mode); // after visible text: the runner must not fail over
        }
        if (mode == FailureMode.Slow) await Task.Delay(thresholdMs + 500, ct);
        await foreach (var chunk in inner(messages, tools, ct).WithCancellation(ct)) yield return chunk;
    }

    private static ModelFn Guarded(ModelFn inner, FallbackRunState state) => [DebuggerNonUserCode] (messages, tools, ct) =>
        state.Stop is not null ? throw new InvalidOperationException("Fallback blocked by a stop condition.") : inner(messages, tools, ct);

    private static StreamFn GuardedStream(StreamFn inner, FallbackRunState state) => [DebuggerNonUserCode] (messages, tools, ct) =>
        state.Stop is not null ? throw new InvalidOperationException("Fallback blocked by a stop condition.") : inner(messages, tools, ct);
}
