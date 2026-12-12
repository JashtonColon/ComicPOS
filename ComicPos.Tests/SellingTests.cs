using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using ComicPos.Core.Models;
using ComicPos.Data;
using Xunit;

namespace ComicPos.Tests;

// 2026-12-11: loyalty rewards and the Square Terminal client.
[Collection("DataDir")]
public class SellingTests
{
    [Fact]
    public void LoyaltyPaysEachStepOnceAndIgnoresOldSpending()
    {
        var dir = Path.Combine(Path.GetTempPath(), "comicpos-test-" + Guid.NewGuid().ToString("N"));
        Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", dir);
        try
        {
            int patId;
            var start = DateTime.Now.AddMinutes(-1);
            using (var db = new ComicDbContext())
            {
                db.Database.EnsureCreated();
                var pat = new Customer { Name = "Pat" };
                db.Customers.Add(pat);
                db.SaveChanges();
                patId = pat.Id;
                // $500 spent before loyalty was turned on: doesn't count.
                db.Sales.Add(new Sale { CustomerId = patId, SoldAt = start.AddDays(-30), Lines = { new SaleLine { Description = "Old", Quantity = 1, PriceEach = 500 } } });
                db.SaveChanges();
            }
            using (var db = new ComicDbContext())
            {
                var customers = new CustomerService(db);
                var checkout = new CheckoutService(db, new InventoryService(db), customers);
                decimal Buy(decimal price)
                {
                    var sale = checkout.StartSale(patId);
                    checkout.AddMiscItem(sale, "Book", price);
                    checkout.CompleteSale(sale);
                    return checkout.AwardLoyalty(sale, 100, 5, start);
                }
                Assert.Equal(0m, Buy(60));
                Assert.Equal(5m, Buy(60));   // crossed $100
                Assert.Equal(10m, Buy(200)); // crossed $200 and $300 in one sale
                Assert.Equal(15m, customers.GetStoreCreditBalance(patId));

                // Return $100 worth, then buy it again: no second reward for the same step.
                var ret = checkout.StartSale(patId);
                checkout.AddMiscItem(ret, "Book", 100);
                ret.Lines[0].Quantity = -1;
                checkout.CompleteSale(ret);
                Assert.Equal(0m, Buy(100));
                Assert.Equal(15m, customers.GetStoreCreditBalance(patId));

                // Voiding a rewarded sale takes the reward back; ringing it again earns it once.
                new StoreSettingsService().Save(new StoreSettings { LoyaltyEveryDollars = 100, LoyaltyRewardDollars = 5 });
                var rewarded = checkout.StartSale(patId);
                checkout.AddMiscItem(rewarded, "Book", 100);
                checkout.CompleteSale(rewarded);
                Assert.Equal(5m, checkout.AwardLoyalty(rewarded, 100, 5, start));
                checkout.VoidSale(rewarded.Id);
                Assert.Equal(15m, customers.GetStoreCreditBalance(patId));
                Assert.Equal(5m, Buy(100));
                Assert.Equal(20m, customers.GetStoreCreditBalance(patId));
            }
        }
        finally
        {
            Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", null);
            try { Directory.Delete(dir, true); } catch { }
        }
    }

    // Answers like Square's spec: create -> PENDING, then get -> COMPLETED.
    private class FakeSquare : HttpMessageHandler
    {
        public readonly List<(HttpMethod Method, string Path, string? Body, string? Auth, string? Version)> Calls = new();
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var body = req.Content == null ? null : await req.Content.ReadAsStringAsync(ct);
            Calls.Add((req.Method, req.RequestUri!.AbsoluteUri, body, req.Headers.Authorization?.ToString(),
                req.Headers.TryGetValues("Square-Version", out var v) ? v.Single() : null));
            var json = req.RequestUri.AbsolutePath.EndsWith("/bad")
                ? (HttpStatusCode.Unauthorized, "{\"errors\":[{\"category\":\"AUTHENTICATION_ERROR\",\"detail\":\"This request could not be authorized.\"}]}")
                : req.Method == HttpMethod.Post && req.RequestUri.AbsolutePath.EndsWith("/checkouts")
                    ? (HttpStatusCode.OK, "{\"checkout\":{\"id\":\"chk1\",\"status\":\"PENDING\"}}")
                    : (HttpStatusCode.OK, "{\"checkout\":{\"id\":\"chk1\",\"status\":\"COMPLETED\",\"payment_ids\":[\"pay1\"]}}");
            return new HttpResponseMessage(json.Item1) { Content = new StringContent(json.Item2, Encoding.UTF8, "application/json") };
        }
    }

    [Fact]
    public async Task SquareTerminalSendsCentsToTheSandboxAndReadsStatus()
    {
        var fake = new FakeSquare();
        var square = new SquareTerminal(new HttpClient(fake), "TOKEN", "device-1", sandbox: true);
        var started = await square.StartAsync(12.345m, "Comic sale");
        Assert.Equal("PENDING", started.Status);
        var done = await square.GetAsync(started.Id);
        Assert.Equal(new[] { "pay1" }, done.PaymentIds);

        var create = fake.Calls[0];
        Assert.Equal("https://connect.squareupsandbox.com/v2/terminals/checkouts", create.Path);
        Assert.Equal("Bearer TOKEN", create.Auth);
        Assert.Equal(SquareTerminal.Version, create.Version);
        var body = JsonNode.Parse(create.Body!)!;
        Assert.False(string.IsNullOrEmpty(body["idempotency_key"]!.GetValue<string>()));
        Assert.Equal(1235, body["checkout"]!["amount_money"]!["amount"]!.GetValue<long>());
        Assert.Equal("USD", body["checkout"]!["amount_money"]!["currency"]!.GetValue<string>());
        Assert.Equal("device-1", body["checkout"]!["device_options"]!["device_id"]!.GetValue<string>());
        Assert.Equal("https://connect.squareupsandbox.com/v2/terminals/checkouts/chk1", fake.Calls[1].Path);

        await square.CancelAsync("chk1");
        Assert.Equal("https://connect.squareupsandbox.com/v2/terminals/checkouts/chk1/cancel", fake.Calls[2].Path);
        var err = await Assert.ThrowsAsync<InvalidOperationException>(() => square.GetAsync("bad"));
        Assert.Contains("could not be authorized", err.Message);
    }
}
