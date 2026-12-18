using System.Globalization;

namespace Blazor.SampleBrowser.Components.Layout;

/// <summary>
/// One Settings field before Apply. <c>Text</c> follows every keystroke; <c>Bound</c> is what the control shows and changes only on a
/// commit (blur, Enter, spin, Reset), so typing is never rewritten under the cursor.
/// </summary>
public sealed class FieldDraft(string applied, string defaultText)
{
    public string Text { get; set; } = applied;
    public string Bound { get; private set; } = applied;
    public string Applied { get; private set; } = applied;
    public string Default { get; } = defaultText;
    public string? Error { get; set; }

    public bool Changed => !Same(Text, Applied);

    public void Set(string? value) => Text = Bound = value ?? "";
    public void Reset() { Set(Default); Error = null; }
    public void MarkApplied() => Applied = Text;

    private static bool Same(string a, string b) =>
        double.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
        && double.TryParse(b, NumberStyles.Float, CultureInfo.InvariantCulture, out var y) ? x == y : a == b;
}
