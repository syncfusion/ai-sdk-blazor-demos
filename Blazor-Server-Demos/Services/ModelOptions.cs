using System.Globalization;

namespace Blazor.SampleBrowser.Services;

/// <summary>The two generation settings shared by every sample (TypeScript <c>MODEL_OPTION_LIMITS</c>).</summary>
public sealed record ModelOptionValues(double Temperature, int MaxOutputTokens);

/// <summary>Why a setting was rejected, with the field it belongs to.</summary>
public sealed record OptionProblem(string Field, string Message);

/// <summary>
/// Temperature and max-output-token settings of the circuit. Values outside the TypeScript ranges are rejected with
/// the TypeScript message and the previous value is kept.
/// </summary>
public sealed class ModelOptions
{
    public const double TemperatureMin = 0, TemperatureMax = 2, TemperatureStep = 0.1;
    public const int MaxTokensMin = 64, MaxTokensMax = 16384, MaxTokensStep = 64;
    public static readonly ModelOptionValues Defaults = new(0.2, 2048);

    public ModelOptionValues Current { get; private set; } = Defaults;

    /// <summary>"stream" or "buffered": the Generation sample's Response mode option.</summary>
    public string ResponseMode { get; set; } = "stream";

    public event Action? Changed;

    /// <summary>A saved value outside its range is replaced by the default.</summary>
    public static ModelOptionValues Sanitize(double? temperature, int? maxOutputTokens) => new(
        temperature is >= TemperatureMin and <= TemperatureMax ? temperature.Value : Defaults.Temperature,
        maxOutputTokens is >= MaxTokensMin and <= MaxTokensMax ? maxOutputTokens.Value : Defaults.MaxOutputTokens);

    public static OptionProblem? CheckTemperature(string? text) =>
        TryTemperature(text, out _) ? null : new("temperature", $"Enter a number from {TemperatureMin} to {TemperatureMax}.");

    public static OptionProblem? CheckMaxTokens(string? text) =>
        TryMaxTokens(text, out _) ? null : new("maxOutputTokens", $"Enter a number from {MaxTokensMin} to {MaxTokensMax}.");

    private static bool TryTemperature(string? text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
        && double.IsFinite(value) && value is >= TemperatureMin and <= TemperatureMax;

    private static bool TryMaxTokens(string? text, out int value) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out value) && value is >= MaxTokensMin and <= MaxTokensMax;

    /// <summary>Applies both values when both are in range; otherwise returns the problems and changes nothing.</summary>
    public IReadOnlyList<OptionProblem> TrySet(string? temperature, string? maxOutputTokens)
    {
        var problems = new List<OptionProblem>();
        if (CheckTemperature(temperature) is { } t) problems.Add(t);
        if (CheckMaxTokens(maxOutputTokens) is { } m) problems.Add(m);
        if (problems.Count > 0) return problems;
        TryTemperature(temperature, out var tv);
        TryMaxTokens(maxOutputTokens, out var mv);
        var next = new ModelOptionValues(Math.Round(tv, 1), mv);
        if (next != Current)
        {
            Current = next;
            Changed?.Invoke();
        }
        return problems;
    }
}
