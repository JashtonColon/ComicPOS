using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Saving cover pictures into the data folder's CoverImages. These lived on
// ComicVineService (2026-12-03: removed with the other pre-Lunar/PRH
// sources), but the Lunar and PRH imports used them too - same folder,
// same file naming, same placeholder check, now on the image client the
// Repair picture fetch already uses (ImageHttp, AutoFetchService.Archive).
public partial class AutoFetchService
{
    // Null when the download fails or the bytes are a known "no art yet"
    // stock graphic (PlaceholderImageRegistry) - the cover then still counts
    // as missing a picture instead of locking in the placeholder.
    private static string? DownloadCoverImage(string imageUrl, string fileNameHint)
    {
        try
        {
            var bytes = ImageHttp.GetByteArrayAsync(imageUrl).GetAwaiter().GetResult();
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            if (PlaceholderImageRegistry.IsKnownPlaceholder(hash)) return null;
            var ext = Path.GetExtension(new Uri(imageUrl).LocalPath);
            return SaveCoverImageBytes(bytes, fileNameHint, string.IsNullOrWhiteSpace(ext) ? ".jpg" : ext);
        }
        catch
        {
            return null;
        }
    }

    // Throws on a disk error (unlike DownloadCoverImage): the caller already
    // has real bytes, so a failure to save them is worth surfacing.
    private static string SaveCoverImageBytes(byte[] bytes, string fileNameHint, string extension = ".jpg")
    {
        var folder = Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "CoverImages");
        Directory.CreateDirectory(folder);
        var invalid = Path.GetInvalidFileNameChars();
        var safeName = new string(fileNameHint.Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray());
        var path = Path.Combine(folder, $"{safeName}{extension}");
        File.WriteAllBytes(path, bytes);
        return path;
    }

    // Books are solicited with early art - often no title or credits yet - and
    // the publisher swaps in the final cover later under the same barcode
    // (Sentry: Lost in the Void #1, 2026-12-05). Pixels can't say "has text";
    // the publisher's picture changing can. Only PRH: Lunar never sends a
    // second picture (one of 16,573 books in its 2026 files), and PRH has
    // none for Lunar-only books. Upcoming books only - the window when final
    // art arrives. The old file is kept; the cover points at the new one.
    private int RefreshUpcomingPrhCovers(System.Text.StringBuilder trace, Action<string>? onProgress)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        DateOnly from = today.AddDays(-14), to = today.AddDays(90);
        var covers = _db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series)
            .Where(c => c.Distributor == DistributorArchive.Prh && c.CoverImagePath != null && c.Issue.ReleaseDate >= from && c.Issue.ReleaseDate <= to)
            .ToList()
            .Select(c => (Cover: c, Barcode: c.Barcode.Split('#')[0]))
            .Where(x => x.Barcode.Length is 13 or 17 && x.Barcode.All(char.IsDigit) && File.Exists(x.Cover.CoverImagePath))
            .ToList();
        if (covers.Count == 0) return 0;
        onProgress?.Invoke($"PRH: checking {covers.Count} upcoming cover(s) for a final picture...");
        FetchPrhPlaceholderHashIfUnknown();
        static string Hash(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b));
        var downloads = new ReadAhead<byte[]?>(covers.Count, PrhWebsiteFetcher.CoverImagesInFlight, k => PrhWebsiteFetcher.DownloadCoverBytesAsync(covers[k].Barcode));
        var updated = 0;
        for (var k = 0; k < covers.Count; k++)
        {
            var (cover, barcode) = covers[k];
            byte[]? bytes;
            try { bytes = downloads.Get(k); } catch { continue; } // network hiccup: checked again next sync
            if (bytes == null) continue;
            var hash = Hash(bytes);
            if (PlaceholderImageRegistry.IsKnownPlaceholder(hash) || hash == Hash(File.ReadAllBytes(cover.CoverImagePath!))) continue;
            cover.CoverImagePath = SaveCoverImageBytes(bytes, $"{cover.Issue.Series.Name}_{cover.Issue.IssueNumber}_{cover.CoverLetter}_prh-isbn");
            updated++;
            trace.AppendLine($"  {cover.Issue.Series.Name} #{cover.Issue.IssueNumber:0.##} ({cover.CoverLetter}): PRH has a newer picture ({barcode})");
        }
        if (updated > 0) TrySaveChanges();
        return updated;
    }
}
