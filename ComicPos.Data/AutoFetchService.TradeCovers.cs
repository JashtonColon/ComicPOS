using System.Text;
using ComicPos.Core;
using ComicPos.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// PRH trades named exactly like their comic. PRH calls the paperback of the
// "Hellboy in Love" miniseries just "Hellboy in Love", with no issue number
// (read as #1). Matched by name, it became another cover of comic #1, and
// PRH's Format column then re-marked that comic as a collected edition
// (2026-12-04: a Reconcile re-import did this to 304 comics, once GCD had
// added their #1s). Lunar names its trades "... TP"/"... HC", so a trade like
// this goes in that series instead, next to Lunar's copy.
public partial class AutoFetchService
{
    // A comic's barcode: a 12-digit UPC plus its 5-digit add-on. A book's is a 978/979 ISBN.
    private static bool IsComicCover(Cover c) => c.Barcode.Length >= 17 && !c.Barcode.StartsWith("97");
    private static bool IsPrhBook(Cover c) => c.Distributor == DistributorArchive.Prh && c.Barcode.StartsWith("97") && c.Barcode.Length == 13;

    private static string TradeSeriesName(string name, string? format) => $"{name} {(format == "Hardcover" ? "HC" : "TP")}";

    // Format and on-sale date of every product in the archived PRH catalogs, by UPC/ISBN.
    private Dictionary<string, (string? Format, DateOnly? Release)> PrhRowsByUpc()
    {
        var byUpc = new Dictionary<string, (string?, DateOnly?)>();
        foreach (var f in _db.SourceFiles.AsNoTracking().Where(f => f.Distributor == DistributorArchive.Prh && !f.Kind.StartsWith(PreviewsKind)).OrderBy(f => f.Period).ToList())
        {
            var path = Archive.FullPath(f);
            if (!File.Exists(path)) continue;
            try { foreach (var r in ComicPos.Importers.PrhCatalogParser.Parse(path).Rows) if (r.Upc != null) byUpc[r.Upc] = (r.Format, r.ReleaseDate); }
            catch { /* unreadable file: skipped, the same as LoadSourceIndex */ }
        }
        return byUpc;
    }

    private string SplitTradesFromComics(bool dryRun, out int found)
    {
        var trace = new StringBuilder();
        trace.AppendLine("3b. PRH trades filed as an extra cover of a same-named comic");
        trace.AppendLine(new string('-', 60));
        var allSeries = _db.AllSeries.Include(s => s.Issues).ThenInclude(i => i.Covers).ToList();
        var hit = allSeries.SelectMany(s => s.Issues).Where(i => i.Covers.Any(IsComicCover) && i.Covers.Any(IsPrhBook)).ToList();
        // The same book filed as an issue of its own: imported before the comics, so
        // the import's rule had no run to see (Titan's "Conan the Barbarian" #1 was a
        // 2023 novel, 2026-12-05).
        var alone = allSeries.Where(s => s.Issues.Any(i => i.Covers.Any(IsComicCover)))
            .SelectMany(s => s.Issues).Where(i => i.Covers.Count > 0 && i.Covers.All(IsPrhBook)).ToList();
        found = hit.Count + alone.Count;
        if (found == 0) { trace.AppendLine("Nothing to repair."); return trace.ToString(); }

        var prh = PrhRowsByUpc();
        var byName = allSeries.GroupBy(s => SeriesNameKey.Normalize(s.Name), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(s => s.Id).First(), StringComparer.OrdinalIgnoreCase);
        Series TradeSeries(Issue issue, string name, DateOnly? release)
        {
            var key = SeriesNameKey.Normalize(name);
            if (!byName.TryGetValue(key, out var series))
            {
                series = new Series { Name = name, StartYear = (release ?? issue.ReleaseDate)?.Year ?? issue.Series.StartYear, CollectsSeriesId = issue.SeriesId };
                _db.AllSeries.Add(series);
                byName[key] = series;
            }
            return series;
        }
        foreach (var issue in alone)
        {
            var book = issue.Covers.First();
            var (format, release) = prh.GetValueOrDefault(book.SourceRowKey ?? book.Barcode);
            var name = TradeSeriesName(issue.Series.Name, format ?? issue.Format);
            trace.AppendLine($"  {issue.Series.Name} ({issue.Series.StartYear}) #{issue.IssueNumber:0.##} is a book ({book.Barcode}, {book.Price:C}) -> {name}");
            if (dryRun) continue;
            issue.Type = IssueType.CollectedEdition;
            MoveOrMerge(issue, TradeSeries(issue, name, release));
        }
        foreach (var issue in hit)
        {
            foreach (var book in issue.Covers.Where(IsPrhBook).ToList())
            {
                var (format, release) = prh.GetValueOrDefault(book.SourceRowKey ?? book.Barcode);
                var name = TradeSeriesName(issue.Series.Name, format);
                trace.AppendLine($"  {issue.Series.Name} ({issue.Series.StartYear}) #{issue.IssueNumber:0.##} cover {book.CoverLetter} ({book.Barcode}, {book.Price:C}) -> {name}");
                if (dryRun) continue;

                var series = TradeSeries(issue, name, release);
                var trade = series.Issues.FirstOrDefault(i => Math.Abs(i.IssueNumber - issue.IssueNumber) < 0.01f);
                if (trade == null)
                {
                    trade = new Issue { Series = series, IssueNumber = issue.IssueNumber, Type = IssueType.CollectedEdition, Format = format,
                        Publisher = issue.Publisher, ReleaseDate = release ?? issue.ReleaseDate };
                    series.Issues.Add(trade);
                    _db.SaveChanges(); // an Id for the holds below
                }
                var letters = trade.Covers.Select(c => c.CoverLetter).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var letter = letters.Contains("A") ? NextFreeLetter(letters, skipA: true) : "A";
                foreach (var hold in _db.IssueHolds.Where(h => h.IssueId == issue.Id && h.CoverLetter == book.CoverLetter))
                { hold.IssueId = trade.Id; hold.CoverLetter = letter; }
                book.CoverLetter = letter;
                book.Issue = trade; // re-point, never Remove from issue.Covers - see MoveIssue
            }
            if (dryRun) continue;
            issue.Type = IssueType.SingleIssue;
            // The trade may have held the A slot (PRH came first): the comic's first cover takes it.
            var left = issue.Covers.Where(c => c.Issue == issue).OrderBy(c => c.CoverLetter).ToList();
            if (left.Count > 0 && !left.Any(c => c.CoverLetter == "A"))
            {
                foreach (var hold in _db.IssueHolds.Where(h => h.IssueId == issue.Id && h.CoverLetter == left[0].CoverLetter)) hold.CoverLetter = "A";
                left[0].CoverLetter = "A";
            }
        }
        if (!dryRun) _db.SaveChanges();
        trace.AppendLine($"{found} trade(s) {(dryRun ? "to move" : "moved")} out of a comic series to its own TP/HC series.");
        return trace.ToString();
    }
}
