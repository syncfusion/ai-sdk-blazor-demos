using System.Text.Json;

namespace Blazor.SampleBrowser.Services.AiWorkflow;

/// <summary>
/// One prompt of the All functionalities assistant: runs <see cref="WorkflowOrchestrator"/> with the connected provider and turns its events
/// into the assistant message in the order they happen (streamed text, result cards, review cards), and into the summary and timeline.
/// </summary>
public sealed class WorkflowRunner(WorkflowHost host, ProviderSession provider, ModelOptions options, RunLimiter limiter)
{
    public const string ResultCardTool = "bank-result", ReviewCardTool = "bank-review";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public async Task RunAsync(string text, AssistResponse response, CancellationToken cancellationToken)
    {
        var run = host.Run;
        run.Begin();
        host.Busy = true;
        host.Notify();
        var status = SummaryStatus.Completed;
        var answered = false;
        try
        {
            if (provider.Current is not { } access)
            {
                run.Event(Parse(new { kind = "setupRequired" }));
                await response.AddNoticeAsync("Connect an AI provider to run this sample. Open the AI provider dialog in the header.");
                status = SummaryStatus.Failed;
                return;
            }
            if (await provider.OnlineLimitAsync(cancellationToken) is { } limit)
            {
                await response.AddNoticeAsync(limit);
                status = SummaryStatus.Failed;
                return;
            }
            using var lease = limiter.TryStart(out var denied);
            if (lease is null)
            {
                await response.AddNoticeAsync(denied!);
                status = SummaryStatus.Failed;
                return;
            }
            var settings = WorkflowSettings.From(options.Current.Temperature, options.Current.MaxOutputTokens);
            var orchestrator = new WorkflowOrchestrator(host.Session, access, settings);
            string? lastAgent = null;
            await foreach (var item in orchestrator.Send(text, cancellationToken))
            {
                var e = Parse(item);
                run.Event(e);
                switch (e.GetProperty("kind").GetString())
                {
                    case "refusal" or "fixedReply":
                        await response.AddNoticeAsync(e.GetProperty("text").GetString() ?? "");
                        answered = true;
                        break;
                    case "routerFailed" or "runFailed":
                        await response.AddNoticeAsync(e.GetProperty("failure").GetProperty("text").GetString() ?? "");
                        status = SummaryStatus.Failed;
                        break;
                    case "precheckDenied":
                        await response.AddNoticeAsync(e.GetProperty("message").GetString() ?? "");
                        break;
                    case "agentStarted":
                        // A second agent in one prompt starts a new paragraph, so its text does not run into the first.
                        if (lastAgent is not null && lastAgent != e.GetProperty("agent").GetString()) await response.AppendTextAsync("\n\n");
                        lastAgent = e.GetProperty("agent").GetString();
                        break;
                    case "update" when e.GetProperty("update").GetProperty("eventKind").GetString() == "text.delta":
                        await response.AppendTextAsync(e.GetProperty("update").GetProperty("payload").GetProperty("text").GetString() ?? "");
                        answered = true;
                        break;
                    case "card":
                        await response.AddToolAsync(ResultCardTool, new ResultCardState(e.GetProperty("type").GetString() ?? "", e.GetProperty("data").Clone()));
                        break;
                    case "reviewOpened":
                    {
                        var r = e.GetProperty("review");
                        var card = new ReviewCardState(r.GetProperty("toolCallId").GetString()!, r.GetProperty("toolName").GetString()!,
                            r.GetProperty("kind").GetString()!, r.GetProperty("toolArguments").Clone(), r.GetProperty("view").Clone(),
                            DateTimeOffset.FromUnixTimeMilliseconds(r.GetProperty("expiresAt").GetInt64()));
                        host.OpenReview = card;
                        host.Notify();
                        await response.AddToolAsync(ReviewCardTool, card);
                        break;
                    }
                    case "reviewClosed":
                        host.OpenReview?.Settle(e.GetProperty("outcome").GetString() switch { "approved" => "approved", "expired" => "expired", _ => "declined" });
                        host.OpenReview = null;
                        host.Notify();
                        break;
                    case "update" when e.GetProperty("update").GetProperty("eventKind").GetString() == "run.failed":
                        status = SummaryStatus.Failed;
                        break;
                    case "update" when e.GetProperty("update").GetProperty("eventKind").GetString() == "run.cancelled":
                        status = SummaryStatus.Stopped;
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            status = SummaryStatus.Stopped;
            throw;
        }
        catch (Exception)
        {
            status = SummaryStatus.Failed;
            throw;
        }
        finally
        {
            host.OpenReview?.Settle("declined");
            host.OpenReview = null;
            host.Busy = false;
            run.Finish(status, answered);
            host.Notify();
        }
    }

    private static JsonElement Parse(object value) => JsonSerializer.SerializeToElement(value, Json);
}
