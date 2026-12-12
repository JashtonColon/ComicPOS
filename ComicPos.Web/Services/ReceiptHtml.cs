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
public static class ReceiptHtml
{
    public static string ItemName(SaleLine l) => l.Cover is { } c
        ? $"{TradeTitle.Plain(c.Issue.Series.Name)} #{c.Issue.IssueNumber:0.##} [{CoverLabel.Of(c)}]"
        : l.Figure?.Name ?? l.Description ?? "";

    public static string Build(Sale sale, string? customerName, string? servedBy, decimal tendered = 0, decimal change = 0, bool reprint = false)
    {
        var subtotal = SaleMath.Subtotal(sale.Lines);
        var tax = sale.Tax ?? 0;
        var total = subtotal + tax;
        var amountDue = total - sale.StoreCreditUsed;
        servedBy ??= sale.ServedBy;
        var sb = new StringBuilder();

        sb.Append("<div class=\"receipt-meta\">");
        sb.Append("<div class=\"receipt-meta-row\">");
        sb.Append($"<span>To: {Esc(string.IsNullOrWhiteSpace(customerName) ? "Walk-in Customer" : customerName)}</span>");
        sb.Append($"<span>Receipt No: #{sale.Id}</span>");
        sb.Append("</div>");
        sb.Append("<div class=\"receipt-meta-row\">");
        sb.Append($"<span>{sale.SoldAt:MMM d, yyyy h:mm tt}</span>");
        sb.Append(string.IsNullOrWhiteSpace(servedBy) ? "<span></span>" : $"<span>Served By: {Esc(servedBy)}</span>");
        sb.Append("</div>");
        if (sale.RefundOfSaleId != null || reprint || sale.IsVoided)
        {
            var notes = new List<string>();
            if (sale.RefundOfSaleId != null)
                notes.Add($"{(sale.Lines.Any(l => l.Quantity > 0) ? "EXCHANGE" : "RETURN")} for receipt #{sale.RefundOfSaleId}");
            if (sale.IsVoided) notes.Add("VOIDED");
            if (reprint) notes.Add("Reprint");
            sb.Append($"<div class=\"receipt-meta-row\"><span><b>{string.Join(" · ", notes)}</b></span><span></span></div>");
        }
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
        Row(sb, "Subtotal", subtotal);
        Row(sb, sale.TaxExempt ? "Tax (tax-exempt sale)" : "Tax", tax);
        Row(sb, "Total", total, grand: true);

        if (total < 0)
        {
            // Money going back is negative in the sale; shown here as what the customer gets.
            var card = total - sale.StoreCreditUsed - sale.CashAmount;
            if (sale.StoreCreditUsed < 0) Row(sb, "Added to store credit", -sale.StoreCreditUsed, grand: true);
            if (sale.CashAmount < 0) Row(sb, "Refunded in cash", -sale.CashAmount, grand: true);
            if (card < 0) Row(sb, "Refunded to card", -card, grand: true);
        }
        else
        {
            // Store credit bought (a hold deposit): no items, the money went onto their account.
            if (sale.StoreCreditUsed < 0) Row(sb, "Added to store credit", -sale.StoreCreditUsed, grand: true);
            if (sale.StoreCreditUsed > 0)
            {
                sb.Append($"<div class=\"receipt-totals-row\"><span>Store Credit Applied</span><span>-{sale.StoreCreditUsed:C}</span></div>");
                Row(sb, "Amount Due", amountDue, grand: true);
            }
            var cashPart = tendered > 0 ? tendered : sale.CashAmount;
            if (sale.PaymentMethod == "Split")
            {
                Row(sb, "Paid in cash", cashPart);
                Row(sb, "Paid by card", amountDue - cashPart);
            }
            else if (sale.PaymentMethod == "Card")
                Row(sb, "Paid by card", amountDue);
            else if (tendered > 0)
            {
                Row(sb, "Cash Tendered", tendered);
                Row(sb, "Change", change);
            }
            else if (sale.PaymentMethod == "Cash")
                Row(sb, "Paid in cash", amountDue);
        }
        sb.Append("</div>");
        return sb.ToString();
    }

    private static void Row(StringBuilder sb, string label, decimal amount, bool grand = false) =>
        sb.Append($"<div class=\"receipt-totals-row{(grand ? " receipt-grand" : "")}\"><span>{label}</span><span>{amount:C}</span></div>");

    private static string Esc(string text) => System.Net.WebUtility.HtmlEncode(text);
}
