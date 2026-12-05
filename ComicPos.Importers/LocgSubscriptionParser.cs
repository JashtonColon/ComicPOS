using System.Text;
using System.Text.RegularExpressions;
using ExcelDataReader;

namespace ComicPos.Importers;

// One row of League of Comic Geeks' store "Subscriptions" export: one
// customer subscribed to one series.
public record LocgSubscriptionRow(string SeriesName, int? StartYear, string Publisher, string Customer, bool Active, int Quantity);

// Reads the Subscriptions-*.xls a store downloads from its LOCG store page
// (leagueofcomicgeeks.com/store/<store>/subscriptions). We read the file the
// owner downloads rather than logging in to LOCG ourselves: the page needs a
// login and sits behind Cloudflare's bot check, which this app must not get
// around. Columns are found by header name, so a column LOCG adds or moves
// later doesn't break the import.
public static class LocgSubscriptionParser
{
    // "Absolute Batman (2024 - Present)" -> "Absolute Batman", 2024
    private static readonly Regex YearSuffix = new(@"^(.*?)\s*\((\d{4})(?:\s*-\s*[^)]*)?\)\s*$", RegexOptions.Compiled);

    static LocgSubscriptionParser() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance); // .xls text is code page 1252

    public static List<LocgSubscriptionRow> Parse(Stream xls)
    {
        using var reader = ExcelReaderFactory.CreateReader(xls);
        if (!reader.Read()) return new();

        var col = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < reader.FieldCount; i++)
            col[reader.GetValue(i)?.ToString()?.Trim() ?? ""] = i;
        foreach (var need in new[] { "Series", "Customer" })
            if (!col.ContainsKey(need))
                throw new InvalidDataException($"This isn't a League of Comic Geeks Subscriptions file: no \"{need}\" column. (The weekly Pulls file isn't the one to import.)");

        string Cell(string name) => col.TryGetValue(name, out var i) ? reader.GetValue(i)?.ToString()?.Trim() ?? "" : "";

        var rows = new List<LocgSubscriptionRow>();
        while (reader.Read())
        {
            var series = Cell("Series");
            var customer = Cell("Customer");
            if (series == "" || customer == "") continue;

            var m = YearSuffix.Match(series);
            var status = Cell("Subscription Status");
            rows.Add(new LocgSubscriptionRow(
                m.Success ? m.Groups[1].Value : series,
                m.Success ? int.Parse(m.Groups[2].Value) : null,
                Cell("Publisher"),
                customer,
                status == "" || status.Equals("Active", StringComparison.OrdinalIgnoreCase),
                double.TryParse(Cell("Qty - Comics"), out var q) && q >= 1 ? (int)q : 1));
        }
        return rows;
    }
}
