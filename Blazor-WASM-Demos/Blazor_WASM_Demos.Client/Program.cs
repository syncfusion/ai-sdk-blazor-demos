using Blazor.SampleBrowser;
using Blazor.SampleBrowser.Services;
using Blazor.SampleBrowser.Services.ModelsFallback;
using Blazor.SampleBrowser.Services.StructuredOutput;
using Blazor.SampleBrowser.Services.Diagnostics;
using Blazor.SampleBrowser.Services.AiWorkflow;
using Blazor.SampleBrowser.Services.ToolsApproval;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;
using Syncfusion.Blazor;
using Syncfusion.Licensing;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
// The host hands over its license key (SYNCFUSION_LICENSE_KEY) before any Syncfusion component renders.
try
{
    using var licenseHttp = new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) };
    if (await licenseHttp.GetStringAsync("api/license") is { Length: > 0 } licenseKey)
        SyncfusionLicenseProvider.RegisterLicense(licenseKey);
}
catch (HttpRequestException) { /* no host key: Syncfusion shows its trial message */ }

builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddScoped(_ => new HttpClient { BaseAddress = new Uri(builder.HostEnvironment.BaseAddress) });
builder.Services.AddSyncfusionBlazor();
Syncfusion.Blazor.A2UI.SyncfusionComponents.SyncfusionA2UIServiceCollectionExtensions.AddA2UIWithSyncfusionComponents(builder.Services);
// The renderer's views for those components (charts, QR code) are a separate, global registry.
Syncfusion.Blazor.A2UI.SyncfusionComponents.SyncfusionComponentRegistrationExtensions.EnsureGlobalSyncfusionComponents();
// The SDK runs in the browser. The provider connection, and every model call, goes through the host that holds the key.
builder.Services.AddScoped<ProviderSession>();
builder.Services.AddScoped<ISourceFileStore, HostSourceFileStore>();
builder.Services.AddScoped<ModelOptions>();
builder.Services.AddScoped<GenerationService>();
builder.Services.AddScoped<ToolsApprovalService>();
builder.Services.AddScoped<FallbackSettings>();
builder.Services.AddScoped<FallbackRunService>();
builder.Services.AddScoped<StructuredService>();
builder.Services.AddScoped<DiagnosticsRunService>();
builder.Services.AddScoped<WorkflowHost>();
builder.Services.AddScoped<WorkflowRunner>();
// RunLimiter takes its limits from configuration; the browser has none, so the defaults apply. The host enforces the real limits.
builder.Services.AddScoped(_ => new RunLimiter(new RunLimits()));

await builder.Build().RunAsync();
