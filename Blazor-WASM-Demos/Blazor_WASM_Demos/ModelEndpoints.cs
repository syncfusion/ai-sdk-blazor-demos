using System.Text.Json;
using Blazor.SampleBrowser.Services;
using Blazor.SampleBrowser.Services.HostModel;
using Syncfusion.AI.Contract;

namespace Blazor.SampleBrowser.Host;

/// <summary>
/// The routes the WebAssembly app calls: the provider connection (<c>/api/ai/{state,connect,disconnect}</c>), the model proxy
/// (<c>/api/ai/model</c>) and the Code tab files (<c>/api/source/{sample}</c>). The AI SDK runs in the browser; only the call to the
/// model provider is made here, because the credentials stay in this process.
/// </summary>
public static class ModelEndpoints
{
    private const int MaxOutputTokens = 16384;

    public static void MapModelEndpoints(this IEndpointRouteBuilder app)
    {
        var ai = app.MapGroup("/api/ai");

        // Asking what the host offers creates nothing: a session exists only once a browser connects.
        ai.MapGet("/state", async (HttpContext http, SessionRegistry registry, IConfiguration configuration) =>
        {
            var session = registry.Resolve(http, create: false)?.Session ?? new ProviderSession(configuration);
            await session.InitializeAsync(http.RequestAborted);
            return Json(new WireState(
                session.Catalog().Select(c => new WireCatalogEntry(c.Id, c.Label, c.Configured)).ToList(),
                session.ServerProviders().Select(p => new WireServerProvider(p.Id, p.Label, p.Model, p.Kind)).ToList(),
                session.Current is { } access ? Connection(access) : null, session.IsOnline, session.OnlineModel));
        });

        // The body holds a key: it is never logged or echoed.
        ai.MapPost("/connect", async (HttpContext http, SessionRegistry registry, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            if (configuration["OnlineDemo:AiServiceUrl"] is { Length: > 0 }) return Json(new WireConnectResult(null, [new("banner", "The provider is fixed by the server.")]), 403);
            var entry = registry.Resolve(http, create: true)!;
            ConnectBody? body;
            try { body = await JsonSerializer.DeserializeAsync<ConnectBody>(http.Request.Body, JsonWireFormat.Options, cancellationToken); }
            catch (JsonException) { return Json(new WireConnectResult(null, [new("banner", "The connect request was not valid.")]), 400); }
            try
            {
                var outcome = await entry.Session.ConnectAsync(body ?? new ConnectBody(), cancellationToken);
                return outcome.Info is not null && entry.Session.Current is { } access
                    ? Json(new WireConnectResult(Connection(access), null))
                    : Json(new WireConnectResult(null, outcome.Errors), outcome.Status);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return Json(new WireConnectResult(null, [new("banner", "The connection check could not run.")]), 502);
            }
        });

        ai.MapPost("/disconnect", (HttpContext http, SessionRegistry registry) =>
        {
            registry.Resolve(http, create: false)?.Session.Disconnect();
            return Results.NoContent();
        });

        ai.MapPost("/model", ModelAsync);

        // Online: the browser's OpenAIProvider talks to these two routes; the shared token stays here and is added on the way to the AI service.
        app.MapMethods("/api/ai-sdk/v1/{**rest}", ["GET", "POST"], OnlineProxyAsync);

        app.MapGet("/api/source/{sample}", (string sample) => Json(SourceFiles.Load(sample), 200));
    }

    private static readonly HttpClient Upstream = new() { Timeout = Timeout.InfiniteTimeSpan };

    private static async Task OnlineProxyAsync(HttpContext http, string rest, IConfiguration configuration, CancellationToken cancellationToken)
    {
        var url = configuration["OnlineDemo:AiServiceUrl"]?.TrimEnd('/');
        var visitor = http.Request.Headers[OnlineDemo.VisitorHeader].ToString();
        if (url is not { Length: > 0 } || rest is not ("chat/completions" or "quota") || !OnlineDemo.VisitorIdPattern().IsMatch(visitor))
        {
            http.Response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        using var request = new HttpRequestMessage(new HttpMethod(http.Request.Method), $"{url}/api/ai-sdk/v1/{rest}");
        request.Headers.Authorization = new("Bearer", configuration["OnlineDemo:Token"]);
        request.Headers.TryAddWithoutValidation(OnlineDemo.VisitorHeader, visitor);
        if (http.Request.Headers[OnlineDemo.SampleHeader].ToString() is { Length: > 0 } sample) request.Headers.TryAddWithoutValidation(OnlineDemo.SampleHeader, sample);
        if (OnlineDemo.Platform.Length > 0) request.Headers.TryAddWithoutValidation(OnlineDemo.PlatformHeader, OnlineDemo.Platform);
        if (http.Request.Method == "POST") request.Content = new StreamContent(http.Request.Body) { Headers = { ContentType = new("application/json") } };
        HttpResponseMessage response;
        try { response = await Upstream.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (HttpRequestException)
        {
            http.Response.StatusCode = StatusCodes.Status502BadGateway;
            return;
        }
        using var _ = response;
        http.Response.StatusCode = (int)response.StatusCode;
        http.Response.ContentType = response.Content.Headers.ContentType?.ToString();
        await response.Content.CopyToAsync(http.Response.Body, cancellationToken);
    }

    private static IResult Json<T>(T value, int status = 200) =>
        Results.Text(JsonSerializer.Serialize(value, JsonWireFormat.Options), "application/json", statusCode: status);

    private static WireConnection Connection(ModelAccess access) => new(
        access.Info, Describe(access.Provider), access.FallbackProvider is { } fallback ? Describe(fallback) : null,
        access.FallbackModelId, access.RejectsTemperature);

    private static WireProvider Describe(IAIProvider provider) => new(provider.Kind, provider.ModelId, provider.IsLocalOrOnPrem);

    private static async Task ModelAsync(HttpContext http, SessionRegistry registry, CancellationToken cancellationToken)
    {
        WireCall? call;
        try { call = await JsonSerializer.DeserializeAsync<WireCall>(http.Request.Body, JsonWireFormat.Options, cancellationToken); }
        catch (JsonException) { call = null; }
        var entry = registry.Resolve(http, create: false);
        var access = entry?.Session.Current;
        var provider = call?.Role == "fallback" ? access?.FallbackProvider : access?.Provider;
        http.Response.ContentType = "application/x-ndjson";
        http.Response.Headers.CacheControl = "no-store";
        if (call is null)
        {
            http.Response.StatusCode = StatusCodes.Status400BadRequest;
            await WriteAsync(http, new("error", Error: Error("invalid-request", "The model request was not valid.")), cancellationToken);
            return;
        }
        if (entry is null || provider is null)
        {
            http.Response.StatusCode = StatusCodes.Status409Conflict;
            await WriteAsync(http, new("error", Error: Error("not-connected", "Connect an AI provider to run this sample.")), cancellationToken);
            return;
        }
        using var lease = entry.ModelCalls.TryStart(out var denied);
        if (lease is null)
        {
            http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
            await WriteAsync(http, new("error", Error: new(AIErrorCodes.ProviderRateLimited, denied ?? RunLimiter.TooFast, 429, true, null)), cancellationToken);
            return;
        }

        // Put back the call arguments the wire format leaves out of a message, so the provider replays each tool call as the model made it.
        var messages = call.Messages.Select((m, i) => call.ToolInputs is { } inputs && i < inputs.Count && inputs[i] is { } json ? m with { ToolInputJson = json } : m).ToList();
        var pendingWarnings = new List<string>();
        // The browser is not trusted with what goes to the provider under the server's credentials: only the values the SDK sets for a call are
        // taken. Headers, provider options and retries (which would multiply the calls past the limiter) are left out.
        var sent = call.Settings;
        var settings = new ModelCallSettings
        {
            Temperature = sent?.Temperature,
            MaxOutputTokens = sent?.MaxOutputTokens is { } max ? Math.Clamp(max, 1, MaxOutputTokens) : null,
            ToolChoice = sent?.ToolChoice,
            TopP = sent?.TopP,
            TopK = sent?.TopK,
            Seed = sent?.Seed,
            StopSequences = sent?.StopSequences,
            PresencePenalty = sent?.PresencePenalty,
            FrequencyPenalty = sent?.FrequencyPenalty
        };
        var tools = call.Tools.Select(t => new ToolDeclaration(t.Name, t.Description, t.InputSchemaJson, RequiresApproval: t.RequiresApproval,
            Kind: t.Kind, IsInputStrict: t.IsInputStrict)).ToList();
        using var warnings = ModelCallScopes.EnterWarningSink(pendingWarnings.Add);
        using var instructions = ModelCallScopes.EnterInstructions(call.Instructions);
        using var schema = ModelCallScopes.EnterOutputSchema(call.OutputSchemaJson);
        using var output = ModelCallScopes.EnterOutputInfo(new OutputInfoOptions
        {
            IsJson = call.IsJson, Name = call.OutputName, Description = call.OutputDescription, IsStrict = call.IsStrict
        });
        using var callSettings = ModelCallScopes.EnterCallSettings(settings);
        try
        {
            if (call.Stream && provider is IStreamingAIProvider streaming)
            {
                await foreach (var chunk in streaming.StreamAsync(messages, tools, cancellationToken))
                {
                    await FlushWarningsAsync(http, pendingWarnings, cancellationToken);
                    await WriteAsync(http, new("chunk", Chunk: chunk), cancellationToken);
                }
            }
            else
            {
                var turn = await provider.CompleteAsync(messages, tools, cancellationToken);
                await FlushWarningsAsync(http, pendingWarnings, cancellationToken);
                await WriteAsync(http, new("turn", Turn: turn), cancellationToken);
            }
            await FlushWarningsAsync(http, pendingWarnings, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // The browser stopped the run: the provider call is cancelled and nobody is left to answer.
        }
        catch (Exception exception)
        {
            await WriteAsync(http, new("error", Error: exception is AIException ai
                ? new(ai.Code, ai.Message, ai.StatusCode, ai.IsRetryable, ai.RetryAfterSeconds)
                : Error(AIErrorCodes.ProviderUnreachable, exception.Message)), CancellationToken.None);
        }
    }

    private static WireError Error(string code, string message) => new(code, message, null, false, null);

    private static async Task FlushWarningsAsync(HttpContext http, List<string> pending, CancellationToken cancellationToken)
    {
        if (pending.Count == 0) return;
        var batch = pending.ToArray();
        pending.Clear();
        foreach (var warning in batch)
            await WriteAsync(http, new("warning", Warning: warning), cancellationToken);
    }

    private static async Task WriteAsync(HttpContext http, WireLine line, CancellationToken cancellationToken)
    {
        await http.Response.WriteAsync(JsonSerializer.Serialize(line, JsonWireFormat.Options) + "\n", cancellationToken);
        await http.Response.Body.FlushAsync(cancellationToken);
    }
}
