using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services;

/// <summary>One error vocabulary for every provider: the raw text only picks a fixed sentence and is never shown.</summary>
public static class ErrorText
{
    /// <summary>
    /// Reasoning models (gpt-5, o-series) accept only the default temperature, so the run is retried once without ours. The .NET SDK
    /// reports a rejected request as "HTTP 400" without the provider's text, so a 400 before any output counts as the rejection (the
    /// TypeScript proxy matches the provider's wording); a provider that does quote it is matched too.
    /// </summary>
    public static bool RejectsTemperature(string raw) =>
        Regex.IsMatch(raw, @"HTTP 400\b") ||
        (Regex.IsMatch(raw, "temperature", RegexOptions.IgnoreCase) && Regex.IsMatch(raw, "unsupported|not support", RegexOptions.IgnoreCase));

    public static string Describe(string raw) =>
        Regex.IsMatch(raw, "timeout|timed out", RegexOptions.IgnoreCase) ? "That took too long. Please try again."
        : Regex.IsMatch(raw, @"\b429\b|rate.?limit|too many requests|quota|throttl", RegexOptions.IgnoreCase) ? "Provider temporarily throttled the request."
        : Regex.IsMatch(raw, @"\b40[13]\b|unauthori[sz]ed|forbidden|api key|credential|authenticat", RegexOptions.IgnoreCase) ? "Authentication failed."
        : Regex.IsMatch(raw, @"\b400\b|invalid|bad request|schema", RegexOptions.IgnoreCase) ? "The provider rejected the request. Try again or change the settings."
        : Regex.IsMatch(raw, @"network|fetch|ECONN|ENOTFOUND|\b50[0-9]\b|overloaded|unavailable|unreachable", RegexOptions.IgnoreCase) ? "Provider currently unavailable."
        : "The request failed. Please try again.";
}
