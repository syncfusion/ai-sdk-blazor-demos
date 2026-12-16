using System.Text.RegularExpressions;
using Syncfusion.AI.Contract;
using Syncfusion.AI.Diagnostics;

namespace Blazor.SampleBrowser.Services;

/// <summary>
/// Cost: the SDK's <see cref="SfOtelExporter"/> turns token counts into US dollars from a pricing table. The prices are
/// sample values per million tokens (input, output), keyed by the model name the picker shows; use your contract prices.
/// A model that is not listed has no cost: the page shows "n/a", never zero.
/// </summary>
public static partial class ObsCost
{
    private static readonly (string Id, decimal In, decimal Out)[] Prices =
    [
        ("gpt-4o", 2.5m, 10m), ("gpt-4o-mini", 0.15m, 0.6m), ("gpt-4.1", 2m, 8m), ("gpt-4.1-mini", 0.4m, 1.6m),
        ("gpt-5", 1.25m, 10m), ("gpt-5-mini", 0.25m, 2m), ("gpt-5-nano", 0.05m, 0.4m),
        ("Claude Sonnet 5.5", 3m, 15m), ("claude-sonnet-5-5", 3m, 15m), ("Claude Sonnet 4.6", 3m, 15m), ("claude-sonnet-4-6", 3m, 15m),
        ("claude-haiku-5-5", 1m, 5m), ("claude-opus-5-5", 5m, 25m), ("Gemini 3.8 Flash", 0.3m, 2.5m), ("gemini-3.8-flash", 0.3m, 2.5m)
    ];

    private static readonly Dictionary<string, ModelPricingTable> Pricing =
        Prices.ToDictionary(p => p.Id, p => new ModelPricingTable(p.Id, p.In, p.Out), StringComparer.OrdinalIgnoreCase);

    private static decimal? Price(string? model, ModelTokenCounts? counts) =>
        model is not null && Pricing.TryGetValue(model, out var table) ? table.EstimateCostUsd(counts) : null;

    /// <summary>Cost of one model call. A dated id such as <c>gpt-5-mini-2025-08-07</c> is priced as its base model.</summary>
    public static decimal? Estimate(string? model, ModelTokenCounts? counts) =>
        Price(model, counts)
        ?? Price(model is null ? null : DatedSuffix().Replace(model, ""), counts);

    /// <summary>Cost of a run: each model call priced by its own model id, the connection's model name when the call has none. Null when nothing is priced.</summary>
    public static decimal? OfRun(RunRecord record, string fallbackModel)
    {
        decimal? total = null;
        foreach (var span in record.Spans.Where(s => s.Kind == RunSpanKind.Model))
            if (Estimate(string.IsNullOrEmpty(span.ModelId) ? fallbackModel : span.ModelId, span.TokenCounts) is { } cost)
                total = (total ?? 0) + cost;
        return total;
    }

    [GeneratedRegex(@"-\d{4}-\d{2}-\d{2}$")]
    private static partial Regex DatedSuffix();
}
