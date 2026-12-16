using System.Net.Http.Json;
using System.Text.Json;
using Blazor.SampleBrowser.Services.HostModel;
using Syncfusion.AI.Contract;

namespace Blazor.SampleBrowser.Services;

/// <summary>The Code tab files, fetched from the host (it holds the copies of the source made at build time).</summary>
public sealed class HostSourceFileStore(HttpClient http) : ISourceFileStore
{
    public async Task<IReadOnlyList<SourceFile>> LoadAsync(string sampleId, CancellationToken cancellationToken = default)
    {
        try
        {
            return await http.GetFromJsonAsync<List<SourceFile>>($"api/source/{Uri.EscapeDataString(sampleId)}", JsonWireFormat.Options, cancellationToken) ?? [];
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException)
        {
            return [];
        }
    }
}
