using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace PosToko.Printing;

/// <summary>
/// Kirim byte mentah ke printer Windows (tanpa driver gambar), cara paling cepat & stabil
/// untuk printer thermal dan dot matrix. Nama printer = nama di Control Panel > Printers.
/// </summary>
[SupportedOSPlatform("windows")]
public static class RawPrinter
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private sealed class DOCINFO
    {
        public string pDocName = "PosToko";
        public string? pOutputFile;
        public string pDataType = "RAW";
    }

    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool OpenPrinter(string pPrinterName, out IntPtr phPrinter, IntPtr pDefault);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool ClosePrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool StartDocPrinter(IntPtr hPrinter, int level, [In] DOCINFO di);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndDocPrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool StartPagePrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool EndPagePrinter(IntPtr hPrinter);
    [DllImport("winspool.drv", SetLastError = true)]
    private static extern bool WritePrinter(IntPtr hPrinter, byte[] pBytes, int dwCount, out int dwWritten);

    public static void Kirim(string namaPrinter, byte[] data, string namaDokumen = "Struk")
    {
        if (!OpenPrinter(namaPrinter, out var h, IntPtr.Zero))
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"Printer '{namaPrinter}' tidak ditemukan");
        try
        {
            if (!StartDocPrinter(h, 1, new DOCINFO { pDocName = namaDokumen }))
                throw new Win32Exception(Marshal.GetLastWin32Error());
            StartPagePrinter(h);
            if (!WritePrinter(h, data, data.Length, out _))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Gagal mengirim data ke printer");
            EndPagePrinter(h);
            EndDocPrinter(h);
        }
        finally
        {
            ClosePrinter(h);
        }
    }
}
