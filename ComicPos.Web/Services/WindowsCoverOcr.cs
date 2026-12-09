using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Storage.Streams;

namespace ComicPos.Web.Services;

// Windows' built-in OCR (the same engine as the Snipping Tool's "copy text"),
// used by CoverCheck to tell early, unlettered art from the final cover.
// Free and offline: no download, no service, no account.
public static class WindowsCoverOcr
{
    private static readonly OcrEngine? Engine =
        OcrEngine.TryCreateFromUserProfileLanguages() ?? OcrEngine.TryCreateFromLanguage(new Windows.Globalization.Language("en-US"));

    // The picture is read at three sizes: comic logos are drawn letters, and
    // OCR finds a given logo at one size but not another (tested on 40 real
    // covers - Ofiusa, Space Ghost and I Saw Spawn were each only read at
    // one of the three). Throws when OCR isn't available, so nothing is
    // remembered and the cover is read again next time.
    public static IReadOnlyList<string> ReadWords(byte[] picture)
    {
        if (Engine == null) throw new InvalidOperationException("Windows OCR isn't available on this PC.");
        return Read(picture).GetAwaiter().GetResult();
    }

    private static async Task<List<string>> Read(byte[] picture)
    {
        using var stream = new InMemoryRandomAccessStream();
        await stream.WriteAsync(picture.AsBuffer());
        stream.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(stream);
        var words = new List<string>();
        foreach (var longSide in new[] { 900.0, 1600.0, 2400.0 })
        {
            var f = longSide / Math.Max(decoder.PixelWidth, decoder.PixelHeight);
            var resize = new BitmapTransform
            {
                ScaledWidth = (uint)(decoder.PixelWidth * f), ScaledHeight = (uint)(decoder.PixelHeight * f),
                InterpolationMode = BitmapInterpolationMode.Fant
            };
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                resize, ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
            var result = await Engine!.RecognizeAsync(bitmap);
            words.AddRange(result.Lines.SelectMany(l => l.Words).Select(w => w.Text));
        }
        return words;
    }
}
