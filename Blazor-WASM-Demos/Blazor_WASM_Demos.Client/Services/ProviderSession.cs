using System.Net.Http.Json;
using System.Text.Json;
using Blazor.SampleBrowser.Services.HostModel;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Providers;

namespace Blazor.SampleBrowser.Services;

/// <summary>
/// The provider connection of this browser tab (scoped service), same members as the Blazor Server app's class of this name. The key is typed
/// into the dialog and sent to the host once; the host keeps it in memory under a cookie and the browser only ever holds a hint.
/// The providers it hands the SDK are <see cref="HostModelProvider"/>s: each model call goes to the host.
/// </summary>
public sealed class ProviderSession(HttpClient http)
{
    private IReadOnlyList<WireCatalogEntry> catalog = [];
    private IReadOnlyList<WireServerProvider> servers = [];
    private volatile ModelAccess? current;
    private bool initialized;

    private ModelAccess? online;
    private string onlineModel = "";

    /// <summary>True for the online demo (the host reports it): the provider is fixed by the host and there is nothing to connect.</summary>
    public bool IsOnline { get; private set; }

    /// <summary>The browser's visitor id (online only). Runs wait for it, so no call reaches the service without one.</summary>
    public string? VisitorId { get; private set; }

    public void SetVisitorId(string? id)
    {
        if (!IsOnline || id is null || !OnlineDemo.VisitorIdPattern().IsMatch(id)) return;
        VisitorId = id;
        Changed?.Invoke();
    }

    public ModelAccess? Current => IsOnline ? (VisitorId is null ? null : online ??= CreateOnline()) : current;

    // The SDK's OpenAI provider pointed at the host's passthrough: the host adds the shared token, so the browser never holds it.
    private ModelAccess CreateOnline() => new(
        new OpenAIProvider
        {
            Name = "session", ModelId = "demo", ApiKey = "online", Endpoint = new Uri(http.BaseAddress!, "api/ai-sdk/v1"),
            HttpClient = new HttpClient(new VisitorIdHandler(() => VisitorId))
        },
        new SessionInfo("AI", "openai", onlineModel, ""));

    /// <summary>The service's limit message when the visitor is out of tokens, else null. A host that cannot be asked does not block the run.</summary>
    public async Task<string?> OnlineLimitAsync(CancellationToken cancellationToken)
    {
        if (!IsOnline || VisitorId is null) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "api/ai-sdk/v1/quota");
            request.Headers.TryAddWithoutValidation(OnlineDemo.VisitorHeader, VisitorId);
            using var response = await http.SendAsync(request, cancellationToken);
            if (!response.IsSuccessStatusCode) return null;
            var body = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            return body.TryGetProperty("exhausted", out var exhausted) && exhausted.GetBoolean() ? body.GetProperty("message").GetString() : null;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return null;
        }
    }

    /// <summary>Raised when the connection changes (connect, switch, disconnect), so a running sample can stop its run.</summary>
    public event Action? Changed;

    /// <summary>Reads what the host offers and the connection it already holds for this browser (it survives a reload).</summary>
    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (initialized) return;
        try
        {
            var state = await http.GetFromJsonAsync<WireState>("api/ai/state", JsonWireFormat.Options, cancellationToken);
            if (state is null) return;
            IsOnline = state.Online;
            onlineModel = state.OnlineModel ?? "";
            catalog = state.Catalog;
            servers = state.Servers;
            current = state.Connection is { } connection ? Access(connection) : null;
            initialized = true;
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            // The host is unreachable: the page stays usable, the dialog explains when the user tries to connect.
        }
    }

    public IReadOnlyList<(string Id, string Label, bool Configured)> Catalog() => catalog.Select(c => (c.Id, c.Label, c.Configured)).ToList();

    public IReadOnlyList<ServerProvider> ServerProviders() => servers
        .Select(p => new ServerProvider(p.Id, p.Label, p.Model, p.Kind, () => throw new NotSupportedException("The host holds this provider.")))
        .ToList();

    public void Disconnect()
    {
        if (IsOnline) return;
        current = null;
        Changed?.Invoke();
        _ = SendDisconnectAsync();
    }

    private async Task SendDisconnectAsync()
    {
        try { await http.PostAsync("api/ai/disconnect", null); }
        catch (HttpRequestException) { /* the host forgets an idle connection by itself */ }
    }

    public async Task<ConnectOutcome> ConnectAsync(ConnectBody body, CancellationToken cancellationToken)
    {
        WireConnectResult? result;
        try
        {
            using var response = await http.PostAsJsonAsync("api/ai/connect", body, JsonWireFormat.Options, cancellationToken);
            result = await response.Content.ReadFromJsonAsync<WireConnectResult>(JsonWireFormat.Options, cancellationToken);
            if (result is null)
                return Failure("The host answered with something unexpected.");
            if (result.Connection is { } connection)
            {
                current = Access(connection);
                initialized = true;
                Changed?.Invoke();
                return new ConnectOutcome(connection.Info, []);
            }
            return new ConnectOutcome(null, result.Errors ?? [], (int)response.StatusCode);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return Failure("The host could not be reached.");
        }
    }

    private void Lost()
    {
        if (current is null) return;
        current = null;
        Changed?.Invoke();
    }

    private static ConnectOutcome Failure(string message) => new(null, [new("banner", message)], 502);

    private ModelAccess Access(WireConnection connection)
    {
        var access = new ModelAccess(new HostModelProvider(http, "session", "session", connection.Primary, Lost), connection.Info)
        {
            FallbackModelId = connection.FallbackModelId,
            FallbackProvider = connection.Fallback is { } fallback ? new HostModelProvider(http, "fallback", "fallback", fallback, Lost) : null
        };
        if (connection.RejectsTemperature) access.MarkRejectsTemperature();
        return access;
    }
}
