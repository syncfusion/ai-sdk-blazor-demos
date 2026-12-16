using Syncfusion.AI.Contract;

namespace Blazor.SampleBrowser.Services;

/// <summary>What the browser may know about the connection. The key itself never leaves the server.</summary>
public sealed record SessionInfo(string Provider, string? Kind, string Model, string KeyHint);

/// <summary>One field-level problem of a connect request, shown under the matching field of the dialog.</summary>
public sealed record FieldError(string Field, string Message);

/// <summary>The connect request the provider dialog posts.</summary>
public sealed class ConnectBody
{
    public string? Kind { get; set; }
    public string? Endpoint { get; set; }
    public string? ApiVersion { get; set; }
    public string? ApiKey { get; set; }
    public string? AccessKeyId { get; set; }
    public string? SecretAccessKey { get; set; }
    public string? Region { get; set; }
    public string? Model { get; set; }
    public string? ServerProviderId { get; set; }
    public string? FallbackModel { get; set; }
}

public sealed record ConnectOutcome(SessionInfo? Info, IReadOnlyList<FieldError> Errors, int Status = 200);

/// <summary>The connected provider: an <see cref="IAIProvider"/> built from one of the SDK's provider classes.</summary>
public sealed class ModelAccess(IAIProvider provider, SessionInfo info)
{
    public IAIProvider Provider { get; } = provider;
    public SessionInfo Info { get; } = info;
    public bool IsLocalOrOnPrem => Provider.IsLocalOrOnPrem;

    private volatile bool rejectsTemperature;

    /// <summary>True once the provider is known to answer HTTP 400 to a request that carries a temperature (reasoning models).</summary>
    public bool RejectsTemperature => rejectsTemperature;

    public void MarkRejectsTemperature() => rejectsTemperature = true;

    /// <summary>The call settings of every sample run: the page's values, without the temperature once the provider rejects it.</summary>
    public ModelCallSettings CallSettings(double? temperature, int? maxOutputTokens) => new()
    {
        Temperature = rejectsTemperature ? null : Math.Clamp(temperature ?? 0.2, 0, 2),
        MaxOutputTokens = Math.Clamp(maxOutputTokens ?? 2048, 16, 16384)
    };

    /// <summary>The optional second model of the same provider and key (the dialog's "Fallback model"); null when none was entered.</summary>
    public string? FallbackModelId { get; init; }

    /// <summary>The provider of that second model, named <c>fallback</c>; null when none was entered.</summary>
    public IAIProvider? FallbackProvider { get; init; }
}

/// <summary>A provider the server holds credentials for (names only; the credentials stay in the configuration).</summary>
public sealed record ServerProvider(string Id, string Label, string Model, string? Kind, Func<IAIProvider> Create);
