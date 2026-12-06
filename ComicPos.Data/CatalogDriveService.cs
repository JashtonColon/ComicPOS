using ComicPos.Core;
using ComicPos.Core.Models;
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
// After a new store is set up, the Dashboard asks whether there's a catalog flash
// drive (2026-12-06: "do you have the flash drive ... if you say no, the normal
// downloading"). Loading copies the pictures and files into the data folder and
// adds the catalog rows to the running store; DataFolderMove re-points the pictures.
public class CatalogDriveService
{
    public const string FolderName = "ComicPos Catalog";
    private const string DbName = "catalog.db";
    private static readonly string[] Folders = { "CoverImages", "DistributorArchive", "Figures" };
    private static readonly string[] Files = { "placeholder-image-hashes.json", "publisher-ids-cache.json" };
    // Parents before children: covers point at issues and source files, issues at series.
    private static readonly string[] CatalogTables = { "AllSeries", "Issues", "SourceFiles", "Covers", "Figures" };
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

    // A new store that still has to say where its catalog comes from: set up, catalog
    // empty, not answered yet. The Dashboard asks; the first-start download waits for it.
    public static bool ChoicePending(ComicDbContext db, StoreSettings settings) =>
        !settings.CatalogSourceChosen && !settings.FirstCatalogFillDone && !db.AllSeries.Any();

    // <driveRoot>\ComicPos Catalog -> this PC, into the running store (after its setup, so
    // the store and its login stay as they are). Only into an empty catalog: rows keep the ids
    // they had on the drive, so covers still point at their issues.
    public static CopyResult LoadFromDrive(string driveRoot, CancellationToken cancel = default) => Run(() =>
    {
        var source = Path.Combine(driveRoot, FolderName);
        if (!HasCatalog(driveRoot)) throw new InvalidOperationException($"No Comic POS catalog on {driveRoot}.");
        using (var db = new ComicDbContext())
            if (db.AllSeries.Any()) throw new InvalidOperationException("This store already has a catalog - a flash drive can only fill an empty one.");
        var data = ComicPosPaths.DataFolder;
        var todo = Plan(source, data, out var unchanged);
        CheckSpace(data, todo.Sum(t => t.Size));

        var copied = CopyAll(todo, cancel);
        Status = "Adding the series, issues and figures...";
        AddCatalogRows(Path.Combine(data, "comic_pos.db"), Path.Combine(source, DbName));
        using (var db = new ComicDbContext())
        {
            DataFolderMove.RebaseCoverPaths(db); // the pictures' paths still name the PC the drive came from
            DataFolderMove.RebaseFigurePaths(db);
        }
        CatalogCache.Invalidate();
        return new CopyResult(copied, unchanged);
    });

    // This PC's own copy, cleaned before it goes on the drive - this PC's database is never touched.
    internal static void StripStoreData(string dbPath)
    {
        using var conn = new SqliteConnection($"Data Source={dbPath};Pooling=False");
        conn.Open();
        using (var tx = conn.BeginTransaction())
        {
            foreach (var t in StoreTables) Exec(conn, $"DELETE FROM \"{t}\"", tx);
            Exec(conn, "UPDATE \"Covers\" SET \"StockQuantity\" = 0", tx);
            Exec(conn, "UPDATE \"Figures\" SET \"StockQuantity\" = 0", tx);
            tx.Commit();
        }
        Exec(conn, "VACUUM"); // the deleted rows' space is really freed
    }

    // The drive's database file isn't trusted: it could carry hidden rules (triggers),
    // extra tables or a worker. So it's opened read-only and only the catalog tables'
    // rows are copied into this store's database, by this app's own column list.
    // Nothing else in the file comes along, and nothing in it runs.
    internal static void AddCatalogRows(string storeDb, string driveDb)
    {
        // Opened by its file: address so SQLite also takes one for the drive (?mode=ro).
        using var conn = new SqliteConnection($"Data Source={new Uri(storeDb).AbsoluteUri};Pooling=False");
        conn.Open();
        try
        {
            using (var attach = conn.CreateCommand())
            {
                attach.CommandText = "ATTACH DATABASE @file AS drive";
                attach.Parameters.AddWithValue("@file", new Uri(driveDb).AbsoluteUri + "?mode=ro");
                attach.ExecuteNonQuery();
            }
            using (var tx = conn.BeginTransaction())
            {
                foreach (var t in CatalogTables)
                {
                    var cols = string.Join(", ", Columns(conn, t).Select(c => $"\"{c}\""));
                    Exec(conn, $"INSERT INTO main.\"{t}\" ({cols}) SELECT {cols} FROM drive.\"{t}\"", tx);
                }
                Exec(conn, "UPDATE main.\"Covers\" SET \"StockQuantity\" = 0", tx);
                Exec(conn, "UPDATE main.\"Figures\" SET \"StockQuantity\" = 0", tx);
                tx.Commit();
            }
            Exec(conn, "DETACH DATABASE drive");
        }
        catch (SqliteException ex)
        {
            throw new InvalidOperationException($"The catalog on the drive can't be read ({ex.Message}). Make the drive again with this version of Comic POS.", ex);
        }
    }

    // The columns of this app's own table (never the drive's).
    private static List<string> Columns(SqliteConnection conn, string table)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = $"SELECT name FROM pragma_table_info('{table}', 'main')";
        using var r = cmd.ExecuteReader();
        var cols = new List<string>();
        while (r.Read()) cols.Add(r.GetString(0));
        return cols;
    }

    private static void Exec(SqliteConnection conn, string sql, SqliteTransaction? tx = null)
    {
        using var cmd = conn.CreateCommand();
        cmd.Transaction = tx;
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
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
