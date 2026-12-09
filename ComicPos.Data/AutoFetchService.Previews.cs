using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using ComicPos.Importers;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Back issues from PRH's monthly publisher PDFs (added 2026-12-01: "they are
// still able to be taken from the pdfs"; widened to every PRH publisher
// 2026-12-02). The monthly catalog XLSX only lists single issues from
// ~2026-03, so ASM (2025) #1-22 etc. were never on file. Two kinds of PDF:
//
//  - IDW / Dark Horse print each book's barcode ("UPC: 76156801438900211")
//    and on-sale date. The barcode says the series (first 12 digits) and the
//    issue (next 3), so the book is matched by barcode - and can even start a
//    series that isn't on file yet.
//  - Marvel / BOOM! print no barcode. A direct-market barcode is
//    [12-digit series UPC][3-digit issue][cover][printing], so for a series
//    already on file the missing issue's barcode follows from its own other
//    issues - and is used only once PRH's image server returns a real cover
//    for it (an unknown barcode gets PRH's stock "no image" graphic).
//
// Nothing is invented: no printed or confirmed barcode, no issue.
public partial class AutoFetchService
{
    private const string PreviewsKind = "previews"; // Marvel's (the first kind archived); others are "previews-<key>"

    // PRH's per-publisher catalog categories. Publisher must match a Tracked
    // Publishers entry (Settings) for its PDFs to be fetched at all.
    private static readonly (string Category, string Kind, string Publisher)[] PrhPublisherPdfs =
    {
        ("marvel-catalogs", PreviewsKind, "Marvel"),
        ("idw-catalogs", "previews-idw", "IDW Publishing"),
        ("dark-horse-catalogs", "previews-darkhorse", "Dark Horse Comics"),
        ("boom-catalogs", "previews-boom", "BOOM! Studios"),
        ("oni-press-catalogs", "previews-oni", "Oni Press"),
        ("dstlry-catalogs", "previews-dstlry", "DSTLRY"),
        ("drawn-quarterly-catalogs", "previews-dq", "Drawn & Quarterly"),
    };

    private static string PublisherOfKind(string kind) =>
        PrhPublisherPdfs.FirstOrDefault(p => p.Kind == kind).Publisher ?? "Marvel";

    public sealed record PreviewsCandidate(int SeriesId, string SeriesName, int StartYear, PreviewsEntry Entry,
        int SourceFileId, DateOnly Release, string Upc12, string Publisher, bool BarcodePrinted = false);

    private static readonly HttpClient PdfHttp = BuildPdfClient();
    private static HttpClient BuildPdfClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(10) }; // ~40 MB each
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ComicPos/1.0 (personal single-store inventory tool)");
        return c;
    }

    // Every PDF one category's pages link, with a first guess at the month it
    // solicits: upload month + 3 (Marvel's lead time, checked against the
    // PREVIEWS20210NN sequence and ASM #23). File names aren't reliable
    // ("..._March_2025" is May's). Publishers that print dates override this
    // per book, and BuildPreviewsPlan corrects it per PDF against issues on file.
    public static List<(string Url, string Period)> DiscoverPrhPdfs(string category, Action<string>? onProgress)
    {
        var baseUrl = $"https://prhcomics.com/catalog/category/{category}/";
        var found = new List<(string Url, string Period)>();
        for (var page = 1; page <= 30; page++)
        {
            onProgress?.Invoke($"PRH PDFs ({category}): reading listing page {page}...");
            string html;
            try { html = PdfHttp.GetStringAsync(page == 1 ? baseUrl : $"{baseUrl}page/{page}/").GetAwaiter().GetResult(); }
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

    // Archive-first: a PDF never changes once posted, so one already archived
    // (same URL) is never downloaded again. Matched by URL, not month: PRH once
    // uploaded three Marvel catalogs in the same month (2021-07).
    internal void SyncPrhPublisherPdfs(AutoFetchResult result, StringBuilder trace, Action<string>? onProgress, CancellationToken cancel = default)
    {
        var tracked = (_storeSettings.Load().TrackedPublishers ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        var have = _db.SourceFiles.AsNoTracking().Where(f => f.SourceUrl != null && f.Kind.StartsWith(PreviewsKind))
            .Select(f => f.SourceUrl!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var (category, kind, publisher) in PrhPublisherPdfs)
        {
            if (tracked.Count > 0 && !tracked.Any(t => publisher.Contains(t, StringComparison.OrdinalIgnoreCase) || t.Contains(publisher, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (cancel.IsCancellationRequested) break;
            int listed = 0, added = 0;
            foreach (var (url, period) in DiscoverPrhPdfs(category, onProgress))
            {
                if (cancel.IsCancellationRequested) break;
                listed++;
                if (have.Contains(url)) continue;
                try
                {
                    onProgress?.Invoke($"PRH {publisher} PDF for {period}: downloading...");
                    var bytes = PdfHttp.GetByteArrayAsync(url).GetAwaiter().GetResult();
                    if (bytes.Length < 5 || Encoding.ASCII.GetString(bytes, 0, 5) != "%PDF-")
                        throw new InvalidDataException("not a PDF");
                    var (_, isNew) = Archive.Store(DistributorArchive.Prh, kind, period, bytes, Path.GetFileName(new Uri(url).LocalPath), url);
                    if (isNew) added++;
                    have.Add(url);
                }
                catch (HttpRequestException ex) when (ex.StatusCode == System.Net.HttpStatusCode.NotFound)
                {
                    // PRH still lists some PDFs it has taken down: nothing to fetch, not a failure.
                    trace.AppendLine($"PRH {publisher} PDF {period}: listed but gone (404) - skipped.");
                }
                catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidDataException or IOException)
                {
                    result.Errors.Add($"PRH {publisher} PDF {period}: {ex.Message}");
                }
            }
            trace.AppendLine($"-- PRH {publisher} PDFs: {listed} listed, {added} downloaded --");
        }
    }

    // Parsed contents per archived PDF, cached by checksum (a 130-page PDF takes seconds).
    private List<(SourceFile File, PreviewsPdf Pdf)> LoadPreviewsPdfs(StringBuilder trace)
    {
        var all = new List<(SourceFile, PreviewsPdf)>();
        foreach (var f in _db.SourceFiles.AsNoTracking().Where(f => f.Kind.StartsWith(PreviewsKind)).OrderBy(f => f.Period).ToList())
        {
            var cache = Path.Combine(Archive.Root, "Metadata", $"previews2-{f.Sha256}.json");
            PreviewsPdf? pdf = null;
            try { if (File.Exists(cache)) pdf = JsonSerializer.Deserialize<PreviewsPdf>(File.ReadAllText(cache)); } catch { }
            if (pdf == null)
            {
                var path = Archive.FullPath(f);
                if (!File.Exists(path)) continue;
                try { pdf = PrhPreviewsParser.Parse(path); }
                catch (Exception ex) { trace.AppendLine($"  couldn't read {f.RelativePath}: {ex.Message}"); continue; }
                Directory.CreateDirectory(Path.GetDirectoryName(cache)!);
                File.WriteAllText(cache, JsonSerializer.Serialize(pdf));
            }
            all.Add((f, pdf));
        }
        return all;
    }

    public sealed record PreviewsPlan(List<PreviewsCandidate> Ready, int Listed, int NoSeries, int Printed, int NewSeries,
        List<PreviewsRun> Unknown);

    // One run (volume) a PDF lists whose series isn't on file and whose PDF
    // prints no barcode - Magik (2025) #1-10. Its series barcode is looked up
    // once on GCD during Repair (ResolvePreviewsRuns).
    public sealed record PreviewsRun(string Title, string Key, float MinIssue, DateOnly MinMonth,
        List<(PreviewsEntry Entry, int FileId, DateOnly Month, string Publisher)> Items);

    // What can be added. Printed barcodes: any whose issue isn't on file.
    // Built barcodes: the series is on file with a known volume UPC, the
    // number isn't, and the PDF's month fits the run (FitsRun) - that keeps a
    // 2022 "AMAZING SPIDER-MAN #5" off the 2025 volume.
    public PreviewsPlan BuildPreviewsPlan(StringBuilder trace)
    {
        var pdfs = LoadPreviewsPdfs(trace);
        var gcd = GcdDump.Load(null); // clean names for series first seen in a PDF
        var series = _db.AllSeries.AsNoTracking().Include(s => s.Issues).ThenInclude(i => i.Covers).ToList()
            .Where(s => !s.Name.Contains("Facsimile", StringComparison.OrdinalIgnoreCase))
            .Select(s =>
            {
                var singles = s.Issues.Where(i => i.Type == IssueType.SingleIssue).ToList();
                var upcs = singles.Select(VolumeUpcOf).OfType<string>().ToList();
                var upc = upcs.GroupBy(u => u).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
                return (Series: s, Upc: upc, AllUpcs: upcs.ToHashSet(),
                        Known: singles.Where(i => i.ReleaseDate != null).GroupBy(i => i.IssueNumber).ToDictionary(g => g.Key, g => g.Min(i => i.ReleaseDate!.Value)),
                        Numbers: singles.Select(i => i.IssueNumber).ToHashSet(),
                        Publisher: singles.Select(i => i.Publisher).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)));
            })
            .ToList();
        var byName = series.Where(x => x.Upc != null)
            .GroupBy(x => NameKey(x.Series.Name)).ToDictionary(g => g.Key, g => g.ToList());
        var byUpc = series.SelectMany(x => x.AllUpcs.Select(u => (u, x))).GroupBy(p => p.u)
            .Where(g => g.Select(p => p.x.Series.Id).Distinct().Count() == 1).ToDictionary(g => g.Key, g => g.First().x);
        var allBarcodes = _db.Covers.AsNoTracking().Select(c => c.Barcode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Same-named series with no barcode on file yet (e.g. a ComicList stand-in):
        // a printed barcode joins it instead of starting a duplicate series.
        var unbarcoded = series.Where(x => x.Upc == null).GroupBy(x => NameKey(x.Series.Name))
            .Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.First());

        var ready = new Dictionary<string, PreviewsCandidate>(); // key: 12-digit series UPC + 3-digit issue
        int listed = 0, noSeries = 0, printed = 0;
        var newSeries = new HashSet<string>();
        var unknownItems = new List<(PreviewsEntry Entry, int FileId, DateOnly Month, string Publisher)>();
        foreach (var (file, pdf) in pdfs)
        {
            var publisher = PublisherOfKind(file.Kind);

            // 1. Printed barcodes (IDW, Dark Horse).
            foreach (var l in pdf.Listings.OrderBy(l => l.Upc))
            {
                if (l.Upc[16] != '1') continue; // a later printing isn't a new issue
                var upc12 = l.Upc[..12];
                var n = int.Parse(l.Upc.Substring(12, 3));
                if (n < 1) continue;
                listed++;
                var key = upc12 + l.Upc.Substring(12, 3);
                if (ready.ContainsKey(key) || allBarcodes.Contains($"{key}11") || allBarcodes.Contains(l.Upc)) continue;
                var release = l.ShipDate is DateOnly d ? (l.ExactDay ? d : FirstWednesday(d)) : FirstWednesday(MonthOf(file));
                var title = PrhPreviewsParser.CleanTitle(l.Title); // older parse caches hold uncleaned titles
                var named = gcd?.SeriesOf(upc12);
                var entry = new PreviewsEntry(title ?? "", n, null, l.Page, l.Writers, null, null, l.Price, l.Description);
                if (byUpc.TryGetValue(upc12, out var on))
                {
                    if (on.Numbers.Contains(n)) continue;
                    ready[key] = new PreviewsCandidate(on.Series.Id, on.Series.Name, on.Series.StartYear, entry, file.Id, release, upc12, on.Publisher ?? publisher, true);
                }
                else if ((named?.Name ?? title) is string nm && unbarcoded.TryGetValue(NameKey(nm), out var bare))
                {
                    if (bare.Numbers.Contains(n)) continue;
                    ready[key] = new PreviewsCandidate(bare.Series.Id, bare.Series.Name, bare.Series.StartYear, entry, file.Id, release, upc12, bare.Publisher ?? publisher, true);
                }
                else if ((named?.Name ?? title) is string name)
                {
                    newSeries.Add(upc12);
                    ready[key] = new PreviewsCandidate(0, name, named?.Year ?? release.Year, entry, file.Id, release, upc12, publisher, true);
                }
                else noSeries++;
                printed++;
            }

            // 2. No barcode printed (Marvel, BOOM!): build it from the series on file.
            // The PDF's month is corrected by how its books already on file actually shipped.
            var month = MonthOf(file).AddMonths(MonthCorrection(pdf.Entries, k => byName.TryGetValue(k, out var vs) ? vs.Select(x => x.Known) : Enumerable.Empty<Dictionary<float, DateOnly>>(), MonthOf(file)));
            foreach (var e in pdf.Entries)
            {
                if (e.IssueNumber % 1 != 0 || e.IssueNumber < 1 || e.IssueNumber > 999) continue;
                listed++;
                if (!byName.TryGetValue(NameKey(e.SeriesName), out var vols)) { noSeries++; unknownItems.Add((e, file.Id, month, publisher)); continue; }
                var fits = vols.Where(v => !v.Numbers.Contains(e.IssueNumber) && FitsRun(v.Known, e.IssueNumber, month)).ToList();
                if (fits.Count != 1)
                {
                    // Fits no volume on file at all (X-Force #5 in a 2019 PDF when only
                    // X-Force (2024) is on file): another volume, so GCD looks it up.
                    // ResolvePreviewsRuns joins an existing series if the barcode is one.
                    if (fits.Count == 0) { noSeries++; if (!vols.Any(v => FitsRun(v.Known, e.IssueNumber, month))) unknownItems.Add((e, file.Id, month, publisher)); }
                    continue;
                }
                var v = fits[0];
                var key = $"{v.Upc}{(int)e.IssueNumber:000}";
                if (allBarcodes.Contains($"{key}11")) continue;
                // Earliest PDF wins, except a priced listing replaces an unpriced teaser.
                if (ready.TryGetValue(key, out var prev) && !(prev.Entry.Price == null && e.Price != null)) continue;
                ready[key] = new PreviewsCandidate(v.Series.Id, v.Series.Name, v.Series.StartYear, e, file.Id, FirstWednesday(month), v.Upc!, v.Publisher ?? publisher);
            }
        }
        var list = ready.Values.OrderBy(c => c.SeriesName).ThenBy(c => c.Entry.IssueNumber).ToList();
        return new PreviewsPlan(list, listed, noSeries, list.Count(c => c.BarcodePrinted), newSeries.Count, GroupIntoRuns(unknownItems));
    }

    // Splits one name's listings into runs: a new run starts when the numbering
    // restarts (drops by more than 2) or the listings stop for over 8 months.
    // X-FORCE #1-50 across two volumes becomes two runs.
    internal static List<PreviewsRun> GroupIntoRuns(List<(PreviewsEntry Entry, int FileId, DateOnly Month, string Publisher)> items)
    {
        var runs = new List<PreviewsRun>();
        foreach (var g in items.Where(i => i.Entry.IssueNumber % 1 == 0 && i.Entry.IssueNumber >= 1).GroupBy(i => NameKey(i.Entry.SeriesName)))
        {
            List<(PreviewsEntry Entry, int FileId, DateOnly Month, string Publisher)>? cur = null;
            float max = 0; DateOnly last = default;
            foreach (var it in g.OrderBy(i => i.Month).ThenBy(i => i.Entry.IssueNumber))
            {
                var months = cur == null ? 0 : (it.Month.Year - last.Year) * 12 + it.Month.Month - last.Month;
                if (cur == null || it.Entry.IssueNumber < max - 2 || months > 8)
                {
                    if (cur != null) runs.Add(Run(cur));
                    cur = new(); max = 0;
                }
                cur.Add(it); // every listing for now - Run() picks one per issue
                max = Math.Max(max, it.Entry.IssueNumber); last = it.Month;
            }
            if (cur is { Count: > 0 }) runs.Add(Run(cur));
        }
        return runs;

        // One listing per issue. Marvel PDFs tease big launches months ahead
        // (MAGIK #1 appears in 2024-06; #2 shipped 2025-02), sometimes with a
        // price, so "earliest" alone gives wrong dates. Walking down from the
        // highest issue, each issue takes its listing nearest before the next
        // issue's month (priced ones first). If every listing is a far-off
        // teaser, the month before the next issue is used instead.
        static PreviewsRun Run(List<(PreviewsEntry Entry, int FileId, DateOnly Month, string Publisher)> list)
        {
            var picked = new List<(PreviewsEntry Entry, int FileId, DateOnly Month, string Publisher)>();
            DateOnly? next = null;
            foreach (var g in list.GroupBy(x => x.Entry.IssueNumber).OrderByDescending(g => g.Key))
            {
                var ordered = g.OrderBy(x => x.Entry.Price == null).ThenBy(x => x.Month).ToList(); // priced, then earliest
                var pick = next is DateOnly n
                    ? ordered.Where(x => x.Month <= n).OrderBy(x => x.Entry.Price == null).ThenByDescending(x => x.Month).FirstOrDefault()
                    : ordered[0];
                if (pick.Entry == null) pick = ordered[0];
                if (next is DateOnly m && pick.Month < m.AddMonths(-3)) pick = pick with { Month = m.AddMonths(-1) };
                picked.Add(pick);
                next = pick.Month;
            }
            var first = picked.OrderBy(x => x.Entry.IssueNumber).First();
            return new PreviewsRun(first.Entry.SeriesName, NameKey(first.Entry.SeriesName), first.Entry.IssueNumber, first.Month, picked);
        }
    }

    private sealed record GcdUpcHit(string? Upc12, string? GcdName, int Year, DateTime CheckedAt);
    private string GcdUpcCachePath => Path.Combine(Archive.Root, "Metadata", "gcd-series-upc.json");

    // Barcodes for runs with no series on file - the one place GCD is used
    // (user's choice 2026-12-02: "Allow GCD for barcodes only"). One lookup
    // per run: the 12-digit series UPC from GCD's copy of the run's lowest
    // issue. Everything else stays PRH's, and ApplyPreviews still adds an
    // issue only when PRH's image server confirms its barcode. Lookups are
    // cached (a miss is retried after 30 days), so a stopped Repair resumes.
    public List<PreviewsCandidate> ResolvePreviewsRuns(List<PreviewsRun> runs, AutoFetchResult result, StringBuilder trace,
        Action<string>? onProgress, CancellationToken cancel)
    {
        Dictionary<string, GcdUpcHit> cache;
        try { cache = File.Exists(GcdUpcCachePath) ? JsonSerializer.Deserialize<Dictionary<string, GcdUpcHit>>(File.ReadAllText(GcdUpcCachePath)) ?? new() : new(); }
        catch { cache = new(); }
        void Save() { try { Directory.CreateDirectory(Path.GetDirectoryName(GcdUpcCachePath)!); File.WriteAllText(GcdUpcCachePath, JsonSerializer.Serialize(cache)); } catch { } }

        // GCD's downloaded database, when there is one, answers every run at
        // once; the website (rate-limited) is only the fallback without it.
        var dump = GcdDump.Load(onProgress);
        trace.AppendLine(dump != null ? $"  GCD: using the downloaded database in {GcdDump.Folder}" : "  GCD: no downloaded database - asking GCD's website (about 20 runs an hour)");

        var ready = new List<PreviewsCandidate>();
        int looked = 0, found = 0, done = 0, failedInRow = 0;
        foreach (var run in runs.OrderBy(r => r.Title))
        {
            if (cancel.IsCancellationRequested) break;
            done++;
            var key = $"{run.Key}|{run.MinIssue:0}|{run.MinMonth:yyyy-MM}";
            // The run began no later than its lowest listed issue's month,
            // and at most one issue a month before it (plus a year of slack).
            // GCD dates a run by its #1's cover date, a few months after the
            // listing - never a year: "+1 year" let a 2022-06 Hellfire Gala
            // listing take the 2023 Gala's barcode (live, 2026-12-02).
            var to = run.MinMonth.AddMonths(6).Year;
            var from = run.MinMonth.AddMonths(-(int)(run.MinIssue - 1)).Year - 1;
            GcdUpcHit hit;
            if (dump != null)
            {
                if (done % 50 == 0) onProgress?.Invoke($"GCD database: run {done}/{runs.Count}...");
                var d = dump.Find(run.Title, from, to, run.MinIssue, run.MinMonth); // instant, so not cached
                hit = new GcdUpcHit(d?.Upc12, d?.GcdName, d?.YearBegan ?? 0, DateTime.Now);
            }
            else if (cache.TryGetValue(key, out var cached) && !(cached.Upc12 == null && cached.CheckedAt < DateTime.Now.AddDays(-30)))
                hit = cached;
            else
            {
                onProgress?.Invoke($"GCD barcode lookup {done}/{runs.Count}: {run.Title} #{run.MinIssue:0}...");
                try
                {
                    var r = _gcd.FindSeriesUpcBase(run.Title, from, to, run.MinIssue, onProgress);
                    hit = new GcdUpcHit(r?.Upc12, r?.GcdName, r?.YearBegan ?? 0, DateTime.Now);
                    cache[key] = hit; looked++;
                    if (looked % 10 == 0) Save();
                }
                catch (GcdRateLimitedException ex)
                {
                    result.Errors.Add($"{ex.Message} - run Repair again then to continue (lookups so far are kept). Or download GCD's database (comics.org/download, SQLite) into {GcdDump.Folder} to skip the wait.");
                    break;
                }
                catch (Exception ex) when (ex is HttpRequestException or InvalidOperationException or TaskCanceledException or JsonException)
                {
                    // Not cached, so the next Repair tries this run again.
                    if (++failedInRow >= 5)
                    {
                        result.Errors.Add($"GCD lookups stopped after 5 failures in a row ({ex.Message}) - run Repair again later to continue (lookups so far are kept).");
                        break;
                    }
                    continue;
                }
                failedInRow = 0;
            }
            if (hit.Upc12 == null) continue;
            found++;
            // Already on file under another name? Then the issues join that series.
            var existing = _db.Covers.AsNoTracking().Where(c => c.Barcode.StartsWith(hit.Upc12)).Select(c => c.Issue.Series).FirstOrDefault();
            var have = existing == null ? new HashSet<float>() : _db.Issues.AsNoTracking().Where(i => i.SeriesId == existing.Id).Select(i => i.IssueNumber).ToHashSet();
            foreach (var (entry, fileId, month, publisher) in run.Items)
            {
                if (have.Contains(entry.IssueNumber)) continue;
                ready.Add(new PreviewsCandidate(existing?.Id ?? 0, existing?.Name ?? hit.GcdName ?? run.Title, existing?.StartYear ?? hit.Year,
                    entry, fileId, FirstWednesday(month), hit.Upc12, publisher));
            }
        }
        Save();
        trace.AppendLine($"  GCD: {looked} new lookup(s); {found} of {done} run(s) have a series barcode.");
        return OnePerIssue(ready);
    }

    // An issue listed twice under one series barcode: a launch teased 9+
    // months early, or a #1 listed again later (YFNS #1 re-listed 2025-09,
    // after #2 - live, 2026-12-02). Keep the listing that fits between the
    // issues listed only once; the latest if none or several fit.
    internal static List<PreviewsCandidate> OnePerIssue(List<PreviewsCandidate> ready) =>
        ready.GroupBy(c => c.Upc12).SelectMany(series =>
        {
            var byIssue = series.GroupBy(c => c.Entry.IssueNumber).ToList();
            var known = byIssue.Where(g => g.Count() == 1).ToDictionary(g => g.Key, g => g.Single().Release);
            return byIssue.Select(g => (g.Where(c => FitsRun(known, g.Key, c.Release)).MaxBy(c => c.Release) ?? g.MaxBy(c => c.Release))!);
        }).ToList();

    private static string NameKey(string name) =>
        SeriesNameKey.Normalize(Regex.Replace(name, @"^THE\s+", "", RegexOptions.IgnoreCase)).ToUpperInvariant();

    // Repair for issues added before GcdDump.Find checked on-sale months
    // (2026-12-02 Repair: 74 issues): a same-named run's listing gave them
    // its date, writer and description - Deadpool (2022) #1 dated 2024. Their
    // barcode and covers are right. Each is re-dated from the PDF listing of
    // that issue whose month matches GCD's on-sale month for the barcode; GCD
    // only picks the listing, everything written comes from the PDF.
    private string RepairPdfIssueDates(bool dryRun, out int found)
    {
        var trace = new StringBuilder();
        trace.AppendLine("6b. PDF issues dated from another volume's listing");
        trace.AppendLine(new string('-', 60));
        found = 0;
        var gcd = GcdDump.Load(null);
        if (gcd == null) { trace.AppendLine($"No GCD data found in {GcdDump.Folder} - skipped."); return trace.ToString(); }
        static int Months(DateOnly a, DateOnly b) => (b.Year - a.Year) * 12 + b.Month - a.Month;

        var wrong = _db.Issues.Include(i => i.Series).Include(i => i.Covers)
            .Where(i => i.ReleaseDate != null && i.Covers.Any(c => c.Distributor == DistributorArchive.Prh && c.SourceRowKey!.StartsWith("pdf ")))
            .ToList()
            .Select(i => (Issue: i, OnSale: VolumeUpcOf(i) is string u && gcd.SeriesOf(u)?.Issues.GetValueOrDefault((int)i.IssueNumber) is DateOnly d ? d : (DateOnly?)null))
            .Where(x => x.OnSale is DateOnly d && Months(d, x.Issue.ReleaseDate!.Value) is < -4 or > 2) // same window as OnSaleAround
            .ToList();
        if (wrong.Count == 0) { trace.AppendLine("Nothing to repair."); return trace.ToString(); }

        var listings = LoadPreviewsPdfs(trace)
            .SelectMany(p => p.Pdf.Entries.Select(e => (Key: GcdService.SeriesKey(e.SeriesName), e.IssueNumber, Entry: e, p.File.Id, Month: MonthOf(p.File))))
            .ToLookup(l => (l.Key, l.IssueNumber));
        int manual = 0;
        foreach (var (issue, onSale) in wrong)
        {
            var d = onSale!.Value;
            var pick = listings[(GcdService.SeriesKey(issue.Series!.Name), issue.IssueNumber)]
                .Where(l => Months(d, l.Month) is >= -4 and <= 2).OrderBy(l => Math.Abs(Months(d, l.Month))).FirstOrDefault();
            if (pick.Entry == null)
            {
                manual++;
                trace.AppendLine($"  {issue.Series.Name} #{issue.IssueNumber:0}: on file {issue.ReleaseDate:MM/yyyy}, barcode's issue went on sale {d:MM/yyyy}; no PDF listing that month - needs a manual look");
                continue;
            }
            found++;
            var release = FirstWednesday(pick.Month);
            trace.AppendLine($"  {issue.Series.Name} (#{issue.SeriesId}) #{issue.IssueNumber:0}: {issue.ReleaseDate:MM/dd/yyyy} -> {release:MM/dd/yyyy}");
            if (dryRun) continue;
            issue.ReleaseDate = release;
            issue.FocDate = release.AddDays(-21);
            issue.Author = pick.Entry.Writers ?? "";
            issue.Penciler = pick.Entry.Artists ?? "";
            foreach (var c in issue.Covers.Where(c => c.Distributor == DistributorArchive.Prh && c.SourceRowKey!.StartsWith("pdf ")))
            {
                c.Description = pick.Entry.Description;
                if (pick.Entry.Price != null) c.Price = pick.Entry.Price.Value;
                c.SourceFileId = pick.Id;
                c.SourceRowKey = $"pdf p{pick.Entry.Page}";
            }
        }
        if (!dryRun && found > 0) _db.SaveChanges();
        trace.AppendLine($"{found} issue(s) {(dryRun ? "to re-date" : "re-dated")}{(manual > 0 ? $", {manual} need a manual look" : "")}.");
        return trace.ToString();
    }

    private static DateOnly MonthOf(SourceFile f) => DateOnly.ParseExact(f.Period + "-01", "yyyy-MM-dd");

    // How many months this PDF's guessed month is off, judged by the books it
    // lists that are already on file with a date: the most common difference,
    // if at least 3 agree; otherwise 0. (IDW/Dark Horse run ~4 months ahead,
    // Marvel/BOOM! ~3 - the guess is Marvel's.)
    private static int MonthCorrection(List<PreviewsEntry> entries, Func<string, IEnumerable<Dictionary<float, DateOnly>>> knownFor, DateOnly guess)
    {
        var votes = new List<int>();
        foreach (var e in entries)
            foreach (var known in knownFor(NameKey(e.SeriesName)))
                if (known.TryGetValue(e.IssueNumber, out var shipped))
                    votes.Add((shipped.Year - guess.Year) * 12 + shipped.Month - guess.Month);
        var top = votes.Where(d => Math.Abs(d) <= 3).GroupBy(d => d).OrderByDescending(g => g.Count()).FirstOrDefault();
        return top != null && top.Count() >= 3 ? top.Key : 0;
    }

    // The neighbour must be a real neighbour: within 50 numbers (the same cap
    // FindGapNumbers uses). ASM (2025) also carries legacy #1000-1010, and
    // measuring a 2023 "ASM #37" against #1000 let a 963-issue gap excuse any
    // date (found in the live scan 2026-12-02). Months between them must fit
    // the numbers both ways: at most one issue a month slower than monthly,
    // and no faster than four a month.
    internal const int MaxNeighbourDistance = 50;

    internal static bool FitsRun(Dictionary<float, DateOnly> known, float n, DateOnly month)
    {
        static int Months(DateOnly a, DateOnly b) => (b.Year - a.Year) * 12 + b.Month - a.Month;
        static bool Fits(int months, float issues) => months >= 0 && months <= issues + 1 && months >= issues / 4 - 1;
        var later = known.Where(k => k.Key > n && k.Key - n <= MaxNeighbourDistance).OrderBy(k => k.Key).FirstOrDefault();
        if (later.Key > 0) return Fits(Months(month, later.Value), later.Key - n);
        var earlier = known.Where(k => k.Key < n && n - k.Key <= MaxNeighbourDistance).OrderByDescending(k => k.Key).FirstOrDefault();
        if (earlier.Key > 0) return Fits(Months(earlier.Value, month), n - earlier.Key);
        return false;
    }

    private static DateOnly FirstWednesday(DateOnly month)
    {
        var d = new DateOnly(month.Year, month.Month, 1);
        while (d.DayOfWeek != DayOfWeek.Wednesday) d = d.AddDays(1);
        return d;
    }

    // Adds each candidate: a printed barcode is taken as is (its image is
    // fetched if PRH has one); a built one only when PRH's image server
    // confirms it. Then every variant (cover digit 2-9) PRH has a real image
    // for. Letters go A, B, C... in barcode order; variant artists aren't
    // guessed from the PDF. A series not on file is created from the PDF title.
    public (int Issues, int Covers, int Unconfirmed) ApplyPreviews(List<PreviewsCandidate> ready, AutoFetchResult result, StringBuilder trace,
        Action<string>? onProgress, CancellationToken cancel)
    {
        FetchPrhPlaceholderHashIfUnknown();
        int issues = 0, covers = 0, unconfirmed = 0, failedInRow = 0, done = 0;
        var created = new Dictionary<string, Series>(); // series UPC -> series made this run
        foreach (var c in ready)
        {
            if (cancel.IsCancellationRequested) break;
            if (++done % 5 == 0) onProgress?.Invoke($"PRH back issues {done}/{ready.Count} ({issues} added)...");
            try
            {
                var stem = $"{c.Upc12}{(int)c.Entry.IssueNumber:000}";
                var mainImage = PrhRealImage($"{stem}11");
                failedInRow = 0;
                if (mainImage == null && !c.BarcodePrinted) { unconfirmed++; continue; }

                Series series;
                if (c.SeriesId != 0) series = _db.AllSeries.Include(s => s.Issues).First(s => s.Id == c.SeriesId);
                else if (!created.TryGetValue(c.Upc12, out series!))
                {
                    series = new Series { Name = c.SeriesName, StartYear = c.StartYear };
                    _db.AllSeries.Add(series);
                    _db.SaveChanges(); // needs an Id for its archive folder
                    created[c.Upc12] = series;
                }
                if (series.Issues.Any(i => i.IssueNumber == c.Entry.IssueNumber && i.Type == IssueType.SingleIssue)) continue;

                var issue = new Issue
                {
                    Series = series, IssueNumber = c.Entry.IssueNumber, Type = IssueType.SingleIssue, Publisher = c.Publisher.ToUpperInvariant(),
                    Author = c.Entry.Writers ?? "", Penciler = c.Entry.Artists ?? "",
                    ReleaseDate = c.Release, FocDate = c.Release.AddDays(-21)
                };
                var folder = Archive.IssueFolder(series, null, issue);
                var letters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                for (var digit = 1; digit <= 9; digit++)
                {
                    var barcode = $"{stem}{digit}1";
                    var image = digit == 1 ? mainImage : PrhRealImage(barcode);
                    if ((image == null && digit != 1) || _db.Covers.Any(x => x.Barcode == barcode)) continue;
                    var letter = digit == 1 ? "A" : NextFreeLetter(letters, skipA: true);
                    letters.Add(letter);
                    string? path = null;
                    if (image != null)
                    {
                        path = Path.Combine(folder, DistributorArchive.SafeName($"{letter} {barcode}") + ".jpg");
                        File.WriteAllBytes(path, image);
                    }
                    issue.Covers.Add(new Cover
                    {
                        Barcode = barcode, CoverLetter = letter, CoverArtist = digit == 1 ? c.Entry.CoverArtist : null,
                        Price = c.Entry.Price ?? 0, Description = c.Entry.Description, CoverImagePath = path,
                        Distributor = DistributorArchive.Prh, SourceFileId = c.SourceFileId, SourceRowKey = $"pdf p{c.Entry.Page}"
                    });
                    covers++;
                }
                _db.Issues.Add(issue);
                series.Issues.Add(issue);
                issues++;
                trace.AppendLine($"  {series.Name} ({series.StartYear}) #{c.Entry.IssueNumber:0}: {issue.Covers.Count} cover(s), {c.Release:MM/dd/yyyy}{(c.BarcodePrinted ? " (barcode printed)" : "")}{(c.SeriesId == 0 ? " [new series]" : "")}");
                if (issues % 10 == 0) _db.SaveChanges();
            }
            catch (Exception ex) when (PrhWebsiteFetcher.IsNetworkFailure(ex))
            {
                if (++failedInRow >= PrhWebsiteFetcher.MaxConsecutiveNetworkFailures)
                {
                    result.Errors.Add($"Stopped adding PRH back issues after {failedInRow} network failures in a row ({ex.Message}). Run Repair again to continue.");
                    break;
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or DbUpdateException)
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
