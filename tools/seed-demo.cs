#:project ../ComicPos.Data/ComicPos.Data.csproj
#:property PublishAot=false

// Builds a DEMO store to click around in (2026-12-11): a copy of the real
// catalog plus made-up customers, pull lists, holds and two months of sales.
//
//   dotnet run tools/seed-demo.cs -- F:\ComicPos-Demo
//
// (tools\make-demo-store.bat runs this and copies the cover pictures.)
// Run it again any time for a fresh demo: it rebuilds the demo database.
//
// Safety, because ComicPos.Scratch once wrote test data into the live store:
// - refuses the real data folder (and anything that links to it);
// - refuses a folder that has files but no DEMO-STORE.txt marker;
// - opens the real database READ-ONLY, only to copy it.
// Every record is written through the app's own services (CheckoutService,
// IssueHoldService, ...), so the demo behaves exactly like real use. The
// only direct writes are back-dating (sales and holds made "weeks ago") and
// re-pointing picture paths, which no service offers - on the demo copy only.

using ComicPos.Core;
using ComicPos.Core.Models;
using ComicPos.Data;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

// The real store's folder, by both names it goes by (AppData\Local\ComicPos is a junction to it).
var appDataFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ComicPos");
var liveFolders = new[] { @"D:\CODE\pos\ComicPos-Data", appDataFolder }.Select(Real).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
var liveNames = liveFolders.Append(appDataFolder).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
var liveDb = Path.Combine(liveFolders[0], "comic_pos.db");

var target = Path.GetFullPath(args.Length > 0 ? args[0] : @"F:\ComicPos-Demo").TrimEnd('\\');
var marker = Path.Combine(target, "DEMO-STORE.txt");
if (liveFolders.Any(l => Same(Real(target), l) || Real(target).StartsWith(l + "\\", StringComparison.OrdinalIgnoreCase)))
    return Fail($"{target} is the real store's data folder. Pick a separate demo folder.");
if (Directory.Exists(target) && Directory.EnumerateFileSystemEntries(target).Any() && !File.Exists(marker))
    return Fail($"{target} already has files but no DEMO-STORE.txt, so it may not be a demo. Pick an empty folder.");

Directory.CreateDirectory(target);
File.WriteAllText(marker, "Demo store made by tools/seed-demo.cs. Everything in here is test data and safe to delete.\r\n");
foreach (var f in new[] { "comic_pos.db", "comic_pos.db-wal", "comic_pos.db-shm" })
    File.Delete(Path.Combine(target, f));

// 1. Copy the real database (read-only) and its settings.
Console.WriteLine("Copying the catalog...");
using (var src = new SqliteConnection($"Data Source={liveDb};Mode=ReadOnly"))
using (var dst = new SqliteConnection($"Data Source={Path.Combine(target, "comic_pos.db")};Pooling=False"))
{
    src.Open(); dst.Open();
    src.BackupDatabase(dst);
}
SqliteConnection.ClearAllPools();
var settingsFile = Path.Combine(liveFolders[0], "store-settings.json");
if (File.Exists(settingsFile)) File.Copy(settingsFile, Path.Combine(target, "store-settings.json"), true);

// From here on every service reads and writes the demo folder only.
Environment.SetEnvironmentVariable("COMICPOS_DATA_DIR", target);
using var db = new ComicDbContext();
db.Database.Migrate();

// 2. Picture paths point at the real folder; point them at the demo's own copies.
var newRoot = target + "\\";
foreach (var old in liveNames.Select(l => l + "\\"))
{
    var n = old.Length;
    db.Covers.Where(c => c.CoverImagePath!.StartsWith(old)).ExecuteUpdate(s => s.SetProperty(c => c.CoverImagePath, c => newRoot + c.CoverImagePath!.Substring(n)));
    db.Covers.Where(c => c.HiResImagePath!.StartsWith(old)).ExecuteUpdate(s => s.SetProperty(c => c.HiResImagePath, c => newRoot + c.HiResImagePath!.Substring(n)));
    db.Figures.Where(f => f.ImagePath!.StartsWith(old)).ExecuteUpdate(s => s.SetProperty(f => f.ImagePath, f => newRoot + f.ImagePath!.Substring(n)));
}
var leftovers = CountLivePaths(Path.Combine(target, "comic_pos.db"), liveNames);
if (leftovers > 0) return Fail($"{leftovers} saved paths still point at the real store - stopping before anything runs on this copy.");

// 3. Made-up store activity, through the app's services. Fixed seed: the same demo every time.
var rng = new Random(2026);
var today = DateTime.Today;
var inventory = new InventoryService(db);
var customers = new CustomerService(db);
var pulls = new PullListService(db);
var holds = new IssueHoldService(db);
var checkout = new CheckoutService(db, inventory, customers);
var workers = db.Workers.Select(w => w.Name).ToList();
if (workers.Count == 0) workers.Add("Admin");
var taxRate = new StoreSettingsService().Load().TaxRatePercent;

Console.WriteLine("Customers and pull lists...");
string[] first = ["Maya", "Devon", "Priya", "Marcus", "Elena", "Tyler", "Aisha", "Ben", "Carmen", "Jordan", "Sam", "Nina", "Omar", "Grace", "Leo", "Hana", "Victor", "Zoe", "Isaac", "Rosa", "Kenji", "Tessa", "Andre", "Lucy", "Felix"];
string[] last = ["Reyes", "Okafor", "Patel", "Hughes", "Novak", "Brooks", "Rahman", "Fischer", "Ortiz", "Kim", "Walsh", "Moreau", "Haddad", "Lindqvist", "Park", "Sato", "Mendes", "Clarke", "Levi", "Duarte", "Tanaka", "Byrne", "Wallace", "Chen", "Graves"];
var people = new List<Customer>();
for (var i = 0; i < first.Length; i++)
{
    var c = customers.AddCustomer($"{first[i]} {last[i]}", $"{first[i].ToLowerInvariant()}.{last[i].ToLowerInvariant()}@example.com", $"555-01{i:00}");
    if (i % 8 == 0) { c.DiscountPercent = 10m; customers.UpdateCustomer(c); }   // a few regulars get a standing discount
    people.Add(c);
}

// Series that have single issues out lately and coming up - what a pull list really holds.
var windowStart = DateOnly.FromDateTime(today.AddDays(-60));
var windowEnd = DateOnly.FromDateTime(today.AddDays(60));
var hotSeries = db.Issues
    .Where(i => i.Type == IssueType.SingleIssue && i.ReleaseDate >= windowStart && i.ReleaseDate <= windowEnd && i.Covers.Any(c => c.Barcode != ""))
    .GroupBy(i => i.SeriesId).Where(g => g.Count() >= 2)
    .OrderByDescending(g => g.Count()).Select(g => g.Key).Take(45).ToList();
var pullsBy = new Dictionary<int, List<PullListEntry>>();
foreach (var c in people)
{
    var mine = hotSeries.OrderBy(_ => rng.Next()).Take(rng.Next(3, 10)).ToList();
    pullsBy[c.Id] = mine.Select(s => pulls.AddToPullList(c.Id, s, rng.Next(6) == 0 ? "B" : "A", rng.Next(10) == 0 ? 2 : 1)).ToList();
}

Console.WriteLine("Receiving stock...");
// Copies the store "ordered": pull boxes plus some for the shelf; variants are scarce.
var recent = db.Issues.Include(i => i.Covers).Include(i => i.Series)
    .Where(i => i.ReleaseDate >= windowStart && i.ReleaseDate <= DateOnly.FromDateTime(today))
    .Where(i => hotSeries.Contains(i.SeriesId) || i.Type == IssueType.CollectedEdition)
    .ToList();
var shelf = new List<Cover>();
foreach (var issue in recent)
foreach (var cover in issue.Covers.Where(c => c.Barcode != ""))
{
    var pulled = pullsBy.Values.SelectMany(p => p).Where(p => p.SeriesId == issue.SeriesId && p.PreferredCoverLetter == cover.CoverLetter).Sum(p => p.Quantity);
    var extra = issue.Type == IssueType.CollectedEdition ? rng.Next(0, 3) : cover.CoverLetter == "A" ? rng.Next(1, 6) : rng.Next(0, 2);
    if (pulled + extra == 0) continue;
    cover.StockQuantity = pulled + extra;
    inventory.UpdateCover(cover);
    shelf.Add(cover);
}
// Barcodes that scan to exactly this cover (a few catalogs reuse barcodes).
shelf = shelf.Where(c => inventory.FindByBarcode(c.Barcode)?.Id == c.Id).ToList();

Console.WriteLine("Two months of sales...");
var bought = new HashSet<(int Customer, int Cover)>();
var sales = new List<Sale>();
for (var day = today.AddDays(-60); day <= today; day = day.AddDays(1))
{
    var count = day.DayOfWeek == DayOfWeek.Wednesday ? rng.Next(14, 24) : day.DayOfWeek == DayOfWeek.Monday ? 0 : rng.Next(4, 11);
    for (var n = 0; n < count; n++)
    {
        var onShelf = shelf.Where(c => c.StockQuantity > 0 && c.Issue.ReleaseDate <= DateOnly.FromDateTime(day)).ToList();
        if (onShelf.Count == 0) continue;
        var sale = checkout.StartSale();
        sale.SoldAt = day.AddHours(11 + rng.Next(8)).AddMinutes(rng.Next(60));
        var customer = rng.Next(10) < 4 ? people[rng.Next(people.Count)] : null;
        if (customer != null)
        {
            checkout.SetCustomer(sale, customer.Id);
            // Pull-box pickup: their series, out in the last four weeks, not bought yet.
            foreach (var p in pullsBy[customer.Id])
            foreach (var c in onShelf.Where(c => c.Issue.SeriesId == p.SeriesId && c.CoverLetter == p.PreferredCoverLetter
                                                 && c.Issue.ReleaseDate >= DateOnly.FromDateTime(day.AddDays(-28)) && !bought.Contains((customer.Id, c.Id))))
                if (Scan(sale, c, Math.Min(p.Quantity, c.StockQuantity))) bought.Add((customer.Id, c.Id));
        }
        for (var extra = rng.Next(customer == null ? 1 : 0, 3); extra > 0; extra--)
            Scan(sale, onShelf[rng.Next(onShelf.Count)], 1);
        if (rng.Next(12) == 0) checkout.AddMiscItem(sale, "Bags & boards (25)", 5.99m);
        if (sale.Lines.Count == 0) continue;

        var subtotal = SaleMath.Subtotal(sale.Lines);
        sale.Tax = SaleMath.Tax(subtotal, taxRate);
        var due = subtotal + sale.Tax.Value;
        sale.PaymentMethod = rng.Next(10) switch { < 4 => "Cash", < 9 => "Card", _ => "Split" };
        sale.CashAmount = sale.PaymentMethod switch { "Cash" => due, "Split" => SaleMath.Cents(due / 2), _ => 0 };
        sale.ServedBy = workers[rng.Next(workers.Count)];
        checkout.CompleteSale(sale);
        sales.Add(sale);
    }
}

// A few returns, a voided sale and some store credit, like a real two months.
foreach (var s in sales.Where(s => s.CustomerId != null).OrderBy(_ => rng.Next()).Take(5).ToList())
{
    var line = s.Lines.First(l => l.CoverId != null);
    var back = checkout.ReturnItems(s.Id, new Dictionary<int, int> { [line.Id] = 1 }, rng.Next(2) == 0 ? "Cash" : "Store credit", taxRate, workers[0]);
    back.SoldAt = s.SoldAt.AddDays(rng.Next(1, 5));
    db.SaveChanges();
}
checkout.VoidSale(sales.Last(s => s.CustomerId == null).Id);
foreach (var c in people.Where((_, i) => i % 6 == 1))
    customers.AdjustStoreCredit(c.Id, 25m, "Trade-in: back issues");

Console.WriteLine("Holds...");
string[] notes = ["ordered in the 20% off sale - honor sale price", "paid $10 deposit", "gift - call before Dec 20", "wants it signed if a signing happens",
                  "will pick up Friday", "call before ordering if over $8", "for her son - text, don't call", "wants it bagged and boarded"];
void Note(IssueHold h) { if (rng.Next(10) < 4) holds.SetNotes(h.Id, notes[rng.Next(notes.Length)]); }
IssueHold Hold(Customer c, Cover cover, int qty = 1)
{
    var h = holds.CreateHold(c.Id, cover.IssueId, cover.CoverLetter, qty);
    h.CreatedAt = DateTime.Now.AddDays(-rng.Next(1, 40)).AddHours(-rng.Next(10));
    db.SaveChanges();
    Note(h);
    return h;
}
Customer Anyone() => people[rng.Next(people.Count)];

// In the store: plenty left on the shelf.
foreach (var c in shelf.Where(c => c.StockQuantity >= 3).OrderBy(_ => rng.Next()).Take(14)) Hold(Anyone(), c);
// Spoken for: the last copy of a scarce cover, then a second customer wanting it too.
foreach (var c in shelf.Where(c => c.StockQuantity == 1).OrderBy(_ => rng.Next()).Take(6)) { Hold(Anyone(), c); Hold(Anyone(), c); }
// Out, none in stock - some already ordered from the distributor.
var soldOut = db.Covers.Include(c => c.Issue)
    .Where(c => c.StockQuantity == 0 && c.Issue.ReleaseDate >= windowStart && c.Issue.ReleaseDate <= DateOnly.FromDateTime(today) && c.Barcode != "")
    .OrderBy(c => c.Id).Take(300).ToList().OrderBy(_ => rng.Next()).Take(12).ToList();
foreach (var c in soldOut) { var h = Hold(Anyone(), c); if (rng.Next(2) == 0) holds.SetOrdered(h.Id, true); }
// Coming soon - special orders for books not out yet; most already ordered.
var upcoming = db.Covers.Include(c => c.Issue)
    .Where(c => c.Issue.ReleaseDate > DateOnly.FromDateTime(today) && c.Issue.ReleaseDate <= windowEnd)
    .OrderBy(c => c.Id).Take(400).ToList().OrderBy(_ => rng.Next()).Take(18).ToList();
foreach (var c in upcoming) { var h = Hold(Anyone(), c, rng.Next(8) == 0 ? 2 : 1); if (rng.Next(3) > 0) holds.SetOrdered(h.Id, true); }
// History: some holds already picked up or cancelled.
foreach (var h in holds.GetAllOutstanding().OrderBy(_ => rng.Next()).Take(6).ToList())
    if (rng.Next(2) == 0) holds.FulfillHold(h.Id); else holds.CancelHold(h.Id);

// Self-check: the demo has what it promised.
var open = holds.GetAllOutstanding();
Check(db.Customers.Count() >= people.Count, "customers");
Check(db.Sales.Count(s => s.SoldAt >= today.AddDays(-60)) > 200, "two months of sales");
Check(open.Count >= 40, "open holds");
Check(open.Any(h => h.OrderedAt != null) && open.Any(h => h.Notes != null), "ordered holds with notes");
Console.WriteLine($"Done: {people.Count} customers, {pullsBy.Values.Sum(p => p.Count)} pulls, {sales.Count} sales, {open.Count} open holds in {target}");
return 0;

bool Scan(Sale sale, Cover c, int qty)
{
    var already = sale.Lines.Where(l => l.CoverId == c.Id).Sum(l => l.Quantity);
    if (qty < 1 || c.StockQuantity - already < qty) return false;
    return checkout.ScanItem(sale, c.Barcode, qty);
}

static void Check(bool ok, string what) { if (!ok) throw new Exception($"Demo self-check failed: {what}"); }

static int Fail(string message) { Console.Error.WriteLine("Not building the demo: " + message); return 1; }

static bool Same(string a, string b) => string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

// A folder as it really is on disk: follows a junction like AppData\Local\ComicPos -> the real data.
static string Real(string path)
{
    var full = Path.GetFullPath(path).TrimEnd('\\');
    try { return Directory.Exists(full) && Directory.ResolveLinkTarget(full, true) is { } t ? t.FullName.TrimEnd('\\') : full; }
    catch (IOException) { return full; }
}

// Any saved text anywhere in the copy that still names the real folder (read-only).
static long CountLivePaths(string dbFile, List<string> live)
{
    using var con = new SqliteConnection($"Data Source={dbFile};Pooling=False");
    con.Open();
    var tables = new List<string>();
    using (var cmd = new SqliteCommand("select name from sqlite_master where type='table'", con))
    using (var r = cmd.ExecuteReader()) while (r.Read()) tables.Add(r.GetString(0));
    long total = 0;
    foreach (var t in tables)
    {
        var cols = new List<string>();
        using (var cmd = new SqliteCommand($"pragma table_info('{t}')", con))
        using (var r = cmd.ExecuteReader()) while (r.Read()) if (r.GetString(2).Equals("TEXT", StringComparison.OrdinalIgnoreCase)) cols.Add(r.GetString(1));
        foreach (var col in cols)
        foreach (var root in live)
        {
            using var cmd = new SqliteCommand($"select count(*) from \"{t}\" where instr(\"{col}\", $p) > 0", con);
            cmd.Parameters.AddWithValue("$p", root + "\\");
            total += (long)cmd.ExecuteScalar()!;
        }
    }
    return total;
}
