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
}
