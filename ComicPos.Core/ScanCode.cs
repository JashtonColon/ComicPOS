using System.Text.RegularExpressions;

namespace ComicPos.Core;

// What the scanner typed -> the code a cover is filed under (2027-01-01).
//
// The small barcode beside the main one means two different things:
// - comics: issue, cover and printing. Part of the identity, so all 17
//   digits are kept (cut it and every issue of a series looks the same).
// - books (ISBN, 978/979): only the price, "51499" = US $14.99. PRH's catalog
//   files the book under the 13-digit ISBN alone.
//
// An ISBN is always 13 digits, so whatever follows them is cut, however long.
// (v1.0.30 only cut a scan of exactly 18 digits, and the store's scanner
// still missed.) The 13th digit is a checksum of the other 12: it has to add
// up, so a misread is "not found" instead of some other book.
public static class ScanCode
{
    // In front, some scanners add a symbology code ("]E0", or one letter) or
    // pad with a 0. The 0 only counts at the two lengths a padded ISBN can
    // have (14, or 19 with the price), so a comic's 17 digits never match it.
    private static readonly Regex Isbn = new(
        @"^(?:\][A-Za-z][0-9]|[A-Za-z]|0(?=[0-9]{13}(?:[0-9]{5})?$))?(97[89][0-9]{10})", RegexOptions.Compiled);

    public static string Clean(string? scanned)
    {
        var text = (scanned ?? "").Trim();
        if (text.Contains('#')) return text; // our own "9781...#B" codes, not a scan
        var packed = string.Concat(text.Where(c => c != '-' && !char.IsWhiteSpace(c) && !char.IsControl(c)));
        var m = Isbn.Match(packed);
        return m.Success && ChecksumOk(m.Groups[1].Value) ? m.Groups[1].Value : text;
    }

    // ISBN-13: digits times 1,3,1,3... add up to a multiple of 10.
    private static bool ChecksumOk(string isbn) => isbn.Select((c, i) => (c - '0') * (i % 2 == 0 ? 1 : 3)).Sum() % 10 == 0;
}
