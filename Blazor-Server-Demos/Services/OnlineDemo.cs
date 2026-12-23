using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services;

/// <summary>
/// Online demo: when <c>OnlineDemo:AiServiceUrl</c> is set, every model call goes to the hosted AI service, which holds the provider
/// key and a daily token budget per visitor. The browser's visitor id (the EJ2 AI AssistView canvas fingerprint) reaches the circuit once,
/// through JS interop, and this handler passes it to the service in <c>X-Visitor-Id</c>.
/// </summary>
public static partial class OnlineDemo
{
    public const string VisitorHeader = "X-Visitor-Id";
    public const string PlatformHeader = "X-Platform";
    /// <summary>The sample a call belongs to, for the usage dashboard. The hosted page adds it to its own requests; there is none when run locally.</summary>
    public const string SampleHeader = "X-Sample";

    /// <summary>The hosted path base without slashes (aspnetcore, aspnetmvc, blazor-server, blazor-wasm); the service uses it to label this app's usage. Empty when run locally.</summary>
    public static string Platform { get; } = (Environment.GetEnvironmentVariable("PathBase") ?? "").Trim('/').Replace('/', '-');

    [GeneratedRegex(@"^[\w-]{8,128}$")]
    public static partial Regex VisitorIdPattern();
}

/// <summary>Adds the circuit's visitor id and sample to the call the provider makes to the service.</summary>
public sealed class VisitorIdHandler(Func<string?> visitorId, Func<string?>? sample = null) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (visitorId() is { Length: > 0 } id)
            request.Headers.TryAddWithoutValidation(OnlineDemo.VisitorHeader, id);
        if (sample?.Invoke() is { Length: > 0 } name)
            request.Headers.TryAddWithoutValidation(OnlineDemo.SampleHeader, name);
        if (OnlineDemo.Platform.Length > 0)
            request.Headers.TryAddWithoutValidation(OnlineDemo.PlatformHeader, OnlineDemo.Platform);
        return base.SendAsync(request, cancellationToken);
    }
}
