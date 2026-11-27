using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using PosToko.Core;
using PosToko.Core.Services;
using PosToko.Data;

namespace PosToko.BackOffice.Halaman;

/// <summary>Satu baris di daftar barang.</summary>
public sealed record BarisBarang(string Kode, string Nama, string Satuan, string Eceran, string GrosirA, string Stok);

/// <summary>
/// Halaman "Barang &amp; Harga" (lihat mockup BO-Barang). Dibuat dengan kode C# saja (tanpa XAML)
/// supaya mudah dibaca dari atas ke bawah.
/// Langkah berikutnya: klik baris -> buka form ubah satuan & harga (mockup BO-BarangForm).
/// </summary>
public sealed class BarangHalaman : UserControl
{
    private readonly TextBox _cari = new() { Width = 300, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(8, 0, 8, 0) };
    private readonly DataGrid _tabel = new()
    {
        AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column,
        GridLinesVisibility = DataGridGridLinesVisibility.Horizontal, RowHeight = 32, CanUserAddRows = false,
    };
    private readonly TextBlock _info = new() { Margin = new Thickness(0, 8, 0, 0) };
    private readonly BarangRepository _repo = new(App.Db);

    public BarangHalaman()
    {
        void Kolom(string judul, string prop, double lebar) =>
            _tabel.Columns.Add(new DataGridTextColumn
            {
                Header = judul, Binding = new Binding(prop),
                Width = lebar > 0 ? new DataGridLength(lebar) : new DataGridLength(1, DataGridLengthUnitType.Star),
            });
        Kolom("KODE", nameof(BarisBarang.Kode), 120);
        Kolom("NAMA BARANG", nameof(BarisBarang.Nama), 0);
        Kolom("SATUAN", nameof(BarisBarang.Satuan), 130);
        Kolom("ECERAN /SAT. DASAR", nameof(BarisBarang.Eceran), 130);
        Kolom("GROSIR A", nameof(BarisBarang.GrosirA), 100);
        Kolom("STOK PER CABANG", nameof(BarisBarang.Stok), 260);

        var tombol = new Button { Content = "Cari", Width = 80, Height = 30, Margin = new Thickness(8, 0, 0, 0) };
        tombol.Click += async (_, _) => await MuatAsync();
        _cari.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await MuatAsync(); };

        var atas = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 10) };
        atas.Children.Add(new TextBlock { Text = "Barang & Harga", FontSize = 20, FontWeight = FontWeights.Bold, Width = 260 });
        atas.Children.Add(_cari);
        atas.Children.Add(tombol);

        var tata = new DockPanel();
        DockPanel.SetDock(atas, Dock.Top);
        DockPanel.SetDock(_info, Dock.Bottom);
        tata.Children.Add(atas);
        tata.Children.Add(_info);
        tata.Children.Add(_tabel);
        Content = tata;

        Loaded += async (_, _) => await MuatAsync();
    }

    private async Task MuatAsync()
    {
        try
        {
            var cabang = App.CabangHargaId;
            var daftar = await _repo.CariAsync(_cari.Text, cabang, 200);
            var stok = await _repo.StokPerCabangAsync(daftar.Select(b => b.Id));
            _tabel.ItemsSource = daftar.Select(b => new BarisBarang(
                b.Kode, b.Nama,
                string.Join(" · ", b.SatuanJual.Select(s => s.Satuan)),
                Format.Angka(PenentuHarga.Tentukan(b, b.SatuanDasar, "ECER", cabang, 1) ?? 0),
                Format.Angka(PenentuHarga.Tentukan(b, b.SatuanDasar, "GROSIR_A", cabang, 1) ?? 0),
                stok.GetValueOrDefault(b.Id, "—"))).ToList();
            _info.Text = $"{daftar.Count} barang ditampilkan.";
        }
        catch (Exception ex)
        {
            _info.Text = "Gagal memuat: " + ex.Message;
        }
    }
}

/// <summary>Penanda untuk menu yang belum dibuat.</summary>
public sealed class BelumDibuat : UserControl
{
    public BelumDibuat(string nama)
    {
        Content = new TextBlock
        {
            Text = $"Halaman \"{nama}\" belum dibuat.\nTampilan & alurnya ada di mockup canvas (halaman Aplikasi Back Office).",
            FontSize = 16, Foreground = System.Windows.Media.Brushes.DimGray, Margin = new Thickness(0, 20, 0, 0),
        };
    }
}
