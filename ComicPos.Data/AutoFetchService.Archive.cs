using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Lunar/PRH as the only catalog sources (2026-12-01). Everything here works
// from the local DistributorArchive first and only goes online for files that
// can still change (current/future weeks and catalogs) or images not yet on
// disk. See DistributorArchive for the folder layout.
public partial class AutoFetchService
{
    private DistributorArchive? _archive;
    private DistributorArchive Archive => _archive ??= new DistributorArchive(_db, _storeSettings);

    // The SourceFile the import running right now came from - set by the two
    // import methods, consumed by MarkImportedSource once their save finishes.
    private SourceFile? _lastImportSource;

    public string ArchiveSourcesFolder
    {
        get { Archive.RegisterLegacyFiles(); return Archive.SourcesFolder; }
    }

    // Every import path (download, manual upload, re-import) lands here, so
    // every file that ever fed the catalog is archived and traceable. A file
    // already archived is recognised by checksum and not stored again.
    private SourceFile? ArchiveForImport(string filePath, string distributor, IEnumerable<DateOnly?> dates, StringBuilder trace)
    {
        try
        {
            var bytes = File.ReadAllBytes(filePath);
            var sha = DistributorArchive.Sha256Of(bytes);
            var known = _db.SourceFiles.FirstOrDefault(f => f.Sha256 == sha && f.Distributor == distributor);
            if (known != null) return known;

            var name = Path.GetFileNameWithoutExtension(filePath);
            var common = dates.OfType<DateOnly>().GroupBy(d => d).OrderByDescending(g => g.Count()).Select(g => (DateOnly?)g.Key).FirstOrDefault();
            string kind, period;
            if (distributor == DistributorArchive.Prh)
            {
                kind = "catalog";
                var m = Regex.Match(name, @"\d{4}-\d{2}");
                period = m.Success ? m.Value : common?.ToString("yyyy-MM", CultureInfo.InvariantCulture) ?? "unknown";
            }
            else
            {
                kind = name.Contains("foc", StringComparison.OrdinalIgnoreCase) ? "foc" : "release";
                var m = Regex.Match(name, @"\d{4}-\d{2}-\d{2}");
                period = m.Success ? m.Value : common?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "unknown";
            }
            var (file, _) = Archive.Store(distributor, kind, period, bytes, Path.GetFileName(filePath), null);
            trace.AppendLine($"Archived as {file.RelativePath}.");
            return file;
        }
        catch (Exception ex)
        {
            trace.AppendLine($"Couldn't archive {Path.GetFileName(filePath)}: {ex.Message} (import continues without source tracking).");
            return null;
        }
    }

    private void MarkImportedSource(string? error, int rows)
    {
        var f = _lastImportSource;
        _lastImportSource = null;
        if (f == null) return;
        try { Archive.MarkImported(f, rows, error); } catch { /* tracking only */ }
    }

    private bool ImportArchived(SourceFile file, bool isLunar, AutoFetchResult result, StringBuilder trace, Action<string>? onProgress)
    {
        var path = Archive.FullPath(file);
        var sub = isLunar ? ImportLunarDistributionRelease(path, onProgress) : ImportPrhCatalogRelease(path, onProgress);
        result.NewIssuesAdded += sub.NewIssuesAdded;
        result.CoversBackfilled += sub.CoversBackfilled;
        result.CoverVariantsAdded += sub.CoverVariantsAdded;
        result.Added.AddRange(sub.Added);
        result.Errors.AddRange(sub.Errors);
        result.Saved = sub.Saved;
        trace.AppendLine(sub.Trace);
        return sub.Saved;
    }

    // ---- Lunar/PRH sync (replaces the old ComicList/Comic Vine weekly check) ----

    // An issue's dates are set once, when it's created; a later Lunar row only
    // corrects a date that's already past (a reprint's row must not re-date the
    // original). So a book made from an early guess kept it: Absolute Green
    // Lantern #23, made 2026-12-03 from an old estimate, showed #22's Feb 3
    // while Lunar's own row says Mar 3 (2026-12-20). For books not out yet the
    // newest Lunar file listing the cover is right - that also catches a book
    // that slipped. Only Lunar's weekly files for the coming weeks are read.
    private string RepairUpcomingLunarDates(bool dryRun, out int found)
    {
        var trace = new StringBuilder();
        trace.AppendLine("4e. Upcoming books dated differently from Lunar's newest listing");
        trace.AppendLine(new string('-', 60));
        found = 0;
        var today = DateOnly.FromDateTime(DateTime.Today);
        var since = today.AddDays(-7).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var newest = new Dictionary<string, (DateOnly Release, DateOnly? Foc)>();
        var files = _db.SourceFiles.AsNoTracking().Where(f => f.Distributor == DistributorArchive.Lunar && f.Kind == "release").ToList()
            .Where(f => string.CompareOrdinal(f.Period, since) >= 0).OrderBy(f => f.DownloadedAt).ThenBy(f => f.Period);
        foreach (var f in files)
        {
            var path = Archive.FullPath(f);
            if (!File.Exists(path)) continue;
            foreach (var r in ComicPos.Importers.LunarDistributionParser.Parse(path).Rows)
                if (r.ReleaseDate is { } d && !string.IsNullOrWhiteSpace(r.Upc)) newest[r.Upc.Trim()] = (d, r.FocDate); // newer file wins
        }

        var issues = _db.Issues.Include(i => i.Series).Include(i => i.Covers)
            .Where(i => i.ReleaseDate >= today && i.Covers.Any(c => c.Distributor == DistributorArchive.Lunar)).ToList();
        foreach (var issue in issues)
        {
            var upc = issue.Covers.Where(c => !CoverLabel.IsReprint(c)).OrderBy(c => c.CoverLetter)
                .Select(c => BarcodeDigits(c.Barcode)).FirstOrDefault(newest.ContainsKey);
            if (upc == null) continue;
            var (release, foc) = newest[upc];
            var focWanted = foc ?? release.AddDays(-21);
            if (issue.ReleaseDate == release && issue.FocDate == focWanted) continue;
            found++;
            if (found <= 300) trace.AppendLine($"  {issue.Series.Name} #{issue.IssueNumber:0.##}: street {issue.ReleaseDate:MM/dd/yyyy} -> {release:MM/dd/yyyy}, FOC {issue.FocDate:MM/dd/yyyy} -> {focWanted:MM/dd/yyyy}");
            if (dryRun) continue;
            issue.ReleaseDate = release;
            issue.FocDate = focWanted;
        }
        if (!dryRun && found > 0) _db.SaveChanges();
        trace.AppendLine($"{found} upcoming issue(s) {(dryRun ? "to re-date" : "re-dated")}.");
        return trace.ToString();
    }

    public AutoFetchResult SyncDistributors(Action<string>? onProgress = null) =>
        WithSharedSeriesGraph(() => SyncDistributorsCore(onProgress));

    private AutoFetchResult SyncDistributorsCore(Action<string>? onProgress)
    {
        var result = new AutoFetchResult();
        var trace = new StringBuilder();
        trace.AppendLine($"Lunar + PRH sync at {DateTime.Now:yyyy-MM-dd HH:mm:ss} (archive: {Archive.Root})");
        trace.AppendLine(new string('=', 60));
        var moved = Archive.RegisterLegacyFiles();
        if (moved > 0) trace.AppendLine($"Moved {moved} older source file(s) into the archive.");

        // Lunar: the last few weeks (late changes) and every future week it
        // already lists - its in-store chain runs months ahead (Dec 2026 had
        // 1,483 products with hi-res covers on 2026-12-01). Settled weeks
        // already archived are skipped without a download.
        try
        {
            onProgress?.Invoke("Lunar: reading this week's release date...");
            var html = LunarWebsiteFetcher.Http.GetStringAsync("https://www.lunardistribution.com/").GetAwaiter().GetResult();
            var start = LunarWebsiteFetcher.FindDataVal(html, "release")?.Split(' ')[0];
            if (start == null) throw new InvalidOperationException("couldn't find the release-date button on lunardistribution.com");
            trace.AppendLine("-- Lunar: recent weeks --");
            WalkAndImportLunarDates("/home/instoreproducts", "release", start, direction: -1, maxSteps: 6, result, trace, onProgress);
            trace.AppendLine("-- Lunar: upcoming weeks --");
            WalkAndImportLunarDates("/home/instoreproducts", "release", start, direction: +1, maxSteps: 120, result, trace, onProgress);
        }
        catch (Exception ex)
        {
            var line = $"Lunar sync stopped: {ex.Message}";
            result.Errors.Add(line);
            trace.AppendLine(line);
        }

        // PRH: every catalog its archive lists; past ones already archived are skipped.
        try
        {
            onProgress?.Invoke("PRH: reading the catalog archive...");
            var codes = PrhWebsiteFetcher.DiscoverAvailableCatalogCodesAsync(onProgress).GetAwaiter().GetResult();
            trace.AppendLine($"-- PRH: {codes.Count} catalog(s) listed --");
            foreach (var code in codes)
            {
                onProgress?.Invoke($"PRH catalog {code}...");
                FetchOnePrhCatalog(code, result, trace, onProgress);
            }
        }
        catch (Exception ex)
        {
            var line = $"PRH sync stopped: {ex.Message}";
            result.Errors.Add(line);
            trace.AppendLine(line);
        }

        // Before FileCoverImagesIntoSeries below, which files the new pictures.
        try
        {
            trace.AppendLine("-- Newer cover pictures --");
            var refreshed = RefreshCoverPictures(trace, onProgress);
            if (refreshed > 0) result.Added.Add($"{refreshed} cover(s) updated to the distributor's newer picture");
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Cover refresh stopped: {ex.Message}");
        }

        try
        {
            var filed = FileCoverImagesIntoSeries(cancel: default);
            if (filed > 0) trace.AppendLine($"{filed} new cover image(s) filed into their series folders.");
        }
        catch (Exception ex) { result.Errors.Add($"Filing cover images into series folders stopped: {ex.Message}"); }

        try { SyncPrhPublisherPdfs(result, trace, onProgress); }
        catch (Exception ex) { result.Errors.Add($"PRH publisher PDFs stopped: {ex.Message}"); }

        // New books in those PDFs (2026-12-06): the weekly sync only looks for
        // what's coming out. Back issues from older PDFs, and anything that
        // fixes books already on file, stay Repair Catalog's job.
        try
        {
            var from = DateOnly.FromDateTime(DateTime.Today).AddDays(-30);
            var upcoming = BuildPreviewsPlan(new StringBuilder()).Ready.Where(c => c.Release >= from).ToList();
            trace.AppendLine($"-- PRH publisher PDFs: {upcoming.Count} upcoming book(s) not on file --");
            var (pi, pc, pu) = ApplyPreviews(upcoming, result, trace, onProgress, default);
            if (pi > 0) result.Added.Add($"{pi} upcoming issue(s), {pc} cover(s), from PRH's publisher PDFs");
            if (pu > 0) trace.AppendLine($"{pu} not confirmed by PRH's image server yet (tried again next week).");
        }
        catch (Exception ex) { result.Errors.Add($"PRH publisher PDF books stopped: {ex.Message}"); }

        // This week's new books take the letters their covers' labels state (see RepairStatedCoverLetters).
        try { trace.AppendLine(RepairStatedCoverLetters(dryRun: false, out _)); }
        catch (Exception ex) { result.Errors.Add($"Cover letters: {ex.Message}"); }
        // And upcoming books take this week's Lunar dates (see RepairUpcomingLunarDates).
        try { trace.AppendLine(RepairUpcomingLunarDates(dryRun: false, out _)); }
        catch (Exception ex) { result.Errors.Add($"Upcoming dates: {ex.Message}"); }

        trace.AppendLine(new string('=', 60));
        trace.AppendLine($"Done: {result.NewIssuesAdded} new issue(s), {result.CoverVariantsAdded} new cover(s), {result.Errors.Count} error(s).");
        result.Trace = trace.ToString();
        DebugLog.WriteCheckNowLog(result.Trace);
        onProgress?.Invoke($"Done - {result.NewIssuesAdded} new issue(s) from Lunar and PRH.");
        return result;
    }

    // One-time fill of Issue.Format (added 2026-12-04) for books imported before
    // it existed: PRH's archived catalogs, matched by each cover's UPC/ISBN.
    public int BackfillPrhFormats()
    {
        var byUpc = PrhRowsByUpc();
        var filled = 0;
        foreach (var issue in _db.Issues.Include(i => i.Covers).Where(i => i.Format == null && i.Covers.Any(c => c.Distributor == DistributorArchive.Prh)).ToList())
        {
            issue.Format = issue.Covers.Select(c => c.SourceRowKey != null && byUpc.TryGetValue(c.SourceRowKey, out var row) ? row.Format : null).FirstOrDefault(x => x != null);
            if (issue.Format != null) filled++;
        }
        _db.SaveChanges();
        return filled;
    }

    // ---- source-row index (extracted metadata, kept apart from the originals) ----

    // One distributor row, without its image bytes. Cached per source file as
    // Metadata/rows-{sha}.json, so a scan reads JSON instead of re-parsing
    // hundreds of XLSX files with embedded pictures.
    private sealed record SourceRow(string Dist, int FileId, string? Key, string? Upc, string? Series, float? Issue,
        DateOnly? Release, string? Publisher, string Title, string? Variant, int? Type);

    private List<SourceRow> LoadSourceIndex(Action<string>? onProgress, StringBuilder trace)
    {
        var rows = new List<SourceRow>();
        var meta = Path.Combine(Archive.Root, "Metadata");
        Directory.CreateDirectory(meta);
        var files = _db.SourceFiles.AsNoTracking().Where(f => !f.Kind.StartsWith(PreviewsKind)).OrderBy(f => f.Period).ToList(); // PDFs: see AutoFetchService.Previews
        int parsed = 0, cached = 0, missingFiles = 0;
        foreach (var f in files)
        {
            var cache = Path.Combine(meta, $"rows-{f.Sha256}.json");
            List<SourceRow>? list = null;
            if (File.Exists(cache))
            {
                try { list = JsonSerializer.Deserialize<List<SourceRow>>(File.ReadAllText(cache)); cached++; } catch { list = null; }
            }
            if (list == null)
            {
                var path = Archive.FullPath(f);
                if (!File.Exists(path)) { missingFiles++; continue; }
                onProgress?.Invoke($"Reading {f.Distributor} {f.Period} ({f.OriginalName})...");
                try
                {
                    list = f.Distributor == DistributorArchive.Lunar
                        ? ComicPos.Importers.LunarDistributionParser.Parse(path).Rows
                            .Select(r => new SourceRow(f.Distributor, f.Id, r.ProductCode, r.Upc, r.SeriesName, r.IssueNumber, r.ReleaseDate,
                                r.Publisher, r.RawTitle, r.PrintingLabel ?? r.VariantText, null)).ToList()
                        : ComicPos.Importers.PrhCatalogParser.Parse(path).Rows
                            .Select(r => new SourceRow(f.Distributor, f.Id, r.Upc, r.Upc, r.SeriesName, r.IssueNumber, r.ReleaseDate,
                                r.Publisher, r.RawTitle, r.VariantText, (int)r.TypeHint)).ToList();
                    File.WriteAllText(cache, JsonSerializer.Serialize(list));
                    parsed++;
                }
                catch (Exception ex) { trace.AppendLine($"  couldn't read {f.RelativePath}: {ex.Message}"); continue; }
            }
            // FileId in a cache written for an earlier row of the same bytes may differ.
            rows.AddRange(list.Select(r => r with { FileId = f.Id }));
        }
        trace.AppendLine($"Source index: {files.Count} archived file(s) ({parsed} parsed, {cached} from cache{(missingFiles > 0 ? $", {missingFiles} missing on disk" : "")}), {rows.Count} row(s).");
        return rows;
    }

    // ---- Repair Catalog -----------------------------------------------------

    public CatalogScan ScanCatalog(Action<string>? onProgress = null)
    {
        var scan = new CatalogScan { At = DateTime.Now };
        var trace = new StringBuilder();
        trace.AppendLine($"Catalog scan at {scan.At:yyyy-MM-dd HH:mm:ss}");
        trace.AppendLine(new string('=', 60));
        var moved = Archive.RegisterLegacyFiles();
        if (moved > 0) trace.AppendLine($"Moved {moved} older source file(s) into the archive.");

        var plan = BuildRepairPlan(onProgress, trace);
        scan.Lines.AddRange(plan.Lines);

        onProgress?.Invoke("Matching PRH's publisher PDFs against the catalog...");
        var previews = BuildPreviewsPlan(trace);
        scan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Single issues in PRH's publisher PDFs (Marvel, IDW, Dark Horse, BOOM!...) that aren't on file",
            Detected = previews.Ready.Count, Repairable = previews.Ready.Count,
            Note = $"{previews.Printed} have their barcode printed in the PDF (IDW, Dark Horse; {previews.NewSeries} of those start a series not on file yet). The rest get their barcode from the series on file and are added only when PRH's image server confirms it. {previews.Listed} listings read from {_db.SourceFiles.Count(f => f.Kind.StartsWith(PreviewsKind))} PDF(s); {previews.NoSeries} are for series not on file with no barcode printed, and are left out."
        });
        trace.AppendLine();
        trace.AppendLine($"Back issues PRH's publisher PDFs list (first 400 of {previews.Ready.Count}):");
        foreach (var c in previews.Ready.Take(400)) trace.AppendLine($"  {c.SeriesName} ({(c.SeriesId == 0 ? "new series" : c.StartYear.ToString())}) #{c.Entry.IssueNumber:0} - {c.Release:MM/dd/yyyy}{(c.BarcodePrinted ? " [barcode printed]" : "")}");
        var runIssues = previews.Unknown.Sum(r => r.Items.Count);
        scan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Single issues in PRH's PDFs whose series isn't on file (barcode looked up on GCD)",
            Detected = runIssues, Repairable = runIssues,
            Note = $"{previews.Unknown.Count} run(s), e.g. Magik (2025). Neither PRH nor Lunar has their barcode any more, so Repair looks up each run's series barcode once on GCD (barcode only - your choice), then adds an issue only when PRH's image server confirms it. With GCD's downloaded database in {GcdDump.Folder} this takes minutes; without it GCD's website allows about 20 runs an hour (Stop and resume is safe, lookups are kept)."
        });
        trace.AppendLine();
        trace.AppendLine($"Runs with no series on file (first 300 of {previews.Unknown.Count}):");
        foreach (var r in previews.Unknown.OrderBy(r => r.Title).Take(300))
            trace.AppendLine($"  {r.Title}: #{string.Join(",", r.Items.Select(i => i.Entry.IssueNumber).OrderBy(n => n))} from {r.MinMonth:MM/yyyy}");

        onProgress?.Invoke("Checking duplicates, cover letters and collected-edition links...");
        var structural = RepairCatalogData(dryRun: true);
        foreach (var line in structural.Added)
        {
            var n = int.TryParse(line.Split(' ')[0], out var v) ? v : 0;
            scan.Lines.Add(new CatalogRepairLine { Problem = line[(line.IndexOf(' ') + 1)..], Detected = n, Repairable = n });
        }
        trace.AppendLine();
        trace.AppendLine(structural.Trace);

        onProgress?.Invoke("Checking each issue has its Cover A...");
        var coverA = RepairCoverAGaps(dryRun: true, out var missingA);
        _db.ChangeTracker.Clear();
        scan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Cover A gaps, issues split across same-named series, empty duplicate issues",
            Detected = missingA, Repairable = missingA,
            Note = "One issue filed in two same-named series (GCD links their covers), GCD covers filed under a duplicate series or away from their main issue, main covers in archived Lunar/PRH rows, GCD main covers lettered B, and coverless duplicates of an issue that has covers. Emptied duplicates are deleted only when nothing uses them."
        });
        trace.AppendLine();
        trace.AppendLine(coverA);

        scan.Trace = trace.ToString();
        DebugLog.WriteCheckNowLog(scan.Trace);
        onProgress?.Invoke("Scan finished.");
        return scan;
    }

    private sealed class RepairPlan
    {
        public List<CatalogRepairLine> Lines { get; } = new();
        public List<SourceFile> FilesToReimport { get; } = new();
        public List<(Cover Cover, SourceRow Row)> ToStamp { get; } = new();
        public List<(Cover Cover, SourceRow? Row)> CoversToFetch { get; } = new();
        public List<(Cover Cover, Issue Target)> ToMove { get; } = new();
    }

    private RepairPlan BuildRepairPlan(Action<string>? onProgress, StringBuilder trace)
    {
        var plan = new RepairPlan();
        var index = LoadSourceIndex(onProgress, trace);
        onProgress?.Invoke("Comparing the archive against the catalog...");

        var tracked = (_storeSettings.Load().TrackedPublishers ?? "")
            .Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
        bool IsTracked(string? p) => tracked.Count == 0 || string.IsNullOrWhiteSpace(p)
            || tracked.Any(t => p.Contains(t, StringComparison.OrdinalIgnoreCase));

        var covers = _db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series).ToList();
        var byBarcode = covers.GroupBy(c => BarcodeDigits(c.Barcode)).ToDictionary(g => g.Key, g => g.ToList());
        var rowByBarcode = new Dictionary<string, SourceRow>();
        var rowByLunarKey = new Dictionary<string, SourceRow>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in index)
        {
            if (r.Upc != null && IsRealBarcode(r.Upc)) rowByBarcode.TryAdd(BarcodeDigits(r.Upc), r); // oldest file wins - the original solicitation
            if (r.Dist == DistributorArchive.Lunar && r.Key != null) rowByLunarKey.TryAdd(r.Key, r);
        }
        var files = _db.SourceFiles.ToDictionary(f => f.Id);
        var today = DateOnly.FromDateTime(DateTime.Today);

        // 1. Rows in the archive that never made it into the catalog, and issues
        //    dated later than an original-printing row says they shipped.
        var missingRows = new List<SourceRow>();
        var lateRows = new List<SourceRow>();
        var untrackedSkipped = 0;
        foreach (var r in index)
        {
            if (r.Upc == null || !IsRealBarcode(r.Upc)) continue;
            if (!IsTracked(r.Publisher)) { untrackedSkipped++; continue; }
            if (!byBarcode.TryGetValue(BarcodeDigits(r.Upc), out var onFile)) { missingRows.Add(r); continue; }
            var issue = onFile[0].Issue;
            if (r.Release is DateOnly d && d <= today && issue.ReleaseDate > d
                && !ReprintLabel.IsMatch(r.Variant ?? "") && !ReprintLabel.IsMatch(r.Title))
                lateRows.Add(r);
        }
        var missingIssues = missingRows.Where(r => r.Series != null && r.Issue != null)
            .Select(r => (SeriesNameKey.Normalize(r.Series!).ToUpperInvariant(), r.Issue!.Value)).Distinct().Count();
        // 1b. Covers sitting on the wrong volume's issue: a cover whose 12-digit
        //     volume UPC is the minority on its issue, when exactly one other issue
        //     with the same series name and number carries that volume (2025
        //     ZATANNA #1's incentive covers filed on the 2026 ZATANNA #1). These
        //     showed up as "late dates" and can't be fixed by re-importing, since
        //     the barcode is already taken by the wrong issue.
        var issuesByKey = covers.Select(c => c.Issue).Distinct()
            .GroupBy(i => (SeriesNameKey.Normalize(i.Series.Name).ToUpperInvariant(), i.IssueNumber))
            .ToDictionary(g => g.Key, g => g.ToList());
        foreach (var issue in covers.Select(c => c.Issue).Distinct())
        {
            var vols = issue.Covers.Select(c => (Cover: c, Vol: VolumeUpcOf(c.Barcode))).Where(x => x.Vol != null).ToList();
            if (vols.Count < 2) continue;
            var groups = vols.GroupBy(x => x.Vol!).OrderByDescending(g => g.Count()).ToList();
            if (groups.Count < 2 || groups[0].Count() == groups[1].Count()) continue; // no clear home volume
            foreach (var minority in groups.Skip(1))
            {
                var key = (SeriesNameKey.Normalize(issue.Series.Name).ToUpperInvariant(), issue.IssueNumber);
                var targets = issuesByKey.GetValueOrDefault(key, new())
                    .Where(t => t.Id != issue.Id && t.Covers.Any(c => VolumeUpcOf(c.Barcode) == minority.Key)).ToList();
                if (targets.Count != 1) continue;
                foreach (var x in minority) plan.ToMove.Add((x.Cover, targets[0]));
            }
        }
        var movedIds = plan.ToMove.Select(m => m.Cover.Id).ToHashSet();
        var parseable = missingRows.Count(r => r.Series != null && r.Issue != null);
        var fixableLate = lateRows.Count(r => byBarcode.TryGetValue(BarcodeDigits(r.Upc!), out var cs) && !cs.Any(c => movedIds.Contains(c.Id)));
        foreach (var id in missingRows.Where(r => r.Series != null && r.Issue != null).Concat(lateRows).Select(r => r.FileId).Distinct())
            if (files.TryGetValue(id, out var f)) plan.FilesToReimport.Add(f);
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Issues/covers in archived Lunar/PRH files but missing from the catalog",
            Detected = missingRows.Count, Repairable = parseable,
            Note = $"{missingIssues} distinct issue(s); re-imported from {plan.FilesToReimport.Count} archived file(s). {missingRows.Count - parseable} row(s) have no issue number the importer can read (e.g. PRH box sets) - listed in the log. {untrackedSkipped} row(s) from publishers outside Tracked Publishers not counted."
        });
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Covers filed under the wrong volume's issue",
            Detected = plan.ToMove.Count, Repairable = plan.ToMove.Count,
            Note = "Moved to the same-numbered issue of the volume its barcode belongs to (cover Id kept, so sales stay linked; holds follow)."
        });
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Release dates later than the original printing shipped",
            Detected = lateRows.Count, Repairable = 0,
            // shortcut: re-import only moves a date when an original-printing row for that
            // exact issue is in the same import group; these {fixableLate} need a per-issue look (listed in the log).
            Note = $"Listed for review in the scan log ({fixableLate} not explained by a wrong-volume cover). Not changed automatically - a source date is never applied over an existing one without the original-printing row."
        });
        trace.AppendLine();
        trace.AppendLine($"Release dates later than an original-printing row: {lateRows.Count}");
        foreach (var r in lateRows.Take(60))
            if (byBarcode.TryGetValue(BarcodeDigits(r.Upc!), out var cs))
                trace.AppendLine($"  {cs[0].Issue.Series.Name} #{cs[0].Issue.IssueNumber:0.##}: on file {cs[0].Issue.ReleaseDate:MM/dd/yyyy}, {r.Dist} row says {r.Release:MM/dd/yyyy} ({r.Title})");
        trace.AppendLine();
        trace.AppendLine($"Covers on the wrong volume: {plan.ToMove.Count}");
        foreach (var (c, t) in plan.ToMove.Take(80))
            trace.AppendLine($"  {c.Issue.Series.Name} ({c.Issue.Series.StartYear}) #{c.Issue.IssueNumber:0.##} cover {c.CoverLetter} {c.Barcode} -> {t.Series.Name} ({t.Series.StartYear}, #{t.SeriesId}) #{t.IssueNumber:0.##}");
        trace.AppendLine();
        trace.AppendLine($"Missing from catalog: {missingRows.Count} row(s), e.g.:");
        foreach (var r in missingRows.Take(60)) trace.AppendLine($"  {r.Dist} {files.GetValueOrDefault(r.FileId)?.Period}: {r.Title} ({r.Upc})");

        // 2. Covers with no record of which distributor supplied them.
        foreach (var c in covers.Where(c => c.Distributor == null))
        {
            SourceRow? row = null;
            if (IsRealBarcode(c.Barcode)) rowByBarcode.TryGetValue(BarcodeDigits(c.Barcode), out row);
            if (row == null && c.Barcode.StartsWith("LUN-", StringComparison.OrdinalIgnoreCase))
                rowByLunarKey.TryGetValue(c.Barcode[4..].Split('#')[0], out row);
            if (row != null) plan.ToStamp.Add((c, row));
        }
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Covers not yet linked to their Lunar/PRH source row",
            Detected = covers.Count(c => c.Distributor == null), Repairable = plan.ToStamp.Count,
            Note = "The rest came from ComicList/Metron/Comic Vine/manual entry and stay as unverified."
        });

        // 3. Covers with no picture on disk.
        var noImage = covers.Where(c => string.IsNullOrWhiteSpace(c.CoverImagePath) || !File.Exists(c.CoverImagePath)).ToList();
        var askedRecently = LoadNoImageCache();
        var knownMisses = 0;
        foreach (var c in noImage)
        {
            if (askedRecently.TryGetValue(c.Id, out var asked) && DateTime.Now - asked < NoImageRecheck
                && !(c.Distributor == DistributorArchive.Lunar && asked < LunarMissesRetryBefore)) { knownMisses++; continue; }
            SourceRow? row = null;
            if (IsRealBarcode(c.Barcode)) rowByBarcode.TryGetValue(BarcodeDigits(c.Barcode), out row);
            if (row == null && c.SourceRowKey != null && c.Distributor == DistributorArchive.Lunar) rowByLunarKey.TryGetValue(c.SourceRowKey, out row);
            if (row == null && c.Barcode.StartsWith("LUN-", StringComparison.OrdinalIgnoreCase)) rowByLunarKey.TryGetValue(c.Barcode[4..].Split('#')[0], out row);
            // Lunar needs its ProductCode; PRH's image CDN answers by barcode.
            if ((row?.Dist == DistributorArchive.Lunar && row.Key != null) || IsPrhShapedBarcode(c.Barcode))
                plan.CoversToFetch.Add((c, row));
        }
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Covers with no image",
            Detected = noImage.Count, Repairable = plan.CoversToFetch.Count,
            Note = $"Downloaded once from Lunar (hi-res) or PRH's image CDN into the series folder. {knownMisses} the distributor had no image for in the last week (asked again after that). {noImage.Count(c => IsGeneratedListBarcode(c.Barcode))} of them are ComicList/Comic Vine stand-ins with no barcode - fixed when a Lunar/PRH row for that issue arrives (Sync), not before."
        });

        var flatPrefix = FlatCoverImagesPrefix;
        var flatCount = _db.Covers.Count(c => c.CoverImagePath != null && c.CoverImagePath.StartsWith(flatPrefix));
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Cover images stored outside their series folder",
            Detected = flatCount, Repairable = flatCount,
            Note = "Moved (not copied) from the old flat CoverImages folder into Series/{Name} [Id]/Issues/..."
        });

        // 4. Stand-ins next to real distributor covers: removed by RepairCatalogData step 4c.

        // 5. Issue-number gaps, split into "a distributor supplies it" and "nobody does".
        var gaps = FindGapNumbers();
        var supplied = 0;
        var sourceKeys = index.Where(r => r.Series != null && r.Issue != null)
            .Select(r => (SeriesNameKey.Normalize(r.Series!).ToUpperInvariant(), r.Issue!.Value)).ToHashSet();
        var notSupplied = new List<string>();
        foreach (var (series, nums) in gaps)
        {
            var key = SeriesNameKey.Normalize(series.Name).ToUpperInvariant();
            var have = nums.Where(n => sourceKeys.Contains((key, n))).ToList();
            supplied += have.Count;
            if (nums.Count > have.Count) notSupplied.Add($"{series.Name} ({series.StartYear}, #{series.Id}): {nums.Count - have.Count} number(s) not in any Lunar/PRH file");
        }
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Gaps in issue numbering",
            Detected = gaps.Sum(g => g.Numbers.Count), Repairable = supplied,
            Note = "Only numbers a Lunar/PRH file actually lists are repairable (included in the first line). The rest neither distributor supplies - kept as known gaps, never invented."
        });
        trace.AppendLine();
        trace.AppendLine("Gaps no distributor file supplies:");
        foreach (var l in notSupplied.Take(150)) trace.AppendLine("  " + l);

        // 6. Information only.
        var unverifiedIssues = _db.Issues.Count(i => !i.Covers.Any(c => c.Distributor != null));
        plan.Lines.Add(new CatalogRepairLine
        {
            Problem = "Issues with no Lunar/PRH-confirmed cover (unverified)",
            Detected = unverifiedIssues, Repairable = 0,
            Note = "Mostly old ComicList/Comic Vine imports. Kept; they become verified when a distributor row for them is imported or stamped above."
        });
        return plan;
    }

    // Same rules as FindIssueNumberGaps: whole numbers from #1 (if the run
    // starts below #200) and holes smaller than 50; facsimile lines skipped.
    private List<(Series Series, List<float> Numbers)> FindGapNumbers() =>
        _db.AllSeries.Include(s => s.Issues).AsNoTracking().ToList()
            .Where(s => !s.Name.Contains("Facsimile", StringComparison.OrdinalIgnoreCase)
                && s.Issues.Count(i => i.Type == IssueType.SingleIssue) >= 3)
            .Select(s =>
            {
                var nums = s.Issues.Where(i => i.Type == IssueType.SingleIssue && i.IssueNumber >= 1 && i.IssueNumber % 1 == 0)
                    .Select(i => (int)i.IssueNumber).Distinct().OrderBy(n => n).ToList();
                var missing = new List<float>();
                if (nums.Count > 0 && nums[0] < 200) missing.AddRange(Enumerable.Range(1, nums[0] - 1).Select(n => (float)n));
                for (var k = 1; k < nums.Count; k++)
                    if (nums[k] - nums[k - 1] < 50) missing.AddRange(Enumerable.Range(nums[k - 1] + 1, nums[k] - nums[k - 1] - 1).Select(n => (float)n));
                return (Series: s, Numbers: missing);
            })
            .Where(x => x.Numbers.Count > 0)
            .ToList();

    public AutoFetchResult RepairCatalog(Action<string>? onProgress = null, CancellationToken cancel = default) =>
        WithSharedSeriesGraph(() => RepairCatalogCore(onProgress, cancel));

    private AutoFetchResult RepairCatalogCore(Action<string>? onProgress, CancellationToken cancel)
    {
        var result = new AutoFetchResult();
        var trace = new StringBuilder();
        trace.AppendLine($"Catalog repair at {DateTime.Now:yyyy-MM-dd HH:mm:ss} (archive: {Archive.Root})");
        trace.AppendLine(new string('=', 60));

        // Safety net first: a full database copy that Settings > Backups can restore.
        try
        {
            onProgress?.Invoke("Backing up the database...");
            trace.AppendLine($"Backup: {new BackupService(_db).BackupNow()}");
        }
        catch (Exception ex)
        {
            result.Errors.Add($"Backup failed, repair not started: {ex.Message}");
            trace.AppendLine(result.Errors[^1]);
            return Finish();
        }

        Archive.RegisterLegacyFiles();
        // Step 0: the issue merges/clean-up of step 2c first, so the re-import
        // below and step 7's start years (and the plan built next) see one DUKE #1, not two (2026-12-02:
        // run only after the imports, the first live Repair still logged 11
        // "already in use" clashes and left DUKE dated 2024). 2c runs again
        // after the imports for anything they add.
        trace.AppendLine();
        trace.AppendLine(RepairCoverAGaps(dryRun: false, out _));
        _db.ChangeTracker.Clear();
        if (_runSeries != null) _runSeries = LoadAllSeriesFromDb(); // the imports' shared graph was loaded before the merges

        var plan = BuildRepairPlan(onProgress, trace);

        // Step 1: re-import archived files that have rows missing from the catalog.
        // Imports only add (matched by barcode) and never delete, so a repeat is safe.
        trace.AppendLine();
        trace.AppendLine($"1. Re-importing {plan.FilesToReimport.Count} archived file(s) with missing rows or late dates");
        foreach (var f in plan.FilesToReimport.OrderBy(f => f.Period))
        {
            if (cancel.IsCancellationRequested) break;
            onProgress?.Invoke($"1/5 Re-importing {f.Distributor} {f.Period}...");
            if (!ImportArchived(f, f.Distributor == DistributorArchive.Lunar, result, new StringBuilder(), onProgress))
                trace.AppendLine($"  {f.RelativePath}: save failed - see errors");
        }
        trace.AppendLine($"  {result.NewIssuesAdded} new issue(s), {result.CoverVariantsAdded} new cover(s).");

        // Step 1b: back issues from PRH's publisher PDFs (printed barcode, or one PRH's image server confirms).
        if (!cancel.IsCancellationRequested)
        {
            onProgress?.Invoke("1/5 Adding back issues from PRH's publisher PDFs...");
            var previews = BuildPreviewsPlan(trace);
            trace.AppendLine();
            trace.AppendLine($"1b. Back issues from PRH's publisher PDFs: {previews.Ready.Count} to check");
            var (pi, pc, pu) = ApplyPreviews(previews.Ready, result, trace, onProgress, cancel);
            trace.AppendLine($"  {pi} issue(s) with {pc} cover(s) added; {pu} not confirmed by PRH's image server (left out).");

            // 1c. Runs whose series isn't on file: series barcode from GCD, then the same PRH confirmation.
            if (!cancel.IsCancellationRequested && previews.Unknown.Count > 0)
            {
                trace.AppendLine();
                trace.AppendLine($"1c. {previews.Unknown.Count} run(s) with no series on file - series barcode from GCD");
                var fromGcd = ResolvePreviewsRuns(previews.Unknown, result, trace, onProgress, cancel);
                var (gi, gc, gu) = ApplyPreviews(fromGcd, result, trace, onProgress, cancel);
                trace.AppendLine($"  {gi} issue(s) with {gc} cover(s) added; {gu} not confirmed by PRH's image server (left out).");
            }
        }

        // Step 2: structural fixes (duplicate letters, split one-shots, Cover A, merged volumes, trade links).
        if (!cancel.IsCancellationRequested)
        {
            onProgress?.Invoke("2/5 Fixing duplicates, cover letters and collected-edition links...");
            var structural = RepairCatalogData(dryRun: false, onProgress);
            trace.AppendLine();
            trace.AppendLine(structural.Trace);
            result.Added.AddRange(structural.Added);
        }

        // Step 2b: move covers filed on the wrong volume's issue.
        if (!cancel.IsCancellationRequested)
        {
            onProgress?.Invoke("2/5 Moving covers filed under the wrong volume...");
            _db.ChangeTracker.Clear();
            var movePlan = BuildRepairPlan(null, new StringBuilder());
            // One letter set per target, kept across the loop: several covers can
            // move into the same issue, and each must see the letters the earlier
            // ones just took (a fresh set per cover made duplicate letters).
            var usedByTarget = new Dictionary<int, HashSet<string>>();
            foreach (var (c, target) in movePlan.ToMove)
            {
                if (!usedByTarget.TryGetValue(target.Id, out var used))
                    usedByTarget[target.Id] = used = target.Covers.Where(x => !movePlan.ToMove.Any(m => m.Cover.Id == x.Id))
                        .Select(x => x.CoverLetter).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var oldIssueId = c.IssueId; var oldLetter = c.CoverLetter;
                var letter = used.Contains(c.CoverLetter) ? NextFreeLetter(used, skipA: true) : c.CoverLetter;
                used.Add(letter);
                foreach (var hold in _db.IssueHolds.Where(h => h.IssueId == oldIssueId && h.CoverLetter == oldLetter))
                { hold.IssueId = target.Id; hold.CoverLetter = letter; }
                trace.AppendLine($"  moved {c.Barcode}: {c.Issue.Series.Name} #{c.Issue.IssueNumber:0.##} {oldLetter} -> {target.Series.Name} ({target.Series.StartYear}) #{target.IssueNumber:0.##} {letter}");
                c.CoverLetter = letter;
                c.IssueId = target.Id;
                c.Issue = target;
            }
            _db.SaveChanges();
            trace.AppendLine($"2b. {movePlan.ToMove.Count} cover(s) moved to their own volume's issue.");
        }

        // Step 2c: issues with covers but no Cover A (mostly left by the first GCD import).
        if (!cancel.IsCancellationRequested)
        {
            onProgress?.Invoke("2/5 Finding each issue's Cover A...");
            _db.ChangeTracker.Clear();
            trace.AppendLine();
            // Again until nothing moves: a merge can make another series a UPC's
            // owner, so a second pass finds a few more (2 of 553 on the live copy).
            var nA = 0;
            for (var pass = 0; pass < 3; pass++)
            {
                trace.AppendLine(RepairCoverAGaps(dryRun: false, out var n));
                _db.ChangeTracker.Clear();
                nA += n;
                if (n == 0) break;
            }
            if (nA > 0) result.Added.Add($"{nA} issue(s) given their Cover A");
        }

        // Step 3: record the source of every cover that matches an archived row.
        // Re-planned after the re-import so newly imported covers aren't double counted.
        if (!cancel.IsCancellationRequested)
        {
            onProgress?.Invoke("3/5 Linking covers to their Lunar/PRH source rows...");
            _db.ChangeTracker.Clear();
            plan = BuildRepairPlan(null, new StringBuilder());
            var stampedMisses = LoadNoImageCache();
            foreach (var (c, r) in plan.ToStamp)
            {
                c.Distributor = r.Dist;
                c.SourceFileId = r.FileId;
                c.SourceRowKey = r.Key;
                stampedMisses.Remove(c.Id); // a "no image" from its old source says nothing about this one
            }
            _db.SaveChanges();
            SaveNoImageCache(stampedMisses);
            if (plan.ToStamp.Count > 0) plan = BuildRepairPlan(null, new StringBuilder()); // step 4 then asks the new source
            trace.AppendLine();
            trace.AppendLine($"3. Source rows recorded on {plan.ToStamp.Count} cover(s).");
        }

        // Step 4: missing images, local archive first, then the distributor.
        if (!cancel.IsCancellationRequested)
        {
            trace.AppendLine();
            trace.AppendLine($"4. Fetching {plan.CoversToFetch.Count} missing cover image(s)");
            int got = 0, none = 0, failedInRow = 0, failed = 0, done = 0;
            var misses = LoadNoImageCache();
            foreach (var (c, row) in plan.CoversToFetch)
            {
                if (cancel.IsCancellationRequested) break;
                done++;
                if (done % 10 == 0) onProgress?.Invoke($"4/5 Cover images {done}/{plan.CoversToFetch.Count} ({got} found)...");
                try
                {
                    var outcome = FetchCoverImages(c, row, wantHiRes: true);
                    if (outcome) { got++; failedInRow = 0; misses.Remove(c.Id); } else { none++; failedInRow = 0; misses[c.Id] = DateTime.Now; }
                }
                catch (Exception ex) when (PrhWebsiteFetcher.IsNetworkFailure(ex))
                {
                    failed++;
                    if (++failedInRow >= PrhWebsiteFetcher.MaxConsecutiveNetworkFailures)
                    {
                        result.Errors.Add($"Stopped fetching images after {failedInRow} network failures in a row ({ex.Message}). Run Repair Catalog again to continue - finished covers are kept.");
                        break;
                    }
                }
                catch (Exception ex) { failed++; result.Errors.Add($"{c.Issue.Series.Name} #{c.Issue.IssueNumber:0.##} {c.CoverLetter}: {ex.Message}"); }
                if (done % 25 == 0) { _db.SaveChanges(); SaveNoImageCache(misses); } // resumable: progress is kept even if the run stops
            }
            _db.SaveChanges();
            SaveNoImageCache(misses);
            result.CoversBackfilled += got;
            trace.AppendLine($"  {got} found, {none} not available from the distributor, {failed} failed.");
        }

        // Step 4b: thumbnails imports left in the old flat CoverImages folder.
        if (!cancel.IsCancellationRequested)
        {
            onProgress?.Invoke("4/5 Filing cover images into their series folders...");
            var filed = FileCoverImagesIntoSeries(cancel);
            trace.AppendLine();
            trace.AppendLine($"4b. {filed} cover image(s) moved from CoverImages into their series folders.");
        }

        // Step 5: per-series metadata files (what's where, and which source row it came from).
        if (!cancel.IsCancellationRequested)
        {
            onProgress?.Invoke("5/5 Writing per-series metadata...");
            var written = WriteSeriesMetadata();
            trace.AppendLine();
            trace.AppendLine($"5. metadata.json written for {written} series under {Path.Combine(Archive.Root, "Series")}.");
        }
        if (cancel.IsCancellationRequested) trace.AppendLine("Stopped early by request - run again to continue.");
        return Finish();

        AutoFetchResult Finish()
        {
            trace.AppendLine(new string('=', 60));
            trace.AppendLine($"Finished {DateTime.Now:yyyy-MM-dd HH:mm:ss}. {result.Errors.Count} error(s).");
            foreach (var e in result.Errors.Take(200)) trace.AppendLine("  ERROR " + e);
            result.Trace = trace.ToString();
            DebugLog.WriteCheckNowLog(result.Trace);
            try
            {
                Directory.CreateDirectory(Archive.HistoryFolder);
                File.WriteAllText(Path.Combine(Archive.HistoryFolder, $"repair-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), result.Trace);
            }
            catch { /* the trace is still in checknow-debug.txt */ }
            onProgress?.Invoke($"Repair finished - {result.NewIssuesAdded} issue(s) added, {result.CoversBackfilled} cover image(s) recovered, {result.Errors.Count} error(s).");
            return result;
        }
    }

    // ---- cover images ---------------------------------------------------------

    // Covers a distributor had no picture for, with when we last asked - so a
    // repair run doesn't re-request ~1,000 known misses every time. Rechecked
    // after a week, since art is often posted after the solicitation.
    private static readonly TimeSpan NoImageRecheck = TimeSpan.FromDays(7);

    // 2026-12-02: 2,092 covers were recorded "no image" while they were still
    // GCD covers (PRH's image server, which doesn't carry them), then stamped
    // Lunar by step 3 - Lunar has their pictures, but the 7-day "asked
    // recently" skip kept step 4 from ever asking it. Misses recorded before
    // this fix are retried once for Lunar covers; step 3 now clears the entry
    // of any cover it stamps, so it can't happen again.
    private static readonly DateTime LunarMissesRetryBefore = new(2026, 12, 3);
    private string NoImageCachePath => Path.Combine(Archive.Root, "Metadata", "no-image-covers.json");
    private Dictionary<int, DateTime> LoadNoImageCache()
    {
        try { return File.Exists(NoImageCachePath) ? JsonSerializer.Deserialize<Dictionary<int, DateTime>>(File.ReadAllText(NoImageCachePath)) ?? new() : new(); }
        catch { return new(); }
    }
    private void SaveNoImageCache(Dictionary<int, DateTime> cache)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(NoImageCachePath)!); File.WriteAllText(NoImageCachePath, JsonSerializer.Serialize(cache)); }
        catch { /* only an optimisation */ }
    }

    private static readonly HttpClient ImageHttp = BuildImageClient();
    private static HttpClient BuildImageClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromSeconds(60) };
        c.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) ComicPos/1.0 (personal single-store inventory tool)");
        return c;
    }

    // Downloads a cover's thumbnail (if it has none) and hi-res image into its
    // series folder. Never replaces an image with a smaller one. True when
    // the distributor had a real picture. Lunar: covers/{code}.jpg and
    // covers/hires/{code}.jpg. PRH: cover/{barcode} (295px, checked against
    // its stock "no image yet" graphic) and cover/700jpg/{barcode}.
    private bool FetchCoverImages(Cover c, SourceRow? row, bool wantHiRes)
    {
        var issue = c.Issue;
        var series = issue.Series;
        var parent = series.CollectsSeriesId is int pid ? _db.AllSeries.Find(pid) : null;
        var folder = Archive.IssueFolder(series, parent, issue);
        var stem = DistributorArchive.SafeName($"{c.CoverLetter} {(row?.Key ?? BarcodeDigits(c.Barcode))}");

        string? thumbUrl, hiUrl;
        string dist;
        if (row?.Dist == DistributorArchive.Lunar && row.Key != null)
        {
            dist = DistributorArchive.Lunar;
            thumbUrl = $"https://media.lunardistribution.com/images/covers/{Uri.EscapeDataString(row.Key)}.jpg";
            hiUrl = $"https://media.lunardistribution.com/images/covers/hires/{Uri.EscapeDataString(row.Key)}.jpg";
        }
        else if (c.Distributor == DistributorArchive.Lunar && c.SourceRowKey != null)
        {
            dist = DistributorArchive.Lunar;
            thumbUrl = $"https://media.lunardistribution.com/images/covers/{Uri.EscapeDataString(c.SourceRowKey)}.jpg";
            hiUrl = $"https://media.lunardistribution.com/images/covers/hires/{Uri.EscapeDataString(c.SourceRowKey)}.jpg";
        }
        else if (IsPrhShapedBarcode(c.Barcode))
        {
            dist = DistributorArchive.Prh;
            var code = Uri.EscapeDataString(BarcodeDigits(c.Barcode));
            thumbUrl = $"https://images.penguinrandomhouse.com/cover/{code}";
            hiUrl = $"https://images.penguinrandomhouse.com/cover/700jpg/{code}";
        }
        else return false;

        var hasThumb = !string.IsNullOrWhiteSpace(c.CoverImagePath) && File.Exists(c.CoverImagePath);
        var thumbPath = Path.Combine(folder, $"{stem}.jpg");
        if (!hasThumb)
        {
            // Local first: a previous (interrupted) run may already have it.
            var bytes = File.Exists(thumbPath) ? File.ReadAllBytes(thumbPath) : GetImage(thumbUrl);
            if (bytes == null) return false;
            if (dist == DistributorArchive.Prh)
            {
                FetchPrhPlaceholderHashIfUnknown();
                if (PlaceholderImageRegistry.IsKnownPlaceholder(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes))))
                    return false;
            }
            File.WriteAllBytes(thumbPath, bytes);
            c.CoverImagePath = thumbPath;
        }

        if (wantHiRes) TryFetchHiRes(c, folder, stem, hiUrl);
        return true;
    }

    private void TryFetchHiRes(Cover c, string folder, string stem, string url)
    {
        var current = c.HiResImagePath != null && File.Exists(Archive.FullPath(c.HiResImagePath)) ? c.HiResWidth ?? 0 : 0;
        var hiPath = Path.Combine(folder, $"{stem}_hires.jpg");
        var bytes = File.Exists(hiPath) ? File.ReadAllBytes(hiPath) : GetImage(url);
        if (bytes == null) return;
        using var ms = new MemoryStream(bytes);
        var width = ImageDimensionReader.TryReadDimensions(ms)?.Width ?? 0;
        var thumbWidth = c.CoverImagePath != null && File.Exists(c.CoverImagePath) ? ImageDimensionReader.TryReadDimensions(c.CoverImagePath)?.Width ?? 0 : 0;
        // Never keep a "hi-res" that isn't bigger than what's already there.
        if (width <= Math.Max(current, thumbWidth)) return;
        File.WriteAllBytes(hiPath, bytes);
        c.HiResImagePath = Archive.Relative(hiPath);
        c.HiResWidth = width;
    }

    private static byte[]? GetImage(string url) => GetImageAsync(url).GetAwaiter().GetResult();

    private static async Task<byte[]?> GetImageAsync(string url)
    {
        using var resp = await ImageHttp.GetAsync(url).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode) return null;
        var type = resp.Content.Headers.ContentType?.MediaType ?? "";
        if (!type.StartsWith("image/", StringComparison.OrdinalIgnoreCase)) return null;
        return await resp.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
    }

    // Where imports (and the old Comic Vine/GCD code) saved thumbnails before
    // the archive existed.
    private static string FlatCoverImagesPrefix =>
        Path.Combine(DistributorArchive.DataFolder, "CoverImages") + Path.DirectorySeparatorChar;

    // Moves thumbnails out of the flat CoverImages folder into each cover's
    // series folder ("keep a local copy of everything, by series"). Imports
    // still save there first - a brand-new series has no Id, so no folder,
    // until the import is saved - and Sync/Repair file them right after.
    // Covers that share one file all follow it. The original is deleted only
    // after the DB points at the copy, so a crash mid-run never leaves a
    // cover pointing at a missing file. Returns the number of covers moved.
    public int FileCoverImagesIntoSeries(CancellationToken cancel)
    {
        var prefix = FlatCoverImagesPrefix;
        var groups = _db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series)
            .Where(c => c.CoverImagePath != null && c.CoverImagePath.StartsWith(prefix))
            .ToList()
            .GroupBy(c => c.CoverImagePath!, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var parents = new Dictionary<int, Series?>();
        var copied = new List<string>();
        var moved = 0;
        foreach (var group in groups)
        {
            if (cancel.IsCancellationRequested) break;
            var src = group.Key;
            if (!File.Exists(src)) continue;
            var first = group.First();
            var series = first.Issue.Series;
            Series? parent = null;
            if (series.CollectsSeriesId is int pid && !parents.TryGetValue(pid, out parent))
                parents[pid] = parent = _db.AllSeries.Find(pid);
            var dest = Path.Combine(Archive.IssueFolder(series, parent, first.Issue), Path.GetFileName(src));
            if (File.Exists(dest))
                dest = Path.Combine(Path.GetDirectoryName(dest)!, $"{Path.GetFileNameWithoutExtension(dest)}-{first.Id}{Path.GetExtension(dest)}");
            File.Copy(src, dest, overwrite: true);
            foreach (var c in group) c.CoverImagePath = dest;
            moved += group.Count();
            copied.Add(src);
            if (copied.Count >= 500) Commit();
        }
        Commit();
        SetAsideUnusedFlatCovers();
        return moved;

        void Commit()
        {
            _db.SaveChanges();
            foreach (var f in copied) { try { File.Delete(f); } catch { /* the copy is in use; harmless leftover */ } }
            copied.Clear();
        }
    }

    // Full-size image for the popup: the archived hi-res file if there is one,
    // otherwise fetched once from the distributor and kept (local-first from
    // then on). Null = no better image than the thumbnail.
    // Covers whose distributor picture turned out no bigger than the thumbnail:
    // asked once per run, not on every zoom.
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<int, bool> NoBiggerHiRes = new();

    public string? GetHiResCoverPath(int coverId)
    {
        if (NoBiggerHiRes.ContainsKey(coverId)) return null;
        var c = _db.Covers.Include(x => x.Issue).ThenInclude(i => i.Series).FirstOrDefault(x => x.Id == coverId);
        if (c == null) return null;
        if (c.HiResImagePath != null && File.Exists(Archive.FullPath(c.HiResImagePath))) return Archive.FullPath(c.HiResImagePath);
        try
        {
            var series = c.Issue.Series;
            var parent = series.CollectsSeriesId is int pid ? _db.AllSeries.Find(pid) : null;
            var folder = Archive.IssueFolder(series, parent, c.Issue);
            var stem = DistributorArchive.SafeName($"{c.CoverLetter} {(c.SourceRowKey ?? BarcodeDigits(c.Barcode))}");
            string? url = c.Distributor == DistributorArchive.Lunar && c.SourceRowKey != null
                ? $"https://media.lunardistribution.com/images/covers/hires/{Uri.EscapeDataString(c.SourceRowKey)}.jpg"
                : c.Barcode.StartsWith("LUN-", StringComparison.OrdinalIgnoreCase)
                    ? $"https://media.lunardistribution.com/images/covers/hires/{Uri.EscapeDataString(c.Barcode[4..].Split('#')[0])}.jpg"
                : IsPrhShapedBarcode(c.Barcode) && c.CoverImagePath != null
                    ? $"https://images.penguinrandomhouse.com/cover/700jpg/{Uri.EscapeDataString(BarcodeDigits(c.Barcode))}"
                    : null;
            if (url == null) return null;
            TryFetchHiRes(c, folder, stem, url);
            if (c.HiResImagePath == null) { NoBiggerHiRes[coverId] = true; return null; }
            _db.SaveChanges();
            return c.HiResImagePath != null ? Archive.FullPath(c.HiResImagePath) : null;
        }
        catch { return null; } // the popup falls back to the thumbnail
    }

    // ---- per-series metadata.json --------------------------------------------

    private int WriteSeriesMetadata()
    {
        var files = _db.SourceFiles.AsNoTracking().ToDictionary(f => f.Id);
        var all = _db.AllSeries.AsNoTracking().Include(s => s.Issues).ThenInclude(i => i.Covers).ToList();
        var byId = all.ToDictionary(s => s.Id);
        var written = 0;
        foreach (var s in all.Where(s => s.Issues.SelectMany(i => i.Covers).Any(c => c.Distributor != null)))
        {
            var parent = s.CollectsSeriesId is int pid ? byId.GetValueOrDefault(pid) : null;
            var folder = Archive.SeriesFolder(s, parent);
            var doc = new
            {
                seriesId = s.Id, name = s.Name, startYear = s.StartYear, collectsSeriesId = s.CollectsSeriesId,
                collectedEditions = all.Where(t => t.CollectsSeriesId == s.Id).Select(t => new { seriesId = t.Id, name = t.Name }).ToList(),
                issues = s.Issues.OrderBy(i => i.IssueNumber).Select(i => new
                {
                    issueId = i.Id, number = i.IssueNumber, type = i.Type.ToString(), i.Publisher,
                    releaseDate = i.ReleaseDate, focDate = i.FocDate,
                    covers = CoverLabel.Ordered(i.Covers).Select(c => new
                    {
                        coverId = c.Id, letter = c.CoverLetter, label = CoverLabel.Of(c), c.Barcode, c.CoverArtist, c.Price,
                        distributor = c.Distributor ?? "unverified (not from Lunar/PRH)",
                        sourceFile = c.SourceFileId is int fid && files.TryGetValue(fid, out var f)
                            ? new { f.Distributor, f.Period, f.OriginalName, archivedAs = f.RelativePath, f.SourceUrl, f.DownloadedAt, f.Sha256 }
                            : null,
                        sourceRowKey = c.SourceRowKey,
                        thumbnail = c.CoverImagePath,
                        hiRes = c.HiResImagePath, hiResWidth = c.HiResWidth
                    }).ToList()
                }).ToList()
            };
            File.WriteAllText(Path.Combine(folder, "metadata.json"),
                JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true }));
            written++;
        }
        return written;
    }
}
