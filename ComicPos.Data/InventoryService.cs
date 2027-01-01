using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public class InventoryService : IInventoryService
{
    private readonly ComicDbContext _db;

    public InventoryService(ComicDbContext db)
    {
        _db = db;
    }

    // Exactly what was scanned first, then cleaned up (see ScanCode): a book's
    // scan can carry its price as 5 extra digits. Every scan box goes through
    // here - checkout, Add New Item, the discount bin.
    public Cover? FindByBarcode(string barcode)
    {
        var covers = _db.Covers
            .Include(c => c.Issue)
            .ThenInclude(i => i.Series);
        var exact = covers.FirstOrDefault(c => c.Barcode == barcode);
        if (exact != null) return exact;

        // Worked out before the query: EF can't turn our own method into SQL.
        var code = ScanCode.Clean(barcode);
        return code == barcode ? null : covers.FirstOrDefault(c => c.Barcode == code);
    }

    // "Batman 12" / "batman #12" = issue 12 of every series matching "batman";
    // "batman" alone = its issues. Newest first, capped: a hold picker, not a browser.
    public List<Issue> SearchIssues(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text ?? "", @"^(.*?)\s*#?\s*(\d+(?:\.\d+)?)\s*$");
        var name = m.Success && m.Groups[1].Value.Trim().Length > 0 ? m.Groups[1].Value : text ?? "";
        float? number = m.Success && m.Groups[1].Value.Trim().Length > 0
            ? float.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) : null;
        if (string.IsNullOrWhiteSpace(name)) return new();
        var series = NameMatches(_db.AllSeries, name);
        var ids = series.Select(s => s.Id).ToList();
        var issues = _db.Issues
            .Include(i => i.Series)
            .Include(i => i.Covers)
            .Where(i => ids.Contains(i.SeriesId) && (number == null || i.IssueNumber == number))
            .ToList();

        // 2026-12-12: "batman" matched 777 series and newest-first put next
        // year's omnibuses on top. Rank the series instead: the exact name
        // first, then names that start with it, then the rest; inside each,
        // series still putting out single issues before trades, then the
        // newest. Without an issue number, each series shows its 5 newest.
        var key = TextKey(name);
        var lastSingle = issues.Where(i => i.Type == IssueType.SingleIssue).GroupBy(i => i.SeriesId)
            .ToDictionary(g => g.Key, g => g.Max(i => i.ReleaseDate) ?? DateOnly.MinValue);
        var newest = issues.GroupBy(i => i.SeriesId).ToDictionary(g => g.Key, g => g.Max(i => i.ReleaseDate) ?? DateOnly.MinValue);
        var halfYearAgo = DateOnly.FromDateTime(DateTime.Today.AddMonths(-6));
        return issues.GroupBy(i => i.SeriesId)
            .OrderBy(g => SearchKeyOf(g.First().Series.Name) == key ? 0 : SearchKeyOf(g.First().Series.Name).StartsWith(key, StringComparison.Ordinal) ? 1 : 2)
            .ThenBy(g => lastSingle.GetValueOrDefault(g.Key) >= halfYearAgo ? 0 : 1)
            .ThenByDescending(g => newest[g.Key])
            .SelectMany(g => g.OrderByDescending(i => i.ReleaseDate).ThenByDescending(i => i.IssueNumber).Take(number == null ? 5 : 40))
            .Take(40)
            .ToList();
    }

    public List<string> GetAllSeriesNames()
    {
        return _db.AllSeries
            .Select(s => s.Name)
            .ToList();
    }
    public List<Issue> GetIssuesForSeries(string seriesName, IssueType type)
    {
        return _db.Issues
            .Include(i => i.Series)
            .Include(i => i.Covers)
            .Where(i => i.Series.Name == seriesName && i.Type == type)
            .ToList();
    }

    public List<Issue> GetSingleIssuesForSeries(int seriesId) =>
        _db.Issues.Include(i => i.Series).Include(i => i.Covers)
            .Where(i => i.SeriesId == seriesId && i.Type == IssueType.SingleIssue)
            .ToList();

    public List<Issue> GetCollectedEditionsForSeries(int seriesId) =>
        _db.Issues.Include(i => i.Series).Include(i => i.Covers)
            .Where(i => i.Type == IssueType.CollectedEdition
                && (i.SeriesId == seriesId || i.Series.CollectsSeriesId == seriesId))
            .ToList();

    public List<Series> GetAllSeriesForDisplay()
    {
        return _db.AllSeries.ToList();
    }
    // Names come in two styles - Lunar's "BLACK TOWER THE RAVEN CONSPIRACY",
    // GCD's "Black Tower: The Raven Conspiracy" - so a plain LIKE missed a
    // series when the search had a colon, hyphen or "The" its name lacks
    // (2026-12-02: "amazing spiderman" didn't find AMAZING SPIDER-MAN). Match
    // on letters and digits only; ~11k names, fine to filter in memory.
    internal static List<Series> NameMatches(IQueryable<Series> series, string? text)
    {
        var key = GcdService.SeriesKey(text ?? ""); // typed text: not cached, only names are
        return series.AsEnumerable().Where(s => SearchKeyOf(s.Name).Contains(key, StringComparison.Ordinal)).ToList();
    }

    // SeriesKey runs a regex; names barely change, so each one's key is
    // computed once per process instead of 11k times per keystroke.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> Keys = new();
    public static string SearchKeyOf(string name) => Keys.GetOrAdd(name, GcdService.SeriesKey);
    public static string TextKey(string text) => GcdService.SeriesKey(text); // uncached, for typed search text

    public List<Series> SearchSeriesForBrowse(string text)
    {
        var searching = !string.IsNullOrWhiteSpace(text);
        return NameMatches(_db.AllSeries
            .Where(s => s.CollectsSeriesId == null
                && (searching || s.Issues.Any(i => i.Type == IssueType.SingleIssue))), text);
    }

    public List<Series> SearchSeriesForDisplay(string text) => NameMatches(_db.AllSeries, text);

    public string SetCoverImage(int coverId, Stream image, string extension)
    {
        var cover = _db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series).First(c => c.Id == coverId);
        // CoverImages is where every import saves first; Repair files it into
        // the series folder later (FileCoverImagesIntoSeries).
        var dir = Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "CoverImages");
        Directory.CreateDirectory(dir);
        var invalid = Path.GetInvalidFileNameChars();
        var safe = new string($"{cover.Issue.Series.Name}_{cover.Issue.IssueNumber:0.##}_{cover.CoverLetter}".Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        var ext = string.IsNullOrWhiteSpace(extension) ? ".jpg" : extension;
        var path = Path.Combine(dir, $"{safe}_{Guid.NewGuid():N}{ext}");
        using (var file = File.Create(path)) image.CopyTo(file);
        cover.CoverImagePath = path;
        _db.SaveChanges();
        return path;
    }

    public Issue? GetIssue(int issueId) =>
        _db.Issues.AsNoTracking().Include(i => i.Series).Include(i => i.Covers).FirstOrDefault(i => i.Id == issueId);

    public List<SeriesCard> GetSeriesCards() => CatalogCache.Get("seriescards", LoadSeriesCards); // shared: read-only

    private List<SeriesCard> LoadSeriesCards()
    {
        var series = _db.AllSeries.AsNoTracking().Select(s => new { s.Id, s.Name, s.StartYear, s.CollectsSeriesId }).ToList();
        var names = series.ToDictionary(s => s.Id, s => s.Name);
        var today = DateOnly.FromDateTime(DateTime.Today);
        // One row per issue with just what a card needs; the picture is the
        // issue's Cover A when it has art, else any cover with art.
        var issues = _db.Issues.AsNoTracking().Select(i => new
        {
            i.SeriesId, i.Type, i.ReleaseDate, i.IssueNumber, i.Publisher,
            Stock = i.Covers.Sum(c => c.StockQuantity),
            CoverId = i.Covers.Where(c => c.CoverImagePath != null && c.CoverImagePath != "")
                .OrderBy(c => c.CoverLetter == "A" ? 0 : 1).Select(c => (int?)c.Id).FirstOrDefault()
        }).ToList().ToLookup(i => i.SeriesId);
        return series.Select(s =>
        {
            var mine = issues[s.Id].ToList();
            var singles = mine.Where(i => i.Type == IssueType.SingleIssue).ToList();
            var art = (singles.Count > 0 ? singles : mine).Where(i => i.CoverId != null)
                .OrderByDescending(i => i.ReleaseDate ?? DateOnly.MinValue).ThenByDescending(i => i.IssueNumber).FirstOrDefault();
            var latest = singles.OrderByDescending(i => i.ReleaseDate ?? DateOnly.MinValue).FirstOrDefault();
            return new SeriesCard
            {
                Id = s.Id, Name = s.Name, SearchKey = SearchKeyOf(s.Name), StartYear = s.StartYear,
                Publisher = mine.Select(i => i.Publisher).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)),
                SingleIssues = singles.Count, CollectedEditions = mine.Count - singles.Count,
                CollectsSeriesId = s.CollectsSeriesId,
                CollectsSeriesName = s.CollectsSeriesId is int pid ? names.GetValueOrDefault(pid) : null,
                CoverId = art?.CoverId,
                FirstRelease = mine.Min(i => i.ReleaseDate), LatestRelease = mine.Max(i => i.ReleaseDate),
                LatestOnSale = mine.Where(i => i.ReleaseDate <= today).Max(i => i.ReleaseDate),
                LatestIssue = latest?.IssueNumber, InStock = mine.Sum(i => i.Stock),
            };
        }).ToList();
    }

    public List<Series> SearchSeriesForPullList(string text)
    {
        var hasSingles = _db.Issues.Where(i => i.Type == IssueType.SingleIssue).Select(i => i.SeriesId).Distinct().ToHashSet();
        return NameMatches(_db.AllSeries, text)
            .OrderByDescending(s => hasSingles.Contains(s.Id))
            .ThenByDescending(s => s.StartYear)
            .ThenBy(s => s.Name)
            .ToList();
    }

    // See IInventoryService's own doc comment for why these two exist
    // separately from the pair just above (Inventory page only, never the
    // Customers pull-list subscribe picker) and what "received" means here.
    public List<Series> SearchReceivedSeriesForDisplay(string text)
    {
        return NameMatches(_db.AllSeries
            .Where(s => s.Issues.Any(i => i.Covers.Any(c => c.StockQuantity > 0))), text);
    }

    public List<Issue> GetReceivedIssuesForSeries(string seriesName, IssueType type)
    {
        return _db.Issues
            .Include(i => i.Series)
            .Include(i => i.Covers)
            .Where(i => i.Series.Name == seriesName && i.Type == type
                && i.Covers.Any(c => c.StockQuantity > 0))
            .ToList();
    }

    public Series? GetSeriesByName(string name)
    {
        return _db.AllSeries.FirstOrDefault(s => s.Name == name);
    }

    public List<string> GetKnownCoverLetters(int seriesId)
    {
        return _db.Issues
            .Include(i => i.Covers)
            .Where(i => i.SeriesId == seriesId)
            .SelectMany(i => i.Covers.Select(c => c.CoverLetter))
            .Where(letter => !string.IsNullOrWhiteSpace(letter))
            .Distinct()
            .OrderBy(letter => letter)
            .ToList();
    }

    // Used when receiving a shipment (stock goes up) or correcting price/
    // description - the cover passed in is already the tracked EF entity
    // (fetched via GetIssuesForSeries), so this just persists the changes.
    public Cover? SetInBin(string barcode, bool inBin)
    {
        if (string.IsNullOrWhiteSpace(barcode)) return null;
        var cover = FindByBarcode(barcode.Trim());
        if (cover == null) return null;
        cover.InBin = inBin;
        _db.SaveChanges();
        return cover;
    }

    public void UpdateCover(Cover cover)
    {
        _db.Covers.Update(cover);
        _db.SaveChanges();
    }

    public void ClearFailedChanges()
    {
        _db.ChangeTracker.Clear();
    }

    public Cover AddOrUpdateItem(
        string seriesName,
        int startYear,
        float issueNumber,
        IssueType type,
        string publisher,
        DateOnly? focDate,
        DateOnly? releaseDate,
        string coverLetter,
        string barcode,
        decimal price,
        int stockQuantity,
        string? description,
        string author = "",
        string penciler = "",
        string inker = "",
        string colorist = "",
        string letterer = "")
    {
        // Saved under the code FindByBarcode finds it by - a scan kept with its
        // price digits would file the same book a second time.
        barcode = FindByBarcode(barcode)?.Barcode ?? ScanCode.Clean(barcode);

        // Matched by the same normalized key AddEntriesAsIssues/
        // ImportService use (see SeriesNameKey) - a plain exact-name
        // match here would re-split "The Flash" from an already-existing
        // "Flash" row (or vice versa) the moment a manual add or UPC scan
        // typed/returned the name with a different "The " prefix than
        // whatever the weekly scrape already created, recreating the
        // exact duplicate-series bug AddEntriesAsIssues had.
        var seriesKey = SeriesNameKey.Normalize(seriesName);
        var series = _db.AllSeries.AsEnumerable().FirstOrDefault(s => SeriesNameKey.Normalize(s.Name) == seriesKey);
        if (series == null)
        {
            series = new Series { Name = seriesName, StartYear = startYear };
            _db.AllSeries.Add(series);
        }

        var issue = _db.Issues
            .Include(i => i.Covers)
            .FirstOrDefault(i => i.Series == series && i.IssueNumber == issueNumber && i.Type == type);

        if (issue == null)
        {
            issue = new Issue
            {
                Series = series,
                IssueNumber = issueNumber,
                Type = type,
                Publisher = publisher,
                FocDate = focDate,
                ReleaseDate = releaseDate,
                Author = author,
                Penciler = penciler,
                Inker = inker,
                Colorist = colorist,
                Letterer = letterer
            };
            _db.Issues.Add(issue);
        }
        else
        {
            issue.Publisher = publisher;
            issue.FocDate = focDate;
            issue.ReleaseDate = releaseDate;
            issue.Author = author;
            issue.Penciler = penciler;
            issue.Inker = inker;
            issue.Colorist = colorist;
            issue.Letterer = letterer;
        }

        var existingCover = _db.Covers.FirstOrDefault(c => c.Barcode == barcode);
        var belongsToThisIssue = issue.Id != 0 && existingCover != null && existingCover.IssueId == issue.Id;
        if (existingCover != null && !belongsToThisIssue)
        {
            throw new InvalidOperationException(
                $"Barcode {barcode} is already used by a different issue. Use a unique barcode for each cover.");
        }

        Cover cover;
        if (existingCover == null)
        {
            cover = new Cover
            {
                Barcode = barcode,
                CoverLetter = coverLetter,
                Price = price,
                StockQuantity = stockQuantity,
                Description = description
            };
            issue.Covers.Add(cover);
        }
        else
        {
            // Same barcode, same issue (or a brand new issue sharing Id 0
            // pre-save) - treat this as updating/receiving that item.
            existingCover.CoverLetter = coverLetter;
            existingCover.Price = price;
            existingCover.StockQuantity = stockQuantity;
            existingCover.Description = description;
            cover = existingCover;
        }

        _db.SaveChanges();
        return cover;
    }
}