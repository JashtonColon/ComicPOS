namespace ComicPos.Core.Models;

// A figure (or other merchandise) sold by barcode - its own catalog, not a
// Series/Issue/Cover, so comic pages, New Books and Repair never see it
// (2026-12-05). Filled from JBK International's store (FigureService.UpdateFromJbk);
// Price is JBK's listed price, which the store sells at.
public class Figure
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public string? Kind { get; set; }          // JBK's product type: "Figure", "Plush"...
    public string Barcode { get; set; } = string.Empty;
    public decimal Price { get; set; }
    public decimal? Cost { get; set; }          // what the store paid; null = estimated (CostMath)
    public int StockQuantity { get; set; }
    public string? ImagePath { get; set; }

    public string? Source { get; set; }         // "JBK"
    public string? SourceHandle { get; set; }   // JBK's product URL name
    public DateTime? SourceUpdatedAt { get; set; } // JBK's own last-change date: unchanged products aren't re-read
    public bool AvailableAtSource { get; set; } // JBK has it in stock to order
    public DateTime AddedAt { get; set; } = DateTime.Now;
}
