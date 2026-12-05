namespace ComicPos.Core.Models;

public class SaleLine
{
    public int Id { get; set; }

    public int SaleId { get; set; }
    public Sale Sale { get; set; } = null!;

    // Exactly one of these: a comic cover, or a figure (2026-12-05). Sales
    // from before figures existed all have a cover.
    public int? CoverId { get; set; }
    public Cover? Cover { get; set; }
    public int? FigureId { get; set; }
    public Figure? Figure { get; set; }

    public int Quantity { get; set; } = 1;
    public decimal PriceEach { get; set; }
    public decimal DiscountPercent { get; set; }
}