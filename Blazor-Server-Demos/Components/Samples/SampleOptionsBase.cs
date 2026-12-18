using Blazor.SampleBrowser.Components.Layout;
using Blazor.SampleBrowser.Services;
using Microsoft.AspNetCore.Components;

namespace Blazor.SampleBrowser.Components.Samples;

/// <summary>
/// A sample's Settings form (TypeScript <c>renderOptions</c>): drafts live here and reach the services only on Apply. Temperature and
/// Max output tokens are common to every sample; a sample adds its own fields through <see cref="Extra"/>.
/// </summary>
public abstract class SampleOptionsBase : ComponentBase
{
    [Inject] protected ModelOptions Options { get; set; } = default!;

    /// <summary>Set by the page: closes the Settings overlay after Apply.</summary>
    [CascadingParameter(Name = "SettingsApplied")] public Action? SettingsApplied { get; set; }

    protected void Refresh() { }

    protected FieldDraft Temperature { get; private set; } = default!;
    protected FieldDraft MaxTokens { get; private set; } = default!;
    protected string Status { get; private set; } = "";

    protected virtual IReadOnlyList<FieldDraft> Extra => [];
    /// <summary>Marks a problem on the sample's own drafts; true when they are all valid.</summary>
    protected virtual bool ValidateExtra() => true;
    protected virtual void CommitExtra() { }

    private IEnumerable<FieldDraft> All => Extra.Prepend(MaxTokens).Prepend(Temperature);
    protected bool Changed => All.Any(d => d.Changed);

    protected override void OnInitialized()
    {
        var now = Options.Current;
        Temperature = new(now.Temperature.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture),
            ModelOptions.Defaults.Temperature.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
        MaxTokens = new(now.MaxOutputTokens.ToString(System.Globalization.CultureInfo.InvariantCulture),
            ModelOptions.Defaults.MaxOutputTokens.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    protected void Reset()
    {
        foreach (var d in All) d.Reset();
        Status = "Defaults restored. Press Apply to use them.";
    }

    protected void Apply()
    {
        if (!Changed) return;
        foreach (var d in All) d.Error = null;
        var okExtra = ValidateExtra();
        Temperature.Error = ModelOptions.CheckTemperature(Temperature.Text)?.Message;
        MaxTokens.Error = ModelOptions.CheckMaxTokens(MaxTokens.Text)?.Message;
        if (!okExtra || Temperature.Error is not null || MaxTokens.Error is not null) { Status = ""; return; }
        Options.TrySet(Temperature.Text, MaxTokens.Text);
        CommitExtra();
        foreach (var d in All) d.MarkApplied();
        Status = "Applied. The next request uses these settings; the conversation is unchanged.";
        SettingsApplied?.Invoke();
    }

    protected static string Num(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
