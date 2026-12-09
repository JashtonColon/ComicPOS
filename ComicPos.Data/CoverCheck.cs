using System.Text.Json;
using ComicPos.Core.Models;

namespace ComicPos.Data;

// The one rule for "is this cover missing?" (user's request 2026-12-08):
// a cover is missing when it has no picture, its picture file is gone, the
// picture is a known "coming soon" stock graphic, or - main cover (A) only -
// the picture is early art with no title text yet. Publishers solicit with
// unfinished art and swap in the final, lettered cover later; the weekly
// sync asks Lunar/PRH again for every future cover this rule calls missing.
//
// "Has title text" comes from Windows' built-in OCR on the hi-res picture,
// read once per picture and remembered here by the thumbnail's SHA-256, so
// a picture is never read twice. Variants (B, C...) are often textless on
// purpose (virgin covers), so only cover A is held to the text rule.
//
// Measured on the store's 1,550 upcoming main covers (2026-12-08): OCR
// errs one way - it misses stylised logos (THOR, PUNISHER), Japanese and
// Korean titles, and nearly all text on PRH's small 700px pictures, but
// it rarely invents a title. So real early art is caught, while some
// finished covers are flagged too. That's acceptable here: a flagged cover
// only costs one small re-download per sync, and its picture is replaced
// only if the distributor's picture actually changed.
public static class CoverCheck
{
    // Set by the Web app at startup (Windows OCR lives there because it needs
    // the Windows-only target framework). Null - in tests, or if OCR isn't
    // available - means text is never checked, only the picture itself.
    public static Func<byte[], IReadOnlyList<string>>? ReadWords;

    // A real word, not OCR noise: four letters or more. ("#3", "01" and
    // two-letter misreads of artwork don't count.)
    public static bool HasTitleText(IEnumerable<string> words) => words.Any(w => w.Count(char.IsLetter) >= 4);

    // Comic covers are tall (about 0.65 wide per 1 high). Pins, shirts, bags
    // and boxes are photographed square-ish and naturally have no title,
    // so they're never held to the text rule.
    public static bool IsComicShaped(int width, int height) => height > 0 && width / (double)height is >= 0.6 and <= 0.72;

    public static string Hash(byte[] bytes) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));

    // Null = the cover is fine. Otherwise the reason it counts as missing.
    public static string? WhyMissing(Cover c)
    {
        if (string.IsNullOrWhiteSpace(c.CoverImagePath)) return "no picture";
        if (!File.Exists(c.CoverImagePath)) return "picture file is gone";
        var hash = Hash(File.ReadAllBytes(c.CoverImagePath));
        if (PlaceholderImageRegistry.IsKnownPlaceholder(hash)) return "stock \"coming soon\" picture";
        if (c.CoverLetter == "A" && TextCheck(hash) == false) return "no title text found";
        return null;
    }

    // ---- remembered OCR results: thumbnail hash -> has title text ----------

    private static Dictionary<string, bool>? _checks;
    private static readonly object Lock = new();
    private static string FilePath => Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "cover-text-checks.json");

    // Null = this picture hasn't been read yet.
    public static bool? TextCheck(string hash)
    {
        lock (Lock) return Load().TryGetValue(hash, out var hasText) ? hasText : null;
    }

    public static void RememberTextCheck(string hash, bool hasText)
    {
        lock (Lock)
        {
            var all = Load();
            all[hash] = hasText;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
                File.WriteAllText(FilePath, JsonSerializer.Serialize(all));
            }
            catch { /* not saved: the picture is simply read again next sync */ }
        }
    }

    private static Dictionary<string, bool> Load()
    {
        if (_checks != null) return _checks;
        _checks = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(FilePath) && JsonSerializer.Deserialize<Dictionary<string, bool>>(File.ReadAllText(FilePath)) is { } saved)
                foreach (var (k, v) in saved) _checks[k] = v;
        }
        catch { /* a damaged file just means every picture is read again */ }
        return _checks;
    }
}
