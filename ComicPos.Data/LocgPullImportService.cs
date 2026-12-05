using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Core.Services;
using ComicPos.Importers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

public record LocgImportResult(
    int Rows, int CustomersCreated, int EntriesAdded, int AlreadyOnList, int Inactive,
    List<string> NewCustomers, List<string> NameOnlyMatches, List<string> Unmatched);

// Turns League of Comic Geeks' Subscriptions export into POS pull lists.
// Safe to run every week with the newest file:
// - a series already on a customer's list is left alone (their chosen cover
//   and notes stay; IPullListService.AddToPullList would reset the cover);
// - nothing is ever removed - a subscription dropped on LOCG stays here until
//   someone removes it on the Customers page;
// - a series the catalog doesn't have yet (announced, not solicited) is kept
//   in locg-waiting.json and added by ResolveWaiting (hourly) once Lunar/PRH
//   list it. A relaunch whose LOCG start year is this year or later and newer
//   than every volume on file waits too, instead of landing on the old volume.
public class LocgPullImportService
{
    private readonly ComicDbContext _db;
    public LocgPullImportService(ComicDbContext db) => _db = db;

    // dryRun: work out and report everything, write nothing (the preview).
    public LocgImportResult Import(IReadOnlyList<LocgSubscriptionRow> rows, bool dryRun)
    {
        var series = _db.AllSeries
            .Select(s => new { s.Id, s.Name, s.StartYear, Latest = s.Issues.Max(i => i.ReleaseDate), Count = s.Issues.Count })
            .AsEnumerable()
            .ToLookup(s => Key(NameYear.Replace(s.Name, ""))); // "Mighty Morphin Power Rangers (2026)" is LOCG's "Mighty Morphin Power Rangers"
        var reYeared = new HashSet<int>();
        var customers = _db.Customers.ToList()
            .GroupBy(c => c.Name.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var entries = _db.PullListEntries.ToList();

        int added = 0, already = 0, inactive = 0;
        var newCustomers = new List<string>();
        var nameOnly = new SortedSet<string>();
        var unmatched = new SortedSet<string>();
        var seen = new HashSet<(string, int)>();
        var waiting = new List<LocgSubscriptionRow>();

        foreach (var row in rows)
        {
            if (!row.Active) { inactive++; continue; }

            var label = row.StartYear is int y ? $"{row.SeriesName} ({y})" : row.SeriesName;
            var candidates = series[Key(row.SeriesName)].ToList();
            var pick = candidates.FirstOrDefault(s => s.StartYear == row.StartYear)
                ?? candidates.OrderByDescending(s => s.Latest).ThenByDescending(s => s.Count).FirstOrDefault();
            var relaunch = row.StartYear is int ly && ly >= DateTime.Today.Year && candidates.All(s => s.StartYear < ly);
            if (pick == null || relaunch) { unmatched.Add(label); waiting.Add(row); continue; }
            if (row.StartYear is int locgYear && pick.StartYear != locgYear)
            {
                // LOCG's year wins: the POS's is often a guess (NIGHTWING "1996" holding the 2016 run).
                nameOnly.Add($"{pick.Name} ({pick.StartYear}) → ({locgYear})");
                if (!dryRun && reYeared.Add(pick.Id) && _db.AllSeries.Find(pick.Id) is { } s) { s.StartYear = locgYear; s.StartYearFromLocg = true; }
            }

            var name = DisplayName(row.Customer);
            if (!seen.Add((name.ToLowerInvariant(), pick.Id))) continue; // same subscription twice in the file

            if (!customers.TryGetValue(name, out var customer))
            {
                newCustomers.Add(name);
                customer = new Customer { Name = name, IsActive = true };
                customers[name] = customer;
                if (!dryRun) _db.Customers.Add(customer);
            }

            var existing = customer.Id == 0 ? null : entries.FirstOrDefault(e => e.CustomerId == customer.Id && e.SeriesId == pick.Id);
            if (existing is { IsActive: true }) { already++; continue; }

            added++;
            if (dryRun) continue;
            if (existing != null) existing.IsActive = true; // removed here earlier, still subscribed on LOCG
            else _db.PullListEntries.Add(new PullListEntry
            {
                Customer = customer, SeriesId = pick.Id, PreferredCoverLetter = "A",
                Quantity = Math.Clamp(row.Quantity, 1, 99), IsActive = true
            });
        }

        if (!dryRun)
        {
            // Earlier imports (2026-12-03) wrote this note; the store doesn't want it.
            foreach (var e in entries.Where(e => e.Notes == "From League of Comic Geeks")) e.Notes = null;
            _db.SaveChanges();
            // The newest LOCG file is the whole list, so its waiting rows replace the old ones.
            File.WriteAllText(WaitingFile, JsonSerializer.Serialize(waiting));
        }
        return new(rows.Count, newCustomers.Count, added, already, inactive, newCustomers, nameOnly.ToList(), unmatched.ToList());
    }

    public static string DefaultImportFolder => Path.Combine(ComicPosPaths.DataFolder, "LOCG Import");
    public static string ImportFolderOf(StoreSettings s) => string.IsNullOrWhiteSpace(s.LocgImportFolder) ? DefaultImportFolder : s.LocgImportFolder.Trim();

    // The POS's drop folder (2026-12-04: one click on LOCG, the rest automatic).
    // Each LOCG export saved there is imported and moved to "Imported", or to
    // "Not imported" with the reason when it can't be read (LOCG's weekly Pulls
    // file, say). Returns what the last file did, or null when there was none.
    public string? ImportFromFolder(IStoreSettingsService settingsService)
    {
        var folder = ImportFolderOf(settingsService.Load());
        Directory.CreateDirectory(folder);
        string? summary = null;
        var files = Directory.GetFiles(folder)
            .Where(f => f.EndsWith(".xls", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase))
            .OrderBy(File.GetLastWriteTimeUtc);
        foreach (var file in files)
        {
            if (DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromSeconds(10)) continue; // still being saved
            var name = Path.GetFileName(file);
            bool ok;
            try
            {
                List<LocgSubscriptionRow> rows;
                using (var s = File.OpenRead(file)) rows = LocgSubscriptionParser.Parse(s);
                var r = Import(rows, dryRun: false);
                summary = $"{name}: {r.EntriesAdded} added to pull lists, {r.CustomersCreated} new customer(s), {r.NameOnlyMatches.Count} start year(s) changed, {r.Unmatched.Count} waiting for a solicitation.";
                ok = true;
            }
            catch (IOException) { continue; } // the browser still has it open: next minute
            catch (Exception ex) { summary = $"{name} wasn't imported: {ex.Message}"; ok = false; }

            var dest = Path.Combine(folder, ok ? "Imported" : "Not imported");
            Directory.CreateDirectory(dest);
            File.Move(file, Path.Combine(dest, $"{DateTime.Now:yyyy-MM-dd HHmm} {name}"), overwrite: true);
            var settings = settingsService.Load();
            if (ok) settings.LastLocgImportAt = DateTime.Now;
            settings.LastLocgImportSummary = summary;
            settingsService.Save(settings);
        }
        return summary;
    }

    public static string WaitingFile => Path.Combine(ComicPosPaths.DataFolder, "locg-waiting.json");

    public static List<LocgSubscriptionRow> LoadWaiting()
    {
        try { return File.Exists(WaitingFile) ? JsonSerializer.Deserialize<List<LocgSubscriptionRow>>(File.ReadAllText(WaitingFile)) ?? new() : new(); }
        catch (JsonException) { return new(); }
    }

    // Adds waiting subscriptions whose series is now in the catalog; the rest keep waiting.
    public LocgImportResult? ResolveWaiting()
    {
        var rows = LoadWaiting();
        return rows.Count == 0 ? null : Import(rows, dryRun: false);
    }

    // LOCG writes "Last, First"; the POS keeps "First Last", so flip it to match
    // (and create) the same customer the store would type in.
    public static string DisplayName(string locgName)
    {
        var parts = locgName.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return parts.Length == 2 ? $"{parts[1]} {parts[0]}" : locgName.Trim();
    }

    private static readonly Regex NameYear = new(@"\s*\(\d{4}\)\s*$");

    private static string Key(string name) => SeriesNameKey.Normalize(name).ToLowerInvariant();
}
