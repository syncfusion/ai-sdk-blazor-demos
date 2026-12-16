using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;

namespace Blazor.SampleBrowser.Services.StructuredOutput;

/// <summary>
/// Structured output (TypeScript <c>structured-output</c> sample): <see cref="SfRunner.Stream"/> with <c>RunOptions.OutputSchema</c> streams
/// partial snapshots and finished array items, then the validated answer. A fresh runner per run carries no history.
/// </summary>
public sealed class StructuredService(ProviderSession session, RunLimiter limiter, ModelOptions options)
{
    private const int TimeoutSeconds = 60;

    public async IAsyncEnumerable<StructuredEvent> RunAsync(string schemaId, string prompt, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (session.Current is not { } access)
        {
            yield return new("error", Message: "Connect an AI provider to run this sample.");
            yield break;
        }
        if (await session.OnlineLimitAsync(cancellationToken) is { } limit)
        {
            yield return new("error", Message: limit);
            yield break;
        }
        using var lease = limiter.TryStart(out var denied);
        if (lease is null)
        {
            yield return new("error", Message: denied);
            yield break;
        }
        var def = StructuredCatalog.Find(schemaId);
        // The schema belongs to the run, not to the runner.
        var runner = new SfRunner(access.Provider)
        {
            Instructions = def.Instructions,
            IsSpanTimingEnabled = true,
            ModelCallTimeoutMs = TimeoutSeconds * 1000,
            DefaultCallSettings = access.CallSettings(options.Current.Temperature, options.Current.MaxOutputTokens)
        };
        var stream = runner.Stream(prompt, new RunOptions { IsEphemeral = true, OutputSchema = Output.Object(def.SchemaJson) }, cancellationToken);
        await using var events = stream.FullStream.GetAsyncEnumerator(cancellationToken);
        while (true)
        {
            StructuredEvent? next = null;
            string? failure = null;
            try
            {
                if (!await events.MoveNextAsync()) break;
                next = Map(events.Current);
            }
            catch (OperationCanceledException) { next = new("failed", Reason: "cancelled"); }
            catch (Exception exception) { failure = exception.Message; }
            if (failure is not null)
            {
                yield return Error(failure);
                yield break;
            }
            if (next is not null) yield return next;
            if (next is { Reason: "cancelled" }) yield break;
        }

        // The result settles after the events: a provider failure throws here, an invalid answer comes back as a failed result.
        RunResult? result = null;
        StructuredEvent? last = null;
        try { result = await stream.Result; }
        catch (OperationCanceledException) { last = new("failed", Reason: "cancelled"); }
        catch (Exception exception) { last = Error(exception.Message); }
        if (last is null && result is { Error: null, Output: { } output })
            last = new("complete", JsonNode.Parse(output.GetRawText()) as JsonObject);
        else if (last is null)
            last = new("failed", Violations: [], Reason: result!.Record.FailureReason is { } kind
                ? JsonNamingPolicy.SnakeCaseLower.ConvertName(kind.ToString()) : "error");
        yield return last;
    }

    private static StructuredEvent Error(string failure)
    {
        var text = ErrorText.Describe(failure);
        return new("error", Message: System.Text.RegularExpressions.Regex.IsMatch(failure, "capab|support", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            ? $"This model does not support structured output: {text}" : text);
    }

    private static StructuredEvent? Map(RunEvent runEvent) => runEvent switch
    {
        PartialOutputEvent p => new("partial", JsonNode.Parse(p.Value.GetRawText()) as JsonObject ?? new JsonObject(), p.CompletePaths, p.Attempt),
        ElementEvent e => new("element", Attempt: e.Attempt),
        _ => null
    };
}
