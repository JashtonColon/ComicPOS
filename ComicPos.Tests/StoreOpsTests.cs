using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-11: manager role, audit log, accounting CSV.
[Collection("DataDir")]
public class StoreOpsTests
{
    [Fact]
    public void FirstWorkerIsManagerAndTheLastManagerStays()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using var db = new ComicDbContext();
            db.Database.EnsureCreated();
            var workers = new WorkerService(db);
            var owner = workers.AddWorker("Owner", "1111");
            var clerk = workers.AddWorker("Clerk", "2222");
            Assert.True(owner.IsManager);
            Assert.False(clerk.IsManager);
            Assert.Throws<InvalidOperationException>(() => workers.SetManager(owner.Id, false));
            Assert.Throws<InvalidOperationException>(() => workers.SetActive(owner.Id, false));
            workers.SetManager(clerk.Id, true);
            workers.SetManager(owner.Id, false); // fine now: Clerk is a manager

            var log = new AuditLog(db);
            log.Write("Clerk", "Voided sale", "Receipt #12, $4.99");
            log.Write("Owner", "Settings saved");
            Assert.Equal(new[] { "Settings saved", "Voided sale" }, log.Recent(DateTime.Today).Select(a => a.Action).ToArray());
            Assert.Single(log.Recent(DateTime.Today, "#12"));

            db.Sales.Add(new Sale { SoldAt = DateTime.Today.AddHours(10), PaymentMethod = "Cash", Tax = 0.30m, CashAmount = 5.29m,
                Lines = { new SaleLine { Description = "Bags", Quantity = 1, PriceEach = 4.99m } } });
            db.SaveChanges();
            var today = DateOnly.FromDateTime(DateTime.Today);
            var csv = new SalesReportService(db).DailyCsv(today.AddDays(-1), today).Split("\r\n");
            Assert.StartsWith("Date,Sales,Items,Revenue,Tax,Cash", csv[0]);
            Assert.Equal($"{today.AddDays(-1):yyyy-MM-dd},0,0,0.00,0.00,0.00,0.00,0.00,0.00,0.00,0.00,0,0.00", csv[1]);
            Assert.Equal($"{today:yyyy-MM-dd},1,1,4.99,0.30,5.29,0.00,0.00,5.29,0.00,0.00,0,0.00", csv[2]);
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
