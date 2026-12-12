namespace ComicPos.Core.Models;

public class Cover
{
    public int Id { get; set; }

    public int IssueId { get; set; }
    public Issue Issue { get; set; } = null!;

    public string Barcode { get; set; } = string.Empty;
    public string CoverLetter { get; set; } = "A";
    public string? Description { get; set; }
    public string? CoverArtist { get; set; }
    public decimal Price { get; set; }
    // What the store paid for one copy (2026-12-12, for profit and taxes).
    // Null = not typed in: CostMath estimates it from the distributor discount in Settings.
    public decimal? Cost { get; set; }
    public int StockQuantity { get; set; }
    // Moved off the new-release wall into the bagged discount bin (2026-12-12):
    // rings up at StoreSettings.BinDiscountPercent off. Marks every copy of this cover.
    public bool InBin { get; set; }
    public string? CoverImagePath { get; set; }

    // Traceability: which distributor supplied this cover ("Lunar"/"PRH"),
    // the archived file it was imported from, and its row key inside that
    // file (Lunar ProductCode, PRH ISBN/UPC). Null Distributor = the record
    // came from a non-distributor source (ComicList, Metron, Comic Vine...)
    // and is shown as unverified until a Lunar/PRH row confirms it.
    public string? Distributor { get; set; }
    public int? SourceFileId { get; set; }
    public SourceFile? SourceFile { get; set; }
    public string? SourceRowKey { get; set; }

    // Full-size image for the enlarged popup (Lunar covers/hires, PRH
    // cover/700jpg). CoverImagePath stays the small catalog thumbnail.
    public string? HiResImagePath { get; set; }
    public int? HiResWidth { get; set; }
}