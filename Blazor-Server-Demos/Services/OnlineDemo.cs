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

    [GeneratedRegex(@"^[\w-]{8,128}$")]
    public static partial Regex VisitorIdPattern();
}

/// <summary>Adds the circuit's visitor id to the call the provider makes to the service.</summary>
public sealed class VisitorIdHandler(Func<string?> visitorId) : DelegatingHandler(new HttpClientHandler())
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (visitorId() is { Length: > 0 } id)
            request.Headers.TryAddWithoutValidation(OnlineDemo.VisitorHeader, id);
        return base.SendAsync(request, cancellationToken);
    }
}
