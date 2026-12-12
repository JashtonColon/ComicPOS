namespace ComicPos.Core.Models;

// Stock taken off the books without a sale (2026-12-12): damaged, stolen,
// lost. The accountant can deduct it, and the reasons show where stock goes.
// The cost is frozen when written off, like a sale line's.
public class InventoryWriteOff
{
    public int Id { get; set; }
    public DateTime At { get; set; } = DateTime.Now;
    public int? CoverId { get; set; }
    public Cover? Cover { get; set; }
    public int? FigureId { get; set; }
    public Figure? Figure { get; set; }
    public string Title { get; set; } = "";     // what it was, kept even if the item is later deleted
    public int Quantity { get; set; }
    public decimal CostEach { get; set; }
    public string Reason { get; set; } = "";    // one of Reasons
    public string? Note { get; set; }
    public string? Worker { get; set; }

    public static readonly string[] Reasons = { "Damaged", "Stolen", "Lost", "Other" };
}
