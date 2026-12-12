using ComicPos.Core.Models;

namespace ComicPos.Core;

// What one copy cost the store (2026-12-12): the cost typed in, or an estimate
// of cover price minus the distributor's discount from Settings. Every report
// (profit, inventory value, write-offs, accounting export) goes through here so
// they all agree.
public static class CostMath
{
    public static decimal DiscountFor(string? distributor, StoreSettings s) => distributor switch
    {
        "Lunar" => s.LunarDiscountPercent,
        "PRH" => s.PrhDiscountPercent,
        _ => s.OtherDiscountPercent
    };

    public static decimal Estimate(decimal price, string? distributor, StoreSettings s) =>
        SaleMath.Cents(price * (1 - Math.Clamp(DiscountFor(distributor, s), 0, 100) / 100));

    public static decimal OfCover(Cover c, StoreSettings s) => c.Cost ?? Estimate(c.Price, c.Distributor, s);
    public static decimal OfFigure(Figure f, StoreSettings s) => f.Cost ?? Estimate(f.Price, null, s);

    // A sold line: the cost saved at the sale, else today's cost of the item,
    // else (no-barcode items) the "Other" discount off what it sold for.
    public static decimal OfLine(SaleLine l, StoreSettings s) => l.CostEach
        ?? (l.Cover != null ? OfCover(l.Cover, s) : l.Figure != null ? OfFigure(l.Figure, s) : Estimate(l.PriceEach, null, s));

    // Negative for returned lines, like their quantity.
    public static decimal LineCost(SaleLine l, StoreSettings s) => SaleMath.Cents(OfLine(l, s) * l.Quantity);
}
