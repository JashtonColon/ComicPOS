using System.Globalization;
using System.Text;
using ComicPos.Core;
using ComicPos.Core.Models;

namespace ComicPos.Web.Services;

// The receipt as HTML (a meta row, an itemized table, then totals), shown by
// ReceiptModal. Moved out of Checkout (2026-12-06) so the Receipts page can
// reprint one: everything comes from the saved sale. Only the cash handed
// over and the change are known just at the register; a reprint shows the
// cash the sale kept instead. Served By comes from the sale (saved since
// 2026-12-06; older sales leave it off rather than guess).
// 2026-12-20: the same receipt as ESC/POS bytes for the thermal printer
// (EscPos). Both are built from MetaRows/TotalRows so they can't disagree.
public static class ReceiptHtml
{
    // Name and cover together, for the staff's lists of sales.
    public static string ItemName(SaleLine l) => l.Cover is { } c ? $"{Title(l)} [{CoverLabel.Of(c)}]" : Title(l);

    private static string Title(SaleLine l) => l.Cover is { } c
        ? $"{TradeTitle.Plain(c.Issue.Series.Name)} #{c.Issue.IssueNumber:0.##}"
        : l.Figure?.Name ?? l.Description ?? "";

    // On the receipt only a variant, incentive or reprint says so (2027-01-01): Cover A
    // is the normal book, and "[Cover A (main)]" wrapped on some names and not on others.
    private static string CoverNote(SaleLine l) =>
        l.Cover is not { } c || (c.CoverLetter == "A" && !CoverLabel.IsReprint(c) && !CoverLabel.IsIncentive(c)) ? "" : CoverLabel.Of(c);

    // Who/when/what kind of receipt: pairs printed left and right on one line.
    public static List<(string Left, string Right)> MetaRows(Sale sale, string? customerName, string? servedBy, bool reprint)
    {
        servedBy ??= sale.ServedBy;
        var rows = new List<(string, string)>
        {
            ($"To: {(string.IsNullOrWhiteSpace(customerName) ? "Walk-in Customer" : customerName)}", sale.SoldAt.ToString("MMM d, yyyy h:mm tt")),
            (string.IsNullOrWhiteSpace(servedBy) ? "" : $"Served By: {servedBy}", $"Receipt No: #{sale.Id}"),
        };
        var notes = new List<string>();
        if (sale.RefundOfSaleId != null)
            notes.Add($"{(sale.Lines.Any(l => l.Quantity > 0) ? "EXCHANGE" : "RETURN")} for receipt #{sale.RefundOfSaleId}");
        if (sale.IsVoided) notes.Add("VOIDED");
        if (reprint) notes.Add("Reprint");
        if (notes.Count > 0) rows.Add((string.Join(" · ", notes), ""));
        return rows;
    }

    // Subtotal down to change; Grand rows are the bold ones.
    public static List<(string Label, string Amount, bool Grand)> TotalRows(Sale sale, decimal tendered = 0, decimal change = 0)
    {
        var subtotal = SaleMath.Subtotal(sale.Lines);
        var tax = sale.Tax ?? 0;
        var total = subtotal + tax;
        var amountDue = total - sale.StoreCreditUsed;
        var rows = new List<(string, string, bool)>();
        void Row(string label, decimal amount, bool grand = false) => rows.Add((label, amount.ToString("C"), grand));

        Row("Subtotal", subtotal);
        Row(sale.TaxExempt ? "Tax (tax-exempt sale)" : "Tax", tax);
        Row("Total", total, grand: true);

        if (total < 0)
        {
            // Money going back is negative in the sale; shown here as what the customer gets.
            var card = total - sale.StoreCreditUsed - sale.CashAmount;
            if (sale.StoreCreditUsed < 0) Row("Added to store credit", -sale.StoreCreditUsed, grand: true);
            if (sale.CashAmount < 0) Row("Refunded in cash", -sale.CashAmount, grand: true);
            if (card < 0) Row("Refunded to card", -card, grand: true);
        }
        else
        {
            // Store credit bought (a hold deposit): no items, the money went onto their account.
            if (sale.StoreCreditUsed < 0) Row("Added to store credit", -sale.StoreCreditUsed, grand: true);
            if (sale.StoreCreditUsed > 0)
            {
                rows.Add(("Store Credit Applied", $"-{sale.StoreCreditUsed:C}", false));
                Row("Amount Due", amountDue, grand: true);
            }
            var cashPart = tendered > 0 ? tendered : sale.CashAmount;
            if (sale.PaymentMethod == "Split")
            {
                Row("Paid in cash", cashPart);
                Row("Paid by card", amountDue - cashPart);
            }
            else if (sale.PaymentMethod == "Card")
                Row("Paid by card", amountDue);
            else if (tendered > 0)
            {
                Row("Cash Tendered", tendered);
                Row("Change", change);
            }
            else if (sale.PaymentMethod == "Cash")
                Row("Paid in cash", amountDue);
        }
        return rows;
    }

    public static string Build(Sale sale, string? customerName, string? servedBy, decimal tendered = 0, decimal change = 0, bool reprint = false)
    {
        var sb = new StringBuilder();

        sb.Append("<div class=\"receipt-meta\">");
        foreach (var (left, right) in MetaRows(sale, customerName, servedBy, reprint))
            sb.Append($"<div class=\"receipt-meta-row\"><span>{Esc(left)}</span><span>{Esc(right)}</span></div>");
        sb.Append("</div>");

        // Same as the paper (2027-01-01): a book's name across the full width, its
        // numbers on the row below. Side by side, nearly every name wrapped.
        sb.Append("<table class=\"receipt-table\"><thead><tr>");
        sb.Append("<th>Qty Item</th><th class=\"col-num\">Price</th><th class=\"col-num\">Dis(%)</th><th class=\"col-num\">Final</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var line in sale.Lines)
        {
            sb.Append($"<tr class=\"receipt-item\"><td colspan=\"4\">{line.Quantity} - {Esc(Title(line))}</td></tr>");
            sb.Append($"<tr><td class=\"receipt-cover\">{Esc(CoverNote(line))}</td>");
            sb.Append($"<td class=\"col-num\">{line.PriceEach:C}</td>");
            sb.Append($"<td class=\"col-num\">{line.DiscountPercent:0.00}%</td>");
            sb.Append($"<td class=\"col-num\">{SaleMath.LineTotal(line):C}</td></tr>");
        }
        sb.Append("</tbody></table>");

        sb.Append("<div class=\"receipt-totals\">");
        foreach (var (label, amount, grand) in TotalRows(sale, tendered, change))
            sb.Append($"<div class=\"receipt-totals-row{(grand ? " receipt-grand" : "")}\"><span>{label}</span><span>{amount}</span></div>");
        sb.Append("</div>");
        return sb.ToString();
    }

    // The receipt in the printer's own language (ESC/POS), sent RAW so no
    // browser dialog, no page margins, no scaling: the printer lays out text itself.
    // shortcut: 42 columns fits every 80mm printer (some do 48); a 58mm printer (32) needs a setting.
    public const int Width = 42;

    public static byte[] EscPos(Sale sale, string? customerName, string? servedBy, StoreSettings store,
        decimal tendered = 0, decimal change = 0, bool reprint = false)
    {
        var sb = new StringBuilder();
        const string esc = "\x1B", gs = "\x1D";
        const string gap = esc + "J\x14";                        // feed 20 dots: a bit over half a line
        // Around each book (2027-01-01, from a printed receipt): the space between two books
        // must be clearly bigger than the space inside one, or the list reads as one block.
        const string bookGap = esc + "J\x40";                    // 64 dots (8 mm) before each book
        const string priceGap = esc + "J\x18";                   // 24 dots (3 mm) between its name and its prices
        sb.Append(esc + "3\x24");                                // 36 dots a line (30 is usual), so it can breathe
        sb.Append(gap);
        sb.Append(esc + "E\x01" + (string.IsNullOrWhiteSpace(store.StoreName) ? "Comic POS" : store.StoreName) + "\n" + esc + "E\x00");
        foreach (var part in AddressLines(store.Address)) sb.Append(part + "\n");
        if (!string.IsNullOrWhiteSpace(store.Phone)) sb.Append(store.Phone + "\n");
        sb.Append(esc + "a\x00");                                // left
        sb.Append("\n");

        foreach (var (left, right) in MetaRows(sale, customerName, servedBy, reprint))
            sb.Append(Pair(left, right));
        sb.Append("\n");

        // Each item: its name across the full width, then its numbers under the headings.
        sb.Append(esc + "E\x01" + Columns("Qty Item", "Price", "Dis(%)", "Final") + esc + "E\x00");
        foreach (var line in sale.Lines)
        {
            sb.Append(bookGap);
            sb.Append(Wrap($"{line.Quantity} - {Title(line)}"));
            sb.Append(priceGap);
            sb.Append(Columns(CoverNote(line) is { Length: > 0 } cover ? "    " + cover : "", line.PriceEach.ToString("C"), $"{line.DiscountPercent:0.00}%", SaleMath.LineTotal(line).ToString("C")));
        }
        sb.Append("\n\n");

        foreach (var (label, amount, grand) in TotalRows(sale, tendered, change))
        {
            var row = label.PadLeft(Width - 12) + amount.PadLeft(12) + "\n";
            sb.Append(grand ? esc + "E\x01" + row + esc + "E\x00" : row);
            if (label == "Total") sb.Append(gap);                // how it was paid sits apart
        }

        sb.Append(new string('-', Width) + "\n");
        sb.Append(esc + "a\x01" + "THANK YOU FOR SHOPPING WITH US\n" + esc + "a\x00");
        sb.Append(esc + "2");                                    // usual line spacing again
        sb.Append(gs + "V\x42\x04");                             // feed past the cutter, then cut

        // The logo is dots, not text, so it goes in as raw bytes: Ascii() would turn them into "?".
        byte[] resetAndCenter = [0x1B, (byte)'@', 0x1B, (byte)'a', 1];
        return [.. resetAndCenter, .. ReceiptLogo.EscPos(store.LogoPath), .. Encoding.ASCII.GetBytes(Ascii(sb.ToString()))];
    }

    // The item table's columns; they add up to Width. The price ends in the same place
    // whatever is left of it; a left part that would touch it gets its own line.
    private static string Columns(string item, string price, string discount, string final)
    {
        const int priceEnd = Width - 18;
        var left = item.Length + 1 + price.Length > priceEnd ? item + "\n" + new string(' ', priceEnd - price.Length) : item.PadRight(priceEnd - price.Length);
        return left + price + discount.PadLeft(9) + final.PadLeft(9) + "\n";
    }

    // Street on one line, city on the next: split at the first comma, so a long
    // address doesn't break in the middle of the zip code.
    public static IEnumerable<string> AddressLines(string? address) =>
        (address ?? "").Split(',', 2, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    // Breaks long text at spaces; the next lines start under the item's name.
    private static string Wrap(string text)
    {
        var sb = new StringBuilder();
        while (text.Length > Width)
        {
            var cut = text.LastIndexOf(' ', Width);
            if (cut <= 4) cut = Width;
            sb.Append(text[..cut]).Append('\n');
            text = "    " + text[cut..].TrimStart();
        }
        return sb.Append(text).Append('\n').ToString();
    }

    // Left text and right text on one line; a left part too long wraps above the right part.
    private static string Pair(string left, string right)
    {
        var room = Width - right.Length - 1;
        var sb = new StringBuilder();
        while (left.Length > room)
        {
            var cut = left.LastIndexOf(' ', room);
            if (cut <= 0) cut = room;
            sb.Append(left[..cut]).Append('\n');
            left = "  " + left[cut..].TrimStart();
        }
        return sb.Append(left.PadRight(room)).Append(' ').Append(right).Append('\n').ToString();
    }

    // The printer's built-in characters are plain ASCII: é -> e, "·" -> "-", anything else -> ?.
    private static string Ascii(string text)
    {
        var sb = new StringBuilder();
        foreach (var ch in text.Replace('·', '-').Replace('—', '-').Replace('–', '-').Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.NonSpacingMark) continue;
            sb.Append(ch < 128 ? ch : '?');
        }
        return sb.ToString();
    }

    private static string Esc(string text) => System.Net.WebUtility.HtmlEncode(text);
}
