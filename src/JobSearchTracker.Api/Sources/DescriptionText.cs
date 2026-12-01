using System.Net;
using System.Text.RegularExpressions;

namespace JobSearchTracker.Api.Sources;

/// <summary>Turns a provider's HTML job description into bounded plain text. The raw HTML is never kept (S2.1 D2).</summary>
public static partial class DescriptionText
{
    [GeneratedRegex(@"(?is)<(script|style)\b.*?</\1\s*>")]
    private static partial Regex ScriptOrStyle();

    [GeneratedRegex(@"(?i)<\s*(?:br|/p|/div|/li|/ul|/ol|/h[1-6]|/tr)\b[^>]*>")]
    private static partial Regex BlockBreak();

    [GeneratedRegex(@"<[^>]*>")]
    private static partial Regex AnyTag();

    [GeneratedRegex(@"[ \t\u00A0]+")]
    private static partial Regex Spaces();

    [GeneratedRegex(@"\s*\n\s*")]
    private static partial Regex LineBreaks();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    /// <summary>
    /// Greenhouse returns the description as HTML that is itself entity-escaped. Decode once, drop scripts and styles, turn block
    /// ends into line breaks, remove the remaining tags, decode again, tidy whitespace and cut at <paramref name="maxLength"/>.
    /// Returns null for an empty result.
    /// </summary>
    public static string? FromHtml(string? html, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return null;
        }

        var text = WebUtility.HtmlDecode(html);
        text = ScriptOrStyle().Replace(text, " ");
        text = BlockBreak().Replace(text, "\n");
        text = AnyTag().Replace(text, " ");
        text = WebUtility.HtmlDecode(text);
        text = Spaces().Replace(text, " ");
        text = LineBreaks().Replace(text, "\n");
        text = BlankLines().Replace(text, "\n\n").Trim();
        if (text.Length == 0)
        {
            return null;
        }

        return text.Length <= maxLength ? text : text[..maxLength];
    }
}
