using System.Collections.Concurrent;
using System.Drawing;

namespace ComicPos.Web.Services;

// Spots product photos on a plain backdrop (2026-12-20): the distributor files
// list pins, shirts and games beside the comics, and on the Dashboard's shelves
// they look like blank white (or black) cards. A comic cover's art runs to its
// edges; a product shot's border is nearly all one flat color. Each file is looked at
// once and the answer kept (the Dashboard asks on every load).
public static class CoverLooks
{
    private static readonly ConcurrentDictionary<string, bool> Seen = new(StringComparer.OrdinalIgnoreCase);

    // shortcut: cached per path for the app's lifetime; a picture replaced under the same name keeps its old answer until restart.
    public static bool IsPlainBackdrop(string? path) =>
        !string.IsNullOrWhiteSpace(path) && Seen.GetOrAdd(path, Check);

    // Share of the border (sampled all the way round) that must match the corner's color.
    public const double PlainShare = 0.9;
    public const double ComicShapeMax = 0.68;

    public static bool Check(string path)
    {
        try
        {
            // Not validated: a few distributor JPEGs are slightly off and GDI+'s strict
            // load refuses them ("Parameter is not valid") though browsers show them fine.
            using var fs = File.OpenRead(path);
            using var img = Image.FromStream(fs, false, false);
            using var bmp = new Bitmap(img);
            int w = bmp.Width, h = bmp.Height, plain = 0, total = 0;
            if (w < 8 || h < 8) return false;
            // Comic-shaped (a cover is ~0.65 wide per 1 tall) means a real cover, even
            // one drawn on white (Daredevil #10, Flash #40). Merch photos measured 0.70+,
            // mostly square. 2026-12-20: 72 white-bordered of 556; this kept the 3 comics.
            if ((double)w / h <= ComicShapeMax) return false;
            var backdrop = bmp.GetPixel(1, 1);
            const int steps = 50;
            for (var i = 0; i <= steps; i++)
            {
                int x = (w - 3) * i / steps + 1, y = (h - 3) * i / steps + 1;
                foreach (var p in new[] { bmp.GetPixel(x, 1), bmp.GetPixel(x, h - 2), bmp.GetPixel(1, y), bmp.GetPixel(w - 2, y) })
                {
                    total++;
                    if (Math.Abs(p.R - backdrop.R) <= 24 && Math.Abs(p.G - backdrop.G) <= 24 && Math.Abs(p.B - backdrop.B) <= 24) plain++;
                }
            }
            return plain >= total * PlainShare;
        }
        catch (Exception) { return false; } // unreadable file: leave it to the normal placeholder handling
    }
}
