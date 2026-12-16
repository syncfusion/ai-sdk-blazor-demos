using System.Runtime.CompilerServices;
using System.Text.Json;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;

namespace Blazor.SampleBrowser.Services;

/// <summary>The Settings tab values of one run.</summary>
public sealed record GenerationRequest(string Prompt, string Mode, double? Temperature, int? MaxOutputTokens);

/// <summary>One update of a run: a text delta, or the final outcome.</summary>
public sealed record GenerationUpdate(string Type, string? Text = null, string? Status = null, string? Message = null,
    int? Tokens = null, double? TtftMs = null, double? DurationMs = null);

/// <summary>
/// Generation and streaming (TypeScript <c>generation</c> sample): one prompt goes to <see cref="SfRunner"/>; Stream mode yields each text
/// delta, Buffered mode the finished answer. Cancelling the token (Stop) cancels the SDK run. A provider that rejects the temperature is
/// retried once without it.
/// </summary>
public sealed class GenerationService(ProviderSession session, RunLimiter limiter)
{
    public const string Instructions = "You are a concise assistant. Always answer in Markdown, using short bullet points.";
    private const int TimeoutSeconds = 60;

    public async IAsyncEnumerable<GenerationUpdate> RunAsync(GenerationRequest body, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (session.Current is not { } access)
        {
            yield return new("done", Status: "failed", Message: "Connect an AI provider to run this sample.");
            yield break;
        }
        if (await session.OnlineLimitAsync(cancellationToken) is { } limit)
        {
            yield return new("done", Status: "failed", Message: limit);
            yield break;
        }
        using var lease = limiter.TryStart(out var denied);
        if (lease is null)
        {
            yield return new("done", Status: "failed", Message: denied);
            yield break;
        }
        var buffered = body.Mode == "buffered";
        for (var attempt = 0; ; attempt++)
        {
            var sentTemperature = !access.RejectsTemperature;
            var runner = new SfRunner(access.Provider)
            {
                Instructions = Instructions,
                ModelCallTimeoutMs = TimeoutSeconds * 1000,
                IsSpanTimingEnabled = true,
                DefaultCallSettings = access.CallSettings(body.Temperature, body.MaxOutputTokens)
            };
            RunRecord? record = null;
            string? error = null;
            var emitted = false;
            if (buffered)
            {
                try { record = await runner.RunAsync(body.Prompt, new RunOptions { IsEphemeral = true }, cancellationToken); }
                catch (Exception exception) when (exception is not OperationCanceledException) { error = exception.Message; }
            }
            else
            {
                await using var updates = runner.RunStreamingAsync(body.Prompt, new RunOptions { IsEphemeral = true }, cancellationToken)
                    .GetAsyncEnumerator(cancellationToken);
                while (true)
                {
                    try { if (!await updates.MoveNextAsync()) break; }
                    catch (Exception exception) when (exception is not OperationCanceledException) { error = exception.Message; break; }
                    var update = updates.Current;
                    switch (update.EventKind)
                    {
                        case RunUpdateEventKinds.TextDelta when update.Payload.TryGetProperty("text", out var text) && text.GetString() is { Length: > 0 } delta:
                            emitted = true;
                            yield return new("text", Text: delta);
                            break;
                        case RunUpdateEventKinds.RunCompleted or RunUpdateEventKinds.RunFailed or RunUpdateEventKinds.RunCancelled:
                            record = JsonSerializer.Deserialize<RunRecord>(update.Payload.GetProperty("record").GetRawText(), JsonWireFormat.Options);
                            break;
                    }
                }
            }
            var failure = error ?? (record?.Status == RunStatus.Failed ? FailureText(record) : null);
            if (attempt == 0 && sentTemperature && !emitted && failure is not null && ErrorText.RejectsTemperature(failure))
            {
                access.MarkRejectsTemperature();
                continue;
            }
            yield return Done(record, error);
            yield break;
        }
    }

    private static string FailureText(RunRecord record) =>
        $"{record.FailureReason} {string.Join(' ', record.Spans.Select(s => s.Attributes?.GetValueOrDefault("sf.ai.error.message")).Where(m => m is not null))}";

    private static GenerationUpdate Done(RunRecord? record, string? exceptionMessage)
    {
        if (record is null)
            return new("done", Status: "failed", Message: ErrorText.Describe(exceptionMessage ?? "failed"));
        var span = record.Spans.LastOrDefault(s => s.Kind == RunSpanKind.Model && s.State != RunSpanState.Error);
        double? ttft = span?.Attributes is { } attributes
            && attributes.TryGetValue("sf.ai.time_to_first_token_ms", out var raw)
            && double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out var ms) ? ms : null;
        var text = record.Messages.LastOrDefault(m => m.Role == RunMessageKind.Assistant)?.Text ?? "";
        return new("done", Text: text, Status: record.Status.ToString().ToLowerInvariant(),
            Message: record.Status == RunStatus.Failed ? ErrorText.Describe(FailureText(record)) : null,
            Tokens: span?.TokenCounts?.Output, TtftMs: ttft, DurationMs: span?.DurationMs);
    }
}
