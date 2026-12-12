using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using ComicPos.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace ComicPos.Data;

// Figures (merchandise) and the JBK International reader (2026-12-05).
//
// JBK (thejbkinternational.com) has no PDF or spreadsheet - it is a Shopify
// store. Its robots.txt and agents.md allow reading the sitemap and product
// pages, ask for backing off on 429, and its bulk products.json answers 403
// to automated clients - so this reads one product page at a time
// (/products/{handle}.js, Shopify's JSON of the page), 2 s apart - about 30
// minutes for JBK's ~560 products. The first request of a run is usually
// answered "429, wait 60 s"; that wait is honored once. Never signs in,
// never touches the cart or checkout. Stock counts are the store's own and
// are never overwritten.
public class FigureService
{
    public const string Jbk = "JBK";
    private const string Site = "https://www.thejbkinternational.com";
    private static readonly TimeSpan Gap = TimeSpan.FromSeconds(2);

    private static HttpClient Http = CreateHttp();
    private static HttpClient CreateHttp()
    {
        // No automatic redirects: Fetchable() checks the address asked for, and a
        // redirect could otherwise lead anywhere. 20 MB is far above any product picture.
        var h = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
            { Timeout = TimeSpan.FromSeconds(30), MaxResponseContentBufferSize = 20_000_000 };
        // Says what it is (agents.md asks agent traffic to identify itself). No store details.
        h.DefaultRequestHeaders.UserAgent.ParseAdd("ComicPOS-catalog-reader/1.0 (point-of-sale inventory; one request every 2s)");
        return h;
    }

    // Shared by every page: an update keeps running when its page is left.
    public static string? JbkStatus { get; private set; }
    public static bool JbkRunning { get; private set; }

    private readonly ComicDbContext _db;
    public FigureService(ComicDbContext db) => _db = db;

    public List<Figure> Search(string? text)
    {
        var q = _db.Figures.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(text))
        {
            var t = text.Trim();
            q = q.Where(f => f.Barcode == t || EF.Functions.Like(f.Name, $"%{t}%") || EF.Functions.Like(f.Brand ?? "", $"%{t}%"));
        }
        return q.OrderByDescending(f => f.StockQuantity > 0).ThenByDescending(f => f.AddedAt).ToList();
    }

    public void SetStock(int figureId, int quantity)
    {
        var f = _db.Figures.Find(figureId) ?? throw new InvalidOperationException("That figure is no longer on file.");
        f.StockQuantity = quantity;
        _db.SaveChanges();
    }

    // Null = estimate it from Settings' "other" discount (CostMath).
    public void SetCost(int figureId, decimal? cost)
    {
        var f = _db.Figures.Find(figureId) ?? throw new InvalidOperationException("That figure is no longer on file.");
        f.Cost = cost is decimal c ? ComicPos.Core.SaleMath.Cents(c) : null;
        _db.SaveChanges();
    }

    public string? ImagePathOf(int figureId) => _db.Figures.Where(f => f.Id == figureId).Select(f => f.ImagePath).FirstOrDefault();

    // ---- JBK reader ----

    public sealed record SitemapEntry(string Handle, DateTime? LastMod);
    public sealed record JbkVariant(string Barcode, string Name, decimal Price, bool Available);
    public sealed record JbkProduct(string Brand, string Kind, string? ImageUrl, List<JbkVariant> Variants);

    // <url><loc>https://.../products/{handle}</loc><lastmod>2026-11-27T13:25:16-08:00</lastmod></url>
    internal static List<SitemapEntry> ParseProductSitemap(string xml) =>
        Regex.Matches(xml, @"<url>\s*<loc>[^<]*/products/(?<h>[^<?/]+)</loc>\s*(?:<lastmod>(?<m>[^<]+)</lastmod>)?", RegexOptions.IgnoreCase)
            // The sitemap writes "ω" as %CF%89; decoded here, since the request encodes it again.
            .Select(m => new SitemapEntry(Uri.UnescapeDataString(WebUtility.HtmlDecode(m.Groups["h"].Value)),
                DateTime.TryParse(m.Groups["m"].Value, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal, out var d) ? d : null))
            .ToList();

    // Shopify's /products/{handle}.js. Prices are in cents. A variant without a
    // barcode can't be scanned at checkout, so it's left out.
    internal static JbkProduct ParseProduct(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var p = doc.RootElement;
        string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()!.Trim() : "";
        var title = Str(p, "title");
        var image = Str(p, "featured_image");
        if (image.Length == 0 && p.TryGetProperty("images", out var imgs) && imgs.GetArrayLength() > 0) image = imgs[0].GetString() ?? "";
        if (image.StartsWith("//")) image = "https:" + image;
        var variants = new List<JbkVariant>();
        foreach (var v in p.GetProperty("variants").EnumerateArray())
        {
            // Digits only: it's scanned (or typed) at checkout and names the picture file, so
            // text from the website can never point outside the Figures folder. Usually a
            // UPC/JAN, but JBK lists some prize figures by maker code (Banpresto 7, Taito 9).
            var barcode = new[] { Str(v, "barcode"), Str(v, "sku") }.FirstOrDefault(c => Regex.IsMatch(c, @"^\d{6,14}$"));
            if (barcode == null) continue;
            var option = Str(v, "title");
            var name = option.Length == 0 || option == "Default Title" ? title : $"{title} - {option}";
            var cents = v.TryGetProperty("price", out var pr) && pr.TryGetInt64(out var c) ? c : 0;
            var available = v.TryGetProperty("available", out var a) && a.ValueKind == JsonValueKind.True;
            variants.Add(new JbkVariant(barcode, name, cents / 100m, available));
        }
        return new JbkProduct(Str(p, "vendor"), Str(p, "type"), Fetchable(image) ? image : null, variants);
    }

    public sealed record JbkResult(int Added, int Updated, int Unchanged, int NoBarcode, int Gone, string? Stopped);

    // Run from a background task with its own scope. progress gets one line per step.
    public JbkResult UpdateFromJbk(Action<string>? progress = null, CancellationToken cancel = default)
    {
        if (JbkRunning) throw new InvalidOperationException("A JBK update is already running.");
        JbkRunning = true;
        void Say(string s) { JbkStatus = s; progress?.Invoke(s); }
        int added = 0, updated = 0, unchanged = 0, noBarcode = 0, gone = 0;
        string? stopped = null;
        try
        {
            Say("Reading JBK's product list...");
            var index = Get($"{Site}/sitemap.xml", cancel);
            var entries = Regex.Matches(index, @"<loc>([^<]*sitemap_products[^<]*)</loc>")
                .Where(m => Fetchable(WebUtility.HtmlDecode(m.Groups[1].Value)))
                .SelectMany(m => { Pause(cancel); return ParseProductSitemap(Get(WebUtility.HtmlDecode(m.Groups[1].Value), cancel)); })
                .GroupBy(e => e.Handle).Select(g => g.First()).ToList();

            var known = _db.Figures.Where(f => f.Source == Jbk).ToList();
            var byHandle = known.Where(f => f.SourceHandle != null).ToLookup(f => f.SourceHandle!);
            var byBarcode = _db.Figures.ToDictionary(f => f.Barcode);

            // No longer listed by JBK: kept (the store may have stock), marked not orderable.
            var listed = entries.Select(e => e.Handle).ToHashSet();
            foreach (var f in known.Where(f => f.AvailableAtSource && !listed.Contains(f.SourceHandle ?? ""))) { f.AvailableAtSource = false; gone++; }

            // JBK re-dates every product every few minutes (seen 2026-12-05), so in practice
            // everything is re-read; products not on file go first, so a stopped run still adds them.
            var todo = entries.Where(e => !byHandle[e.Handle].Any() || byHandle[e.Handle].Any(f => e.LastMod == null || f.SourceUpdatedAt == null || f.SourceUpdatedAt < e.LastMod))
                .OrderBy(e => byHandle[e.Handle].Any()).ToList();
            unchanged = entries.Count - todo.Count;
            var done = 0;
            foreach (var e in todo)
            {
                if (cancel.IsCancellationRequested) { stopped = "Stopped."; break; }
                Pause(cancel);
                done++;
                Say($"JBK: {done} of {todo.Count} new or changed product(s)...");
                string json;
                try { json = Get($"{Site}/products/{Uri.EscapeDataString(e.Handle)}.js", cancel); }
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.Forbidden)
                {
                    // JBK asked us to slow down or stop: what's read so far is kept, the rest waits for the next run.
                    stopped = $"JBK answered {(int)ex.StatusCode!} at \"{e.Handle}\" after {done - 1} product(s) - run Update again later to continue.";
                    break;
                }
                // Gone, or moved (a renamed product redirects): skipped this run.
                catch (HttpRequestException ex) when (ex.StatusCode is HttpStatusCode.NotFound or >= HttpStatusCode.MultipleChoices and < HttpStatusCode.BadRequest) { continue; }

                var product = ParseProduct(json);
                if (product.Variants.Count == 0) { noBarcode++; continue; }
                string? image = null;
                foreach (var v in product.Variants)
                {
                    if (!byBarcode.TryGetValue(v.Barcode, out var f))
                    {
                        f = new Figure { Barcode = v.Barcode, Source = Jbk };
                        _db.Figures.Add(f);
                        byBarcode[v.Barcode] = f;
                        added++;
                    }
                    else updated++;
                    f.Name = v.Name;
                    f.Brand = NullIfEmpty(product.Brand);
                    f.Kind = NullIfEmpty(product.Kind);
                    f.Price = v.Price;
                    f.AvailableAtSource = v.Available;
                    f.SourceHandle = e.Handle;
                    f.SourceUpdatedAt = e.LastMod ?? DateTime.UtcNow;
                    if (product.ImageUrl != null)
                        f.ImagePath = image ??= SaveImage(product.ImageUrl, v.Barcode) ?? f.ImagePath;
                }
                _db.SaveChanges(); // each product: the Figures page fills in as it goes (one every ~3 s, so cheap)
            }
            _db.SaveChanges();
            Say(stopped ?? $"JBK update done: {added} new, {updated} updated, {unchanged} unchanged" + (noBarcode > 0 ? $", {noBarcode} without a barcode skipped" : "") + ".");
            return new JbkResult(added, updated, unchanged, noBarcode, gone, stopped);
        }
        catch (Exception ex)
        {
            _db.SaveChanges(); // keep what was read
            Say($"JBK update stopped: {ex.Message}");
            throw;
        }
        finally { JbkRunning = false; }
    }

    // Addresses come from JBK's own pages, so only JBK's site and Shopify's picture
    // server are followed - never another site or something on the store's network.
    internal static bool Fetchable(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && u.Host is "www.thejbkinternational.com" or "cdn.shopify.com";

    private static string? NullIfEmpty(string s) => s.Length == 0 ? null : s;

    private static void Pause(CancellationToken cancel) => cancel.WaitHandle.WaitOne(Gap);

    private static string Get(string url, CancellationToken cancel, bool mayRetry = true)
    {
        using var resp = Http.GetAsync(url).GetAwaiter().GetResult();
        // One retry after the full wait JBK asks for (under 2 minutes), on a new
        // connection: one whose first answer was 429 keeps answering 429 however
        // long it's open, while a new one is fine (tested 2026-12-05). Only one
        // update runs at a time (JbkRunning), so swapping the client is safe.
        if (mayRetry && resp.StatusCode == HttpStatusCode.TooManyRequests && resp.Headers.RetryAfter?.Delta is { } wait && wait < TimeSpan.FromMinutes(2))
        {
            if (cancel.WaitHandle.WaitOne(wait)) throw new OperationCanceledException(cancel);
            var stuck = Http;
            Http = CreateHttp();
            stuck.Dispose();
            return Get(url, cancel, mayRetry: false);
        }
        resp.EnsureSuccessStatusCode();
        return resp.Content.ReadAsStringAsync().GetAwaiter().GetResult();
    }

    // Figures\JBK\{barcode}.jpg in the data folder. A failed download keeps the old picture.
    private static string? SaveImage(string url, string barcode)
    {
        try
        {
            // cdn.shopify.com, not JBK's store: no pause needed.
            var bytes = Http.GetByteArrayAsync(url).GetAwaiter().GetResult();
            var folder = Path.Combine(ComicPos.Core.ComicPosPaths.DataFolder, "Figures", Jbk);
            Directory.CreateDirectory(folder);
            var ext = Path.GetExtension(new Uri(url).AbsolutePath);
            var path = Path.Combine(folder, barcode + (ext is ".png" or ".webp" ? ext : ".jpg"));
            File.WriteAllBytes(path, bytes);
            return path;
        }
        catch { return null; }
    }
}
