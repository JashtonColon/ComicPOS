using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace ComicPos.Data;

// GCD's downloadable database (comics.org/download, SQLite, CC BY-SA, private
// use), saved by the user in <data>/GCD on 2026-12-02. Used exactly like the
// API's FindSeriesUpcBase - a run's series barcode, nothing else - but
// offline: the API allows ~40 requests an hour (~60 hours for ~1,300 runs),
// the file answers them all at once. Reading the 7 GB file takes minutes,
// so it's read once per dump into a small index saved next to it.
public sealed class GcdDump
{
    // Issues: each barcoded issue number -> the month GCD says it went on sale
    // (null when GCD doesn't know). Used only to check a match, never stored.
    public sealed record Series(string Name, int Year, string Upc12, Dictionary<int, DateOnly?> Issues);

    private readonly Dictionary<string, List<Series>> _byKey;
    private readonly Dictionary<string, Series> _byUpc;
    private GcdDump(List<Series> all)
    {
        _byKey = all.GroupBy(s => GcdService.SeriesKey(s.Name)).ToDictionary(g => g.Key, g => g.ToList());
        _byUpc = all.GroupBy(s => s.Upc12).ToDictionary(g => g.Key, g => g.First());
    }

    // The series a 12-digit series barcode belongs to - its clean name ("Star
    // Wars: Crimson Reign") for a series first seen in a PDF.
    public Series? SeriesOf(string upc12) => _byUpc.GetValueOrDefault(upc12);

    public static string Folder => Path.Combine(DistributorArchive.DataFolder, "GCD");

    // The app only ever reads two small files made from the 7 GB database (the
    // barcode index and the issues since 2020, ~18 MB). Those are published as
    // the "gcd-data" release on GitHub (2026-12-03: "when getting from github
    // you can get GCD back-issue database no problem"), so a store without the
    // full download fetches just them. GCD data is CC BY-SA 4.0 - the zip
    // carries the credit. A newer comics.org .db in the folder still wins.
    private const string IndexZipUrl = "https://github.com/JashtonColon/ComicPOS/releases/download/gcd-data/gcd-index.zip";
    private static bool _downloadTried;

    // "<Folder>\2026-12-01": the newest dump, from its .db or its index files alone.
    private static string? NewestDump()
    {
        string? Find() => !Directory.Exists(Folder) ? null
            : Directory.GetFiles(Folder, "*.db").Concat(Directory.GetFiles(Folder, "*.barcodes2.json"))
                .Select(f => Path.Combine(Folder, Path.GetFileName(f).Split('.')[0])).OrderByDescending(f => f).FirstOrDefault();
        return Find() ?? (TryDownloadIndex() ? Find() : null);
    }

    // Once per run: offline just means "no GCD" until the next start.
    private static bool TryDownloadIndex()
    {
        if (_downloadTried) return false;
        _downloadTried = true;
        var tmp = Path.Combine(Path.GetTempPath(), $"comicpos-gcd-{Guid.NewGuid():N}");
        try
        {
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("ComicPOS");
            var zip = tmp + ".zip";
            File.WriteAllBytes(zip, http.GetByteArrayAsync(IndexZipUrl).GetAwaiter().GetResult());
            System.IO.Compression.ZipFile.ExtractToDirectory(zip, tmp);
            File.Delete(zip);
            Directory.CreateDirectory(Folder);
            // Only the index files, each checked to be real JSON, before anything lands in the folder.
            var files = Directory.GetFiles(tmp, "*.json").Where(f => f.EndsWith(".barcodes2.json") || f.Contains(".issues2-")).ToList();
            foreach (var f in files) using (var s = File.OpenRead(f)) JsonDocument.Parse(s).Dispose();
            foreach (var f in Directory.GetFiles(tmp).Where(f => files.Contains(f) || Path.GetFileName(f).StartsWith("README", StringComparison.OrdinalIgnoreCase)))
                File.Move(f, Path.Combine(Folder, Path.GetFileName(f)), overwrite: true);
            return files.Count > 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (Directory.Exists(tmp)) Directory.Delete(tmp, true); } catch { }
        }
    }

    // The newest dump in the GCD folder, or null when there is none and the download failed.
    public static GcdDump? Load(Action<string>? onProgress)
    {
        var dump = NewestDump();
        if (dump == null) return null;
        var index = dump + ".barcodes2.json"; // 2: with on-sale months
        if (File.Exists(index)) return new GcdDump(JsonSerializer.Deserialize<List<Series>>(File.ReadAllText(index)) ?? new());
        var db = dump + ".db";
        if (!File.Exists(db)) return null;
        onProgress?.Invoke($"Reading GCD's database {Path.GetFileName(db)} once (a few minutes)...");
        var all = Build(db);
        File.WriteAllText(index, JsonSerializer.Serialize(all));
        return new GcdDump(all);
    }

    // Every series with direct-market barcodes: 17 digits whose add-on is the
    // issue's own number (anything else is another book's copy). Its series
    // UPC is the most common first 12 digits.
    internal static List<Series> Build(string dbPath)
    {
        var bySeries = new Dictionary<long, (string Name, int Year, Dictionary<string, int> Upcs, Dictionary<int, DateOnly?> Issues)>();
        using var con = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        con.Open();
        using var cmd = con.CreateCommand();
        cmd.CommandText = """
            SELECT s.id, s.name, s.year_began, i.number, i.barcode, i.on_sale_date, i.key_date
            FROM gcd_issue i JOIN gcd_series s ON s.id = i.series_id
            WHERE i.deleted = 0 AND s.deleted = 0 AND length(i.barcode) >= 17
            """;
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            if (r.IsDBNull(2) || r.IsDBNull(3)) continue;
            var digits = new string(r.GetString(4).Where(char.IsAsciiDigit).ToArray());
            if (digits.Length != 17 || GcdService.LeadingNumber(r.GetString(3)) is not float n
                || n % 1 != 0 || (int)n != int.Parse(digits.Substring(12, 3))) continue;
            var id = r.GetInt64(0);
            if (!bySeries.TryGetValue(id, out var s))
                bySeries[id] = s = (r.GetString(1), r.GetInt32(2), new(), new());
            s.Upcs[digits[..12]] = s.Upcs.GetValueOrDefault(digits[..12]) + 1;
            s.Issues[(int)n] = Month(r.IsDBNull(5) ? null : r.GetString(5), 0) ?? Month(r.IsDBNull(6) ? null : r.GetString(6), -2);
        }
        return bySeries.Values.Select(s => new Series(s.Name, s.Year, s.Upcs.MaxBy(u => u.Value).Key, s.Issues)).ToList();
    }

    // "2022-11-02" / "2022-11-00" -> 2022-11; a cover date (key_date) runs
    // about two months after the on-sale day.
    private static DateOnly? Month(string? date, int shift) =>
        date is { Length: >= 7 } && int.TryParse(date[..4], out var y) && int.TryParse(date[5..7], out var m) && y > 1900 && m is >= 1 and <= 12
            ? new DateOnly(y, m, 1).AddMonths(shift) : null;

    // Name matches and began in [yearFrom, yearTo], like the API lookup - and
    // the series must have been on sale around the PDF's month. Name and year
    // alone gave the 2022 DEADPOOL run's barcode to the 2024 run's listings,
    // when GCD had no barcodes for the 2024 volume (live, 2026-12-02).
    // Preferred: GCD's dates agree, then it has this issue's barcode, then newest.
    public (string Upc12, string GcdName, int YearBegan)? Find(string seriesName, int yearFrom, int yearTo, float issueNumber, DateOnly listed)
    {
        if (!_byKey.TryGetValue(GcdService.SeriesKey(seriesName), out var all)) return null;
        var n = (int)issueNumber;
        var s = all.Where(x => x.Year >= yearFrom && x.Year <= yearTo)
            .Select(x => (x, ok: OnSaleAround(x, n, listed))).Where(t => t.ok != false)
            .OrderByDescending(t => t.ok == true).ThenByDescending(t => t.x.Issues.ContainsKey(n)).ThenByDescending(t => t.x.Year)
            .Select(t => t.x).FirstOrDefault();
        return s == null ? null : (s.Upc12, s.Name, s.Year);
    }

    // Was issue n on sale near the listing month? Its own date if GCD has one
    // (PRH's PDF month is about the ship month: 2 early to 4 late allowed),
    // else its dated neighbours (AutoFetchService.FitsRun); null = no dates.
    internal static bool? OnSaleAround(Series s, int n, DateOnly listed)
    {
        if (s.Issues.GetValueOrDefault(n) is DateOnly d)
        {
            var months = (d.Year - listed.Year) * 12 + d.Month - listed.Month;
            return months is >= -2 and <= 4;
        }
        var known = s.Issues.Where(i => i.Value != null).ToDictionary(i => (float)i.Key, i => i.Value!.Value);
        return known.Count == 0 ? null : AutoFetchService.FitsRun(known, n, listed);
    }

    internal static GcdDump From(List<Series> all) => new(all); // tests

    // One first-printing cover GCD has a direct-market barcode for (a base
    // issue or one of its variants). Writers/Artists/CoverArtist are on the
    // base issue only. Used by AutoFetchService.ImportFromGcd.
    public sealed record IssueRow(long Id, long? VariantOf, string Series, int YearBegan, string Publisher, int Number,
        string Barcode, string? VariantName, decimal? Price, DateOnly Release, string? Writers, string? Artists, string? CoverArtist);

    // Every barcoded cover whose issue went on sale from `since` on, read once
    // per dump and cached next to it (a cold read of the 7 GB file takes minutes).
    public static List<IssueRow>? ReadIssuesSince(DateOnly since, Action<string>? onProgress)
    {
        var dump = NewestDump();
        if (dump == null) return null;
        // v2: keeps a main issue whose number is a GCD typo (see ReadIssues) - a new
        // name so the old cache, which left those out, isn't reused.
        var cache = dump + $".issues2-{since:yyyy-MM}.json";
        if (File.Exists(cache)) return JsonSerializer.Deserialize<List<IssueRow>>(File.ReadAllText(cache));
        var db = dump + ".db";
        if (!File.Exists(db)) return null;
        var rows = ReadIssues(db, since, onProgress);
        File.WriteAllText(cache, JsonSerializer.Serialize(rows));
        return rows;
    }

    private static List<IssueRow> ReadIssues(string dbPath, DateOnly since, Action<string>? onProgress)
    {
        using var con = new SqliteConnection($"Data Source={dbPath};Mode=ReadOnly");
        con.Open();
        onProgress?.Invoke("GCD database: reading issues (once per download, a few minutes)...");
        var raw = new Dictionary<long, (long? VariantOf, string Series, int Year, string Publisher, string Number, string Digits, string? Variant, string? Price, string? OnSale, string? KeyDate)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = """
                SELECT i.id, i.variant_of_id, s.name, s.year_began, p.name, i.number, i.barcode, i.variant_name, i.price, i.on_sale_date, i.key_date
                FROM gcd_issue i JOIN gcd_series s ON s.id = i.series_id JOIN gcd_publisher p ON p.id = s.publisher_id
                WHERE i.deleted = 0 AND s.deleted = 0 AND length(i.barcode) >= 17
                """;
            using var r = cmd.ExecuteReader();
            string? S(int c) => r.IsDBNull(c) ? null : r.GetString(c);
            while (r.Read())
            {
                var digits = new string(r.GetString(6).Where(char.IsAsciiDigit).ToArray());
                if (digits.Length != 17 || r.IsDBNull(3)) continue;
                raw[r.GetInt64(0)] = (r.IsDBNull(1) ? null : r.GetInt64(1), r.GetString(2), r.GetInt32(3), r.GetString(4), r.GetString(5),
                    digits, S(7), S(8), S(9), S(10));
            }
        }
        // A variant usually leaves its on-sale date blank: it ships with its base issue.
        DateOnly? ReleaseOf(long id, int depth = 0)
        {
            if (!raw.TryGetValue(id, out var x)) return null;
            return Day(x.OnSale)
                ?? (x.VariantOf is long b && depth < 3 ? ReleaseOf(b, depth + 1) : null)
                ?? (Month(x.KeyDate, -2) is DateOnly m ? FirstWednesday(m) : null);
        }
        // A main issue's own number is sometimes a GCD typo ("2.1" for Doctor Who:
        // The Thirteenth Doctor #1) while its variants say 1: those numbers count too.
        var variantsOf = raw.Where(p => p.Value.VariantOf != null).ToLookup(p => p.Value.VariantOf!.Value, p => p.Key);
        int? Whole(string number) => GcdService.LeadingNumber(number) is float n && n % 1 == 0 ? (int)n : null;
        var keep = new List<(long Id, DateOnly Release, int Number)>();
        foreach (var (id, x) in raw)
        {
            // Direct market, first printing, add-on = the issue's own number (else another book's copy).
            var addOn = int.Parse(x.Digits.Substring(12, 3));
            if (x.Digits[16] != '1') continue;
            if (Whole(x.Number) != addOn && (x.VariantOf != null || !variantsOf[id].Any(v => Whole(raw[v].Number) == addOn))) continue;
            // A main issue with no date of its own ships with its variants.
            var release = ReleaseOf(id) ?? (x.VariantOf == null ? variantsOf[id].Select(v => Day(raw[v].OnSale)).Min() : null);
            if (release is DateOnly rel && rel >= since && rel <= DateOnly.FromDateTime(DateTime.Today)) keep.Add((id, rel, addOn));
        }

        // Credits for base issues: GCD keeps them per story (comic story = 19, cover = 6).
        onProgress?.Invoke($"GCD database: reading credits for {keep.Count} cover(s)...");
        var bases = keep.Where(k => raw[k.Id].VariantOf == null).Select(k => k.Id).ToHashSet();
        var storyOf = new Dictionary<long, (long Issue, int Type)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT id, issue_id, type_id FROM gcd_story WHERE deleted = 0 AND type_id IN (6, 19)";
            using var r = cmd.ExecuteReader();
            while (r.Read()) if (bases.Contains(r.GetInt64(1))) storyOf[r.GetInt64(0)] = (r.GetInt64(1), r.GetInt32(2));
        }
        // One sequential pass: looking credits up by story is a random read per row on this file (15 s each, measured).
        var credits = new List<(long Issue, int StoryType, int CreditType, long Creator)>();
        using (var cmd = con.CreateCommand())
        {
            cmd.CommandText = "SELECT story_id, credit_type_id, creator_id, deleted FROM gcd_story_credit";
            using var r = cmd.ExecuteReader();
            while (r.Read())
                if (r.GetInt32(3) == 0 && storyOf.TryGetValue(r.GetInt64(0), out var st) && !r.IsDBNull(2))
                    credits.Add((st.Issue, st.Type, r.GetInt32(1), r.GetInt64(2)));
        }
        var names = new Dictionary<long, string>();
        foreach (var chunk in credits.Select(c => c.Creator).Distinct().Chunk(500))
        {
            using var cmd = con.CreateCommand();
            cmd.CommandText = $"SELECT id, name FROM gcd_creator_name_detail WHERE id IN ({string.Join(",", chunk)})";
            using var r = cmd.ExecuteReader();
            while (r.Read()) names[r.GetInt64(0)] = r.GetString(1);
        }
        // Credit types: 1 script; 2, 7, 8, 9, 14 art; 10-13 both.
        int[] script = { 1, 10, 11, 12, 13 }, art = { 2, 7, 8, 9, 10, 11, 12, 13, 14 };
        var byIssue = credits.GroupBy(c => c.Issue).ToDictionary(g => g.Key, g => g.ToList());
        string? Names(long issue, int storyType, int[] types) =>
            string.Join(", ", byIssue[issue].Where(c => c.StoryType == storyType && types.Contains(c.CreditType))
                .Select(c => names.GetValueOrDefault(c.Creator)).OfType<string>().Distinct()) is { Length: > 0 } s ? s : null;

        return keep.Select(k =>
        {
            var x = raw[k.Id];
            var has = byIssue.ContainsKey(k.Id);
            return new IssueRow(k.Id, x.VariantOf, x.Series, x.Year, x.Publisher, k.Number, x.Digits, string.IsNullOrWhiteSpace(x.Variant) ? null : x.Variant.Trim(),
                Price(x.Price), k.Release,
                has ? Names(k.Id, 19, script) : null, has ? Names(k.Id, 19, art) : null, has ? Names(k.Id, 6, art) : null);
        }).ToList();
    }

    // "4.99 USD; 6.49 CAD" -> 4.99 (US price only).
    internal static decimal? Price(string? gcd) =>
        System.Text.RegularExpressions.Regex.Match(gcd ?? "", @"(\d+\.\d\d)\s*USD") is { Success: true } m ? decimal.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) : null;

    // "2022-11-02" -> that day; a month-only date ("2022-11-00") -> its first Wednesday.
    internal static DateOnly? Day(string? date) =>
        Month(date, 0) is not DateOnly m ? null
        : date!.Length >= 10 && int.TryParse(date[8..10], out var d) && d >= 1 && d <= DateTime.DaysInMonth(m.Year, m.Month) ? new DateOnly(m.Year, m.Month, d)
        : FirstWednesday(m);

    private static DateOnly FirstWednesday(DateOnly month)
    {
        var d = new DateOnly(month.Year, month.Month, 1);
        while (d.DayOfWeek != DayOfWeek.Wednesday) d = d.AddDays(1);
        return d;
    }
}
