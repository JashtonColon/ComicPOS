using ComicPos.Core;
using ComicPos.Core.Models;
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

    // Every future cover CoverCheck calls missing (no picture, a stock
    // "coming soon" picture, or a main cover with no title text yet) is
    // asked for again at Lunar and PRH - publishers swap in the final,
    // lettered art later under the same code/barcode (Sentry: Lost in the
    // Void #1, 2026-12-05). Covers that aren't missing are left alone, so
    // finished covers cost no downloads. Main covers not read for text yet
    // are read first (once per picture: CoverCheck remembers the result).
    // The old file is kept; the cover points at the new one.
    private int RecheckMissingFutureCovers(System.Text.StringBuilder trace, Action<string>? onProgress)
    {
        var today = DateOnly.FromDateTime(DateTime.Today);
        var covers = _db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series)
            .Where(c => c.Issue.ReleaseDate >= today).ToList()
            .Select(c => (Cover: c, Urls: CoverUrls(c)))
            .Where(x => x.Urls != null).Select(x => (x.Cover, Urls: x.Urls!.Value)).ToList();
        if (covers.Count == 0) return 0;
        FetchPrhPlaceholderHashIfUnknown();

        // 1. Main covers whose picture hasn't been read for title text yet.
        var unread = covers.Where(x => x.Cover.CoverLetter == "A" && NeedsTextCheck(x.Cover)).ToList();
        if (CoverCheck.ReadWords != null && unread.Count > 0)
        {
            onProgress?.Invoke($"Reading {unread.Count} upcoming main cover(s) for title text...");
            var hiRes = new ReadAhead<byte[]?>(unread.Count, 4, k => Task.Run(() => HiResBytes(unread[k].Cover, unread[k].Urls.HiUrl)));
            for (var k = 0; k < unread.Count; k++)
            {
                byte[]? bytes;
                try { bytes = hiRes.Get(k); } catch { continue; } // network hiccup: read next sync
                if (bytes != null) CheckTitleText(unread[k].Cover, bytes);
            }
        }

        // 2. Ask again for every future cover that's still missing.
        var missing = covers.Select(x => (x.Cover, x.Urls, Why: CoverCheck.WhyMissing(x.Cover))).Where(x => x.Why != null).ToList();
        trace.AppendLine($"  {missing.Count} future cover(s) missing"
            + (missing.Count == 0 ? "." : $": {string.Join(", ", missing.GroupBy(m => m.Why).Select(g => $"{g.Count()} {g.Key}"))}."));
        if (missing.Count == 0) return 0;
        onProgress?.Invoke($"Asking Lunar and PRH again for {missing.Count} missing future cover(s)...");
        var thumbs = new ReadAhead<byte[]?>(missing.Count, 4, k => Task.Run(() => GetImage(missing[k].Urls.ThumbUrl)));
        var updated = 0;
        for (var k = 0; k < missing.Count; k++)
        {
            var (cover, urls, why) = missing[k];
            byte[]? bytes;
            try { bytes = thumbs.Get(k); } catch { continue; } // network hiccup: asked again next sync
            if (bytes == null) continue;
            var hash = CoverCheck.Hash(bytes);
            if (PlaceholderImageRegistry.IsKnownPlaceholder(hash)) continue;
            if (cover.CoverImagePath != null && File.Exists(cover.CoverImagePath))
            {
                if (hash == CoverCheck.Hash(File.ReadAllBytes(cover.CoverImagePath))) continue;
                // Never a smaller picture: Lunar's 180px thumbnail of the same
                // art would otherwise replace a 300px one (seen in the test sync).
                using var ms = new MemoryStream(bytes);
                if ((ImageDimensionReader.TryReadDimensions(ms)?.Width ?? 0) < (ImageDimensionReader.TryReadDimensions(cover.CoverImagePath)?.Width ?? 0)) continue;
            }
            cover.CoverImagePath = SaveCoverImageBytes(bytes, $"{cover.Issue.Series.Name}_{cover.Issue.IssueNumber}_{cover.CoverLetter}_{urls.Dist.ToLowerInvariant()}");
            cover.HiResImagePath = null; // belonged to the old picture; the popup fetches the new one
            cover.HiResWidth = null;
            if (cover.CoverLetter == "A" && CoverCheck.ReadWords != null)
                try { if (HiResBytes(cover, urls.HiUrl) is { } hi) CheckTitleText(cover, hi); } catch { /* download failed: read next sync */ }
            updated++;
            trace.AppendLine($"  {cover.Issue.Series.Name} #{cover.Issue.IssueNumber:0.##} ({cover.CoverLetter}): new picture from {urls.Dist} (was: {why})");
        }
        if (updated > 0) TrySaveChanges();
        return updated;
    }

    private static bool NeedsTextCheck(Cover c) =>
        !string.IsNullOrWhiteSpace(c.CoverImagePath) && File.Exists(c.CoverImagePath)
        && CoverCheck.TextCheck(CoverCheck.Hash(File.ReadAllBytes(c.CoverImagePath))) == null;

    // OCR needs the big picture: on the 180px thumbnails it reads nothing,
    // even on covers with a large title (tested on 40 real covers).
    private byte[]? HiResBytes(Cover c, string hiUrl) =>
        c.HiResImagePath != null && File.Exists(Archive.FullPath(c.HiResImagePath))
            ? File.ReadAllBytes(Archive.FullPath(c.HiResImagePath))
            : GetImage(hiUrl);

    // Remembered against the thumbnail's hash, since that's what the cover
    // points at. Pictures that aren't comic-shaped (pins, shirts) count as
    // fine. An OCR failure remembers nothing, so it's tried again.
    private static void CheckTitleText(Cover c, byte[] hiRes)
    {
        using var ms = new MemoryStream(hiRes);
        var size = ImageDimensionReader.TryReadDimensions(ms);
        bool hasText;
        try { hasText = size is not { } d || !CoverCheck.IsComicShaped(d.Width, d.Height) || CoverCheck.HasTitleText(CoverCheck.ReadWords!(hiRes)); }
        catch { return; }
        CoverCheck.RememberTextCheck(CoverCheck.Hash(File.ReadAllBytes(c.CoverImagePath!)), hasText);
    }
}
