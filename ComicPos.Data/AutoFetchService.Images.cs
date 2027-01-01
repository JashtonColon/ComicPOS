using ComicPos.Core.Services;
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
    // the distributor's picture changing can.
    //
    // 2027-01-01 (Justice League Arctic Attack Special #1: the grid showed the
    // art with no title, the zoom the finished cover): Lunar is asked too. It was
    // left out because its weekly FILES almost never carry a second picture, but
    // its image server does swap in the final cover under the same product code.
    //
    // Two passes (v1.0.27; v1.0.25 did it all at the end of the sync, every PRH book
    // ever before Lunar's first, so this week's covers were the last to change):
    // - Upcoming, at the START of every sync: books not out yet, and the last two
    //   weeks' releases. Lunar first.
    // - Older, at the end, once: books that came out while still showing their
    //   early art. StoreSettings.AllCoverPicturesChecked remembers that it's done.
    // The old file is kept; the cover points at the new one.
    private void RefreshCoverPictures(bool upcoming, AutoFetchResult result, System.Text.StringBuilder trace, Action<string>? onProgress)
    {
        if (!upcoming && _storeSettings.Load().AllCoverPicturesChecked) return;
        trace.AppendLine(upcoming ? "-- Newer cover pictures: upcoming books --" : "-- Newer cover pictures: older books (once) --");
        var allDone = true;
        foreach (var distributor in new[] { DistributorArchive.Lunar, DistributorArchive.Prh })
        {
            // Each on its own: one distributor failing mustn't skip the other.
            try
            {
                var (updated, done) = RefreshCoversFrom(distributor, upcoming, trace, onProgress);
                allDone &= done;
                result.CoverPicturesUpdated += updated;
                if (updated > 0) result.Added.Add($"{updated} {(upcoming ? "upcoming" : "older")} cover(s) updated to {distributor}'s newer picture");
            }
            catch (Exception ex)
            {
                allDone = false;
                result.Errors.Add($"{distributor} cover refresh stopped: {ex.Message}");
                trace.AppendLine(result.Errors[^1]);
            }
        }
        if (upcoming || !allDone) return;
        var settings = _storeSettings.Load();
        settings.AllCoverPicturesChecked = true;
        _storeSettings.Save(settings);
    }

    // Done = nearly every picture was reached (not: the internet was down).
    private (int Updated, bool Done) RefreshCoversFrom(string distributor, bool upcoming, System.Text.StringBuilder trace, Action<string>? onProgress)
    {
        var prh = distributor == DistributorArchive.Prh;
        var from = DateOnly.FromDateTime(DateTime.Today).AddDays(-14);
        var covers = _db.Covers.Include(c => c.Issue).ThenInclude(i => i.Series)
            .Where(c => c.Distributor == distributor && c.CoverImagePath != null && (upcoming ? c.Issue.ReleaseDate >= from : c.Issue.ReleaseDate < from || c.Issue.ReleaseDate == null))
            .ToList()
            .Select(c => (Cover: c, Code: PictureCode(c)))
            // "barcode#B" shares its barcode, so PRH answers with Cover A's picture: fine
            // for a new book's stand-in, but don't put it over an older variant's own art.
            .Where(x => x.Code != null && (!prh || upcoming || !x.Cover.Barcode.Contains('#')))
            .Where(x => File.Exists(x.Cover.CoverImagePath))
            .ToList();
        if (covers.Count == 0) return (0, true);
        onProgress?.Invoke($"{distributor}: checking {covers.Count:N0} {(upcoming ? "upcoming" : "older")} cover(s) for a newer picture...");
        if (prh) FetchPrhPlaceholderHashIfUnknown();
        var downloads = new ReadAhead<byte[]?>(covers.Count, PrhWebsiteFetcher.CoverImagesInFlight, k => prh
            ? PrhWebsiteFetcher.DownloadCoverBytesAsync(covers[k].Code!)
            : GetImageAsync($"https://media.lunardistribution.com/images/covers/{Uri.EscapeDataString(covers[k].Code!)}.jpg"));
        int updated = 0, unreached = 0;
        for (var k = 0; k < covers.Count; k++)
        {
            if (k > 0 && k % 500 == 0) onProgress?.Invoke($"{distributor}: checked {k:N0} of {covers.Count:N0} cover pictures, {updated:N0} newer...");
            var (cover, code) = covers[k];
            byte[]? bytes;
            try { bytes = downloads.Get(k); } catch { unreached++; continue; } // network hiccup: checked again next sync
            if (bytes == null || PlaceholderImageRegistry.IsKnownPlaceholder(Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)))) continue;
            try
            {
                if (!IsNewerPicture(File.ReadAllBytes(cover.CoverImagePath!), bytes)) continue;
                var big = prh ? $"https://images.penguinrandomhouse.com/cover/700jpg/{Uri.EscapeDataString(code!)}"
                    : $"https://media.lunardistribution.com/images/covers/hires/{Uri.EscapeDataString(code!)}.jpg";
                if (!ForgetOldHiRes(cover, big)) continue;
                cover.CoverImagePath = SaveCoverImageBytes(bytes, $"{cover.Issue.Series.Name}_{cover.Issue.IssueNumber:0.##}_{cover.CoverLetter}_{(prh ? "prh" : "lunar")}-{code}");
            }
            catch (IOException) { continue; } // that one file is in use: next sync
            updated++;
            if (updated <= 300) trace.AppendLine($"  {cover.Issue.Series.Name} #{cover.Issue.IssueNumber:0.##} ({cover.CoverLetter}): {distributor} has a newer picture ({code})");
            if (updated % 200 == 0) SaveOrStop(); // a long first run keeps what it has done
        }
        SaveOrStop();
        trace.AppendLine($"{distributor}: {covers.Count} cover picture(s) checked, {updated} newer, {unreached} not reached.");
        return (updated, unreached <= covers.Count / 20);

        // A failed save detaches every cover, so carrying on would save nothing more.
        void SaveOrStop()
        {
            var (saved, error) = TrySaveChanges();
            if (!saved) throw new InvalidOperationException($"couldn't save the new pictures: {error}");
        }
    }

    // What the distributor's image server knows a cover by; null = it can't be asked.
    private static string? PictureCode(ComicPos.Core.Models.Cover c)
    {
        if (c.Distributor == DistributorArchive.Lunar) return string.IsNullOrWhiteSpace(c.SourceRowKey) ? null : c.SourceRowKey;
        var barcode = c.Barcode.Split('#')[0];
        return barcode.Length is 13 or 17 && barcode.All(char.IsDigit) ? barcode : null;
    }

    // Different bytes = the distributor changed it. But never swap a picture for one
    // that's smaller both ways: that one was uploaded by hand in the store. (Both ways,
    // because final art can be a different shape: PRH's are all 450 tall, Lunar's 180 wide.)
    public static bool IsNewerPicture(byte[] onFile, byte[] fromDistributor)
    {
        if (onFile.AsSpan().SequenceEqual(fromDistributor)) return false;
        static ComicPos.Core.ImageDimensionReader.Dimensions? Size(byte[] b) { using var ms = new MemoryStream(b); return ComicPos.Core.ImageDimensionReader.TryReadDimensions(ms); }
        if (Size(fromDistributor) is not { Width: > 0 } theirs) return false;
        return Size(onFile) is not { } ours || theirs.Width >= ours.Width || theirs.Height >= ours.Height;
    }

    // The zoom's big copy may be of the old picture too, so the next zoom must
    // download it again. Kept when the distributor's big one is still the same size
    // in bytes (only the headers are read) - a big one is ~5 MB. The old file is
    // renamed, not deleted: TryFetchHiRes reuses a "..._hires.jpg" it finds on disk,
    // which would bring it right back.
    // False = the big copy is open in a zoom right now: leave both, next sync does them.
    private bool ForgetOldHiRes(ComicPos.Core.Models.Cover cover, string bigUrl)
    {
        NoBiggerHiRes.TryRemove(cover.Id, out _);
        if (cover.HiResImagePath == null) return true;
        var old = Archive.FullPath(cover.HiResImagePath);
        if (File.Exists(old))
        {
            try
            {
                using var resp = ImageHttp.GetAsync(bigUrl, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
                if (!resp.IsSuccessStatusCode || resp.Content.Headers.ContentLength == new FileInfo(old).Length) return true;
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException) { return false; } // next sync
            try { File.Move(old, Path.ChangeExtension(old, $".{DateTime.Now:yyyyMMddHHmmss}.old.jpg")); }
            catch (IOException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }
        cover.HiResImagePath = null;
        cover.HiResWidth = null;
        return true;
    }
}
