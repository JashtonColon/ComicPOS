using System.Text;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Import from GCD's downloaded database (2026-12-02, the user: "now that we
// have the gcd sql ... pull everything from 2020 to now"). Changes the
// Lunar/PRH-only rule for back issues: GCD may now supply whole issues.
// Chosen rules:
//  - Fill gaps only. A cover whose barcode is on file is never touched; an
//    issue on file only gets empty fields filled (release date, writer,
//    artist). Lunar/PRH data is never overwritten.
//  - Every barcoded first printing GCD has, not only ones PRH has an image
//    for. Images come from PRH's image server when it has one (Marvel, IDW,
//    Dark Horse, BOOM!...); DC/Image covers come in without a picture.
//  - GCD covers stay "unverified" (Distributor null, SourceRowKey
//    "gcd issue <id>"), so Repair step 3 still stamps them Lunar/PRH as soon
//    as a distributor file lists the same barcode.
// Matching: by the 12-digit series barcode first (the series that has it);
// else a same-named series with no barcode yet that began within a year;
// else a new series.
public partial class AutoFetchService
{
    public static readonly DateOnly GcdImportFrom = new(2020, 1, 1);
    private const string GcdRowKey = "gcd issue ";

    public AutoFetchResult ImportFromGcd(bool dryRun, Action<string>? onProgress = null, CancellationToken cancel = default)
    {
        var result = new AutoFetchResult();
        var trace = new StringBuilder();
        trace.AppendLine($"GCD import {(dryRun ? "(DRY RUN - nothing changed) " : "")}at {DateTime.Now:yyyy-MM-dd HH:mm:ss}, issues on sale {GcdImportFrom:MM/yyyy} to now");
        trace.AppendLine(new string('=', 60));
        var rows = GcdDump.ReadIssuesSince(GcdImportFrom, onProgress);
        if (rows == null)
        {
            result.Errors.Add($"No GCD data in {GcdDump.Folder}, and it couldn't be downloaded from Comic POS's GitHub release (offline?) - try again later, or put comics.org/download's SQLite file there.");
            return Finish(result, trace, dryRun);
        }
        if (!dryRun)
        {
            try { trace.AppendLine($"Backup: {new BackupService(_db).BackupNow()}"); }
            catch (Exception ex) { result.Errors.Add($"Backup failed, nothing imported: {ex.Message}"); return Finish(result, trace, dryRun); }
        }

        onProgress?.Invoke("Matching GCD issues against the catalog...");
        var series = _db.AllSeries.Include(s => s.Issues).ThenInclude(i => i.Covers).ToList();
        var barcodes = _db.Covers.Select(c => c.Barcode).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var byUpc = SeriesByVolumeUpc(series);
        var unbarcoded = series.Where(s => !s.Issues.Any(i => VolumeUpcOf(i) != null))
            .GroupBy(s => NameKey(s.Name)).ToDictionary(g => g.Key, g => g.ToList());

        int newSeries = 0, newIssues = 0, newCovers = 0, filled = 0, skippedOnFile = 0, done = 0;
        // One group per GCD issue: a variant goes with its main issue, even when
        // GCD gives it another series barcode (Haha #1's variants: 709853030836,
        // the issue 709853030577) - grouping by barcode made a second "Haha".
        var groups = rows.GroupBy(r => r.VariantOf ?? r.Id).OrderBy(g => g.Min(r => r.Release)).ToList();
        foreach (var g in groups)
        {
            if (cancel.IsCancellationRequested) { trace.AppendLine("Stopped - run Import again to continue."); break; }
            if (++done % 500 == 0) onProgress?.Invoke($"GCD import {done}/{groups.Count} issues ({newIssues} new, {newCovers} covers)...");
            var main = g.FirstOrDefault(r => r.VariantOf == null) ?? g.OrderBy(r => r.Barcode).First();
            var key = (Upc: main.Barcode[..12], main.Number);
            // GCD sometimes enters one barcode twice (a "variant" repeating its base): one cover each.
            var missing = g.Where(r => !barcodes.Contains(r.Barcode)).GroupBy(r => r.Barcode)
                .Select(b => b.OrderBy(r => r.VariantOf != null).First()).OrderBy(r => r.Barcode).ToList();
            // Cover A: the main first-printing barcode ("...11"), else GCD's main issue
            // (Alterna Giants: Blood Realm #1 is GCD's main issue with a "...21" barcode).
            var coverA = missing.FirstOrDefault(r => r.Barcode[15] == '1') ?? missing.FirstOrDefault(r => r.VariantOf == null);

            var s = byUpc.GetValueOrDefault(key.Upc)
                ?? (unbarcoded.GetValueOrDefault(NameKey(main.Series)) is { } same
                    ? same.Where(x => Math.Abs(x.StartYear - main.YearBegan) <= 1).OrderBy(x => Math.Abs(x.StartYear - main.YearBegan)).FirstOrDefault()
                    : null);
            if (s != null && !byUpc.ContainsKey(key.Upc)) unbarcoded[NameKey(s.Name)].Remove(s); // claimed by this barcode
            var issue = s?.Issues.FirstOrDefault(i => i.IssueNumber == key.Number && i.Type == IssueType.SingleIssue);

            // Fill gaps on an issue already on file.
            if (issue != null)
            {
                var fills = 0;
                if (issue.ReleaseDate == null) { fills++; if (!dryRun) { issue.ReleaseDate = main.Release; issue.FocDate ??= main.Release.AddDays(-21); } }
                if (string.IsNullOrWhiteSpace(issue.Author) && main.Writers != null) { fills++; if (!dryRun) issue.Author = main.Writers; }
                if (string.IsNullOrWhiteSpace(issue.Penciler) && main.Artists != null) { fills++; if (!dryRun) issue.Penciler = main.Artists; }
                filled += fills;
            }
            if (missing.Count == 0) { skippedOnFile++; continue; }

            var isNew = s == null;
            if (s == null)
            {
                newSeries++;
                s = new Series { Name = main.Series, StartYear = main.YearBegan };
                byUpc[key.Upc] = s;
                if (!dryRun) { _db.AllSeries.Add(s); _db.SaveChanges(); } // needs an Id for its archive folder
            }
            else if (!byUpc.ContainsKey(key.Upc)) byUpc[key.Upc] = s; // a matched unbarcoded series now has this barcode

            if (issue == null)
            {
                newIssues++;
                issue = new Issue
                {
                    Series = s, IssueNumber = key.Number, Type = IssueType.SingleIssue,
                    Publisher = s.Issues.Select(i => i.Publisher).FirstOrDefault(p => !string.IsNullOrWhiteSpace(p)) ?? main.Publisher.ToUpperInvariant(),
                    Author = main.Writers ?? "", Penciler = main.Artists ?? "",
                    ReleaseDate = main.Release, FocDate = main.Release.AddDays(-21)
                };
                s.Issues.Add(issue);
                if (!dryRun) _db.Issues.Add(issue);
                trace.AppendLine($"  {s.Name} ({s.StartYear}) #{key.Number}: {missing.Count} cover(s), {main.Release:MM/dd/yyyy}{(isNew ? " [new series]" : "")}");
            }

            var letters = issue.Covers.Select(c => c.CoverLetter).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var r in missing)
            {
                newCovers++;
                barcodes.Add(r.Barcode);
                var letter = r == coverA && !letters.Contains("A") ? "A" : NextFreeLetter(letters, skipA: true);
                letters.Add(letter);
                var cover = new Cover
                {
                    Barcode = r.Barcode, CoverLetter = letter, Price = r.Price ?? main.Price ?? 0,
                    CoverArtist = r.VariantName ?? (r == main ? main.CoverArtist : null),
                    SourceRowKey = $"{GcdRowKey}{r.Id}"
                };
                issue.Covers.Add(cover);
            }
            if (!dryRun && done % 200 == 0) _db.SaveChanges();
        }
        if (!dryRun) _db.SaveChanges();
        else _db.ChangeTracker.Clear(); // the dry run added issues/covers to tracked series in memory only

        trace.AppendLine();
        trace.AppendLine($"{rows.Count} barcoded cover(s) in GCD since {GcdImportFrom:MM/yyyy} ({groups.Count} issues); {skippedOnFile} issue(s) already complete on file.");
        trace.AppendLine($"{(dryRun ? "Would add" : "Added")}: {newSeries} series, {newIssues} issue(s), {newCovers} cover(s); {filled} empty field(s) {(dryRun ? "to fill" : "filled")} on issues on file.");
        result.NewIssuesAdded += dryRun ? 0 : newIssues;
        result.CoverVariantsAdded += dryRun ? 0 : newCovers;
        result.Added.Add($"{newSeries} series, {newIssues} issues, {newCovers} covers, {filled} fields");

        if (!dryRun && !cancel.IsCancellationRequested) FetchGcdCoverImages(result, trace, onProgress, cancel);
        return Finish(result, trace, dryRun);
    }

    // Images for GCD covers from PRH's image server - one request per cover A
    // first; an issue whose cover A PRH doesn't have (DC, Image...) isn't asked
    // about its variants. Misses are remembered (the no-image cache), so
    // running Import again only asks about covers not tried yet.
    private void FetchGcdCoverImages(AutoFetchResult result, StringBuilder trace, Action<string>? onProgress, CancellationToken cancel)
    {
        FetchPrhPlaceholderHashIfUnknown();
        var misses = LoadNoImageCache();
        var issues = _db.Issues.Include(i => i.Series).Include(i => i.Covers)
            .Where(i => i.Covers.Any(c => c.SourceRowKey!.StartsWith(GcdRowKey) && c.CoverImagePath == null))
            .ToList()
            .Where(i => !i.Covers.Any(c => FromGcd(c) && misses.ContainsKey(c.Id) && c.CoverLetter == "A"))
            .ToList();
        int got = 0, none = 0, failedInRow = 0, done = 0;
        trace.AppendLine();
        trace.AppendLine($"Images: {issues.Count} issue(s) with GCD covers to ask PRH about");
        foreach (var issue in issues)
        {
            if (cancel.IsCancellationRequested) break;
            if (++done % 10 == 0) onProgress?.Invoke($"GCD cover images {done}/{issues.Count} ({got} found)...");
            try
            {
                var folder = Archive.IssueFolder(issue.Series!, null, issue);
                foreach (var c in issue.Covers.Where(c => FromGcd(c) && c.CoverImagePath == null && !misses.ContainsKey(c.Id))
                             .OrderBy(c => c.CoverLetter != "A"))
                {
                    var image = PrhRealImage(c.Barcode);
                    failedInRow = 0;
                    if (image == null)
                    {
                        none++;
                        misses[c.Id] = DateTime.Now;
                        if (c.CoverLetter == "A") break; // PRH doesn't carry this issue
                        continue;
                    }
                    var path = Path.Combine(folder, DistributorArchive.SafeName($"{c.CoverLetter} {c.Barcode}") + ".jpg");
                    File.WriteAllBytes(path, image);
                    c.CoverImagePath = path;
                    got++;
                }
            }
            catch (Exception ex) when (PrhWebsiteFetcher.IsNetworkFailure(ex))
            {
                if (++failedInRow >= PrhWebsiteFetcher.MaxConsecutiveNetworkFailures)
                {
                    result.Errors.Add($"Stopped fetching GCD cover images after {failedInRow} network failures in a row ({ex.Message}). Run Import again to continue.");
                    break;
                }
            }
            catch (IOException ex) { result.Errors.Add($"{issue.Series?.Name} #{issue.IssueNumber:0}: {ex.Message}"); }
            if (done % 25 == 0) { _db.SaveChanges(); SaveNoImageCache(misses); }
        }
        _db.SaveChanges();
        SaveNoImageCache(misses);
        result.CoversBackfilled += got;
        trace.AppendLine($"  {got} image(s) from PRH, {none} cover(s) PRH has no image for.");
    }

    // Each volume UPC's series. Several series can hold one (a stray issue filed
    // under SANTA PRISCA has JOKER (2021)'s): the one with most of its issues
    // owns it, a tie owns nothing. Requiring a single holder made the import
    // start "The Joker (2021)" next to JOKER (2021).
    internal static Dictionary<string, Series> SeriesByVolumeUpc(IEnumerable<Series> series) =>
        series.SelectMany(s => s.Issues.Select(VolumeUpcOf).OfType<string>().Select(u => (u, s)))
            .GroupBy(p => p.u)
            .Select(g => (Upc: g.Key, Top: g.GroupBy(p => p.s).Select(x => (Series: x.Key, Count: x.Count())).OrderByDescending(x => x.Count).Take(2).ToList()))
            .Where(x => x.Top.Count == 1 || x.Top[0].Count > x.Top[1].Count)
            .ToDictionary(x => x.Upc, x => x.Top[0].Series);

    private static bool FromGcd(Cover c) => c.SourceRowKey?.StartsWith(GcdRowKey) == true;

    private AutoFetchResult Finish(AutoFetchResult result, StringBuilder trace, bool dryRun)
    {
        if (result.Errors.Count > 0) trace.AppendLine($"{result.Errors.Count} error(s):").AppendLine(string.Join("\n", result.Errors.Select(e => "  " + e)));
        result.Trace = trace.ToString();
        DebugLog.WriteCheckNowLog(result.Trace);
        if (!dryRun)
            try { File.WriteAllText(Path.Combine(Archive.HistoryFolder, $"gcd-import-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), result.Trace); } catch (IOException) { }
        return result;
    }
}
