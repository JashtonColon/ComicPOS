using System.Data;
using System.Linq;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ComicPos.Core.Services;

namespace ComicPos.Data;

public class BackupService : IBackupService
{
    private readonly ComicDbContext _db;

    public BackupService(ComicDbContext db)
    {
        _db = db;
    }

    // Now that backups can also happen automatically once a day (see
    // MainForm/StoreSettings.AutoBackupEnabled), nothing deletes old ones
    // on its own - left unchecked, this folder grows by one full database
    // copy a day forever. Capped at the most recent N so disk usage stays
    // bounded without anyone having to remember to clean it out, while
    // still keeping a long enough history to recover from a mistake
    // noticed days (not just hours) later.
    private const int MaxBackupsToKeep = 30;

    private static string BackupsFolder => Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "Backups");

    // Why the last BackupNow couldn't also copy to StoreSettings.BackupCopyFolder
    // (null = it did, or none is set). Deliberately not an exception: the
    // backup itself worked, and a failure here would make the daily
    // auto-backup retry every hour while a flash drive is unplugged, pruning
    // away a month of history in a day.
    public string? CopyProblem { get; private set; }

    public string BackupNow()
    {
        var fullPath = WriteBackup("comic_pos_backup_");
        PruneOldBackups(BackupsFolder);
        CopyToSecondFolder(fullPath);
        return fullPath;
    }

    private string WriteBackup(string prefix)
    {
        Directory.CreateDirectory(BackupsFolder);
        // Milliseconds too: two backups in the same second (a double click) used to
        // fail with "output file already exists".
        var fullPath = Path.Combine(BackupsFolder, $"{prefix}{DateTime.Now:yyyyMMdd_HHmmss_fff}.db");

        // SQLite's VACUUM INTO writes a clean, consistent standalone copy of
        // the database in one step - correctly folds in anything still sitting
        // in the WAL journal, unlike a plain file copy of comic_pos.db which
        // can miss recent transactions that haven't been checkpointed yet.
        _db.Database.ExecuteSqlInterpolated($"VACUUM INTO {fullPath}");
        return fullPath;
    }

    // A second copy somewhere else (2026-12-06): a dead disk takes the
    // Backups folder with it, a flash drive or a synced cloud folder doesn't.
    private void CopyToSecondFolder(string backup)
    {
        CopyProblem = null;
        var folder = new StoreSettingsService().Load().BackupCopyFolder;
        if (string.IsNullOrWhiteSpace(folder)) return;
        try
        {
            if (Path.GetFullPath(folder).TrimEnd('\\', '/').Equals(Path.GetFullPath(BackupsFolder).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase))
                return;
            if (!Directory.Exists(Path.GetPathRoot(Path.GetFullPath(folder))))
                throw new IOException("that drive isn't there (unplugged?)");
            Directory.CreateDirectory(folder);
            File.Copy(backup, Path.Combine(folder, Path.GetFileName(backup)), overwrite: true);
            PruneOldBackups(folder);
        }
        catch (Exception ex)
        {
            CopyProblem = $"Couldn't also copy it to {folder}: {ex.Message}";
        }
    }

    private static void PruneOldBackups(string folder)
    {
        try
        {
            var oldBackups = new DirectoryInfo(folder)
                .GetFiles("comic_pos_backup_*.db")
                .OrderByDescending(f => f.CreationTimeUtc)
                .Skip(MaxBackupsToKeep);

            foreach (var file in oldBackups)
                file.Delete();
        }
        catch
        {
            // Pruning is a nice-to-have, not the point of this method - a
            // locked or permission-denied old file should never make the
            // backup that was just written successfully look like it failed.
        }
    }

    // Every backup in the Backups folder, newest first: the daily ones and
    // the "before restore" ones Restore leaves behind.
    public List<BackupFile> ListBackups()
    {
        if (!Directory.Exists(BackupsFolder)) return new();
        return new DirectoryInfo(BackupsFolder).GetFiles("comic_pos_*.db")
            .OrderByDescending(f => f.LastWriteTime)
            .Select(f => new BackupFile(f.Name, f.LastWriteTime, f.Length))
            .ToList();
    }

    // Puts a backup back in place of the live database (2026-12-06), while
    // Comic POS keeps running: SQLite's backup API copies it page by page
    // into the open database. Only a name from ListBackups is accepted, never
    // a path. The database as it is right now is backed up first, under its
    // own name so pruning never removes it, which makes a restore undoable.
    // Returns that "before restore" file's path.
    public string Restore(string backupName)
    {
        var chosen = ListBackups().FirstOrDefault(b => b.Name == backupName)
            ?? throw new InvalidOperationException("That backup isn't in the Backups folder.");
        var source = Path.Combine(BackupsFolder, chosen.Name);

        using var src = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        src.Open();
        using (var check = src.CreateCommand())
        {
            check.CommandText = "SELECT count(*) FROM sqlite_master WHERE type = 'table' AND name IN ('Sales', 'Covers', 'Customers')";
            if (Convert.ToInt32(check.ExecuteScalar()) != 3)
                throw new InvalidOperationException("That file isn't a Comic POS backup.");
        }

        var before = WriteBackup("comic_pos_before_restore_");

        var live = (SqliteConnection)_db.Database.GetDbConnection();
        var openedHere = live.State != ConnectionState.Open;
        if (openedHere) live.Open();
        try { src.BackupDatabase(live); }
        finally { if (openedHere) live.Close(); }

        // Nothing this context remembers is true any more; and a backup from
        // an older Comic POS gets today's tables and columns.
        _db.ChangeTracker.Clear();
        if (_db.Database.GetAppliedMigrations().Any())   // one made by migrations, as every store's is
            _db.Database.Migrate();
        return before;
    }
}
