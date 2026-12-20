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
    public static string ItemName(SaleLine l) => l.Cover is { } c
        ? $"{TradeTitle.Plain(c.Issue.Series.Name)} #{c.Issue.IssueNumber:0.##} [{CoverLabel.Of(c)}]"
        : l.Figure?.Name ?? l.Description ?? "";

    // Who/when/what kind of receipt: pairs printed left and right on one line.
    public static List<(string Left, string Right)> MetaRows(Sale sale, string? customerName, string? servedBy, bool reprint)
    {
        servedBy ??= sale.ServedBy;
        var rows = new List<(string, string)>
        {
            ($"To: {(string.IsNullOrWhiteSpace(customerName) ? "Walk-in Customer" : customerName)}", $"Receipt No: #{sale.Id}"),
            (sale.SoldAt.ToString("MMM d, yyyy h:mm tt"), string.IsNullOrWhiteSpace(servedBy) ? "" : $"Served By: {servedBy}"),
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

        sb.Append("<table class=\"receipt-table\"><thead><tr>");
        sb.Append("<th class=\"col-qty\">Qty</th><th class=\"col-item\">Item</th><th class=\"col-num\">Price</th><th class=\"col-num\">Disc%</th><th class=\"col-num\">Total</th>");
        sb.Append("</tr></thead><tbody>");
        foreach (var line in sale.Lines)
        {
            sb.Append("<tr>");
            sb.Append($"<td class=\"col-qty\">{line.Quantity}</td>");
            sb.Append($"<td class=\"col-item\">{Esc(ItemName(line))}</td>");
            sb.Append($"<td class=\"col-num\">{line.PriceEach:C}</td>");
            sb.Append($"<td class=\"col-num\">{(line.DiscountPercent > 0 ? line.DiscountPercent.ToString("0.##") + "%" : "-")}</td>");
            sb.Append($"<td class=\"col-num\">{SaleMath.LineTotal(line):C}</td>");
            sb.Append("</tr>");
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
        sb.Append(esc + "@");                                    // reset
        sb.Append(esc + "a\x01");                                // center
        sb.Append(esc + "E\x01" + (string.IsNullOrWhiteSpace(store.StoreName) ? "Comic POS" : store.StoreName) + "\n" + esc + "E\x00");
        if (!string.IsNullOrWhiteSpace(store.Address)) sb.Append(store.Address + "\n");
        if (!string.IsNullOrWhiteSpace(store.Phone)) sb.Append(store.Phone + "\n");
        sb.Append(esc + "a\x00");                                // left
        var rule = new string('-', Width) + "\n";

        sb.Append(rule);
        foreach (var (left, right) in MetaRows(sale, customerName, servedBy, reprint))
            sb.Append(Pair(left, right));
        sb.Append(rule);

        foreach (var line in sale.Lines)
        {
            sb.Append(Pair($"{line.Quantity} {ItemName(line)}", SaleMath.LineTotal(line).ToString("C")));
            if (line.Quantity is > 1 or < -1 || line.DiscountPercent > 0)
                sb.Append($"   {Math.Abs(line.Quantity)} @ {line.PriceEach:C}{(line.DiscountPercent > 0 ? $", {line.DiscountPercent:0.##}% off" : "")}\n");
        }
        sb.Append(rule);

        foreach (var (label, amount, grand) in TotalRows(sale, tendered, change))
            sb.Append(grand ? esc + "E\x01" + Pair(label, amount) + esc + "E\x00" : Pair(label, amount));

        sb.Append("\n" + esc + "a\x01" + "Thank you for shopping with us!\n" + esc + "a\x00");
        sb.Append(gs + "V\x42\x04");                             // feed past the cutter, then cut
        return Encoding.ASCII.GetBytes(Ascii(sb.ToString()));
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
