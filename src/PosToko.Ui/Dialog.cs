using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using PosToko.Core.Models;
using PosToko.Printing;

namespace PosToko.Ui;

/// <summary>Kotak dialog standar.</summary>
public static class Dialog
{
    public static void Info(Window? pemilik, string pesan, string judul = "PosToko") =>
        Tampil(pemilik, pesan, judul, MessageBoxButton.OK, MessageBoxImage.Information);

    public static void Error(Window? pemilik, string pesan, string judul = "PosToko") =>
        Tampil(pemilik, pesan, judul, MessageBoxButton.OK, MessageBoxImage.Warning);

    public static bool Tanya(Window? pemilik, string pesan, string judul = "Konfirmasi") =>
        Tampil(pemilik, pesan, judul, MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    private static MessageBoxResult Tampil(Window? p, string pesan, string judul, MessageBoxButton b, MessageBoxImage i) =>
        p is null ? MessageBox.Show(pesan, judul, b, i) : MessageBox.Show(p, pesan, judul, b, i);

    /// <summary>Jendela kecil standar (judul, isi, tombol OK/Batal). Enter = OK, Esc = Batal.</summary>
    public static Window Jendela(Window? pemilik, string judul, UIElement isi, double lebar = 420, Func<bool>? okKlik = null,
                                 string teksOk = "OK", bool adaBatal = true)
    {
        var w = new Window
        {
            Title = judul, Width = lebar, SizeToContent = SizeToContent.Height, ResizeMode = ResizeMode.NoResize,
            WindowStartupLocation = pemilik is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner,
            Owner = pemilik, FontFamily = new FontFamily("Segoe UI"), FontSize = 14, Background = Tema.Latar, ShowInTaskbar = pemilik is null,
        };
        var tombol = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
        var ok = Rakit.Tombol(teksOk, null, utama: true, lebar: 110);
        ok.IsDefault = true;
        ok.Click += (_, _) => { if (okKlik is null || okKlik()) w.DialogResult = true; };
        tombol.Children.Add(ok);
        if (adaBatal)
        {
            var batal = Rakit.Tombol("Batal (Esc)", null, lebar: 110);
            batal.IsCancel = true;
            tombol.Children.Add(batal);
        }
        var sp = new StackPanel { Margin = new Thickness(18) };
        sp.Children.Add(isi);
        sp.Children.Add(tombol);
        w.Content = sp;
        return w;
    }

    /// <summary>Minta satu isian teks. null = dibatalkan.</summary>
    public static string? Input(Window? pemilik, string judul, string label, string awal = "", bool angka = false)
    {
        var kotak = Rakit.Kotak(awal, angka: angka);
        kotak.FontSize = 16; kotak.Height = 36;
        var sp = new StackPanel();
        sp.Children.Add(Rakit.Label(label));
        sp.Children.Add(kotak);
        var w = Jendela(pemilik, judul, sp);
        w.Loaded += (_, _) => { kotak.Focus(); kotak.SelectAll(); };
        return w.ShowDialog() == true ? kotak.Text.Trim() : null;
    }

    /// <summary>Minta PIN (disamarkan). null = dibatalkan.</summary>
    public static string? Pin(Window? pemilik, string judul, string keterangan)
    {
        var pin = Rakit.Pin();
        var sp = new StackPanel();
        sp.Children.Add(Rakit.Teks(keterangan, warna: Tema.Redup));
        sp.Children.Add(Rakit.Label("PIN"));
        sp.Children.Add(pin);
        var w = Jendela(pemilik, judul, sp, 360);
        w.Loaded += (_, _) => pin.Focus();
        return w.ShowDialog() == true ? pin.Password : null;
    }

    /// <summary>Pilih satu dari daftar. null = dibatalkan.</summary>
    public static T? Pilih<T>(Window? pemilik, string judul, IReadOnlyList<T> pilihan, Func<T, string> teks) where T : class
    {
        var lb = new ListBox { Height = Math.Min(400, 36 * Math.Max(3, pilihan.Count) + 8), FontSize = 15 };
        foreach (var p in pilihan) lb.Items.Add(new ListBoxItem { Content = teks(p), Tag = p, Padding = new Thickness(8, 6, 8, 6) });
        if (lb.Items.Count > 0) lb.SelectedIndex = 0;
        var w = Jendela(pemilik, judul, lb, 520, () => lb.SelectedItem is not null);
        lb.MouseDoubleClick += (_, _) => { if (lb.SelectedItem is not null) w.DialogResult = true; };
        w.Loaded += (_, _) => { lb.Focus(); (lb.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus(); };
        return w.ShowDialog() == true ? (lb.SelectedItem as ListBoxItem)?.Tag as T : null;
    }
}

/// <summary>
/// Pratinjau dokumen (faktur, surat jalan, kwitansi, ...) dalam huruf lebar-tetap, lalu cetak.
///  - Printer dot matrix: dikirim RAW (teks) -> cepat, rapi di kertas continuous form ½ folio.
///  - Printer biasa (A4/laser/inkjet): dicetak lewat driver Windows dengan huruf Consolas.
/// </summary>
public sealed class PratinjauWindow : Window
{
    private readonly List<string> _baris;
    private readonly ComboBox _printer;
    private readonly CheckBox _raw;

    public PratinjauWindow(Window? pemilik, string judul, List<string> baris, PengaturanPrinter? pp = null)
    {
        _baris = baris;
        Title = "Pratinjau — " + judul;
        Owner = pemilik;
        Width = 900; Height = 720; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI");

        var isi = new TextBox
        {
            Text = DokumenTeks.Gabung(baris), FontFamily = Tema.Mono, FontSize = 13, IsReadOnly = true,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            Background = Brushes.White, Padding = new Thickness(16), BorderBrush = Tema.Garis,
        };
        var daftar = new List<string>();
        try { daftar = new LocalPrintServer().GetPrintQueues().Select(q => q.FullName).ToList(); } catch { /* tanpa spooler */ }
        _printer = Rakit.Combo(daftar, 300);
        _printer.SelectedItem = daftar.FirstOrDefault(p => p == pp?.NamaPrinterFaktur) ?? daftar.FirstOrDefault();
        _raw = Rakit.Cek("Printer dot matrix (kirim teks langsung)", pp?.FakturDotMatrix ?? true);

        var atas = Rakit.Baris(Rakit.Teks("Printer: "), _printer, new Border { Width = 12 }, _raw,
                            Rakit.Tombol("Cetak (Ctrl+P)", Cetak, utama: true), Rakit.Tombol("Tutup (Esc)", Close));
        var d = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(atas, Dock.Top);
        d.Children.Add(atas);
        d.Children.Add(isi);
        Content = d;
        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) Close();
            if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control) Cetak();
        };
    }

    public bool Dicetak { get; private set; }

    private void Cetak()
    {
        var nama = _printer.SelectedItem as string;
        if (string.IsNullOrEmpty(nama)) { Dialog.Error(this, "Belum ada printer terpasang di Windows."); return; }
        try
        {
            if (_raw.IsChecked == true) RawPrinter.Kirim(nama, DokumenTeks.KeDotMatrix(_baris), Title);
            else CetakDriver(nama, _baris, Title);
            Dicetak = true;
            Close();
        }
        catch (Exception ex) { Dialog.Error(this, "Gagal mencetak: " + ex.Message); }
    }

    /// <summary>Cetak teks lewat driver Windows (printer A4 biasa).</summary>
    public static void CetakDriver(string namaPrinter, IEnumerable<string> baris, string judul)
    {
        var pd = new PrintDialog { PrintQueue = new PrintQueue(new LocalPrintServer(), namaPrinter) };
        var doc = new FlowDocument
        {
            FontFamily = Tema.Mono, FontSize = 10, PagePadding = new Thickness(40), ColumnWidth = double.MaxValue,
            PageWidth = pd.PrintableAreaWidth, PageHeight = pd.PrintableAreaHeight,
        };
        doc.Blocks.Add(new Paragraph(new Run(DokumenTeks.Gabung(baris))) { Margin = new Thickness(0) });
        pd.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, judul);
    }

    /// <summary>Tampilkan pratinjau. Kembalikan true jika user mencetak.</summary>
    public static bool Tampil(Window? pemilik, string judul, List<string> baris, PengaturanPrinter? pp = null)
    {
        var w = new PratinjauWindow(pemilik, judul, baris, pp);
        w.ShowDialog();
        return w.Dicetak;
    }
}

/// <summary>Kop nota dibaca dari Pengaturan (diatur di BO Pusat, turun ke toko lewat sinkron).</summary>
public static class KopDariPengaturan
{
    public static KopToko Buat(IReadOnlyDictionary<string, string> p, string namaCabang)
    {
        string T(string k, string d = "") => Data.PengaturanRepository.Teks(p, k, d);
        var alamat = T("alamat_toko", namaCabang);
        return new KopToko(T("nama_toko", "[NAMA TOKO]"), alamat, T("telp_toko"), T("npwp"), T("catatan_kaki_struk"))
        {
            CatatanFaktur = T("catatan_kaki_faktur"), Rekening = T("rekening_bank"),
            Kota = alamat.Split(',', StringSplitOptions.TrimEntries).LastOrDefault() ?? "",
        };
    }
}
