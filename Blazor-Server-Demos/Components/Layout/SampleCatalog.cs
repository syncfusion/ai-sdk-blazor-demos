namespace Blazor.SampleBrowser.Components.Layout;

public sealed record SampleInfo(string Id, string Icon, string Tag, string Title, string Description);

/// <summary>The six samples, with the ids, tags, titles and descriptions of the TypeScript <c>samples.ts</c>.</summary>
public static class SampleCatalog
{
    public static readonly IReadOnlyList<SampleInfo> All =
    [
        new("ai-workflow", "<rect x=\"3\" y=\"3\" width=\"6\" height=\"6\" rx=\"1\"/><rect x=\"15\" y=\"3\" width=\"6\" height=\"6\" rx=\"1\"/><rect x=\"9\" y=\"15\" width=\"6\" height=\"6\" rx=\"1\"/><path d=\"M6 9v3h12V9M12 12v3\"/>", "End-to-end flow", "All functionalities", "Follow a request from prompt to tool approval to the final AI response."),
        new("generation", "<path d=\"M4 7h10M4 12h14M4 17h10M17 15l3 2-3 2\"/>", "Incremental tokens", "Generation and streaming", "Watch a response stream in as it is generated, and stop it at any time."),
        new("tools-approval", "<path d=\"M12 3l8 3v6c0 5-3.500 8-8 9-4.500-1-8-4-8-9V6z\"/><path d=\"M8.500 12l2.500 2.500L16 9.500\"/>", "Human-in-the-loop", "Tool calling, authorization, and approval", "See how the SDK checks permissions and asks for your approval before a tool runs."),
        new("models-fallback", "<path d=\"M4 8h14l-3-3M20 16H6l3 3\"/>", "Resilient routing", "Providers, model switching, and fallback", "Choose a primary and a fallback model, and see which provider answers when the primary fails."),
        new("structured-output", "<path d=\"M8 4c-2 0-3 1-3 3v2c0 1.500-1 3-2 3 1 0 2 1.500 2 3v2c0 2 1 3 3 3M16 4c2 0 3 1 3 3v2c0 1.500 1 3 2 3-1 0-2 1.500-2 3v2c0 2-1 3-3 3\"/>", "Schema validation", "Structured output", "Generate a schema-validated result and inspect its fields and raw JSON."),
        new("diagnostics", "<path d=\"M3 12h4l3-8 4 16 3-8h4\"/>", "Telemetry and evaluation", "Observability and evaluation", "Send a prompt, then inspect the run: timeline, tokens, cost, and evaluation tests.")
    ];

    public static SampleInfo? Find(string? id) => All.FirstOrDefault(s => s.Id == id);
}

public sealed record TabInfo(string Id, string Label);

/// <summary>Tabs per sample and the route rules: <c>/{sample}</c> opens its first tab (<see cref="First"/>), an unknown tab goes back to it.</summary>
public static class SampleTabs
{
    private static readonly TabInfo[] Standard = [new("demo", "Demo"), new("code", "Code"), new("api", "API"), new("options", "Options")];
    private static readonly TabInfo[] Workflow =
        [new("app", "App"), new("assistant", "Assistant"), new("timeline", "Run Timeline"), new("code", "Code"), new("api", "API"), new("options", "Options")];

    public static IReadOnlyList<TabInfo> For(string sampleId) => sampleId == "ai-workflow" ? Workflow : Standard;

    /// <summary>The tab a sample opens on: the Assistant for All functionalities (as the other platforms), the Demo elsewhere.</summary>
    public static string First(string sampleId) => sampleId == "ai-workflow" ? "assistant" : For(sampleId)[0].Id;

    /// <summary>The tab to show, and the route to redirect to when the requested tab does not exist (null when no redirect is needed).</summary>
    public static (string TabId, string? RedirectTo) Resolve(string sampleId, string? requestedTab)
    {
        var tabs = For(sampleId);
        if (requestedTab is null) return (First(sampleId), null);
        return tabs.Any(t => t.Id == requestedTab) ? (requestedTab, null) : (First(sampleId), $"/{sampleId}");
    }
}
