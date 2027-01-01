using System.Runtime.InteropServices;

namespace ComicPos.Web.Services;

// Opens the cash drawer (2026-12-11). A drawer plugs into the receipt printer,
// and the printer opens it when it gets the ESC/POS "pulse" command
// ESC p 0 25 250 (pin 2, 50 ms on, 500 ms off). A browser can't send raw
// bytes to a printer, but this server runs on the store PC, so it hands the
// bytes to the Windows print spooler as a RAW job.
public static class CashDrawer
{
    private static readonly byte[] Pulse = { 0x1B, 0x70, 0x00, 0x19, 0xFA };

    public static void Open(string printerName) => Send(printerName, Pulse, "Open cash drawer");

    // The "print by itself" setting: null when it printed or is off, else what went wrong.
    // Never throws: the sale is already saved, so a printer problem is only worth a message.
    public static string? AutoPrint(ComicPos.Core.Models.StoreSettings store, byte[] receipt)
    {
        if (!store.AutoPrintReceipt) return null;
        if (string.IsNullOrWhiteSpace(store.ReceiptPrinterName))
            return "The receipt didn't print: no receipt printer is set in Settings.";
        try { Send(store.ReceiptPrinterName, receipt, "Receipt"); return null; }
        catch (Exception ex) { return $"The receipt didn't print: {ex.Message}"; }
    }

    // Any raw bytes to the printer: the drawer pulse above, or a whole receipt (2026-12-20).
    public static void Send(string printerName, byte[] bytes, string jobName)
    {
        if (!OpenPrinter(printerName, out var h, IntPtr.Zero))
            throw new InvalidOperationException($"No printer called \"{printerName}\" on this PC.");
        try
        {
            var doc = new DocInfo { Name = jobName, DataType = "RAW" };
            if (!StartDocPrinter(h, 1, doc)) throw new InvalidOperationException("The printer wouldn't take the job.");
            try
            {
                StartPagePrinter(h);
                if (!WritePrinter(h, bytes, bytes.Length, out var written) || written != bytes.Length)
                    throw new InvalidOperationException("The printer wouldn't take the job.");
                EndPagePrinter(h);
            }
            finally { EndDocPrinter(h); }
        }
        finally { ClosePrinter(h); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private class DocInfo
    {
        public string? Name;
        public string? OutputFile;
        public string? DataType;
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "OpenPrinterW")]
    private static extern bool OpenPrinter(string name, out IntPtr handle, IntPtr defaults);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr handle);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "StartDocPrinterW")]
    private static extern bool StartDocPrinter(IntPtr handle, int level, [In] DocInfo doc);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr handle);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr handle, byte[] bytes, int count, out int written);
}
