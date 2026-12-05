using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-05: JBK International figures - read from its Shopify product pages,
// sold at checkout by barcode alongside comics.
public class JbkParseTests
{
    [Fact]
    public void ReadsAProductPage()
    {
        // Trimmed from https://www.thejbkinternational.com/products/<handle>.js
        const string json = """
        {"title":"[Japan Import] Sega Luminasta Mega Man Rock Man Figure, 7.5\"","vendor":"Japan Video Games","type":"Figure",
         "featured_image":"//cdn.shopify.com/s/files/1/3005/8042/files/4582733445489.jpg?v=1",
         "variants":[{"title":"Default Title","sku":"4582733445489","barcode":"4582733445489","price":3699,"available":true}]}
        """;
        var p = FigureService.ParseProduct(json);
        Assert.Equal(("Japan Video Games", "Figure"), (p.Brand, p.Kind));
        Assert.Equal("https://cdn.shopify.com/s/files/1/3005/8042/files/4582733445489.jpg?v=1", p.ImageUrl);
        var v = Assert.Single(p.Variants);
        Assert.Equal(("4582733445489", 36.99m, true), (v.Barcode, v.Price, v.Available));
        Assert.Equal("[Japan Import] Sega Luminasta Mega Man Rock Man Figure, 7.5\"", v.Name);
    }

    [Fact]
    public void EachBarcodedVariantIsItsOwnFigureAndOneWithoutABarcodeIsSkipped()
    {
        const string json = """
        {"title":"Kirby Plush","vendor":"Little Buddy","type":"Plush","images":["//cdn.shopify.com/a.png"],
         "variants":[{"title":"Sleeping","sku":"","barcode":"0123456789012","price":1499,"available":false},
                     {"title":"Jumping","sku":"0123456789029","barcode":"","price":1499,"available":true},
                     {"title":"Mystery","sku":"MYST-1","barcode":"","price":999,"available":true},
                     {"title":"Prize","sku":"","barcode":"2832000","price":2999,"available":true},
                     {"title":"Bad","sku":"","barcode":"..\\..\\evil","price":999,"available":true}]}
        """;
        var p = FigureService.ParseProduct(json);
        Assert.Equal("https://cdn.shopify.com/a.png", p.ImageUrl);
        Assert.Equal(new[] { ("0123456789012", "Kirby Plush - Sleeping"), ("0123456789029", "Kirby Plush - Jumping"), ("2832000", "Kirby Plush - Prize") },
            p.Variants.Select(v => (v.Barcode, v.Name)).ToArray());
    }

    [Theory]
    [InlineData("//cdn.shopify.com/s/files/a.jpg", true)]
    [InlineData("//localhost/admin.jpg", false)]
    [InlineData("http://cdn.shopify.com/a.jpg", false)]
    [InlineData("https://cdn.shopify.com.evil.test/a.jpg", false)]
    public void OnlyFollowsPicturesOnShopifysServer(string image, bool kept)
    {
        var json = "{\"title\":\"X\",\"featured_image\":\"" + image + "\",\"variants\":[]}";
        Assert.Equal(kept, FigureService.ParseProduct(json).ImageUrl != null);
    }

    [Fact]
    public void ReadsTheProductSitemap()
    {
        const string xml = """
        <urlset><url><loc>https://www.thejbkinternational.com/</loc></url>
        <url><loc>https://www.thejbkinternational.com/products/little-buddy-kirby</loc><lastmod>2026-11-27T13:25:16-08:00</lastmod></url>
        <url><loc>https://www.thejbkinternational.com/products/no-date</loc></url>
        <url><loc>https://www.thejbkinternational.com/products/uzaki-chan-%CF%89-figure</loc></url></urlset>
        """;
        var e = FigureService.ParseProductSitemap(xml);
        Assert.Equal(new[] { "little-buddy-kirby", "no-date", "uzaki-chan-ω-figure" }, e.Select(x => x.Handle).ToArray());
        Assert.Equal(new DateTime(2026, 11, 27, 21, 25, 16, DateTimeKind.Utc), e[0].LastMod);
        Assert.Null(e[1].LastMod);
    }
}

[Collection("DataDir")]
public class FigureCheckoutTests
{
    [Fact]
    public void AFigureSellsByBarcodeNextToAComicAndVoidingPutsItBack()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                db.AllSeries.Add(new Series { Name = "Batman", Issues = { new Issue { IssueNumber = 1, Publisher = "DC COMICS",
                    Covers = { new Cover { Barcode = "76194134182800111", CoverLetter = "A", Price = 4.99m, StockQuantity = 3 } } } } });
                db.Figures.Add(new Figure { Name = "Mega Man", Brand = "Sega", Barcode = "4582733445489", Price = 36.99m, StockQuantity = 2 });
                db.SaveChanges();
            }
            int saleId;
            using (var db = new ComicDbContext())
            {
                var checkout = new CheckoutService(db, new InventoryService(db), new CustomerService(db));
                var sale = checkout.StartSale();
                Assert.True(checkout.ScanItem(sale, "76194134182800111"));
                Assert.True(checkout.ScanItem(sale, "4582733445489"));
                Assert.True(checkout.ScanItem(sale, "4582733445489"));
                Assert.False(checkout.ScanItem(sale, "0000000000000"));
                var figureLine = sale.Lines.Single(l => l.Figure != null);
                Assert.Equal((2, 36.99m), (figureLine.Quantity, figureLine.PriceEach));
                Assert.Empty(checkout.GetLowStockWarnings(sale));
                checkout.CompleteSale(sale);
                saleId = sale.Id;
            }
            using (var db = new ComicDbContext())
            {
                Assert.Equal(0, db.Figures.Single().StockQuantity);
                Assert.Equal(2, db.Covers.Single().StockQuantity);
                var r = new SalesReportService(db).Summarize(DateTime.Today, DateTime.Today.AddDays(1));
                Assert.Equal((3, 1, 2, 0), (r.Items, r.Singles, r.Figures, r.Trades));
                Assert.Equal(4.99m + 2 * 36.99m, r.Revenue);
                Assert.Contains(r.TopSeries, x => x.Label == "Mega Man");
                new CheckoutService(db, new InventoryService(db), new CustomerService(db)).VoidSale(saleId);
            }
            using (var db = new ComicDbContext())
            {
                Assert.Equal(2, db.Figures.Single().StockQuantity);
                Assert.Equal(3, db.Covers.Single().StockQuantity);
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { Directory.Delete(dir, true); } catch { }
        }
    }
}
