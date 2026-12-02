using System.Text.RegularExpressions;
using ComicPos.Core.Models;

namespace ComicPos.Core;

// What a cover is called on screen. A reprint is filed as one more cover
// letter on its issue (so holds/pull lists/stock keep working by letter), but
// it is NOT a variant: "Absolute Batman #1 T" was really the Twelfth Printing.
// The printing is read only from the source's own words (Lunar "2ND PTG",
// PRH "Second Printing", "(4th & Final Printing)") kept in CoverArtist -
// never from the barcode, whose last digit is a cover number on DC books.
public static class CoverLabel
{
    private static readonly string[] Ordinals =
    {
        "first", "second", "third", "fourth", "fifth", "sixth",
        "seventh", "eighth", "ninth", "tenth", "eleventh", "twelfth"
    };

    private static readonly Regex Numbered = new(
        @"\b(?:(?<n>\d{1,2})(?:st|nd|rd|th)|(?<w>" + string.Join("|", Ordinals) + @"))\s+(?:&\s*final\s+)?(?:printing|print|ptg)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "New Printing", "Final Printing", "(2025 REPRINT)": a reprint, number not given.
    private static readonly Regex Unnumbered = new(@"\b(?:new|final)\s+(?:printing|ptg)\b|\breprint\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Printing number from the label: 1 = first printing / not a reprint,
    // 0 = a reprint whose number the source didn't give.
    public static int PrintingOf(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return 1;
        var m = Numbered.Match(text);
        if (m.Success)
            return m.Groups["n"].Success
                ? int.Parse(m.Groups["n"].Value)
                : Array.IndexOf(Ordinals, m.Groups["w"].Value.ToLowerInvariant()) + 1;
        return Unnumbered.IsMatch(text) ? 0 : 1;
    }

    public static bool IsReprint(Cover cover) => PrintingOf(cover.CoverArtist) != 1;

    public static string Of(Cover cover) => PrintingOf(cover.CoverArtist) switch
    {
        0 => "Reprint",
        1 => cover.CoverLetter == "A" ? "Cover A (main)" : $"Cover {cover.CoverLetter}",
        var n => $"Reprint #{n}"
    };

    // Covers in display order: first-printing covers by letter, then reprints by printing.
    public static IEnumerable<Cover> Ordered(IEnumerable<Cover> covers) =>
        covers.OrderBy(c => IsReprint(c)).ThenBy(c => PrintingOf(c.CoverArtist)).ThenBy(c => c.CoverLetter);
}
