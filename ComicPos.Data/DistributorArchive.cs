using System.Security.Cryptography;
using System.Text.RegularExpressions;
using ComicPos.Core.Models;
using ComicPos.Core.Services;

namespace ComicPos.Data;

// The local Lunar/PRH archive (2026-12-01: "stop repeatedly downloading the
// same source files"). Two halves, on purpose:
//
//  Sources/{Distributor}/{yyyy}/...xlsx - each original distributor file
//    stored ONCE, named by period + checksum, registered in the SourceFiles
//    table. One Lunar weekly file lists hundreds of series, so it can't live
//    inside one series' folder without being copied hundreds of times.
//
//  Series/{Name} [{SeriesId}]/ - one folder per series: Issues/Issue 001/
//    (hi-res + thumbnail covers), Collected Editions/{Trades|Hardcovers|
//    Omnibus|Other}/, and metadata.json pointing each cover back to the
//    exact source file and row. Found by the "[Id]" suffix, never by name, so
//    two volumes that share a name never share a folder, and a series rename
//    never breaks a stored path (the folder keeps its first name).
//
// Paths stored in the DB are relative to Root, so moving the whole archive
// is one Settings change (StoreSettings.ArchiveFolder).
public class DistributorArchive
{
    public const string Lunar = "Lunar";
    public const string Prh = "PRH";

    private readonly ComicDbContext _db;
    public string Root { get; }

    public DistributorArchive(ComicDbContext db, IStoreSettingsService settings)
    {
        _db = db;
        var configured = settings.Load().ArchiveFolder;
        Root = string.IsNullOrWhiteSpace(configured) ? DefaultRoot : configured;
    }

    public static string DataFolder => ComicPos.Core.ComicPosPaths.DataFolder;
    public static string DefaultRoot => Path.Combine(DataFolder, "DistributorArchive");
    // Where files were kept before the archive existed - moved in by RegisterLegacyFiles.
    public static string LegacySourceFolder => Path.Combine(DataFolder, "SourceFiles");

    public string SourcesFolder => Path.Combine(Root, "Sources");
    public string HistoryFolder => Path.Combine(Root, "History");
    public string FullPath(SourceFile f) => Path.Combine(Root, f.RelativePath);
    public string FullPath(string relative) => Path.Combine(Root, relative);
    public string Relative(string fullPath) => Path.GetRelativePath(Root, fullPath);

    // Content checksum, not a raw file hash: Lunar regenerates its XLSX on every
    // download (new docProps timestamp, renumbered xl/media/imageNNNN.jpg), so two
    // downloads of an unchanged week differed byte-wise and the archive never
    // recognised a repeat (found in testing 2026-12-01). Hashes every zip entry's
    // bytes, sorted, ignoring entry names, docProps/ and relationship files.
    // A file that isn't a zip falls back to a plain SHA-256.
    public static string Sha256Of(byte[] bytes)
    {
        try
        {
            using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes), System.IO.Compression.ZipArchiveMode.Read);
            var parts = new List<string>();
            foreach (var e in zip.Entries)
            {
                if (e.FullName.StartsWith("docProps/", StringComparison.OrdinalIgnoreCase)
                    || e.FullName.EndsWith(".rels", StringComparison.OrdinalIgnoreCase)
                    || e.FullName.Equals("[Content_Types].xml", StringComparison.OrdinalIgnoreCase)) continue;
                using var s = e.Open();
                parts.Add(Convert.ToHexString(SHA256.HashData(s)));
            }
            parts.Sort(StringComparer.Ordinal);
            return Convert.ToHexString(SHA256.HashData(System.Text.Encoding.ASCII.GetBytes(string.Join("|", parts)))).ToLowerInvariant();
        }
        catch (InvalidDataException)
        {
            return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        }
    }

    // Newest archived copy of a period, or null. Callers decide whether it's
    // fresh enough to use instead of downloading (see IsSettled).
    public SourceFile? Latest(string distributor, string kind, string period) =>
        _db.SourceFiles.Where(f => f.Distributor == distributor && f.Kind == kind && f.Period == period)
            .OrderByDescending(f => f.DownloadedAt).FirstOrDefault();

    // Stores the bytes unless this exact content is already archived for the
    // period; returns the (new or existing) row and whether it was new.
    public (SourceFile File, bool IsNew) Store(string distributor, string kind, string period, byte[] bytes, string originalName, string? sourceUrl)
    {
        var sha = Sha256Of(bytes);
        var existing = _db.SourceFiles.FirstOrDefault(f => f.Distributor == distributor && f.Period == period && f.Sha256 == sha);
        if (existing != null && File.Exists(FullPath(existing))) return (existing, false);

        var year = period.Length >= 4 ? period[..4] : "unknown";
        var ext = Path.GetExtension(originalName) is { Length: > 1 } e ? e.ToLowerInvariant() : ".xlsx";
        var name = $"{distributor.ToLowerInvariant()}_{kind}_{period}_{sha[..8]}{ext}";
        var relative = Path.Combine("Sources", distributor, year, name);
        Directory.CreateDirectory(Path.GetDirectoryName(FullPath(relative))!);
        File.WriteAllBytes(FullPath(relative), bytes);

        if (existing != null) { existing.RelativePath = relative; _db.SaveChanges(); return (existing, true); }
        var row = new SourceFile
        {
            Distributor = distributor, Kind = kind, Period = period, RelativePath = relative,
            OriginalName = originalName, Sha256 = sha, SizeBytes = bytes.Length,
            SourceUrl = sourceUrl, DownloadedAt = DateTime.Now
        };
        _db.SourceFiles.Add(row);
        _db.SaveChanges();
        return (row, true);
    }

    public void MarkImported(SourceFile f, int rows, string? error)
    {
        if (error == null) f.ImportedAt = DateTime.Now;
        f.RowCount = rows;
        f.ImportError = error;
        _db.SaveChanges();
    }

    // A distributor file for a period that's well in the past doesn't change
    // any more, so an archived copy is used instead of downloading again.
    // Current/future weeks and catalogs are re-downloaded (they get updated),
    // and the checksum decides whether anything actually changed.
    public static bool IsSettled(string kind, string period)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        if (kind == "catalog" && DateOnly.TryParseExact(period + "-01", "yyyy-MM-dd", out var month))
            return month.AddMonths(2) < today;
        if (DateOnly.TryParseExact(period, "yyyy-MM-dd", out var week))
            return week.AddDays(21) < today;
        return false;
    }

    // One-time move of the old flat SourceFiles folder (lunar_release_*.xlsx,
    // prh_*.xlsx) into the archive, registering each file. Moved, not copied,
    // so nothing is stored twice; a file that can't be moved is left in place.
    public int RegisterLegacyFiles()
    {
        if (!Directory.Exists(LegacySourceFolder)) return 0;
        var moved = 0;
        foreach (var path in Directory.GetFiles(LegacySourceFolder, "*.xlsx"))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            var m = Regex.Match(name, @"^lunar_(release|foc)_(\d{4}-\d{2}-\d{2})$");
            var p = Regex.Match(name, @"^prh_(\d{4}-\d{2})$");
            if (!m.Success && !p.Success) continue;
            try
            {
                var bytes = File.ReadAllBytes(path);
                var (row, _) = m.Success
                    ? Store(Lunar, m.Groups[1].Value, m.Groups[2].Value, bytes, Path.GetFileName(path), null)
                    : Store(Prh, "catalog", p.Groups[1].Value, bytes, Path.GetFileName(path), null);
                row.DownloadedAt = File.GetLastWriteTime(path);
                // Everything in the old folder had already been imported once.
                row.ImportedAt ??= row.DownloadedAt;
                _db.SaveChanges();
                File.Delete(path); // the archived copy above is byte-identical (same checksum)
                moved++;
            }
            catch { /* stays in the legacy folder; the next run tries again */ }
        }
        return moved;
    }

    // ---- per-series folders -------------------------------------------------

    private static readonly char[] Invalid = Path.GetInvalidFileNameChars();

    public static string SafeName(string name)
    {
        var s = new string(name.Select(c => Invalid.Contains(c) || c < 32 ? ' ' : c).ToArray());
        s = Regex.Replace(s, @"\s+", " ").Trim().TrimEnd('.', ' ');
        if (s.Length > 80) s = s[..80].TrimEnd('.', ' ');
        // Windows reserves these names whatever the extension.
        if (Regex.IsMatch(s, @"^(CON|PRN|AUX|NUL|COM\d|LPT\d)$", RegexOptions.IgnoreCase)) s = "_" + s;
        return s.Length == 0 ? "Untitled" : s;
    }

    // Folder for a series, by Id. A collected edition linked to its run
    // (CollectsSeriesId) lives inside that run's folder, under Collected Editions.
    public string SeriesFolder(Series series, Series? parent = null)
    {
        if (parent != null)
        {
            var group = Regex.IsMatch(series.Name, @"\bOMNIBUS\b", RegexOptions.IgnoreCase) ? "Omnibus"
                : Regex.IsMatch(series.Name, @"\b(?:HC|OHC|HARDCOVER)\b", RegexOptions.IgnoreCase) ? "Hardcovers"
                : Regex.IsMatch(series.Name, @"\b(?:TP|TPB|SC|GN)\b|\bVol(?:ume)?\.?\s*\d", RegexOptions.IgnoreCase) ? "Trades"
                : "Other";
            return FindOrCreate(Path.Combine(SeriesFolder(parent), "Collected Editions", group), series);
        }
        return TopSeriesFolder(series);
    }

    // Series\<Publisher>\<Name> [Id] (2026-12-04: 20k series side by side was
    // unbrowsable). A series' folder is found wherever it already is - its
    // publisher folder, the old flat Series\ level, or another publisher - so a
    // publisher that changes later never splits one series into two folders.
    private string TopSeriesFolder(Series series)
    {
        var root = Path.Combine(Root, "Series");
        var pattern = $"* [{series.Id}]";
        var home = Path.Combine(root, PublisherFolderName(PublisherOf(series)));
        Directory.CreateDirectory(home);
        var existing = Directory.GetDirectories(home, pattern).FirstOrDefault()
            ?? Directory.GetDirectories(root, pattern).FirstOrDefault()
            ?? Directory.GetDirectories(root).Where(d => !SeriesFolderId.IsMatch(d)).SelectMany(d => Directory.GetDirectories(d, pattern)).FirstOrDefault();
        if (existing != null) return existing;
        var dir = Path.Combine(home, $"{SafeName(series.Name)} [{series.Id}]");
        Directory.CreateDirectory(dir);
        return dir;
    }

    // "Name [123]" - a series folder, not a publisher folder.
    public static readonly Regex SeriesFolderId = new(@" \[(\d+)\]$");

    private static string? PublisherOf(Series series) =>
        series.Issues.Select(i => i.Publisher).Where(p => !string.IsNullOrWhiteSpace(p))
            .GroupBy(p => p, StringComparer.OrdinalIgnoreCase).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key;

    // Lunar and PRH spell one publisher several ways ("DC COMICS", "DC", "DC Black
    // Label"): the default tracked-publisher names merge them into one folder.
    public static string PublisherFolderName(string? publisher)
    {
        if (string.IsNullOrWhiteSpace(publisher)) return "Other publishers";
        // Lunar writes "AMP COMICS [2025]"; a folder ending in " [2025]" reads as series #2025.
        publisher = SeriesFolderId.Replace(publisher.Trim(), "");
        foreach (var name in StoreSettings.DefaultTrackedPublishers.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
            if (Regex.IsMatch(publisher, $@"\b{Regex.Escape(name)}\b", RegexOptions.IgnoreCase)) return SafeName(name);
        return SafeName(System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(publisher.Trim().ToLowerInvariant()));
    }

    private static string FindOrCreate(string container, Series series)
    {
        Directory.CreateDirectory(container);
        // .NET search patterns only know * and ?, so "[123]" matches literally.
        var existing = Directory.GetDirectories(container, $"* [{series.Id}]").FirstOrDefault();
        if (existing != null) return existing;
        var dir = Path.Combine(container, $"{SafeName(series.Name)} [{series.Id}]");
        Directory.CreateDirectory(dir);
        return dir;
    }

    public string IssueFolder(Series series, Series? parent, Issue issue)
    {
        var dir = issue.Type == IssueType.CollectedEdition
            ? SeriesFolder(series, parent)
            : Path.Combine(SeriesFolder(series, parent), "Issues", $"Issue {issue.IssueNumber.ToString("000.##", System.Globalization.CultureInfo.InvariantCulture)}");
        Directory.CreateDirectory(dir);
        return dir;
    }
}
