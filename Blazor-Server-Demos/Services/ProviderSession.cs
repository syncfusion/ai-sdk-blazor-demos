using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Components;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Core;
using Syncfusion.AI.Providers;

namespace Blazor.SampleBrowser.Services;

/// <summary>
/// The provider connection of one Blazor circuit (scoped service). Kept in memory only: no key is written to disk,
/// logged or returned. It is the C# counterpart of the TypeScript sample's `/api/ai` proxy session.
/// </summary>
public sealed class ProviderSession(IConfiguration configuration, NavigationManager? navigation = null)
{
    private static readonly string[] LocalHosts = ["localhost", "127.0.0.1", "[::1]"];
    private const string AzureApiVersion = "2024-10-21";
    private const string SessionName = "session";
    private volatile ModelAccess? current;
    private ModelAccess? online;
    /// <summary>Online: the model the service says it runs, for the labels; empty until <see cref="InitializeAsync"/> has asked.</summary>
    public string OnlineModel { get; private set; } = "";
    private static readonly HttpClient QuotaClient = new() { Timeout = TimeSpan.FromSeconds(5) };

    /// <summary>The hosted AI service every model call goes to online (<c>OnlineDemo:AiServiceUrl</c>), or null when running locally.</summary>
    private string? OnlineUrl => Env("OnlineDemo:AiServiceUrl")?.TrimEnd('/');

    /// <summary>True for the online demo: the provider is fixed by the server and cannot be connected or changed.</summary>
    public bool IsOnline => OnlineUrl is not null;

    /// <summary>The browser's visitor id, set once per circuit (online only). Runs wait for it, so no call reaches the service without one.</summary>
    public string? VisitorId { get; private set; }

    public void SetVisitorId(string? id)
    {
        if (!IsOnline || id is null || !OnlineDemo.VisitorIdPattern().IsMatch(id)) return;
        VisitorId = id;
        Changed?.Invoke();
    }

    public ModelAccess? Current => IsOnline ? (VisitorId is null ? null : online ??= CreateOnline()) : current;

    /// <summary>
    /// The SDK's own OpenAI provider pointed at the service's OpenAI-compatible endpoint, so the SDK maps tools, structured output and
    /// streaming as for any OpenAI call. The shared token is its API key; the service chooses the model and holds the real key.
    /// </summary>
    private ModelAccess CreateOnline()
    {
        var token = Env("OnlineDemo:Token") ?? throw new InvalidOperationException("OnlineDemo:Token is required with OnlineDemo:AiServiceUrl.");
        var provider = new OpenAIProvider
        {
            Name = SessionName, ModelId = "demo", ApiKey = token, Endpoint = new Uri(OnlineUrl + "/api/ai-sdk/v1"),
            HttpClient = new HttpClient(new VisitorIdHandler(() => VisitorId, () => navigation?.ToBaseRelativePath(navigation.Uri).Split('/', '?', '#')[0]))
        };
        return new ModelAccess(provider, new SessionInfo("AI", "openai", OnlineModel, ""));
    }

    /// <summary>The service's limit message when the visitor is out of tokens (or the demo is at capacity), else null. A service that cannot be asked does not block the run.</summary>
    public async Task<string?> OnlineLimitAsync(CancellationToken cancellationToken)
    {
        if (!IsOnline || VisitorId is null) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, OnlineUrl + "/api/ai-sdk/v1/quota");
            request.Headers.Authorization = new("Bearer", Env("OnlineDemo:Token"));
            request.Headers.TryAddWithoutValidation(OnlineDemo.VisitorHeader, VisitorId);
            using var response = await QuotaClient.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>(cancellationToken);
            return body.TryGetProperty("exhausted", out var exhausted) && exhausted.GetBoolean() ? body.GetProperty("message").GetString() : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// The connection lives in this circuit's memory, so the only thing to load is the online model's name (EJ2 reads the same
    /// <c>/api/ai/connection</c>). A service that cannot be asked leaves it empty.
    /// </summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (!IsOnline || OnlineModel.Length > 0) return;
        try
        {
            var state = await QuotaClient.GetFromJsonAsync<System.Text.Json.JsonElement>(OnlineUrl + "/api/ai/connection", cancellationToken);
            if (state.TryGetProperty("model", out var model)) OnlineModel = model.GetString() ?? "";
            online = null;
        }
        catch (Exception exception) when (exception is HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
        }
    }

    /// <summary>Raised when the connection changes (connect, switch, disconnect), so a running sample can stop its run.</summary>
    public event Action? Changed;

    public void Disconnect()
    {
        if (IsOnline) return;
        current = null;
        Changed?.Invoke();
    }

    private string? Env(string name) => string.IsNullOrWhiteSpace(configuration[name]) ? null : configuration[name];

    /// <summary>The providers the server can be configured with, and whether each one has credentials.</summary>
    public IReadOnlyList<(string Id, string Label, bool Configured)> Catalog()
    {
        // Online, nothing is configured here (the provider is fixed), but the list still gives the fallback sample its simulated 503 choices.
        var configured = ServerProviders().Select(p => p.Id).ToHashSet();
        return
        [
            ("azure-openai", "Azure OpenAI", configured.Contains("azure-openai")),
            ("openai", "OpenAI", configured.Contains("openai")),
            ("anthropic", "Anthropic", configured.Contains("anthropic")),
            ("gemini", "Google Gemini", configured.Contains("gemini")),
            ("bedrock", "AWS Bedrock", configured.Contains("bedrock")),
            ("mistral", "Mistral", configured.Contains("mistral")),
            ("ollama", "Ollama", configured.Contains("ollama"))
        ];
    }

    /// <summary>Providers whose credentials are present in the server configuration or environment.</summary>
    public IReadOnlyList<ServerProvider> ServerProviders()
    {
        if (IsOnline) return [];
        var list = new List<ServerProvider>();
        if (Env("AZURE_OPENAI_API_KEY") is { } azureKey && Env("AZURE_OPENAI_ENDPOINT") is { } azureEndpoint)
        {
            var model = Env("AZURE_OPENAI_DEPLOYMENT") ?? "gpt-4o";
            list.Add(new("azure-openai", "Azure OpenAI", model, "azure",
                () => new AzureOpenAIProvider
                {
                    Name = SessionName, Endpoint = new Uri(azureEndpoint), DeploymentName = model, ApiKey = azureKey, ApiVersion = AzureApiVersion
                }));
        }
        if (Env("OPENAI_API_KEY") is { } openAiKey)
        {
            var model = Env("OPENAI_MODEL") ?? "gpt-4.1";
            list.Add(new("openai", "OpenAI", model, "openai", () => new OpenAIProvider { Name = SessionName, ModelId = model, ApiKey = openAiKey }));
        }
        if (Env("ANTHROPIC_API_KEY") is { } anthropicKey)
        {
            var model = Env("ANTHROPIC_MODEL") ?? "claude-sonnet-5-5";
            list.Add(new("anthropic", "Anthropic", model, "anthropic", () => new AnthropicProvider { Name = SessionName, ModelId = model, ApiKey = anthropicKey, Endpoint = AnthropicEndpoint(Env("ANTHROPIC_ENDPOINT")) }));
        }
        if (Env("GEMINI_API_KEY") is { } geminiKey)
        {
            var model = Env("GEMINI_MODEL") ?? "gemini-3.8-flash";
            list.Add(new("gemini", "Google Gemini", model, "gemini", () => new GeminiProvider { Name = SessionName, ModelId = model, ApiKey = geminiKey, Endpoint = GeminiEndpoint(Env("GEMINI_ENDPOINT")) }));
        }
        if (Env("BEDROCK_ACCESS_KEY_ID") is { } accessKey && Env("BEDROCK_SECRET_ACCESS_KEY") is { } secretKey)
        {
            var model = Env("BEDROCK_MODEL") ?? "us.anthropic.claude-sonnet-4-6";
            var region = Env("BEDROCK_REGION") ?? "us-east-1";
            list.Add(new("bedrock", "Amazon Bedrock", model, "bedrock",
                () => new BedrockProvider
                {
                    Name = SessionName, ModelId = model, Region = region, AccessKeyId = accessKey, SecretAccessKey = secretKey
                }));
        }
        if (Env("MISTRAL_API_KEY") is { } mistralKey)
        {
            // Mistral serves the OpenAI chat-completions wire format, so the SDK's OpenAI provider talks to it through its endpoint.
            var model = Env("MISTRAL_MODEL") ?? "mistral-large-latest";
            list.Add(new("mistral", "Mistral", model, null,
                () => new OpenAIProvider
                {
                    Name = SessionName, ModelId = model, ApiKey = mistralKey, Endpoint = new Uri("https://api.mistral.ai/v1")
                }));
        }
        if (Env("OLLAMA_ENDPOINT") is { } ollama)
        {
            var model = Env("OLLAMA_MODEL") ?? "llama3.1";
            list.Add(new("ollama", "Ollama (local)", model, null, () => new OllamaProvider
                {
                    Name = SessionName, ModelId = model, Endpoint = new Uri(ollama), IsLocalOrOnPrem = true
                }));
        }
        return list;
    }

    /// <summary>An Azure AI Foundry resource serves the Anthropic API under /anthropic; the SDK adds /v1/messages.</summary>
    private static Uri? AnthropicEndpoint(string? raw)
    {
        if (raw is null || !Uri.TryCreate(raw, UriKind.Absolute, out var uri)) return null;
        return uri.Host.EndsWith(".services.ai.azure.com", StringComparison.OrdinalIgnoreCase) && uri.AbsolutePath.Trim('/').Length == 0
            ? new Uri(uri, "/anthropic") : uri;
    }

    /// <summary>The SDK adds /models/{model}:generateContent, so a base that already ends in /models is trimmed back to /v1beta.</summary>
    private static Uri? GeminiEndpoint(string? raw)
    {
        var trimmed = raw?.TrimEnd('/');
        if (trimmed is not null && trimmed.EndsWith("/models", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[..^"/models".Length];
        return trimmed is not null && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ? uri : null;
    }

    private static readonly Dictionary<string, string> KindLabel = new()
    {
        ["azure"] = "Azure OpenAI", ["openai"] = "OpenAI", ["anthropic"] = "Anthropic",
        ["gemini"] = "Google Gemini", ["bedrock"] = "AWS Bedrock"
    };

    public async Task<ConnectOutcome> ConnectAsync(ConnectBody body, CancellationToken cancellationToken)
    {
        if (IsOnline)
            return Fail("banner", "The AI provider is fixed for this demo.");
        if (!string.IsNullOrEmpty(body.ServerProviderId))
        {
            var entry = ServerProviders().FirstOrDefault(p => p.Id == body.ServerProviderId);
            if (entry is null)
                return Fail("banner", "That provider is not configured on this server.");
            var provider = entry.Create();
            var (serverFailure, serverRejects) = await PingAsync(provider, cancellationToken);
            if (serverFailure is not null)
                return Fail("banner", "Could not verify credentials. Check the server configuration.");
            var info = new SessionInfo(entry.Kind is { } k ? KindLabel[k] : entry.Label, entry.Kind, entry.Model, "");
            var serverAccess = new ModelAccess(provider, info);
            if (serverRejects) serverAccess.MarkRejectsTemperature();
            current = serverAccess;
            Changed?.Invoke();
            return new ConnectOutcome(info, []);
        }

        var kind = body.Kind ?? "";
        if (!KindLabel.ContainsKey(kind))
            return Fail("banner", "Choose a provider.");
        var values = new
        {
            Model = (body.Model ?? "").Trim(), ApiKey = (body.ApiKey ?? "").Trim(), Endpoint = (body.Endpoint ?? "").Trim(),
            ApiVersion = string.IsNullOrWhiteSpace(body.ApiVersion) ? AzureApiVersion : body.ApiVersion.Trim(), AccessKeyId = (body.AccessKeyId ?? "").Trim(),
            SecretAccessKey = (body.SecretAccessKey ?? "").Trim(), Region = (body.Region ?? "").Trim()
        };
        var errors = new List<FieldError>();
        if (values.Model.Length == 0)
            errors.Add(new("model", kind == "azure" ? "Enter the deployment name." : kind == "bedrock" ? "Enter a model ID." : "Enter a model."));
        if (kind == "bedrock")
        {
            if (values.AccessKeyId.Length == 0) errors.Add(new("accessKeyId", "Enter the access key ID."));
            if (values.SecretAccessKey.Length == 0) errors.Add(new("secretAccessKey", "Enter the secret access key."));
            if (!Regex.IsMatch(values.Region, @"^[a-z]{2}(-[a-z]+)+-\d$")) errors.Add(new("region", "Enter an AWS region such as us-east-1."));
        }
        else if (values.ApiKey.Length == 0)
            errors.Add(new("apiKey", "Enter an API key."));
        if (kind == "azure")
        {
            var problem = values.Endpoint.Length > 0 ? EndpointError(values.Endpoint) : "Enter the endpoint URL.";
            if (problem is not null) errors.Add(new("endpoint", problem));
        }
        if (errors.Count > 0)
            return new ConnectOutcome(null, errors, 400);

        var fallbackModel = string.IsNullOrWhiteSpace(body.FallbackModel) || body.FallbackModel.Trim() == values.Model ? null : body.FallbackModel.Trim();
        IAIProvider Create(string name, string model) => kind switch
        {
            "azure" => new AzureOpenAIProvider
            {
                Name = name, Endpoint = new Uri(values.Endpoint), DeploymentName = model, ApiKey = values.ApiKey, ApiVersion = values.ApiVersion
            },
            "openai" => new OpenAIProvider { Name = name, ModelId = model, ApiKey = values.ApiKey },
            "anthropic" => new AnthropicProvider { Name = name, ModelId = model, ApiKey = values.ApiKey },
            "gemini" => new GeminiProvider { Name = name, ModelId = model, ApiKey = values.ApiKey },
            _ => new BedrockProvider
            {
                Name = name, ModelId = model, Region = values.Region, AccessKeyId = values.AccessKeyId, SecretAccessKey = values.SecretAccessKey
            }
        };
        var typed = Create(SessionName, values.Model);
        var (failure, typedRejects) = await PingAsync(typed, cancellationToken);
        if (failure is not null)
            return new ConnectOutcome(null, ConnectErrors(failure, kind), 400);
        var secret = kind == "bedrock" ? values.AccessKeyId : values.ApiKey;
        var sessionInfo = new SessionInfo(KindLabel[kind], kind, values.Model, "••••" + secret[^Math.Min(4, secret.Length)..]);
        var typedAccess = new ModelAccess(typed, sessionInfo)
        {
            FallbackModelId = fallbackModel,
            FallbackProvider = fallbackModel is null ? null : Create("fallback", fallbackModel)
        };
        if (typedRejects) typedAccess.MarkRejectsTemperature();
        current = typedAccess;
        Changed?.Invoke();
        return new ConnectOutcome(sessionInfo, []);
    }

    private static ConnectOutcome Fail(string field, string message) => new(null, [new FieldError(field, message)], 400);

    /// <summary>
    /// A test call with "Reply with OK", the temperature, at most 5 output tokens and a 15 second limit. A provider that answers HTTP 400
    /// is asked once more without the temperature; when that succeeds the connection is marked as rejecting it. Returns the failure
    /// (null when the provider answered) and that mark.
    /// </summary>
    private static async Task<(Exception? Failure, bool RejectsTemperature)> PingAsync(IAIProvider provider, CancellationToken cancellationToken)
    {
        var failure = await PingOnceAsync(provider, 0.2, cancellationToken);
        if (failure is not null && ErrorText.RejectsTemperature(failure.Message) && await PingOnceAsync(provider, null, cancellationToken) is null)
            return (null, true);
        return (failure, false);
    }

    private static async Task<Exception?> PingOnceAsync(IAIProvider provider, double? temperature, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var runner = new SfRunner(provider)
        {
            ModelCallTimeoutMs = 15_000,
            DefaultCallSettings = new ModelCallSettings { Temperature = temperature, MaxOutputTokens = 5 }
        };
        try
        {
            var record = await runner.RunAsync("Reply with OK", new RunOptions { IsEphemeral = true }, timeout.Token);
            if (record.Status != RunStatus.Failed)
                return null;
            // A rejected call does not throw: the run record carries the SDK error code and message on its spans.
            string? Attribute(string key) => record.Spans.Select(s => s.Attributes?.GetValueOrDefault(key)).FirstOrDefault(v => v is not null);
            var message = Attribute("sf.ai.error.message") ?? record.FailureReason?.ToString() ?? "The test call failed.";
            return Attribute("sf.ai.error.code") is { } code && AIErrorCodes.All.Contains(code) ? new AIException(message, code) : new InvalidOperationException(message);
        }
        catch (Exception exception)
        {
            return exception;
        }
    }

    /// <summary>https only (plain http only to this machine), and no private-range literals: the server calls this URL.</summary>
    private static string? EndpointError(string raw)
    {
        if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
            return "Enter a full URL such as https://your-resource.openai.azure.com.";
        var local = LocalHosts.Contains(uri.Host) || LocalHosts.Contains("[" + uri.Host + "]");
        if (uri.Scheme != Uri.UriSchemeHttps && !(local && uri.Scheme == Uri.UriSchemeHttp))
            return "Endpoint must start with https://.";
        if (local)
            return null;
        var host = uri.Host;
        if (Regex.IsMatch(host, @"^(10\.|127\.|169\.254\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|0\.)") ||
            Regex.IsMatch(host, @"^(fc|fd|fe80|::)", RegexOptions.IgnoreCase) || host.EndsWith(".internal", StringComparison.OrdinalIgnoreCase))
            return "Private network addresses are not allowed.";
        return null;
    }

    /// <summary>Turns a failed test call into the field that explains it. The SDK gives each failure a code; the message may carry the HTTP status.</summary>
    private static IReadOnlyList<FieldError> ConnectErrors(Exception exception, string kind)
    {
        var code = (exception as AIException)?.Code;
        var status = (exception as AIException)?.StatusCode is { } s and > 0 ? s.ToString() : Regex.Match(exception.Message, @"HTTP (\d{3})").Groups[1].Value;
        var credentialField = kind == "bedrock" ? "accessKeyId" : "apiKey";
        return code switch
        {
            AIErrorCodes.ProviderUnreachable => [new(kind == "azure" ? "endpoint" : "banner", "The provider is unavailable or failed TLS verification.")],
            AIErrorCodes.ProviderAuthRejected => [new(credentialField, $"Invalid credentials{(status.Length > 0 ? $" (HTTP {status})" : "")}.")],
            AIErrorCodes.ProviderRateLimited => [new("banner", "The provider is rate limiting this key. Try again shortly.")],
            AIErrorCodes.ProviderModelNotFound => [new("model", kind == "azure" ? "Deployment not found. Use the deployment name." : "Model not found.")],
            _ => [new("banner", kind == "azure" && status == "404"
                ? "Not found. Check the endpoint, deployment name and API version."
                : "Could not verify credentials. Check the values above.")]
        };
    }
}
