using Microsoft.EntityFrameworkCore;
using ComicPos.Core.Models;

namespace ComicPos.Data;

public class ComicDbContext : DbContext
{
    public DbSet<Series> AllSeries { get; set; } = null!;
    public DbSet<Issue> Issues { get; set; } = null!;
    public DbSet<Cover> Covers { get; set; } = null!;
    public DbSet<Sale> Sales { get; set; } = null!;
    public DbSet<SaleLine> SaleLines { get; set; } = null!;
    public DbSet<Customer> Customers { get; set; } = null!;
    public DbSet<PullListEntry> PullListEntries { get; set; } = null!;
    public DbSet<IssueHold> IssueHolds { get; set; } = null!;
    public DbSet<Worker> Workers { get; set; } = null!;
    public DbSet<StoreCreditTransaction> StoreCreditTransactions { get; set; } = null!;
    public DbSet<SourceFile> SourceFiles { get; set; } = null!;

    protected override void OnConfiguring(DbContextOptionsBuilder options)
    {
        var dbPath = Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "comic_pos.db");

        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        options.UseSqlite($"Data Source={dbPath}");
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Cover>()
            .HasIndex(c => c.Barcode)
            .IsUnique();
        modelBuilder.Entity<Cover>().HasIndex(c => c.SourceRowKey);
        modelBuilder.Entity<Cover>()
            .HasOne(c => c.SourceFile).WithMany()
            .HasForeignKey(c => c.SourceFileId)
            .OnDelete(DeleteBehavior.SetNull);
        modelBuilder.Entity<Issue>().HasIndex(i => new { i.SeriesId, i.IssueNumber });
        // Same period + same bytes = same file; a changed re-download is a new version row.
        modelBuilder.Entity<SourceFile>().HasIndex(f => new { f.Distributor, f.Period, f.Sha256 }).IsUnique();
        modelBuilder.Entity<SourceFile>().HasIndex(f => f.Sha256);
    }
}