namespace ComicPos.Core.Services;

public record BackupFile(string Name, DateTime Taken, long Bytes);

public interface IBackupService
{
    // Returns the full path of the backup file it just wrote.
    string BackupNow();

    // Set by BackupNow when the backup worked but the copy to the second
    // folder (StoreSettings.BackupCopyFolder) didn't; null otherwise.
    string? CopyProblem { get; }

    List<BackupFile> ListBackups();

    // Replaces the live database with a backup (by name, from ListBackups).
    // Backs up the current one first and returns that file's path.
    string Restore(string backupName);
}
