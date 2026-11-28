using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Extensions.Configuration;
using PosToko.Core.Models;

namespace PosToko.Ui;

/// <summary>Warna &amp; ukuran sama dengan mockup (navy, biru aksen, abu-abu latar).</summary>
public static class Tema
{
    public static readonly SolidColorBrush Navy = Kuas("#10233F");
    public static readonly SolidColorBrush Aksen = Kuas("#1F5FBF");
    public static readonly SolidColorBrush AksenMuda = Kuas("#EAF1FC");
    public static readonly SolidColorBrush Latar = Kuas("#E9ECF1");
    public static readonly SolidColorBrush Garis = Kuas("#CDD3DD");
    public static readonly SolidColorBrush Redup = Kuas("#5A6575");
    public static readonly SolidColorBrush Hijau = Kuas("#1F7A4D");
    public static readonly SolidColorBrush HijauMuda = Kuas("#E5F4EC");
    public static readonly SolidColorBrush Merah = Kuas("#B4321A");
    public static readonly SolidColorBrush MerahMuda = Kuas("#FBEAE6");
    public static readonly SolidColorBrush Emas = Kuas("#FFC857");
    public static readonly SolidColorBrush Kuning = Kuas("#FFF6DD");
    public static readonly FontFamily Mono = new("Consolas");

    /// <summary>
    /// Format angka &amp; tanggal gaya Indonesia di seluruh tampilan WPF (1.234.567 dan 27/11/2026).
    /// Tanpa ini WPF memakai en-US (1,234,567). Dipanggil sekali di App.OnStartup.
    /// </summary>
    public static void PasangBudayaIndonesia()
    {
        var id = System.Globalization.CultureInfo.GetCultureInfo("id-ID");
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = id;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = id;
        System.Threading.Thread.CurrentThread.CurrentCulture = id;
        System.Threading.Thread.CurrentThread.CurrentUICulture = id;
        FrameworkElement.LanguageProperty.OverrideMetadata(typeof(FrameworkElement),
            new FrameworkPropertyMetadata(System.Windows.Markup.XmlLanguage.GetLanguage("id-ID")));
    }

    private static SolidColorBrush Kuas(string hex)
    {
        var b = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        b.Freeze();
        return b;
    }
}

/// <summary>Pembantu menyusun tampilan dengan kode C# (tanpa XAML) supaya halaman mudah dibaca dari atas ke bawah.</summary>
public static class Rakit
{
    public static TextBlock Judul(string teks, double ukuran = 20) =>
        new() { Text = teks, FontSize = ukuran, FontWeight = FontWeights.Bold, Foreground = Tema.Navy, Margin = new Thickness(0, 0, 0, 8) };

    public static TextBlock Teks(string teks, double ukuran = 13, bool tebal = false, Brush? warna = null) =>
        new() { Text = teks, FontSize = ukuran, FontWeight = tebal ? FontWeights.SemiBold : FontWeights.Normal,
                Foreground = warna ?? Brushes.Black, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };

    public static TextBlock Label(string teks) =>
        new() { Text = teks.ToUpperInvariant(), FontSize = 10.5, FontWeight = FontWeights.Bold, Foreground = Tema.Redup, Margin = new Thickness(0, 6, 0, 2) };

    public static TextBox Kotak(string? isi = null, double lebar = double.NaN, bool angka = false)
    {
        var t = new TextBox
        {
            Text = isi ?? "", Width = lebar, Height = 30, VerticalContentAlignment = VerticalAlignment.Center,
            Padding = new Thickness(6, 0, 6, 0), BorderBrush = Tema.Garis,
        };
        if (angka) t.HorizontalContentAlignment = HorizontalAlignment.Right;
        t.GotKeyboardFocus += (_, _) => t.SelectAll();
        return t;
    }

    public static PasswordBox Pin(double lebar = double.NaN) =>
        new() { Width = lebar, Height = 34, FontSize = 18, VerticalContentAlignment = VerticalAlignment.Center, MaxLength = 8, BorderBrush = Tema.Garis };

    public static Button Tombol(string teks, Action? klik = null, bool utama = false, double lebar = double.NaN, bool bahaya = false)
    {
        var b = new Button
        {
            Content = teks, Width = lebar, Height = 32, Padding = new Thickness(14, 0, 14, 0), Margin = new Thickness(0, 0, 8, 0),
            Background = utama ? Tema.Aksen : bahaya ? Tema.Merah : Brushes.White,
            Foreground = utama || bahaya ? Brushes.White : Tema.Navy, BorderBrush = utama ? Tema.Aksen : Tema.Garis,
            FontWeight = utama ? FontWeights.SemiBold : FontWeights.Normal, Cursor = Cursors.Hand,
        };
        if (klik is not null) b.Click += (_, _) => klik();
        return b;
    }

    public static ComboBox Combo(IEnumerable? isi = null, double lebar = double.NaN, string? tampil = null)
    {
        var c = new ComboBox { Width = lebar, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, ItemsSource = isi };
        if (tampil is not null) c.DisplayMemberPath = tampil;
        return c;
    }

    public static DatePicker Tanggal(DateTime? nilai = null, double lebar = 130) =>
        new() { SelectedDate = nilai ?? DateTime.Today, Width = lebar, Height = 30, VerticalContentAlignment = VerticalAlignment.Center };

    public static CheckBox Cek(string teks, bool nilai = false) =>
        new() { Content = teks, IsChecked = nilai, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 4, 12, 4) };

    public static Border Kartu(UIElement isi, double padding = 14) =>
        new()
        {
            Child = isi, Background = Brushes.White, BorderBrush = Tema.Garis, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10), Padding = new Thickness(padding), Margin = new Thickness(0, 0, 0, 12),
        };

    /// <summary>Kartu angka besar untuk Beranda (Omzet hari ini, Piutang, ...).</summary>
    public static Border KartuAngka(string judul, string angka, string? keterangan = null, Brush? warna = null)
    {
        var sp = new StackPanel();
        sp.Children.Add(Label(judul));
        sp.Children.Add(new TextBlock { Text = angka, FontSize = 22, FontWeight = FontWeights.Bold, Foreground = warna ?? Tema.Navy, FontFamily = Tema.Mono });
        if (keterangan is not null) sp.Children.Add(Teks(keterangan, 11.5, warna: Tema.Redup));
        var k = Kartu(sp);
        k.Margin = new Thickness(0, 0, 12, 12);
        return k;
    }

    public static StackPanel Baris(params UIElement[] isi)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        foreach (var e in isi) sp.Children.Add(e);
        return sp;
    }

    /// <summary>Isian dengan label di atasnya.</summary>
    public static StackPanel Isian(string label, FrameworkElement isian, double lebar = 180)
    {
        var sp = new StackPanel { Width = lebar, Margin = new Thickness(0, 0, 12, 4) };
        sp.Children.Add(Label(label));
        isian.HorizontalAlignment = HorizontalAlignment.Stretch;
        sp.Children.Add(isian);
        return sp;
    }

    /// <summary>Panel isian yang turun ke baris baru jika tidak muat.</summary>
    public static WrapPanel Form(params UIElement[] isi)
    {
        var w = new WrapPanel { Margin = new Thickness(0, 0, 0, 8) };
        foreach (var e in isi) w.Children.Add(e);
        return w;
    }

    public static DataGrid Tabel(bool bisaUbah = false)
    {
        var g = new DataGrid
        {
            AutoGenerateColumns = false, IsReadOnly = !bisaUbah, HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, HorizontalGridLinesBrush = Kuas("#EEF0F4"),
            RowHeight = 30, CanUserAddRows = false, CanUserDeleteRows = false, SelectionMode = DataGridSelectionMode.Single,
            BorderBrush = Tema.Garis, Background = Brushes.White, RowBackground = Brushes.White, AlternatingRowBackground = Kuas("#FAFBFC"),
            ColumnHeaderHeight = 30, FontSize = 13, CanUserResizeRows = false, EnableRowVirtualization = true,
        };
        var gaya = new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        gaya.Setters.Add(new Setter(Control.BackgroundProperty, Kuas("#F3F5F8")));
        gaya.Setters.Add(new Setter(Control.ForegroundProperty, Tema.Redup));
        gaya.Setters.Add(new Setter(Control.FontWeightProperty, FontWeights.Bold));
        gaya.Setters.Add(new Setter(Control.FontSizeProperty, 11.0));
        gaya.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(6, 0, 6, 0)));
        gaya.Setters.Add(new Setter(Control.BorderBrushProperty, Tema.Garis));
        gaya.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0, 0, 0, 1)));
        g.ColumnHeaderStyle = gaya;
        return g;
    }

    private static SolidColorBrush Kuas(string hex) => new((Color)ColorConverter.ConvertFromString(hex));

    /// <summary>Tambah kolom teks. lebar 0 = isi sisa ruang.</summary>
    public static DataGridTextColumn Kolom(this DataGrid g, string judul, string properti, double lebar = 0, bool kanan = false,
                                           bool bisaUbah = false, string? format = null)
    {
        var b = new Binding(properti) { StringFormat = format };
        if (bisaUbah) { b.Mode = BindingMode.TwoWay; b.UpdateSourceTrigger = UpdateSourceTrigger.LostFocus; }
        var k = new DataGridTextColumn
        {
            Header = judul.ToUpperInvariant(), Binding = b, IsReadOnly = !bisaUbah,
            Width = lebar > 0 ? new DataGridLength(lebar) : new DataGridLength(1, DataGridLengthUnitType.Star),
        };
        var gaya = new Style(typeof(TextBlock));
        gaya.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        gaya.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(6, 0, 6, 0)));
        if (kanan) gaya.Setters.Add(new Setter(TextBlock.TextAlignmentProperty, TextAlignment.Right));
        k.ElementStyle = gaya;
        if (bisaUbah)
        {
            var edit = new Style(typeof(TextBox));
            if (kanan) edit.Setters.Add(new Setter(TextBox.TextAlignmentProperty, TextAlignment.Right));
            edit.Setters.Add(new Setter(Control.BackgroundProperty, Tema.Kuning));
            k.EditingElementStyle = edit;
        }
        g.Columns.Add(k);
        return k;
    }

    public static DataGridCheckBoxColumn KolomCek(this DataGrid g, string judul, string properti, double lebar = 70)
    {
        var k = new DataGridCheckBoxColumn
        {
            Header = judul.ToUpperInvariant(), Width = new DataGridLength(lebar), IsReadOnly = false,
            Binding = new Binding(properti) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged },
        };
        g.Columns.Add(k);
        return k;
    }

    /// <summary>Halaman standar: judul + toolbar di atas, isi di tengah, baris status di bawah.</summary>
    public static DockPanel Halaman(string judul, UIElement? toolbar, UIElement isi, TextBlock? status = null)
    {
        var d = new DockPanel { LastChildFill = true };
        var atas = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
        var j = Judul(judul);
        j.Margin = new Thickness(0);
        DockPanel.SetDock(j, Dock.Left);
        atas.Children.Add(j);
        if (toolbar is not null)
        {
            if (toolbar is FrameworkElement fe) fe.HorizontalAlignment = HorizontalAlignment.Right;
            atas.Children.Add(toolbar);
        }
        DockPanel.SetDock(atas, Dock.Top);
        d.Children.Add(atas);
        if (status is not null)
        {
            DockPanel.SetDock(status, Dock.Bottom);
            status.Margin = new Thickness(0, 6, 0, 0);
            d.Children.Add(status);
        }
        d.Children.Add(isi);
        return d;
    }

    /// <summary>Tampilkan pesan di baris status (merah jika error).</summary>
    public static void Pesan(this TextBlock status, string teks, bool error = false)
    {
        status.Text = teks;
        status.Foreground = error ? Tema.Merah : Tema.Redup;
        status.FontWeight = error ? FontWeights.SemiBold : FontWeights.Normal;
    }

    /// <summary>
    /// Jalankan aksi async dengan penanganan error: AturanBisnisException ditampilkan apa adanya,
    /// error lain ditampilkan dengan pesan teknisnya.
    /// </summary>
    public static async Task<bool> AmanAsync(Func<Task> aksi, TextBlock? status = null, Window? pemilik = null, string? sukses = null)
    {
        Mouse.OverrideCursor = Cursors.Wait;
        try
        {
            await aksi();
            if (status is not null && sukses is not null) status.Pesan(sukses);
            return true;
        }
        catch (Exception ex)
        {
            var pesan = ex is AturanBisnisException ? ex.Message : "Terjadi kesalahan: " + ex.Message;
            if (status is not null) status.Pesan(pesan, true);
            else Dialog.Error(pemilik, pesan);
            return false;
        }
        finally { Mouse.OverrideCursor = null; }
    }
}

/// <summary>
/// Baca appsettings.json, lalu appsettings.Local.json (password asli, dibuat skrip pemasangan, tidak di-commit).
/// Argumen "--pusat" menambah appsettings.PusatLokal.json: Back Office mode PUSAT di server toko selama masa uji tanpa VPS.
/// </summary>
public static class Konfigurasi
{
    public static IConfigurationRoot Muat()
    {
        var b = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: false)
            .AddJsonFile("appsettings.Local.json", optional: true);
        if (Environment.GetCommandLineArgs().Any(a => string.Equals(a, "--pusat", StringComparison.OrdinalIgnoreCase)))
            b.AddJsonFile("appsettings.PusatLokal.json", optional: false);
        return b.Build();
    }
}

public sealed class PengaturanPrinter
{
    public string NamaPrinterStruk { get; set; } = "";
    public bool Kertas80mm { get; set; } = true;
    public bool BukaLaci { get; set; } = true;
    /// <summary>Printer faktur / surat jalan. Jika DotMatrix = true dikirim RAW (teks), selain itu lewat driver Windows.</summary>
    public string NamaPrinterFaktur { get; set; } = "";
    public bool FakturDotMatrix { get; set; } = true;
}
