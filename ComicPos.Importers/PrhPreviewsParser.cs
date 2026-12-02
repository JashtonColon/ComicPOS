using System.Globalization;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace ComicPos.Importers;

// One single issue as a PRH publisher PDF solicits it (no barcode printed).
public record PreviewsEntry(
    string SeriesName, float IssueNumber, int? OfCount, int Page,
    string? Writers, string? Artists, string? CoverArtist, decimal? Price, string? Description);

// A solicitation that prints its own barcode (IDW, Dark Horse): "UPC: 76156801438900211".
// The barcode already says the series (first 12 digits) and the issue (next 3).
// ShipDate: the printed on-sale date - a whole month ("OCTOBER 2025") when
// ExactDay is false, a real day ("Oct 15, 2025") when true.
public record UpcListing(string Upc, string? Title, int Page, decimal? Price, DateOnly? ShipDate, bool ExactDay,
    string? Writers, string? Description);

public record PreviewsPdf(List<PreviewsEntry> Entries, List<UpcListing> Listings);

// Reads PRH's monthly Marvel Previews PDF (prhcomics.com/catalog/category/
// marvel-catalogs). Added 2026-12-01: the monthly catalog XLSX only started
// listing single issues around 2026-03, but these PDFs list every single
// issue back to 2023. It's a designed magazine, not a data sheet - no
// barcodes (bar a few "ORDER USING" specials) and no week-exact dates -
// so this only reads what a page states plainly: the "TITLE #N (OF M)"
// header, the "(W)/(A)" credits line under it, "COVER BY ...", and the
// "...$4.99" price. Barcodes are confirmed elsewhere (PRH's image server),
// never invented here.
public static class PrhPreviewsParser
{
    // "AMAZING SPIDER-MAN #5", "GWENPOOL #2 (OF 5)", "X-MEN #18.1"
    private static readonly Regex Header = new(
        @"^(?<name>[A-Z0-9][A-Z0-9 '’:&!.,/+\-()]*?[A-Z0-9!)])\s+#(?<num>\d{1,4}(?:\.\d)?)(?:\s+\(OF\s+(?<of>\d+)\))?\s*$",
        RegexOptions.Compiled);
    // "32 PGS./RATED T …$4.99" (Marvel) or a bare "$5.99" line (BOOM!).
    private static readonly Regex Price = new(@"PGS\..*?\$(?<p>\d+\.\d\d)|^\$(?<p>\d+\.\d\d)$", RegexOptions.Compiled);
    private static readonly Regex CoverBy = new(@"(?:^|•)\s*COVER BY (?<a>[^•]+)", RegexOptions.Compiled);
    // A "collecting X #1-5" trade or a "variant cover for X #33" caption isn't a solicitation.
    private static readonly Regex NotAnIssue = new(@"\b(?:TPB|HC|OMNIBUS|GN|POSTER|VARIANT COVER FOR|COLLECTING|FACSIMILE EDITION|INTERIOR ART|ART FROM|PREVIEW OF)\b", RegexOptions.Compiled);

    public static PreviewsPdf Parse(string pdfPath)
    {
        using var doc = PdfDocument.Open(pdfPath);
        var pages = doc.GetPages().Select(p => (p.Number, Text: ContentOrderTextExtractor.GetText(p))).ToList();
        var listings = ParseUpcListings(pages);
        // A book with a printed barcode is taken from that; the header reader
        // only covers what the barcode reader didn't.
        var withUpc = listings.Select(l => (l.Page, Issue: float.Parse(l.Upc.Substring(12, 3), CultureInfo.InvariantCulture))).ToHashSet();
        var entries = ParsePages(pages).Where(e => !withUpc.Contains((e.Page, e.IssueNumber))).ToList();
        return new PreviewsPdf(entries, listings);
    }

    private static readonly Regex UpcLine = new(@"(?:\bUPC:?\s*|^)(?<u>\d{17})\b", RegexOptions.Compiled);
    // "32 Pages • $4.99 • OCTOBER 2025" (IDW) / "32pgs • $4.99 • Oct 15, 2025" (Dark Horse)
    private static readonly Regex InfoLine = new(
        @"\$(?<p>\d+\.\d\d)\s*•\s*(?<m>[A-Za-z]{3,9})\.?\s+(?:(?<d>\d{1,2}),\s*)?(?<y>\d{4})", RegexOptions.Compiled);
    private static readonly Regex Writer = new(@"(?<n>[A-Z][^()]*?)\s*\(W\)", RegexOptions.Compiled);

    public static List<UpcListing> ParseUpcListings(IEnumerable<(int Number, string Text)> pages)
    {
        var found = new Dictionary<string, UpcListing>();
        foreach (var (number, text) in pages)
        {
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            for (var i = 0; i < lines.Count; i++)
            {
                var m = UpcLine.Match(lines[i]);
                if (!m.Success) continue;
                var upc = m.Groups["u"].Value;
                if (found.ContainsKey(upc)) continue;
                var issue = int.Parse(upc.Substring(12, 3), CultureInfo.InvariantCulture);

                Match? info = null;
                for (var k = i; k >= Math.Max(0, i - 3) && info is not { Success: true }; k--) info = InfoLine.Match(lines[k]);
                decimal? price = info is { Success: true } ? decimal.Parse(info.Groups["p"].Value, CultureInfo.InvariantCulture) : null;
                DateOnly? ship = null; var exact = false;
                if (info is { Success: true } && MonthOf(info.Groups["m"].Value) is int month)
                {
                    var year = int.Parse(info.Groups["y"].Value, CultureInfo.InvariantCulture);
                    exact = info.Groups["d"].Success;
                    var day = exact ? int.Parse(info.Groups["d"].Value, CultureInfo.InvariantCulture) : 1;
                    if (day <= DateTime.DaysInMonth(year, month)) ship = new DateOnly(year, month, day);
                }

                var after = lines.Skip(i + 1).Take(4).ToList();
                var writers = string.Join(", ", after.SelectMany(l => Writer.Matches(l).Select(w => w.Groups["n"].Value.Trim()))
                    .Select(w => Regex.Replace(w, @"^.*\)\s*", "")).Where(w => w.Length > 0));
                var blurb = lines.Skip(i + 1).Take(14)
                    .TakeWhile(l => !l.StartsWith("Additional Covers", StringComparison.OrdinalIgnoreCase) && !UpcLine.IsMatch(l))
                    .Where(l => l.Count(char.IsLower) > l.Length / 3 && !l.Contains("(W)") && !l.Contains("(A)"))
                    .ToList();
                found[upc] = new UpcListing(upc, TitleFor(lines, i, issue), number, price, ship, exact,
                    writers.Length > 0 ? writers : null, blurb.Count > 0 ? string.Join(" ", blurb) : null);
            }
        }
        return found.Values.ToList();
    }

    // The "#N" header nearest the barcode, plus the all-caps lines just above
    // it ("TEENAGE MUTANT NINJA TURTLES:" / "SHREDDER #2"). Only used to name a
    // series that isn't on file yet - matching goes by the barcode.
    private static string? TitleFor(List<string> lines, int upcLine, int issue)
    {
        var num = new Regex($@"^(?<t>.*?)#0*{issue}\b");
        var best = -1;
        for (var k = 0; k < lines.Count; k++)
            if (num.IsMatch(lines[k]) && !lines[k].Any(char.IsLower) && (best < 0 || Math.Abs(k - upcLine) < Math.Abs(best - upcLine)))
                best = k;
        if (best < 0) return null;
        var parts = new List<string> { num.Match(lines[best]).Groups["t"].Value.Trim() };
        for (var k = best - 1; k >= Math.Max(0, best - 3); k--)
        {
            var l = lines[k];
            if (l.Any(char.IsLower) || l.All(c => char.IsDigit(c) || c == ' ') || l == "COMICS" || l.Contains('#') || CleanTitle(l) != l) break;
            parts.Insert(0, l);
        }
        return CleanTitle(Regex.Replace(string.Join(" ", parts), @"\s+", " "));
    }

    // The text extractor sometimes runs the previous book's info line into a
    // title: "32 PGS./RATED T …$3.99 ORDER USING UPC 75960609600802111 STAR
    // WARS: CRIMSON REIGN" (found live 2026-12-02). Everything up to the last
    // barcode, price or page count isn't the title.
    private static readonly Regex InfoPrefix = new(@"^.*(?:\d{17}|\$\d+\.\d\d|\bPGS\.|\bPAGES\b)\S*\s*", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    public static string? CleanTitle(string? title)
    {
        var t = InfoPrefix.Replace(title ?? "", "").Trim(' ', ':', '•', '…');
        return t.Length == 0 ? null : t;
    }

    private static int? MonthOf(string word)
    {
        var w = word.Length >= 3 ? word[..3].ToUpperInvariant() : "";
        var i = Array.IndexOf(new[] { "JAN", "FEB", "MAR", "APR", "MAY", "JUN", "JUL", "AUG", "SEP", "OCT", "NOV", "DEC" }, w);
        return i < 0 ? null : i + 1;
    }

    // Split from Parse so the line logic is testable without a PDF.
    public static List<PreviewsEntry> ParsePages(IEnumerable<(int Number, string Text)> pages)
    {
        var found = new List<PreviewsEntry>();
        foreach (var (number, text) in pages)
        {
            var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
            var headers = new List<int>();
            for (var i = 0; i < lines.Count; i++)
                if (Header.IsMatch(lines[i]) && !NotAnIssue.IsMatch(lines[i])) headers.Add(i);
            if (headers.Count == 0) continue;

            var prices = lines.Select(l => Price.Match(l)).Where(m => m.Success)
                .Select(m => decimal.Parse(m.Groups["p"].Value, CultureInfo.InvariantCulture)).ToList();
            // Description and price are only trusted when the page solicits one
            // book (or the prices line up one-to-one) - the text order inside a
            // designed page doesn't say which blurb belongs to which header.
            var single = headers.Count == 1;
            foreach (var (h, k) in headers.Select((h, k) => (h, k)))
            {
                var m = Header.Match(lines[h]);
                var credits = h + 1 < lines.Count && lines[h + 1].Contains("(W)") ? lines[h + 1] : null;
                var coverLine = lines.Skip(h + 1).Take(3).Select(l => CoverBy.Match(l)).FirstOrDefault(x => x.Success);
                found.Add(new PreviewsEntry(
                    SeriesName: m.Groups["name"].Value.Trim(),
                    IssueNumber: float.Parse(m.Groups["num"].Value, CultureInfo.InvariantCulture),
                    OfCount: m.Groups["of"].Success ? int.Parse(m.Groups["of"].Value, CultureInfo.InvariantCulture) : null,
                    Page: number,
                    Writers: Credit(credits, "W"),
                    Artists: Credit(credits, "A") ?? Credit(credits, "A/C"),
                    CoverArtist: coverLine?.Groups["a"].Value.Trim(),
                    Price: single && prices.Count >= 1 ? prices[0] : prices.Count == headers.Count ? prices[k] : null,
                    Description: single ? Blurb(lines, h) : null));
            }
        }
        // A book solicited twice in one PDF (a teaser page + its real page): keep the fuller one.
        return found.GroupBy(e => (e.SeriesName, e.IssueNumber))
            .Select(g => g.OrderByDescending(e => (e.Price != null ? 2 : 0) + (e.Writers != null ? 1 : 0)).First())
            .ToList();
    }

    // "KEVIN SMITH, AL EWING (W) • MARK BUCKINGHAM (A)" -> W: "KEVIN SMITH, AL EWING"
    private static string? Credit(string? line, string role)
    {
        if (line == null) return null;
        foreach (var part in line.Split('•'))
        {
            var p = part.Trim();
            if (p.EndsWith($"({role})", StringComparison.Ordinal)) return p[..^(role.Length + 2)].Trim();
        }
        return null;
    }

    // The prose lines between the credits/cover lines and the "PGS./RATED" line.
    private static string? Blurb(List<string> lines, int header)
    {
        var body = lines.Skip(header + 1)
            .TakeWhile(l => !Price.IsMatch(l))
            .Where(l => !l.Contains("(W)") && !l.Contains("COVER BY") && l.Any(char.IsLower))
            .ToList();
        return body.Count == 0 ? null : string.Join(" ", body);
    }
}
