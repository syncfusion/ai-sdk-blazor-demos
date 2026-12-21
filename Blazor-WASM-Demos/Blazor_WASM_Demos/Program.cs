using Blazor.SampleBrowser.Host;
using Blazor.SampleBrowser.Services;
using Syncfusion.Licensing;

// Set SYNCFUSION_LICENSE_KEY on the host; leave the fallback empty in source.
var licenseKey = Environment.GetEnvironmentVariable("SYNCFUSION_LICENSE_KEY") ?? "";
SyncfusionLicenseProvider.RegisterLicense(licenseKey);
var builder = WebApplication.CreateBuilder(args);
// Library assets (_content/*) are only mapped automatically in Development.
builder.WebHost.UseStaticWebAssets();
// A model call carries the whole conversation and the tool schemas: larger bodies get 413.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4 * 1024 * 1024);
// The provider connection is per browser (a cookie), not per circuit: the SDK runs in the browser, the credentials stay here.
builder.Services.AddSingleton<SessionRegistry>();

var app = builder.Build();
// Hosted behind a reverse proxy under a sub-path (for example /blazor/server): PathBase env var, X-Forwarded-* from the proxy. Unset locally.
if (app.Configuration["PathBase"] is { Length: > 0 } pathBase) app.UsePathBase(pathBase);
app.UseForwardedHeaders(new ForwardedHeadersOptions { ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedHost | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto, ForwardLimit = null });
// Explicit, after UsePathBase: the implicit routing middleware would match endpoints before the base is stripped.
app.UseRouting();
// Same-origin rule for every request that is not a static file: another site's page cannot drive the AI endpoints.
app.Use(async (context, next) =>
{
    if (!SameOrigin.IsAllowed(context.Request.Headers.Origin.ToString(), context.Request.Host.Value ?? ""))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        return;
    }
    await next();
});
app.MapModelEndpoints();
// The WASM client registers the key in the browser, where Syncfusion validates it; it cannot read the host environment.
app.MapGet("/api/license", () => Results.Text(licenseKey, "text/plain"));
app.UseBlazorFrameworkFiles();
app.UseStaticFiles();
// A file-like or asset path that matches no file is a 404, never index.html (HTML served for a script or style).
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? "";
    if (Path.HasExtension(path) || path.StartsWith("/_content/") || path.StartsWith("/_framework/"))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }
    await next();
});
// index.html carries <base href="/">; under a path base it must name that base so _framework, api/ and css/ resolve.
app.MapFallback(async context =>
{
    var html = await File.ReadAllTextAsync(app.Environment.WebRootFileProvider.GetFileInfo("index.html").PhysicalPath!);
    context.Response.ContentType = "text/html; charset=utf-8";
    await context.Response.WriteAsync(html.Replace("<base href=\"/\" />", $"<base href=\"{context.Request.PathBase}/\" />"));
});
app.Run();
