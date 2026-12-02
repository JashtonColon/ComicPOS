using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using ComicPos.Importers;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Marvel back issues from PRH's monthly Previews PDFs (added 2026-12-01:
// "they are still able to be taken from the pdfs"). The monthly catalog XLSX
// only lists single issues from ~2026-03, so ASM (2025) #1-22, X-Men #1-25
// etc. were never on file. The PDFs list them, but carry no barcodes. A
// Marvel barcode is [12-digit series UPC][3-digit issue][cover][printing],
// so for a series already on file the missing issue's barcode follows from
// its own later issues - and is only used once PRH's image server returns a
// real cover for it (an unknown barcode gets PRH's stock "no image" graphic).
// Nothing is invented: no confirmed barcode, no issue.
public partial class AutoFetchService
{
    private const string PreviewsKind = "previews";
    private const string MarvelCatalogsUrl = "https://prhcomics.com/catalog/category/marvel-catalogs/";

    public sealed record PreviewsCandidate(int SeriesId, string SeriesName, int StartYear, PreviewsEntry Entry,
        int SourceFileId, DateOnly Release, string Upc12, string Publisher);

    private static readonly HttpClient PdfHttp = BuildPdfClient();
    private static HttpClient BuildPdfClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) }; // ~40 MB each
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ComicPos/1.0 (personal single-store inventory tool)");
        return c;
    }

    // Every Marvel Previews PDF the category pages link. A PDF uploaded in
    // month M solicits the books shipping in M+3 (checked against the
    // PREVIEWS20210NN sequence and ASM #23: uploaded 2025-12, shipped
    // 2026-03); its file name is not reliable ("..._March_2025" is May's).
    public static List<(string Url, string Period)> DiscoverMarvelPreviews(Action<string>? onProgress)
    {
        var found = new List<(string Url, string Period)>();
        for (var page = 1; page <= 30; page++)
        {
            onProgress?.Invoke($"PRH Marvel PDFs: reading listing page {page}...");
            string html;
            try { html = PdfHttp.GetStringAsync(page == 1 ? MarvelCatalogsUrl : $"{MarvelCatalogsUrl}page/{page}/").GetAwaiter().GetResult(); }
            catch (HttpRequestException) { break; } // past the last page
            var links = Regex.Matches(html, @"https://prhcomics\.com/wp-content/uploads/(\d{4})/(\d{2})/[^""'\s<>]+?\.pdf")
                .Select(m => (Url: m.Value, Period: new DateOnly(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), 1).AddMonths(3).ToString("yyyy-MM")))
                .Where(l => found.All(f => f.Url != l.Url))
                .ToList();
            if (links.Count == 0) break;
            found.AddRange(links);
        }
        return found;
    }

    // Archive-first: a Previews PDF never changes once posted, so one already
    // archived for its month is never downloaded again.
    internal void SyncMarvelPreviews(AutoFetchResult result, StringBuilder trace, Action<string>? onProgress, CancellationToken cancel = default)
    {
        var list = DiscoverMarvelPreviews(onProgress);
        int added = 0, kept = 0;
        foreach (var (url, period) in list)
        {
            if (cancel.IsCancellationRequested) break;
            var have = Archive.Latest(DistributorArchive.Prh, PreviewsKind, period);
            if (have != null && File.Exists(Archive.FullPath(have))) { kept++; continue; }
            try
            {
                onProgress?.Invoke($"PRH Marvel PDF for {period}: downloading...");
                var bytes = PdfHttp.GetByteArrayAsync(url).GetAwaiter().GetResult();
                if (bytes.Length < 5 || Encoding.ASCII.GetString(bytes, 0, 5) != "%PDF-")
                    throw new InvalidDataException("not a PDF");
                var (row, isNew) = Archive.Store(DistributorArchive.Prh, PreviewsKind, period, bytes, Path.GetFileName(new Uri(url).LocalPath), url);
                if (isNew) added++;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
            {
                result.Errors.Add($"PRH Marvel PDF {period}: {ex.Message}");
            }
        }
        trace.AppendLine($"-- PRH Marvel Previews PDFs: {list.Count} listed, {added} downloaded, {kept} already archived --");
    }

    // Parsed entries per archived PDF, cached by checksum (parsing a 130-page PDF takes seconds).
    private List<(SourceFile File, PreviewsEntry Entry)> LoadPreviewsEntries(StringBuilder trace)
    {
        var all = new List<(SourceFile, PreviewsEntry)>();
        foreach (var f in _db.SourceFiles.AsNoTracking().Where(f => f.Kind == PreviewsKind).OrderBy(f => f.Period).ToList())
        {
            var cache = Path.Combine(Archive.Root, "Metadata", $"previews-{f.Sha256}.json");
            List<PreviewsEntry>? entries = null;
            try { if (File.Exists(cache)) entries = JsonSerializer.Deserialize<List<PreviewsEntry>>(File.ReadAllText(cache)); } catch { }
            if (entries == null)
            {
                var path = Archive.FullPath(f);
                if (!File.Exists(path)) continue;
                try { entries = PrhPreviewsParser.Parse(path); }
                catch (Exception ex) { trace.AppendLine($"  couldn't read {f.RelativePath}: {ex.Message}"); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                File.WriteAllText(cache, JsonSerializer.Serialize(entries));
            }
            all.AddRange(entries.Select(e => (f, e)));
        }
        return all;
    }

    // Which PDF-listed issues can be added: the series is on file with a known
    // volume UPC, the number isn't, and the PDF's month fits the run - its
    // nearest later issue on file shipped no sooner than the PDF month and no
    // more months later than the issue gap (+1). That keeps a 2022 "AMAZING
    // SPIDER-MAN #5" off the 2025 volume, whose own #5 shipped 2025-06.
    public (List<PreviewsCandidate> Ready, int Listed, int NoSeries) BuildPreviewsPlan(StringBuilder trace)
    {
        var entries = LoadPreviewsEntries(trace);
        var series = _db.AllSeries.AsNoTracking().Include(s => s.Issues).ThenInclude(i => i.Covers).ToList()
            .Where(s => !s.Name.Contains("Facsimile", StringComparison.OrdinalIgnoreCase))
            .Select(s =>
            {
                var singles = s.Issues.Where(i => i.Type == IssueType.SingleIssue).ToList();
                var upc = singles.Select(VolumeUpcOf).OfType<string>().GroupBy(u => u).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
                return (Series: s, Upc: upc, Known: singles.Where(i => i.ReleaseDate != null).GroupBy(i => i.IssueNumber).ToDictionary(g => g.Key, g => g.Min(i => i.ReleaseDate!.Value)),
                        Numbers: singles.Select(i => i.IssueNumber).ToHashSet(),
                        Publisher: singles.Select(i => i.Publisher).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? "MARVEL");
            })
            .Where(x => x.Upc != null && x.Upc.StartsWith("7596", StringComparison.Ordinal)) // Marvel's UPC prefix
            .GroupBy(x => SeriesNameKey.Normalize(x.Series.Name).ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.ToList());
        var allBarcodes = _db.Covers.AsNoTracking().Select(c => c.Barcode).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var ready = new Dictionary<(int, float), PreviewsCandidate>();
        int listed = 0, noSeries = 0;
        foreach (var (file, e) in entries)
        {
            if (e.IssueNumber % 1 != 0 || e.IssueNumber < 1 || e.IssueNumber > 999) continue;
            listed++;
            var key = SeriesNameKey.Normalize(Regex.Replace(e.SeriesName, @"^THE\s+", "")).ToUpperInvariant();
            if (!series.TryGetValue(key, out var vols) && !series.TryGetValue(SeriesNameKey.Normalize(e.SeriesName).ToUpperInvariant(), out vols)) { noSeries++; continue; }
            var month = DateOnly.ParseExact(file.Period + "-01", "yyyy-MM-dd");
            var release = FirstWednesday(month);
            var fits = vols.Where(v => !v.Numbers.Contains(e.IssueNumber) && FitsRun(v.Known, e.IssueNumber, month)).ToList();
            if (fits.Count != 1) { if (fits.Count == 0) noSeries++; continue; }
            var v = fits[0];
            var main = $"{v.Upc}{(int)e.IssueNumber:000}11";
            if (allBarcodes.Contains(main) || ready.ContainsKey((v.Series.Id, e.IssueNumber))) continue; // earliest PDF wins
            ready[(v.Series.Id, e.IssueNumber)] = new PreviewsCandidate(v.Series.Id, v.Series.Name, v.Series.StartYear, e, file.Id, release, v.Upc!, v.Publisher);
        }
        return (ready.Values.OrderBy(c => c.SeriesName).ThenBy(c => c.Entry.IssueNumber).ToList(), listed, noSeries);
    }

    internal static bool FitsRun(Dictionary<float, DateOnly> known, float n, DateOnly month)
    {
        var later = known.Where(k => k.Key > n).OrderBy(k => k.Key).FirstOrDefault();
        var earlier = known.Where(k => k.Key < n).OrderByDescending(k => k.Key).FirstOrDefault();
        static int Months(DateOnly a, DateOnly b) => (b.Year - a.Year) * 12 + b.Month - a.Month;
        if (later.Key > 0)
        {
            var gap = Months(month, later.Value);
            return gap >= 0 && gap <= later.Key - n + 1;
        }
        if (earlier.Key > 0)
        {
            var gap = Months(earlier.Value, month);
            return gap >= 0 && gap <= n - earlier.Key + 1;
        }
        return false;
    }

    private static DateOnly FirstWednesday(DateOnly month)
    {
        var d = month;
        while (d.DayOfWeek != DayOfWeek.Wednesday) d = d.AddDays(1);
        return d;
    }

    // Adds each candidate whose main barcode PRH's image server confirms, plus
    // every variant (cover digit 2-9) it also has a real image for. Letters go
    // A, B, C... in barcode order; variant artists aren't guessed from the PDF.
    public (int Issues, int Covers, int Unconfirmed) ApplyPreviews(List<PreviewsCandidate> ready, AutoFetchResult result, StringBuilder trace,
        Action<string>? onProgress, CancellationToken cancel)
    {
        FetchPrhPlaceholderHashIfUnknown();
        int issues = 0, covers = 0, unconfirmed = 0, failedInRow = 0, done = 0;
        foreach (var c in ready)
        {
            if (cancel.IsCancellationRequested) break;
            if (++done % 5 == 0) onProgress?.Invoke($"Marvel back issues {done}/{ready.Count} ({issues} added)...");
            try
            {
                var series = _db.AllSeries.Include(s => s.Issues).First(s => s.Id == c.SeriesId);
                if (series.Issues.Any(i => i.IssueNumber == c.Entry.IssueNumber && i.Type == IssueType.SingleIssue)) continue;
                var stem = $"{c.Upc12}{(int)c.Entry.IssueNumber:000}";
                var mainImage = PrhRealImage($"{stem}11");
                failedInRow = 0;
                if (mainImage == null) { unconfirmed++; continue; }

                var issue = new Issue
                {
                    Series = series, IssueNumber = c.Entry.IssueNumber, Type = IssueType.SingleIssue, Publisher = c.Publisher,
                    Author = c.Entry.Writers ?? "", Penciler = c.Entry.Artists ?? "",
                    ReleaseDate = c.Release, FocDate = c.Release.AddDays(-21)
                };
                var folder = Archive.IssueFolder(series, null, issue);
                var letters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var digit = 1; digit <= 9; digit++)
                {
                    var barcode = $"{stem}{digit}1";
                    var image = digit == 1 ? mainImage : PrhRealImage(barcode);
                    if (image == null || _db.Covers.Any(x => x.Barcode == barcode)) continue;
                    var letter = digit == 1 ? "A" : NextFreeLetter(letters, skipA: true);
                    letters.Add(letter);
                    var path = Path.Combine(folder, DistributorArchive.SafeName($"{letter} {barcode}") + ".jpg");
                    File.WriteAllBytes(path, image);
                    var cover = new Cover
                    {
                        Barcode = barcode, CoverLetter = letter, CoverArtist = digit == 1 ? c.Entry.CoverArtist : null,
                        Price = c.Entry.Price ?? 0, Description = c.Entry.Description, CoverImagePath = path,
                        Distributor = DistributorArchive.Prh, SourceFileId = c.SourceFileId, SourceRowKey = $"pdf p{c.Entry.Page}"
                    };
                    issue.Covers.Add(cover);
                    covers++;
                }
                _db.Issues.Add(issue);
                issues++;
                trace.AppendLine($"  {c.SeriesName} ({c.StartYear}) #{c.Entry.IssueNumber:0}: {issue.Covers.Count} cover(s), {c.Release:MM/yyyy} (PDF page {c.Entry.Page})");
                if (issues % 10 == 0) _db.SaveChanges();
            }
            catch (Exception ex) when (PrhWebsiteFetcher.IsNetworkFailure(ex))
            {
                if (++failedInRow >= PrhWebsiteFetcher.MaxConsecutiveNetworkFailures)
                {
                    result.Errors.Add($"Stopped adding Marvel back issues after {failedInRow} network failures in a row ({ex.Message}). Run Repair again to continue.");
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException)
            {
                result.Errors.Add($"{c.SeriesName} #{c.Entry.IssueNumber:0}: {ex.Message}");
            }
        }
        _db.SaveChanges();
        result.NewIssuesAdded += issues;
        result.CoverVariantsAdded += covers;
        return (issues, covers, unconfirmed);
    }

    // PRH's image server: real cover bytes, or null for its stock "no image" graphic / no answer.
    private static byte[]? PrhRealImage(string barcode)
    {
        var bytes = GetImage($"https://images.penguinrandomhouse.com/cover/{barcode}");
        if (bytes == null) return null;
        return PlaceholderImageRegistry.IsKnownPlaceholder(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))) ? null : bytes;
    }
}
