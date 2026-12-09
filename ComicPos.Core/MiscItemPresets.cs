using System.Globalization;

namespace ComicPos.Core;

// The quick buttons for things with no barcode (2026-12-06), kept in
// StoreSettings.MiscItems as plain text so Settings can edit them as a list:
// one "Name | price" per line. The price is only a starting point; the
// register can change it every time.
public static class MiscItemPresets
{
    public const string Default = """
        Back issue | 2.00
        Dollar bin comic | 1.00
        Bag & board | 0.50
        Used trade | 8.00
        Card pack | 5.00
        Poster | 5.00
        Snack | 2.00
        Drink | 2.00
        """;

    // Lines that don't read as "name | price" are skipped, not an error.
    public static List<(string Name, decimal Price)> Parse(string? text) =>
        (text ?? Default).Split('\n')
            .Select(line => line.Split('|'))
            .Where(p => p.Length == 2 && p[0].Trim().Length > 0)
            .Select(p => (Name: p[0].Trim(), Ok: decimal.TryParse(p[1].Trim().TrimStart('$'), NumberStyles.Number, CultureInfo.InvariantCulture, out var price), Price: price))
            .Where(p => p.Ok && p.Price >= 0)
            .Select(p => (p.Name, SaleMath.Cents(p.Price)))
            .ToList();
}
