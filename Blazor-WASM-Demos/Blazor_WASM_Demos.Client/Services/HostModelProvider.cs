using System.Runtime.CompilerServices;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using Blazor.SampleBrowser.Services.HostModel;
using Syncfusion.AI.Contract;

namespace Blazor.SampleBrowser.Services;

/// <summary>
/// A model provider that lives on the host. The SDK in the browser calls it like any <see cref="IAIProvider"/>; it sends the conversation, the
/// tools and the values <see cref="ModelCallScopes"/> holds to <c>/api/ai/model</c>, and the host calls the real provider with its credentials.
/// </summary>
public sealed class HostModelProvider(HttpClient http, string role, string name, WireProvider info, Action? connectionLost = null) : IAIProvider, IStreamingAIProvider
{
    public string Name => name;
    public string Kind => info.Kind;
    public string ModelId => info.ModelId;
    public bool IsLocalOrOnPrem => info.IsLocalOrOnPrem;

    public async Task<ModelTurn> CompleteAsync(IReadOnlyList<RunMessage> messages, IReadOnlyList<ToolDeclaration> tools, CancellationToken cancellationToken)
    {
        ModelTurn? turn = null;
        await foreach (var line in CallAsync(messages, tools, stream: false, cancellationToken))
            turn = line.Turn ?? turn;
        return turn ?? throw Failure("The host sent no answer.");
    }

    public async IAsyncEnumerable<ModelChunk> StreamAsync(IReadOnlyList<RunMessage> messages, IReadOnlyList<ToolDeclaration> tools,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await foreach (var line in CallAsync(messages, tools, stream: true, cancellationToken))
            if (line.Chunk is { } chunk)
                yield return chunk;
    }

    private async IAsyncEnumerable<WireLine> CallAsync(IReadOnlyList<RunMessage> messages, IReadOnlyList<ToolDeclaration> tools, bool stream,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var call = new WireCall(role, stream, messages,
            tools.Select(t => new WireTool(t.Name, t.Description, t.InputSchemaJson, t.RequiresApproval, t.Kind, t.IsInputStrict)).ToList(),
            ModelCallScopes.Instructions, ModelCallScopes.OutputSchemaJson, ModelCallScopes.IsJsonOutput, ModelCallScopes.OutputName,
            ModelCallScopes.OutputDescription, ModelCallScopes.IsStrictOutput, ModelCallScopes.CallSettings, messages.Select(m => m.ToolInputJson).ToList());
        using var request = new HttpRequestMessage(HttpMethod.Post, "api/ai/model")
        {
            Content = JsonContent.Create(call, options: JsonWireFormat.Options)
        };
#if NET8_0
        request.SetBrowserResponseStreamingEnabled(true);
#endif
        HttpResponseMessage response;
        try { response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken); }
        catch (HttpRequestException)
        {
            throw Failure("The sample host could not be reached.");
        }
        using (response)
        {
            await using var body = await response.Content.ReadAsStreamAsync(cancellationToken);
            using var reader = new StreamReader(body);
            var sawLine = false;
            while (await reader.ReadLineAsync(cancellationToken) is { } text)
            {
                if (text.Length == 0) continue;
                sawLine = true;
                var line = JsonSerializer.Deserialize<WireLine>(text, JsonWireFormat.Options) ?? throw Failure("The host sent an unreadable answer.");
                switch (line.T)
                {
                    case "warning" when line.Warning is not null:
                        ModelCallScopes.AddWarning(line.Warning);
                        break;
                    case "error" when line.Error is { Code: "not-connected" } gone:
                        // The host forgot this browser (it restarted, or the connection sat idle): the header must stop saying connected.
                        connectionLost?.Invoke();
                        throw Failure(gone.Message);
                    case "error" when line.Error is { } error:
                        // An unknown code is not accepted by the exception: the host's own codes stand for an unreachable provider.
                        throw new AIException(error.Message, AIErrorCodes.All.Contains(error.Code) ? error.Code : AIErrorCodes.ProviderUnreachable, null,
                            new AIExceptionOptions { StatusCode = error.StatusCode, IsRetryable = error.IsRetryable, RetryAfterSeconds = error.RetryAfterSeconds });
                    default:
                        yield return line;
                        break;
                }
            }
            if (!sawLine)
                throw Failure($"The host answered HTTP {(int)response.StatusCode}.");
        }
    }

    private static AIException Failure(string message) => new(message, AIErrorCodes.ProviderUnreachable);
}
