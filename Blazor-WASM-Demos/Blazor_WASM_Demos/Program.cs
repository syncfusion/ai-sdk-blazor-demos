using Blazor.SampleBrowser.Host;
using Blazor.SampleBrowser.Services;
using Syncfusion.Licensing;

var licenseKey = "";
SyncfusionLicenseProvider.RegisterLicense(licenseKey);
var builder = WebApplication.CreateBuilder(args);
// Library assets (_content/*) are only mapped automatically in Development.
builder.WebHost.UseStaticWebAssets();
// A model call carries the whole conversation and the tool schemas: larger bodies get 413.
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 4 * 1024 * 1024);
// The provider connection is per browser (a cookie), not per circuit: the SDK runs in the browser, the credentials stay here.
builder.Services.AddSingleton<SessionRegistry>();

var app = builder.Build();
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
app.MapFallbackToFile("index.html");
app.Run();
