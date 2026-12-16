using System.Collections.Concurrent;
using System.Security.Cryptography;
using Blazor.SampleBrowser.Services;

namespace Blazor.SampleBrowser.Host;

/// <summary>
/// The provider connection of each browser. A WebAssembly app has no circuit, so the connection is kept here, under an HttpOnly cookie,
/// in server memory only. A key is never written to disk, logged or sent back.
/// </summary>
public sealed class SessionRegistry(IConfiguration configuration)
{
    private const string CookieName = "sb-session";
    private const int MaxSessions = 2000;
    private static readonly TimeSpan Idle = TimeSpan.FromHours(2);

    private readonly ConcurrentDictionary<string, Entry> entries = new();
    private long lastSweep = Environment.TickCount64;

    public sealed class Entry(ProviderSession session, RunLimiter modelCalls)
    {
        public ProviderSession Session { get; } = session;
        /// <summary>Model calls of this browser: every model call counts, not only every run, so the limits are higher than the run limits.</summary>
        public RunLimiter ModelCalls { get; } = modelCalls;
        internal long LastUsed = Environment.TickCount64;
    }

    /// <summary>The browser's entry; with <paramref name="create"/> a new one when the cookie is missing. Null when none exists.</summary>
    public Entry? Resolve(HttpContext context, bool create)
    {
        Sweep();
        if (context.Request.Cookies.TryGetValue(CookieName, out var id) && entries.TryGetValue(id, out var existing))
        {
            existing.LastUsed = Environment.TickCount64;
            return existing;
        }
        if (!create)
            return null;
        // Full: the browser idle the longest loses its connection, instead of nobody being able to connect.
        if (entries.Count >= MaxSessions && entries.MinBy(e => e.Value.LastUsed).Key is { } oldest)
            entries.TryRemove(oldest, out _);
        id = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).Replace('+', '-').Replace('/', '_').TrimEnd('=');
        var section = configuration.GetSection("SampleBrowser");
        var entry = new Entry(new ProviderSession(configuration),
            new RunLimiter(new RunLimits(section.GetValue("MaxConcurrentModelCallsPerSession", 8), section.GetValue("MaxModelCallsPerMinutePerSession", 240))));
        entries[id] = entry;
        context.Response.Cookies.Append(CookieName, id, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = context.Request.IsHttps, Path = "/", IsEssential = true
        });
        return entry;
    }

    private void Sweep()
    {
        var now = Environment.TickCount64;
        if (now - Interlocked.Read(ref lastSweep) < 300_000) return;
        Interlocked.Exchange(ref lastSweep, now);
        foreach (var (id, entry) in entries)
            if (now - entry.LastUsed > Idle.TotalMilliseconds)
                entries.TryRemove(id, out _);
    }
}
