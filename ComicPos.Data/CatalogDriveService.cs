using ComicPos.Core;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Catalog flash drive (2026-12-05: "just have all the covers and issues and
// series and figures built in ... a simple move over of stuff"). Downloading
// every Lunar week, PRH catalog and picture takes hours, so a new register
// can be filled from a drive made on a PC that already has it all.
//
// The drive holds ONLY the catalog: series, issues, covers, figures, the
// pictures and the distributor files. Customers, pull lists, holds, sales,
// store credit, drawer counts and workers are removed from the drive's copy
// (never from this PC's database), stock is set to 0, and store settings,
// email and the logo stay behind - the store sets those up itself.
//
// On the store PC, "Load catalog from flash drive" on the first-run setup
// screen copies everything into the data folder and restarts; at startup
// SwapInLoadedCatalog puts the catalog database in place (the empty one is
// moved aside), and DataFolderMove re-points the pictures.
public class CatalogDriveService
{
    public const string FolderName = "ComicPos Catalog";
    private const string DbName = "catalog.db";
    private const string ImportName = "catalog-import.db";
    private static readonly string[] Folders = { "CoverImages", "DistributorArchive", "Figures" };
    private static readonly string[] Files = { "placeholder-image-hashes.json", "publisher-ids-cache.json" };
    // Children before parents (sale lines before sales, sales before customers and workers).
    private static readonly string[] StoreTables = { "SaleLines", "StoreCreditTransactions", "IssueHolds", "PullListEntries", "DrawerCounts", "Sales", "Customers", "Workers" };

    // Shared by every page: a copy keeps going when the page is left.
    public static string? Status { get; private set; }
    public static bool Running { get; private set; }

    private readonly ComicDbContext _db;
    public CatalogDriveService(ComicDbContext db) => _db = db;

    public sealed record CopyResult(int Copied, int Unchanged);

    // Is there a catalog drive at this root (e.g. "E:\")?
    public static bool HasCatalog(string driveRoot) => File.Exists(Path.Combine(driveRoot, FolderName, DbName));

    // This PC -> <driveRoot>\ComicPos Catalog.
    public CopyResult MakeDrive(string driveRoot, CancellationToken cancel = default) => Run(() =>
    {
        var target = Path.Combine(driveRoot, FolderName);
        var todo = Plan(ComicPosPaths.DataFolder, target, out var unchanged);
        CheckSpace(target, todo.Sum(t => t.Size) + new FileInfo(Path.Combine(ComicPosPaths.DataFolder, "comic_pos.db")).Length);
        Directory.CreateDirectory(target);

        Status = "Copying the catalog...";
        // VACUUM INTO: a consistent copy even while sales happen (see BackupService). It won't overwrite.
        // Made and cleaned on this PC: a copy cut off midway never leaves customers on the drive.
        var local = Path.Combine(ComicPosPaths.DataFolder, "catalog-drive.tmp.db");
        var partial = Path.Combine(target, DbName + ".partial");
        try
        {
            File.Delete(local);
            _db.Database.ExecuteSqlInterpolated($"VACUUM INTO {local}");
            StripStoreData(local);
            File.Copy(local, partial, overwrite: true);
            File.Move(partial, Path.Combine(target, DbName), overwrite: true);
        }
        finally { File.Delete(local); }

        return new CopyResult(CopyAll(todo, cancel), unchanged);
    });

    // <driveRoot>\ComicPos Catalog -> this PC. The caller restarts the app afterwards.
    public static CopyResult LoadFromDrive(string driveRoot, CancellationToken cancel = default) => Run(() =>
    {
        var source = Path.Combine(driveRoot, FolderName);
        if (!HasCatalog(driveRoot)) throw new InvalidOperationException($"No Comic POS catalog on {driveRoot}.");
        var data = ComicPosPaths.DataFolder;
        var todo = Plan(source, data, out var unchanged);
        var dbFile = Path.Combine(source, DbName);
        CheckSpace(data, todo.Sum(t => t.Size) + new FileInfo(dbFile).Length);

        var copied = CopyAll(todo, cancel);
        Status = "Copying the catalog...";
        // Copied under a temporary name, then renamed: a half-copied database is never swapped in.
        var partial = Path.Combine(data, ImportName + ".partial");
        File.Copy(dbFile, partial, overwrite: true);
        StripStoreData(partial); // again here: a tampered drive can't bring in a worker whose PIN someone knows
        File.Move(partial, Path.Combine(data, ImportName), overwrite: true);
        return new CopyResult(copied, unchanged);
    });

    // At startup, before anything opens the database: a loaded catalog replaces the
    // database. The one it replaces is moved aside (comic_pos.before-catalog-<time>.db), never deleted.
    public static bool SwapInLoadedCatalog()
    {
        var data = ComicPosPaths.DataFolder;
        var incoming = Path.Combine(data, ImportName);
        if (!File.Exists(incoming)) return false;
        var db = Path.Combine(data, "comic_pos.db");
        var aside = Path.Combine(data, $"comic_pos.before-catalog-{DateTime.Now:yyyyMMdd-HHmmss}.db");
        foreach (var suffix in new[] { "", "-wal", "-shm" })
            if (File.Exists(db + suffix)) File.Move(db + suffix, aside + suffix);
        File.Move(incoming, db);
        return true;
    }

    // Only the drive's copy is changed here - this PC's own database is never touched.
    internal static void StripStoreData(string dbPath)
    {
        using (var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False"))
        {
            conn.Open();
            // Comic POS makes no triggers or views, so any here came from a tampered
            // drive (e.g. one that puts a worker back when workers are deleted).
            var extras = new List<string>();
            using (var list = conn.CreateCommand())
            {
                list.CommandText = "SELECT type, name FROM sqlite_master WHERE type IN ('trigger', 'view')";
                using var r = list.ExecuteReader();
                while (r.Read()) extras.Add($"DROP {r.GetString(0).ToUpperInvariant()} IF EXISTS \"{r.GetString(1).Replace("\"", "\"\"")}\"");
            }
            foreach (var sql in extras)
            {
                using var drop = conn.CreateCommand();
                drop.CommandText = sql;
                drop.ExecuteNonQuery();
            }
            using (var tx = conn.BeginTransaction())
            {
                foreach (var sql in StoreTables.Select(t => $"DELETE FROM \"{t}\"")
                    .Append("UPDATE \"Covers\" SET \"StockQuantity\" = 0")
                    .Append("UPDATE \"Figures\" SET \"StockQuantity\" = 0"))
                {
                    using var cmd = conn.CreateCommand();
                    cmd.Transaction = tx;
                    cmd.CommandText = sql;
                    cmd.ExecuteNonQuery();
                }
                tx.Commit();
            }
            foreach (var t in StoreTables) // checked, not assumed
            {
                using var count = conn.CreateCommand();
                count.CommandText = $"SELECT COUNT(*) FROM \"{t}\"";
                if (Convert.ToInt64(count.ExecuteScalar()) != 0) throw new InvalidOperationException("This catalog can't be cleaned of store data - make the drive again.");
            }
            using var vacuum = conn.CreateCommand();
            vacuum.CommandText = "VACUUM"; // the deleted rows' space is really freed
            vacuum.ExecuteNonQuery();
        }
    }

    // Every file to copy, minus those already there with the same size and date.
    // Each side is read once: a folder listing already carries size and date, while
    // asking per file meant ~100,000 extra lookups (slow over USB). The first read
    // of a hard drive's ~60,000 folders still takes a minute or two - hence the count.
    internal static List<(string From, string To, long Size)> Plan(string source, string target, out int unchanged)
    {
        var there = CatalogFiles(target).ToDictionary(f => Path.GetRelativePath(target, f.FullName), StringComparer.OrdinalIgnoreCase);
        var todo = new List<(string, string, long)>();
        unchanged = 0;
        foreach (var s in CatalogFiles(source))
        {
            var rel = Path.GetRelativePath(source, s.FullName);
            // 2 s: FAT32 flash drives keep file times to 2 seconds.
            if (there.TryGetValue(rel, out var d) && d.Length == s.Length && Math.Abs((d.LastWriteTimeUtc - s.LastWriteTimeUtc).TotalSeconds) <= 2) unchanged++;
            else todo.Add((s.FullName, Path.Combine(target, rel), s.Length));
            if ((todo.Count + unchanged) % 5000 == 0) Status = $"Working out what to copy: {todo.Count + unchanged:N0} files looked at...";
        }
        return todo;
    }

    private static IEnumerable<FileInfo> CatalogFiles(string root) =>
        Folders.Select(f => new DirectoryInfo(Path.Combine(root, f))).Where(d => d.Exists)
            .SelectMany(d => d.EnumerateFiles("*", SearchOption.AllDirectories))
            .Concat(Files.Select(f => new FileInfo(Path.Combine(root, f))).Where(f => f.Exists));

    private static int CopyAll(List<(string From, string To, long Size)> todo, CancellationToken cancel)
    {
        long total = todo.Sum(t => t.Size), done = 0;
        var copied = 0;
        foreach (var (from, to, size) in todo)
        {
            cancel.ThrowIfCancellationRequested();
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            File.Copy(from, to, overwrite: true); // keeps the date, so the next run sees it as unchanged
            done += size;
            if (++copied % 200 == 0) Status = $"Copying pictures and files: {Gb(done)} of {Gb(total)}...";
        }
        return copied;
    }

    private static void CheckSpace(string folder, long needed)
    {
        var free = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!).AvailableFreeSpace;
        if (needed > free) throw new InvalidOperationException($"That needs {Gb(needed)} free, but the drive has {Gb(free)}.");
    }

    private static string Gb(long bytes) => $"{bytes / 1e9:0.0} GB";

    private static CopyResult Run(Func<CopyResult> copy)
    {
        if (Running) throw new InvalidOperationException("A copy is already running.");
        Running = true;
        try
        {
            Status = "Working out what to copy...";
            var r = copy();
            Status = $"Done: {r.Copied:N0} file(s) copied, {r.Unchanged:N0} already there.";
            return r;
        }
        catch (Exception ex)
        {
            Status = ex is OperationCanceledException ? "Stopped." : "Copy stopped: " + ex.Message;
            throw;
        }
        finally { Running = false; }
    }
}
