namespace ComicPos.Core;

// What the scanner typed -> the code a cover is filed under (2027-01-01).
//
// The small barcode beside the main one means two different things:
// - comics: issue, cover and printing. Part of the identity, so all 17
//   digits are kept (cut it and every issue of a series looks the same).
// - books (ISBN, 978/979): only the price, "51499" = US $14.99. PRH's catalog
//   files the book under the 13-digit ISBN alone, so a scanner that reads the
//   add-on sent 18 digits and checkout said "not found".
public static class ScanCode
{
    public static string Clean(string? scanned)
    {
        var text = (scanned ?? "").Trim();
        var digits = text.Replace(" ", "").Replace("-", "");
        // Only books are touched: "LUN-..." placeholders and comics pass through.
        if (!digits.All(char.IsAsciiDigit) || !(digits.StartsWith("978") || digits.StartsWith("979")))
            return text;
        return digits.Length switch
        {
            13 => digits,        // also an ISBN typed with its dashes
            18 => digits[..13],  // ISBN + price add-on
            _ => text,
        };
    }
}
