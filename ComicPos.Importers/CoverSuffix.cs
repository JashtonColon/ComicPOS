using System.Text.RegularExpressions;

namespace ComicPos.Importers;

// Splits a cover marker off a title that has NO "#N" - one-shots and
// collected editions. Both title parsers used to put the whole "#N"-less
// title straight into SeriesName, so "Godzilla Rivals Vs. Gigan Variant A
// (Su)" and "... CVR B (artist)" each became their own one-issue Series
// instead of covers A/B on one issue (281 series found after the
// 2026-11-27 full PRH history fetch). Shared by LunarTitleParser,
// PrhTitleParser and AutoFetchService.RepairCoverSuffixSeries so the
// import fix and the cleanup of old rows can never disagree.
//
// Accepts all three spellings seen in real feeds: Lunar "CVR A",
// PRH/Marvel "Cover A", IDW "Variant A". Only a single letter counts, so
// "... Omnibus Greg Capullo Cover [DM Only]" is left alone.
public static class CoverSuffix
{
    private static readonly Regex Marker = new(@"\b(?:CVR|Cover|Variant)\s+([A-Za-z])\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // "Godzilla Rivals Vs. Gigan Variant A (Su)" -> ("Godzilla Rivals Vs. Gigan", "A", "(Su)").
    // False when there's no marker, or nothing in front of it to be a name.
    public static bool TrySplit(string title, out string name, out string letter, out string rest)
    {
        name = title; letter = "A"; rest = "";
        var m = Marker.Match(title);
        if (!m.Success) return false;

        // Trim a "(" left behind by "(CVR A)" and its matching ")" after it.
        // Collapse first: real titles carry non-breaking spaces ("SpaceGodzilla Cover A").
        var before = Regex.Replace(title.Substring(0, m.Index), @"\s+", " ").TrimEnd(' ', '(', ':', '-', ',');
        if (before.Length == 0) return false;

        name = before;
        letter = m.Groups[1].Value.ToUpperInvariant();
        rest = Regex.Replace(title.Substring(m.Index + m.Length), @"^\s*\)", "").Trim(' ', '-', ',');
        return true;
    }
}
