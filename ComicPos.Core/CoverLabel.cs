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

    // Ratio incentive covers (a store gets 1 per N copies ordered), from the
    // source's own words in CoverArtist: Lunar "INC 1:25 JAE LEE VAR", PRH
    // "RI (15) Haines". 2026-12-03: Sonic x Godzilla #5's 1:15 showed as
    // plain "Cover D". The letter stays underneath (holds/stock use it).
    private static readonly Regex Ratio = new(@"\b1\s*:\s*(?<n>\d{1,4})\b|\bRI\s*\((?<n>\d{1,4})\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex IncentiveWord = new(@"\b(?:RI|INCV?|INCENTIVE)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Null = not an incentive; 0 = incentive with no ratio given; else the N of 1:N.
    public static int? IncentiveRatio(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var m = Ratio.Match(text);
        if (m.Success) return int.Parse(m.Groups["n"].Value);
        return IncentiveWord.IsMatch(text) ? 0 : null;
    }

    public static bool IsIncentive(Cover cover) => IncentiveRatio(cover.CoverArtist) != null;

    public static string Of(Cover cover) => PrintingOf(cover.CoverArtist) switch
    {
        0 => "Reprint",
        1 => IncentiveRatio(cover.CoverArtist) switch
        {
            null => cover.CoverLetter == "A" ? "Cover A (main)" : $"Cover {cover.CoverLetter}",
            0 => "Incentive",
            var r => $"Incentive 1:{r}"
        },
        var n => $"Reprint #{n}"
    };

    // Display order: regular covers by letter, then incentives (lowest ratio
    // first), then reprints by printing.
    public static IEnumerable<Cover> Ordered(IEnumerable<Cover> covers) =>
        covers.OrderBy(c => IsReprint(c)).ThenBy(c => PrintingOf(c.CoverArtist))
            .ThenBy(c => IsIncentive(c)).ThenBy(c => IncentiveRatio(c.CoverArtist) ?? 0).ThenBy(c => c.CoverLetter);
}
