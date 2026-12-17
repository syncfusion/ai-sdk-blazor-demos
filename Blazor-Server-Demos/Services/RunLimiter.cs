namespace Blazor.SampleBrowser.Services;

/// <summary>Limits of one session: how many runs may be live at once and how many may start per minute (appsettings <c>SampleBrowser</c>).</summary>
public sealed record RunLimits(int MaxConcurrentRuns = 2, int MaxRunsPerMinute = 30)
{
    public static RunLimits From(IConfiguration configuration)
    {
        var section = configuration.GetSection("SampleBrowser");
        return new RunLimits(
            section.GetValue("MaxConcurrentRunsPerSession", 2),
            section.GetValue("MaxRunsPerMinutePerSession", 30));
    }
}

/// <summary>
/// Keeps one session from using up the server's provider credits. One instance per session (scoped service); the clock is a parameter
/// so the minute window can be tested.
/// </summary>
public sealed class RunLimiter(RunLimits limits, Func<DateTimeOffset>? clock = null)
{
    public const string TooManyRuns = "Too many runs are active. Wait for one to finish.";
    public const string TooFast = "Too many requests. Try again in a moment.";

    private readonly object gate = new();
    private readonly Queue<DateTimeOffset> starts = new();
    private readonly Func<DateTimeOffset> now = clock ?? (() => DateTimeOffset.UtcNow);
    private int active;

    public RunLimiter(IConfiguration configuration) : this(RunLimits.From(configuration)) { }

    /// <summary>Takes a run slot. Returns null and the reason in <paramref name="denied"/> when a limit is reached; dispose the lease when the run ends.</summary>
    public IDisposable? TryStart(out string? denied)
    {
        lock (gate)
        {
            var t = now();
            while (starts.Count > 0 && t - starts.Peek() >= TimeSpan.FromMinutes(1))
                starts.Dequeue();
            if (active >= limits.MaxConcurrentRuns) { denied = TooManyRuns; return null; }
            if (starts.Count >= limits.MaxRunsPerMinute) { denied = TooFast; return null; }
            starts.Enqueue(t);
            active++;
            denied = null;
            return new Lease(this);
        }
    }

    private void Release() { lock (gate) active--; }

    private sealed class Lease(RunLimiter owner) : IDisposable
    {
        private int released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) owner.Release();
        }
    }
}

/// <summary>The same-origin rule of the AI endpoints: a browser request whose <c>Origin</c> host differs from the request host is refused.</summary>
public static class SameOrigin
{
    public static bool IsAllowed(string? origin, string requestHost)
    {
        if (string.IsNullOrEmpty(origin)) return true;
        return Uri.TryCreate(origin, UriKind.Absolute, out var uri) &&
               string.Equals(uri.Authority, requestHost, StringComparison.OrdinalIgnoreCase);
    }
}
