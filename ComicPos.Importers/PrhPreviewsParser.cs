using System.Globalization;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;

namespace ComicPos.Importers;

// One single issue as PRH's monthly Marvel Previews PDF solicits it.
public record PreviewsEntry(
    string SeriesName, float IssueNumber, int? OfCount, int Page,
    string? Writers, string? Artists, string? CoverArtist, decimal? Price, string? Description);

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
    private static readonly Regex Price = new(@"PGS\..*?\$(?<p>\d+\.\d\d)", RegexOptions.Compiled);
    private static readonly Regex CoverBy = new(@"(?:^|•)\s*COVER BY (?<a>[^•]+)", RegexOptions.Compiled);
    // A "collecting X #1-5" trade or a "variant cover for X #33" caption isn't a solicitation.
    private static readonly Regex NotAnIssue = new(@"\b(?:TPB|HC|OMNIBUS|GN|POSTER|VARIANT COVER FOR|COLLECTING|FACSIMILE EDITION|INTERIOR ART|ART FROM|PREVIEW OF)\b", RegexOptions.Compiled);

    public static List<PreviewsEntry> Parse(string pdfPath)
    {
        using var doc = PdfDocument.Open(pdfPath);
        var pages = doc.GetPages().Select(p => (p.Number, Text: ContentOrderTextExtractor.GetText(p))).ToList();
        return ParsePages(pages);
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
