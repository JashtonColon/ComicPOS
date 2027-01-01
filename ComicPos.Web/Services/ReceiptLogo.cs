using System.Drawing;
using System.Drawing.Drawing2D;

namespace ComicPos.Web.Services;

// The store logo in the receipt printer's own language (2027-01-01). EscPos
// sends text, and the printer can't open a PNG: it wants one bit per dot,
// 1 = burn it black, 8 dots to a byte, row by row (the "GS v 0" command).
public static class ReceiptLogo
{
    // An 80mm printer has 8 dots to the mm, so this is at most 48 x 30 mm.
    private const int MaxWidth = 384, MaxHeight = 240;

    // No logo, or one that won't open, prints nothing: a bad picture must never stop a receipt.
    public static byte[] EscPos(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return [];
        try
        {
            using var logo = new Bitmap(path);
            var scale = Math.Min((double)MaxWidth / logo.Width, (double)MaxHeight / logo.Height);
            int w = Math.Max(1, (int)(logo.Width * scale)), h = Math.Max(1, (int)(logo.Height * scale));

            // Drawn onto white first: a see-through background counts as black
            // otherwise, and the logo comes out as a dark box.
            using var page = new Bitmap(w, h);
            using (var g = Graphics.FromImage(page))
            {
                g.Clear(Color.White);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(logo, new Rectangle(0, 0, w, h));
            }
            return Raster(w, h, (x, y) => IsDark(page.GetPixel(x, y)));
        }
        catch (Exception) { return []; }
    }

    // How dark the eye sees a color: green looks bright, red and blue dark. Not
    // GetBrightness(), which scores a bright red just over half, so the red
    // logo's box could print white and its white letters vanish.
    public static bool IsDark(Color c) => 0.299 * c.R + 0.587 * c.G + 0.114 * c.B < 128;

    // GS v 0, then the width in bytes and the height in dots (low byte first), then the dots.
    public static byte[] Raster(int width, int height, Func<int, int, bool> isBlack)
    {
        var rowBytes = (width + 7) / 8;
        var data = new byte[8 + rowBytes * height];
        new byte[] { 0x1D, 0x76, 0x30, 0x00, (byte)rowBytes, (byte)(rowBytes >> 8), (byte)height, (byte)(height >> 8) }.CopyTo(data, 0);
        for (var y = 0; y < height; y++)
            for (var x = 0; x < width; x++)
                if (isBlack(x, y))
                    data[8 + y * rowBytes + x / 8] |= (byte)(0x80 >> (x % 8)); // leftmost dot is the highest bit
        return data;
    }
}
