using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Blazor.SampleBrowser.Services;

/// <summary>
/// Small Markdown renderer for model answers (headings, lists, tables, fenced code, bold, inline code). Every piece of text is
/// HTML-encoded before any tag is added, so model output is never interpreted as HTML (TypeScript <c>answer-render.ts</c> builds DOM text nodes).
/// </summary>
public static partial class MarkdownLite
{
    public static string ToHtml(string? markdown)
    {
        if (string.IsNullOrWhiteSpace(markdown)) return "";
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var html = new StringBuilder();
        string? list = null;
        void CloseList() { if (list is not null) { html.Append("</").Append(list).Append('>'); list = null; } }

        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i];
            if (line.TrimStart().StartsWith("```", StringComparison.Ordinal))
            {
                CloseList();
                var code = new StringBuilder();
                for (i++; i < lines.Length && !lines[i].TrimStart().StartsWith("```", StringComparison.Ordinal); i++) code.AppendLine(lines[i]);
                html.Append("<pre class=\"sb-md-code\"><code>").Append(WebUtility.HtmlEncode(code.ToString().TrimEnd('\n', '\r'))).Append("</code></pre>");
                continue;
            }
            if (IsTableRow(line) && i + 1 < lines.Length && TableSeparator().IsMatch(lines[i + 1]))
            {
                CloseList();
                html.Append("<table class=\"sb-md-table\"><thead><tr>");
                foreach (var cell in Cells(line)) html.Append("<th>").Append(Inline(cell)).Append("</th>");
                html.Append("</tr></thead><tbody>");
                for (i += 2; i < lines.Length && IsTableRow(lines[i]); i++)
                {
                    html.Append("<tr>");
                    foreach (var cell in Cells(lines[i])) html.Append("<td>").Append(Inline(cell)).Append("</td>");
                    html.Append("</tr>");
                }
                i--;
                html.Append("</tbody></table>");
                continue;
            }
            var heading = Heading().Match(line);
            if (heading.Success)
            {
                CloseList();
                var level = Math.Min(heading.Groups[1].Length + 2, 6);
                html.Append($"<h{level}>").Append(Inline(heading.Groups[2].Value)).Append($"</h{level}>");
                continue;
            }
            var bullet = Bullet().Match(line);
            var number = Numbered().Match(line);
            if (bullet.Success || number.Success)
            {
                var kind = bullet.Success ? "ul" : "ol";
                if (list != kind) { CloseList(); html.Append('<').Append(kind).Append('>'); list = kind; }
                html.Append("<li>").Append(Inline((bullet.Success ? bullet : number).Groups[1].Value)).Append("</li>");
                continue;
            }
            CloseList();
            if (line.Trim().Length > 0) html.Append("<p>").Append(Inline(line)).Append("</p>");
        }
        CloseList();
        return html.ToString();
    }

    private static bool IsTableRow(string line) => line.Contains('|') && line.Trim().Length > 1;

    private static IEnumerable<string> Cells(string line) => line.Trim().Trim('|').Split('|').Select(c => c.Trim());

    private static string Inline(string text)
    {
        var encoded = WebUtility.HtmlEncode(text);
        encoded = InlineCode().Replace(encoded, "<code>$1</code>");
        return Bold().Replace(encoded, "<strong>$1</strong>");
    }

    [GeneratedRegex(@"^\s*\|?\s*:?-{3,}:?\s*(\|\s*:?-{3,}:?\s*)*\|?\s*$")] private static partial Regex TableSeparator();
    [GeneratedRegex(@"^(#{1,4})\s+(.*)$")] private static partial Regex Heading();
    [GeneratedRegex(@"^\s*[-*]\s+(.*)$")] private static partial Regex Bullet();
    [GeneratedRegex(@"^\s*\d+[.)]\s+(.*)$")] private static partial Regex Numbered();
    [GeneratedRegex(@"`([^`]+)`")] private static partial Regex InlineCode();
    [GeneratedRegex(@"\*\*([^*]+)\*\*")] private static partial Regex Bold();
}
