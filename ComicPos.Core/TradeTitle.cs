using System.Text.RegularExpressions;

namespace ComicPos.Core;

// How a series name is SHOWN: "PHANTOM ROAD TP VOL 03 (MR)" reads as
// "PHANTOM ROAD Vol. 3 (MR)" with a "Trade Paperback" badge (2026-12-03: the
// store didn't want TP/HC in titles). Display only - Series.Name itself is
// never rewritten, because the TP/HC in it is what keeps a paperback and a
// hardcover of the same book apart when imports match and when the
// duplicate-series merger runs (see SeriesNameKey).
public static class TradeTitle
{
    // Lunar's ordering notes, not part of the title.
    private static readonly Regex Notes = new(@"\((?:NET|Previously on FOC[^)]*|C:[^)]*)\)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    // "TP DIRECT MARKET EXCLUSIVE MARK ENGLERT CVR" - which cover of a trade is
    // ordered. Up to three words before CVR are the artist; never eat the format
    // or a volume number ("TP VOL 02 MARK ENGLERT CVR").
    private static readonly Regex CoverTag = new(@"(?:\s+DIRECT MARKET EXCLUSIVE)?(?:\s+(?!(?:TP|TPB|HC|SC|GN|OGN|VOL|\d+)\b)[^\s()]+){0,3}\s+CVR\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Deluxe = new(@"\bDLX\s+ED(?:ITION)?\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Volume = new(@"\bVOL\.?\s+0*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex Spaces = new(@"\s{2,}", RegexOptions.Compiled);

    // Checked in order: a "OGN HC" is a hardcover first.
    private static readonly (Regex Token, string Format)[] Formats =
    {
        (new(@"\bHC\b", RegexOptions.Compiled), "Hardcover"),
        (new(@"\bTPB?\b", RegexOptions.Compiled), "Trade Paperback"),
        (new(@"\bSC\b", RegexOptions.Compiled), "Softcover"),
        (new(@"\bO?GN\b", RegexOptions.Compiled), "Graphic Novel"),
        (new(@"\bBOX SET\b", RegexOptions.Compiled), "Box Set"),
    };

    public static (string Title, string? Format) Split(string name)
    {
        var t = Notes.Replace(name, " ");
        t = CoverTag.Replace(t, " ");
        t = Deluxe.Replace(t, m => char.IsUpper(m.Value[1]) ? "DELUXE EDITION" : "Deluxe Edition");

        string? format = null;
        foreach (var (token, label) in Formats)
        {
            // Case-sensitive on purpose: "TP"/"HC" are Lunar's upper-case codes;
            // a title word like "Gn" or "Sc" in a mixed-case PRH name is left alone.
            if (!token.IsMatch(t)) continue;
            format ??= label;
            t = token.Replace(t, " ");
        }

        t = Volume.Replace(t, m => $"Vol. {m.Groups[1].Value}");
        t = Spaces.Replace(t, " ").Trim();
        return (t.Length == 0 ? name.Trim() : t, format);
    }

    // Editions that get their own slot on a series page instead of sitting with
    // that volume's paperback/hardcover. "ABSOLUTE EDITION" only: "Absolute
    // Superman" is a series name.
    private static readonly Regex Edition = new(@"\b(OMNIBUS|ABSOLUTE EDITION|COMPENDIUM|DELUXE EDITION|COMPACT|EPIC COLLECTION|COMPLETE COLLECTION|ULTIMATE COLLECTION|MODERN ERA EPIC|LIBRARY EDITION|ARTIST'?S? EDITION|GALLERY EDITION|TREASURY|BOX SET)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex VolumeNumber = new(@"\b(?:VOL\.?|VOLUME|BOOK)\s*0*(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // Which slot a collected edition goes in on its series page: Lunar's "ABSOLUTE
    // SUPERMAN TP VOL 01 ..." and PRH's "Absolute Superman Vol. 1: Last Dust of
    // Krypton" (the hardcover) are one slot; "... Omnibus Vol. 1" is its own.
    public static string GroupKey(string name)
    {
        var (title, _) = Split(name);
        var edition = Edition.Match(title) is { Success: true } e ? e.Value.ToUpperInvariant() : "";
        return VolumeNumber.Match(title) is { Success: true } v
            ? $"{edition}|vol {v.Groups[1].Value}"
            : $"{edition}|{Regex.Replace(title.ToUpperInvariant(), "[^A-Z0-9]", "")}";
    }

    // For plain text (receipts, tooltips, popup titles): "Title (Hardcover)".
    public static string Plain(string name)
    {
        var (title, format) = Split(name);
        return format == null ? title : $"{title} ({format})";
    }
}
