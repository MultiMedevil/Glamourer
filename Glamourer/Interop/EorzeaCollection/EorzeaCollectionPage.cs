using System.Net;

namespace Glamourer.Interop.EorzeaCollection;

/// <summary> Utility to recognize links to glamours on Eorzea Collection and to split the page of a glamour into its visible texts. </summary>
/// <remarks>
///   This intentionally does not depend on the layout or the CSS classes of the website.
///   The visible texts are compared to item and dye names from the game data instead.
/// </remarks>
public static partial class EorzeaCollectionPage
{
    /// <summary> The symbols used as colored dots in front of dyes. </summary>
    private const string DyeMarkers = "⬤●•○◯⚫⚪◉";

    /// <summary> A single visible text on a page. </summary>
    /// <param name="Text"> The normalized text. </param>
    /// <param name="Marked"> Whether the text was preceded by a colored dot and thus denotes a dye channel. </param>
    public readonly record struct Line(string Text, bool Marked);

    /// <summary> Check whether a text consists only of a link to a glamour. </summary>
    /// <param name="text"> The text to check. </param>
    /// <param name="url"> The normalized address of the glamour. </param>
    /// <param name="name"> The name of the glamour as contained in the link, or empty if the link does not contain any. </param>
    public static bool TryParseUrl(string text, [NotNullWhen(true)] out Uri? url, out string name)
    {
        var match = UrlRegex().Match(text.Trim());
        if (!match.Success)
        {
            url  = null;
            name = string.Empty;
            return false;
        }

        var slug = match.Groups["slug"].Value;
        url = new Uri($"https://ffxiv.eorzeacollection.com/glamour/{match.Groups["id"].Value}{(slug.Length > 0 ? $"/{slug}" : string.Empty)}");
        // Slashes would be treated as folders by the design file system.
        name = Uri.UnescapeDataString(slug).Replace('-', ' ').Replace('/', ' ').Trim();
        name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
        return true;
    }

    /// <summary> Check whether a text could be the copied content or source of a page instead of an encoded design. </summary>
    public static bool IsPageText(string text)
    {
        var span = text.AsSpan().Trim();
        // JSON and Base64 are regular design data, even if they contain line breaks.
        return span.Length > 0 && span[0] is not '{' && span.Contains('\n') && span.ContainsAnyExcept(Base64Characters);
    }

    /// <summary> Split either the source code or the copied text of a page into its visible texts in order. </summary>
    public static List<Line> GetLines(string page)
    {
        if (page.Contains("<html", StringComparison.OrdinalIgnoreCase))
        {
            page = InvisibleRegex().Replace(page, "\n");
            page = TagRegex().Replace(page, "\n");
            page = WebUtility.HtmlDecode(page);
        }

        var ret    = new List<Line>();
        var marked = false;
        foreach (var part in PartRegex().EnumerateMatches(page))
        {
            var text = page.AsSpan(part.Index, part.Length);
            if (DyeMarkers.Contains(text[0]))
            {
                marked = true;
                continue;
            }

            var normalized = Normalize(text.ToString());
            if (normalized.Length is 0)
                continue;

            ret.Add(new Line(normalized, marked));
            marked = false;
        }

        return ret;
    }

    /// <summary> Unify different kinds of whitespace and apostrophes and remove invisible symbols. </summary>
    public static string Normalize(string text)
        => WhitespaceRegex().Replace(text.Replace("\u00AD", string.Empty).Replace("\u200B", string.Empty).Replace('\u2019', '\''), " ").Trim();

    /// <summary> Malformed pages could otherwise take very long to parse. </summary>
    private const int RegexTimeout = 2000;

    private static readonly System.Buffers.SearchValues<char> Base64Characters =
        System.Buffers.SearchValues.Create("ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/= \t\r\n");

    [GeneratedRegex(@"^(?:https?://)?(?:www\.)?ffxiv\.eorzeacollection\.com/glamour/(?<id>\d+)(?:/(?<slug>[^/?#\s]*))?/?(?:[?#]\S*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex UrlRegex();

    [GeneratedRegex(@"<!--.*?-->|<(?<tag>script|style|title|noscript|template)\b.*?</\k<tag>\s*>",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline, RegexTimeout)]
    private static partial Regex InvisibleRegex();

    [GeneratedRegex("""<[a-z/!?](?>[^"'>]+|"[^"]*"|'[^']*')*>""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, RegexTimeout)]
    private static partial Regex TagRegex();

    [GeneratedRegex($@"[{DyeMarkers}]|[^\r\n\t{DyeMarkers}]+", RegexOptions.CultureInvariant)]
    private static partial Regex PartRegex();

    [GeneratedRegex(@"\s+", RegexOptions.CultureInvariant)]
    private static partial Regex WhitespaceRegex();
}
