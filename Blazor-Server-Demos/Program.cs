using Blazor.SampleBrowser.Components;
using Blazor.SampleBrowser.Services;
using Syncfusion.Blazor;
using Syncfusion.Licensing;

// Set SYNCFUSION_LICENSE_KEY on the host; leave the fallback empty in source.
var licenseKey = Environment.GetEnvironmentVariable("SYNCFUSION_LICENSE_KEY") ?? "";
SyncfusionLicenseProvider.RegisterLicense(licenseKey);
var builder = WebApplication.CreateBuilder(args);
// Library assets (_content/Syncfusion.*, _framework) are only mapped automatically in Development;
// without this a run in Production (the default when no launch profile is used) answers them with 500.
builder.WebHost.UseStaticWebAssets();
if (builder.Environment.IsDevelopment())
    builder.Services.Configure<Microsoft.AspNetCore.Components.Server.CircuitOptions>(o => o.DetailedErrors = true);
// No request carries more than a prompt and a few options: larger bodies get 413.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 1024 * 1024);
builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddSyncfusionBlazor();
Syncfusion.Blazor.A2UI.SyncfusionComponents.SyncfusionA2UIServiceCollectionExtensions.AddA2UIWithSyncfusionComponents(builder.Services);
// The renderer's views for those components (charts, QR code) are a separate, global registry.
Syncfusion.Blazor.A2UI.SyncfusionComponents.SyncfusionComponentRegistrationExtensions.EnsureGlobalSyncfusionComponents();
// One provider session per Blazor circuit: the key lives in server memory only and is never rendered.
builder.Services.AddScoped<ProviderSession>();
builder.Services.AddScoped<RunLimiter>();
builder.Services.AddSingleton<ISourceFileStore, DiskSourceFileStore>();
builder.Services.AddScoped<ModelOptions>();
builder.Services.AddScoped<GenerationService>();
builder.Services.AddScoped<Blazor.SampleBrowser.Services.ToolsApproval.ToolsApprovalService>();
builder.Services.AddScoped<Blazor.SampleBrowser.Services.ModelsFallback.FallbackSettings>();
builder.Services.AddScoped<Blazor.SampleBrowser.Services.ModelsFallback.FallbackRunService>();
builder.Services.AddScoped<Blazor.SampleBrowser.Services.StructuredOutput.StructuredService>();
builder.Services.AddScoped<Blazor.SampleBrowser.Services.Diagnostics.DiagnosticsRunService>();
builder.Services.AddScoped<Blazor.SampleBrowser.Services.AiWorkflow.WorkflowHost>();
builder.Services.AddScoped<Blazor.SampleBrowser.Services.AiWorkflow.WorkflowRunner>();

var app = builder.Build();
// Hosted behind a reverse proxy under a sub-path (for example /blazor/server): PathBase env var, X-Forwarded-* from the proxy. Unset locally.
if (app.Configuration["PathBase"] is { Length: > 0 } pathBase) app.UsePathBase(pathBase);
app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedHost | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto, ForwardLimit = null });
if (!app.Environment.IsDevelopment())
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
// A page of another site cannot open the circuit or call the app: a different Origin host gets 403.
app.Use(async (context, next) =>
{
    if (!SameOrigin.IsAllowed(context.Request.Headers.Origin.ToString(), context.Request.Host.Value ?? ""))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});
app.MapGet("/favicon.ico", () => Results.NoContent());
#if !NET9_0_OR_GREATER
// Before routing: once a route has matched, the static file middleware leaves the request alone, and the Razor catch-all matches every path.
app.UseStaticFiles();
#endif
app.UseRouting();
// A file-like or asset path that matches no file must not fall into the Razor catch-all (HTML for a script or style).
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    var endpoint = context.GetEndpoint();
    var isPage = endpoint?.Metadata.GetMetadata<Microsoft.AspNetCore.Components.Endpoints.RootComponentMetadata>() is not null;
    if (isPage && (Path.HasExtension(path) || path.StartsWith("/_content/") || path.StartsWith("/_framework/")))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});
app.UseAntiforgery();
#if NET9_0_OR_GREATER
app.MapStaticAssets();
#endif
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();

public partial class Program;
