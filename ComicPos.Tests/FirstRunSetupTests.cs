using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

[Collection("DataDir")]
public class FirstRunSetupTests
{
    private static void WithDb(Action<Func<ComicDbContext>> test)
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext()) db.Database.EnsureCreated();
            test(() => new ComicDbContext());
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void AWorkerCanBeRenamedButNotToBlankOrAnotherActiveName() => WithDb(open =>
    {
        using var db = open();
        var workers = new WorkerService(db);
        var sam = workers.AddWorker("Sam", "1111");
        var alex = workers.AddWorker("Alex", "2222");
        workers.Rename(sam.Id, "  Samantha ");
        Assert.Equal("Samantha", db.Workers.Find(sam.Id)!.Name);
        Assert.Throws<InvalidOperationException>(() => workers.Rename(sam.Id, "   "));
        Assert.Throws<InvalidOperationException>(() => workers.Rename(sam.Id, "alex")); // the register couldn't tell them apart
        workers.SetActive(alex.Id, false);
        workers.Rename(sam.Id, "Alex"); // fine once the other Alex is inactive
        Assert.NotNull(workers.TryLogin(sam.Id, "1111")); // the PIN still works
    });

    [Fact]
    public void NewInstallSignsUpItsOwnAdminOnce() => WithDb(open =>
    {
        using var db = open();
        var workers = new WorkerService(db);
        Assert.True(workers.NeedsFirstRunSetup());
        Assert.Throws<InvalidOperationException>(() => workers.CompleteFirstRunSetup("Sam", "12"));    // too short
        Assert.Throws<InvalidOperationException>(() => workers.CompleteFirstRunSetup("Sam", "12ab"));  // not digits
        var sam = workers.CompleteFirstRunSetup(" Sam ", "4821");
        Assert.Equal("Sam", sam.Name);
        Assert.False(workers.NeedsFirstRunSetup());
        Assert.NotNull(workers.TryLogin(sam.Id, "4821"));
        Assert.Throws<InvalidOperationException>(() => workers.CompleteFirstRunSetup("Mallory", "1111")); // only once
    });

    [Fact]
    public void OldSeededAdminIsReplacedNotKeptBeside() => WithDb(open =>
    {
        using (var db = open()) { db.Workers.Add(new Worker { Name = "Admin", Pin = "9876", IsActive = true }); db.SaveChanges(); }
        using (var db = open())
        {
            var workers = new WorkerService(db);
            Assert.True(workers.NeedsFirstRunSetup());
            workers.CompleteFirstRunSetup("Sam", "4821");
        }
        using (var db = open())
        {
            var w = Assert.Single(db.Workers.ToList());
            Assert.Equal(("Sam", "4821"), (w.Name, w.Pin)); // the guessable 9876 login is gone
        }
    });

    [Fact]
    public void AStoreWithRealWorkersIsNeverAskedAgain() => WithDb(open =>
    {
        using (var db = open()) { db.Workers.Add(new Worker { Name = "Admin", Pin = "5555", IsActive = true }); db.SaveChanges(); }
        using var db2 = open();
        Assert.False(new WorkerService(db2).NeedsFirstRunSetup()); // an Admin with its own PIN is a real worker
    });
}
