using System.Text;
using ComicPos.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Repair step 2c (2026-12-02 sweep: 388 issues had covers but no Cover A).
// Most were the first GCD import's doing, fixed for later imports in
// ImportFromGcd; this puts back what it already filed:
//  1. an issue made only of GCD covers, in a series that isn't its volume
//     UPC's owner (SeriesByVolumeUpc) -> into the owner ("The Joker (2021)"
//     #2 -> JOKER (2021) #2);
//  2. a GCD variant not on the issue holding its GCD main issue's cover
//     (a variant GCD gave another series barcode: Haha, Hellions);
//  3. an issue on file whose main cover is in an archived Lunar/PRH row the
//     import skipped (publisher outside Tracked Publishers - user's choice
//     2026-12-02: add the cover when the issue is already on file);
//  4. GCD's main cover lettered B because its barcode isn't "...11".
// Issues and series left empty by 1-2 are deleted only when nothing uses
// them (no holds, pull-list entries or collected-edition links) - user's
// choice 2026-12-02. Lunar/PRH covers are never re-lettered or moved here.
public partial class AutoFetchService
{
    internal string RepairCoverAGaps(bool dryRun, out int found)
    {
        var trace = new StringBuilder();
        trace.AppendLine("2c. Cover A gaps, issues split across series, empty duplicates");
        trace.AppendLine(new string('-', 60));
        int merged = 0, followed = 0, fromArchive = 0, relettered = 0;

        var series = _db.AllSeries.Include(s => s.Issues).ThenInclude(i => i.Covers).ToList();
        var issues = series.SelectMany(s => s.Issues).ToList();
        var owners = SeriesByVolumeUpc(series);
        var emptied = new HashSet<Issue>();      // issues that lost covers
        var leftSeries = new HashSet<Series>();  // series that lost a whole issue
        var moved = new HashSet<Cover>();
        // An issue's covers as they are after the moves so far (a dry run moves nothing).
        IEnumerable<Cover> Now(Issue i) => i.Covers.Where(c => dryRun ? !moved.Contains(c) : c.Issue == i);
        var rows = GcdDump.ReadIssuesSince(GcdImportFrom, null);
        var byId = rows?.ToDictionary(r => r.Id) ?? new();
        GcdDump.IssueRow? RowOf(Cover c) =>
            FromGcd(c) && long.TryParse(c.SourceRowKey![GcdRowKey.Length..], out var id) ? byId.GetValueOrDefault(id) : null;
        var used = new Dictionary<Issue, HashSet<string>>();
        HashSet<string> Letters(Issue i) => used.TryGetValue(i, out var u) ? u
            : used[i] = i.Covers.Select(c => c.CoverLetter).ToHashSet(StringComparer.OrdinalIgnoreCase);
        void Move(Cover c, Issue to)
        {
            var from = c.Issue;
            var letters = Letters(to);
            var letter = letters.Contains(c.CoverLetter) ? NextFreeLetter(letters, skipA: true) : c.CoverLetter;
            letters.Add(letter);
            Letters(from).Remove(c.CoverLetter);
            trace.AppendLine($"    {c.Barcode} {c.CoverLetter} -> {to.Series.Name} ({to.Series.StartYear}) #{to.IssueNumber:0.##} {letter}");
            moved.Add(c);
            emptied.Add(from);
            if (dryRun) return;
            foreach (var hold in _db.IssueHolds.Where(h => h.IssueId == from.Id && h.CoverLetter == c.CoverLetter))
            { hold.IssueId = to.Id; hold.CoverLetter = letter; }
            c.CoverLetter = letter;
            c.Issue = to; // re-point, never Remove from from.Covers - see MoveIssue
            to.Covers.Add(c);
        }
        static bool Same(Issue a, Issue b) => Math.Abs(a.IssueNumber - b.IssueNumber) < 0.01f && a.Type == b.Type;

        // 0a. The same issue number twice in ONE series (DAREDEVIL (2026) #1:
        //     its 5th printing alone on a second #1). Covers go to the copy
        //     with more of them; the emptied one is deleted below.
        var doubled = 0;
        foreach (var g in issues.GroupBy(i => (i.SeriesId, i.IssueNumber, i.Type)).Where(g => g.Count() > 1).ToList())
        {
            var keep = g.OrderByDescending(i => i.Covers.Count).ThenBy(i => i.Id).First();
            foreach (var extra in g.Where(i => i != keep))
            {
                doubled++;
                trace.AppendLine($"  {keep.Series.Name} ({keep.Series.StartYear}, #{keep.SeriesId}) #{keep.IssueNumber:0.##} is on file twice - merging issue {extra.Id} into {keep.Id}");
                if (extra.ReleaseDate != null && (keep.ReleaseDate == null || extra.ReleaseDate < keep.ReleaseDate) && !dryRun) keep.ReleaseDate = extra.ReleaseDate;
                foreach (var c in extra.Covers.ToList()) Move(c, keep);
                emptied.Add(extra);
            }
        }

        // 0. One issue split across two same-named series. GCD links each
        //    variant to its main issue; when a cover's main sits on the
        //    same-numbered issue of a same-named series, they are one issue
        //    (DUKE #1: cover A 709853038528-00111 filed as "DUKE (2023)",
        //    covers B-H 709853038542-001x1 as "DUKE (2024)" - different series
        //    barcodes on one book, so every UPC-based check missed it). Kept in
        //    the series holding more of the run; the merged issue takes the
        //    earlier date (the original printing), and a first-printing main
        //    cover takes letter A from a later printing.
        var mergedIssues = 0;
        if (rows != null)
        {
            var gcdByBarcode = rows.GroupBy(r => r.Barcode).ToDictionary(g => g.Key, g => g.First());
            var coverByBarcode = issues.SelectMany(i => i.Covers).GroupBy(c => BarcodeDigits(c.Barcode)).ToDictionary(g => g.Key, g => g.First());
            var done = new HashSet<Issue>();
            foreach (var y in issues.Where(i => i.Type == IssueType.SingleIssue).ToList())
            {
                if (done.Contains(y)) continue;
                var x = y.Covers.Select(c => gcdByBarcode.GetValueOrDefault(BarcodeDigits(c.Barcode))?.VariantOf)
                    .OfType<long>().Select(b => byId.GetValueOrDefault(b)).OfType<GcdDump.IssueRow>()
                    .Select(b => coverByBarcode.GetValueOrDefault(b.Barcode)?.Issue)
                    .FirstOrDefault(i => i != null && i != y && i.SeriesId != y.SeriesId && Same(i, y)
                        && NameKey(i.Series.Name) == NameKey(y.Series.Name));
                if (x == null || done.Contains(x)) continue;
                done.Add(x); done.Add(y);
                var (keep, gone) = x.Series.Issues.Count > y.Series.Issues.Count || (x.Series.Issues.Count == y.Series.Issues.Count && x.SeriesId < y.SeriesId) ? (x, y) : (y, x);
                mergedIssues++;
                trace.AppendLine($"  {gone.Series.Name} ({gone.Series.StartYear}, #{gone.SeriesId}) #{gone.IssueNumber:0.##} is the same issue as {keep.Series.Name} ({keep.Series.StartYear}, #{keep.SeriesId}) #{keep.IssueNumber:0.##} (GCD lists their covers as one issue)");
                var goneIsOriginal = gone.ReleaseDate != null && (keep.ReleaseDate == null || gone.ReleaseDate < keep.ReleaseDate);
                var earliest = new[] { keep.ReleaseDate, gone.ReleaseDate }.Where(d => d != null).Min();
                if (!dryRun && earliest != null && earliest != keep.ReleaseDate)
                {
                    trace.AppendLine($"    release {keep.ReleaseDate:MM/dd/yyyy} -> {earliest:MM/dd/yyyy} (the original printing)");
                    keep.ReleaseDate = earliest;
                    keep.FocDate = gone.FocDate ?? keep.FocDate;
                }
                var incomingMain = gone.Covers.FirstOrDefault(c => BarcodeDigits(c.Barcode) is { Length: 17 } d && d[15] == '1' && d[16] == '1');
                var keptA = Now(keep).FirstOrDefault(c => c.CoverLetter == "A");
                if (goneIsOriginal && incomingMain != null && keptA != null && BarcodeDigits(keptA.Barcode) is { Length: 17 } ka && !(ka[15] == '1' && ka[16] == '1'))
                {
                    // the later printing gives up A to the first-printing main cover
                    var letters = Letters(keep);
                    var newLetter = NextFreeLetter(letters, skipA: true);
                    letters.Add(newLetter); letters.Remove("A");
                    trace.AppendLine($"    {keptA.Barcode} A -> {newLetter} (a later printing; the first-printing main cover takes A)");
                    if (!dryRun)
                    {
                        foreach (var hold in _db.IssueHolds.Where(h => h.IssueId == keep.Id && h.CoverLetter == "A")) hold.CoverLetter = newLetter;
                        keptA.CoverLetter = newLetter;
                    }
                }
                foreach (var c in gone.Covers.ToList()) Move(c, keep);
            }
        }

        // 1. GCD-only issues filed outside their volume's series.
        foreach (var x in issues.Where(i => i.Type == IssueType.SingleIssue && i.Covers.Count > 0 && i.Covers.All(FromGcd)).ToList())
        {
            var upc = x.Covers.Select(c => VolumeUpcOf(c.Barcode)).OfType<string>().GroupBy(u => u).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;
            if (upc == null || owners.GetValueOrDefault(upc) is not { } owner || owner == x.Series) continue;
            merged++;
            var target = owner.Issues.FirstOrDefault(i => i != x && Same(i, x));
            trace.AppendLine($"  {x.Series.Name} ({x.Series.StartYear}, #{x.SeriesId}) #{x.IssueNumber:0.##}: GCD issue of {owner.Name} ({owner.StartYear}, #{owner.Id}), which owns UPC {upc}");
            if (target == null)
            {
                trace.AppendLine("    whole issue moved");
                leftSeries.Add(x.Series);
                if (!dryRun) MoveIssue(x, owner);
            }
            else foreach (var c in x.Covers.ToList()) Move(c, target);
        }

        // 2. GCD variants away from their main issue's cover.
        if (rows != null)
        {
            var covers = issues.SelectMany(i => i.Covers).ToList();
            var byKey = covers.Where(FromGcd).GroupBy(c => c.SourceRowKey!).ToDictionary(g => g.Key, g => g.First());
            var byBarcode = covers.GroupBy(c => c.Barcode).ToDictionary(g => g.Key, g => g.First());
            foreach (var c in covers.Where(FromGcd).ToList())
            {
                if (moved.Contains(c) || RowOf(c)?.VariantOf is not long baseId) continue;
                var home = byKey.GetValueOrDefault($"{GcdRowKey}{baseId}")?.Issue
                    ?? (byId.GetValueOrDefault(baseId) is { } b ? byBarcode.GetValueOrDefault(b.Barcode)?.Issue : null);
                if (home == null || home == c.Issue || home.Type != IssueType.SingleIssue) continue;
                followed++;
                trace.AppendLine($"  {c.Issue.Series.Name} ({c.Issue.Series.StartYear}) #{c.Issue.IssueNumber:0.##}: GCD variant of {home.Series.Name} ({home.Series.StartYear}) #{home.IssueNumber:0.##}");
                Move(c, home);
            }
        }
        else trace.AppendLine("  No GCD database downloaded - GCD variants not checked.");

        // 3 + 4. Still no Cover A.
        var archived = LoadSourceIndex(null, new StringBuilder())
            .Where(r => r.Upc != null && IsRealBarcode(r.Upc) && BarcodeDigits(r.Upc) is { Length: 17 } d && d[15] == '1' && d[16] == '1')
            .GroupBy(r => BarcodeDigits(r.Upc!)).ToDictionary(g => g.Key, g => g.First());
        var onFile = issues.SelectMany(i => i.Covers).Select(c => BarcodeDigits(c.Barcode)).ToHashSet();
        foreach (var issue in issues.Where(i => i.Type == IssueType.SingleIssue && Now(i).Any() && !Letters(i).Contains("A")))
        {
            var mainBarcode = Now(issue).Select(c => BarcodeDigits(c.Barcode)).FirstOrDefault(b => b.Length == 17 && b.All(char.IsAsciiDigit)) is { } b ? b[..15] + "11" : null;
            if (mainBarcode != null && !onFile.Contains(mainBarcode) && archived.TryGetValue(mainBarcode, out var row))
            {
                fromArchive++;
                onFile.Add(mainBarcode);
                Letters(issue).Add("A");
                trace.AppendLine($"  {issue.Series.Name} ({issue.Series.StartYear}) #{issue.IssueNumber:0.##}: Cover A {mainBarcode} from {row.Dist} row \"{row.Title}\"");
                if (!dryRun)
                    issue.Covers.Add(new Cover
                    {
                        Barcode = mainBarcode, CoverLetter = "A", CoverArtist = row.Variant,
                        Price = issue.Covers.Max(c => c.Price),
                        Distributor = row.Dist, SourceFileId = row.FileId, SourceRowKey = row.Key
                    });
                continue;
            }
            var gcdMain = Now(issue).Where(FromGcd).FirstOrDefault(c => BarcodeDigits(c.Barcode) == mainBarcode)
                ?? Now(issue).FirstOrDefault(c => RowOf(c) is { VariantOf: null });
            if (gcdMain == null) continue;
            relettered++;
            trace.AppendLine($"  {issue.Series.Name} ({issue.Series.StartYear}) #{issue.IssueNumber:0.##}: GCD main cover {gcdMain.Barcode} {gcdMain.CoverLetter} -> A");
            Letters(issue).Add("A");
            if (dryRun) continue;
            foreach (var hold in _db.IssueHolds.Where(h => h.IssueId == issue.Id && h.CoverLetter == gcdMain.CoverLetter)) hold.CoverLetter = "A";
            gcdMain.CoverLetter = "A";
        }

        // 5. Empty shells: an issue with no covers at all whose twin - same
        //    number and type, in a series named the same apart from
        //    punctuation/case/"The" - does have covers. Left by imports that
        //    matched a row by name ("Hellraiser (Facsimile Edition)") before
        //    the barcode-first match, then skipped every cover; one more per
        //    Repair run. Deleted below with the other emptied issues.
        var shells = 0;
        var covered = issues.Where(i => Now(i).Any()).ToLookup(i => (ComicPos.Data.InventoryService.SearchKeyOf(i.Series.Name), i.IssueNumber, i.Type));
        foreach (var shell in issues.Where(i => i.Covers.Count == 0))
        {
            var twin = covered[(ComicPos.Data.InventoryService.SearchKeyOf(shell.Series.Name), shell.IssueNumber, shell.Type)].FirstOrDefault(t => t != shell);
            if (twin == null) continue;
            shells++;
            emptied.Add(shell);
            trace.AppendLine($"  {shell.Series.Name} ({shell.Series.StartYear}, #{shell.SeriesId}) #{shell.IssueNumber:0.##}: empty duplicate of {twin.Series.Name} ({twin.Series.StartYear}, #{twin.SeriesId}) #{twin.IssueNumber:0.##}");
        }

        // Emptied issues, then emptied series - only when nothing uses them.
        int issuesDeleted = 0, seriesDeleted = 0;
        if (!dryRun)
        {
            _db.ChangeTracker.DetectChanges(); // moved covers leave their old issue's list here, before any delete cascades
            foreach (var issue in emptied.Where(i => i.Covers.Count == 0 && !_db.IssueHolds.Any(h => h.IssueId == i.Id)))
            {
                trace.AppendLine($"  deleted empty issue {issue.Series.Name} ({issue.Series.StartYear}) #{issue.IssueNumber:0.##}");
                _db.Issues.Remove(issue);
                issuesDeleted++;
            }
            _db.ChangeTracker.DetectChanges();
            bool Empty(Series s) => s.Issues.All(i => _db.Entry(i).State == EntityState.Deleted);
            // An emptied duplicate's trades (CollectsSeriesId) and pull-list
            // subscriptions follow to its same-named twin that holds the issues -
            // they kept TRANSFORMERS/VOID RIVALS/CAPES (2024-25) alive, empty, after
            // the 2026-12-02 merges. Also picks up series a previous run emptied.
            var twinsByKey = series.Where(x => !Empty(x)).ToLookup(x => ComicPos.Data.InventoryService.SearchKeyOf(x.Name));
            var candidates = emptied.Select(i => i.Series).Concat(leftSeries).Concat(series.Where(x => x.Issues.Count == 0)).Distinct().Where(Empty).ToList();
            foreach (var s in candidates)
            {
                var twin = twinsByKey[ComicPos.Data.InventoryService.SearchKeyOf(s.Name)].Where(t => t != s).OrderByDescending(t => t.Issues.Count).FirstOrDefault();
                if (twin == null) continue;
                foreach (var trade in _db.AllSeries.Where(o => o.CollectsSeriesId == s.Id).ToList()) trade.CollectsSeriesId = twin.Id;
                foreach (var pull in _db.PullListEntries.Where(p => p.SeriesId == s.Id).ToList()) pull.SeriesId = twin.Id;
            }
            _db.SaveChanges();
            foreach (var s in candidates.Where(s => !_db.PullListEntries.Any(p => p.SeriesId == s.Id) && !_db.AllSeries.Any(o => o.CollectsSeriesId == s.Id)))
            {
                trace.AppendLine($"  deleted empty series {s.Name} ({s.StartYear}, #{s.Id})");
                _db.AllSeries.Remove(s);
                seriesDeleted++;
            }
            _db.SaveChanges();
        }

        found = doubled + mergedIssues + merged + followed + fromArchive + relettered + shells;
        trace.AppendLine(found == 0 ? "Nothing to repair." :
            $"{doubled} doubled issue number(s) merged, {mergedIssues} issue(s) split across same-named series {(dryRun ? "to merge" : "merged")}, {merged} GCD issue(s) {(dryRun ? "to merge" : "merged")} into their volume's series, {followed} GCD variant(s) {(dryRun ? "to move" : "moved")} to their main issue, " +
            $"{fromArchive} Cover A(s) {(dryRun ? "to add" : "added")} from archived rows, {relettered} GCD main cover(s) {(dryRun ? "to re-letter" : "re-lettered")} A, {shells} empty duplicate issue(s) {(dryRun ? "to delete" : "found")}" +
            (dryRun ? "." : $"; {issuesDeleted} empty issue(s) and {seriesDeleted} empty series deleted."));
        return trace.ToString();
    }
}
