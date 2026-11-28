using System.Collections;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Data;
using PosToko.Ui;

namespace PosToko.BackOffice.Halaman;

/// <summary>Dasar semua halaman: konteks, baris status, jalankan aksi dengan aman.</summary>
public abstract class HalamanDasar : UserControl
{
    protected readonly KonteksBo K;
    protected readonly TextBlock Status = Rakit.Teks("", 12.5, warna: Tema.Redup);

    protected HalamanDasar(KonteksBo k)
    {
        K = k;
        Loaded += async (_, _) => { k.CabangBerubah += SaatCabangBerubah; await Aman(MuatAsync); };
        Unloaded += (_, _) => k.CabangBerubah -= SaatCabangBerubah;
    }

    private async void SaatCabangBerubah() => await Aman(MuatAsync);

    protected Window? Jendela => Window.GetWindow(this);
    protected virtual Task MuatAsync() => Task.CompletedTask;
    protected Task<bool> Aman(Func<Task> aksi, string? sukses = null) => Rakit.AmanAsync(aksi, Status, null, sukses);

    /// <summary>Kode cabang untuk ditampilkan.</summary>
    protected string NamaCabang(Guid? id) => id is null ? "Semua cabang" : K.Cabang.FirstOrDefault(c => c.Id == id)?.Nama ?? "?";

    /// <summary>Pusat yang sedang melihat "Semua cabang" diminta memilih satu cabang untuk aksi tertentu.</summary>
    protected Guid CabangWajib()
    {
        if (K.FilterCabang is { } id) return id;
        throw new AturanBisnisException("Pilih satu cabang dulu di bar atas (Cabang: ...)");
    }
}

/// <summary>Baris dasar dengan pemberitahuan perubahan (untuk tabel yang bisa diisi).</summary>
public abstract class BarisVm : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Ubah([CallerMemberName] string? nama = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nama));
    protected void UbahSemua() => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));
    public void Segarkan() => UbahSemua();
}

public static class Bantu
{
    /// <summary>Kolom pilihan (ComboBox) di DataGrid, mis. satuan per baris (KLG / CRT / DZ).</summary>
    public static void KolomPilihan(this DataGrid g, string judul, string nilai, string daftar, double lebar = 100)
    {
        var f = new FrameworkElementFactory(typeof(ComboBox));
        f.SetBinding(ItemsControl.ItemsSourceProperty, new Binding(daftar));
        f.SetBinding(System.Windows.Controls.Primitives.Selector.SelectedItemProperty,
            new Binding(nilai) { Mode = BindingMode.TwoWay, UpdateSourceTrigger = UpdateSourceTrigger.PropertyChanged });
        f.SetValue(FrameworkElement.MarginProperty, new Thickness(2));
        g.Columns.Add(new DataGridTemplateColumn
        {
            Header = judul.ToUpperInvariant(), Width = new DataGridLength(lebar), CellTemplate = new DataTemplate { VisualTree = f },
        });
    }

    /// <summary>Cari barang dari kode / barcode / nama. Jika lebih dari satu cocok, tampilkan daftar pilihan.</summary>
    public static async Task<(Barang Barang, string Satuan)?> CariBarangAsync(Window? w, KonteksBo k, Guid cabangHarga, string teks)
    {
        teks = teks.Trim();
        if (teks.Length == 0) return null;
        var hasil = await new BarangRepository(k.Db).CariAsync(teks, cabangHarga, 60);
        var persis = hasil.FirstOrDefault(b => string.Equals(b.Kode, teks, StringComparison.OrdinalIgnoreCase));
        if (persis is not null) return (persis, persis.SatuanDasar);
        var lewatBarcode = hasil.Select(b => (b, s: b.SatuanDariBarcode(teks))).FirstOrDefault(x => x.s is not null);
        if (lewatBarcode.s is not null) return (lewatBarcode.b, lewatBarcode.s.Satuan);
        if (hasil.Count == 0) throw new AturanBisnisException($"Barang '{teks}' tidak ditemukan");
        if (hasil.Count == 1) return (hasil[0], hasil[0].SatuanDasar);
        var pilih = Dialog.Pilih(w, "Pilih Barang", hasil, b => $"{b.Kode,-14} {b.Nama}");
        return pilih is null ? null : (pilih, pilih.SatuanDasar);
    }

    /// <summary>Simpan isi tabel ke file CSV (titik koma, bisa dibuka Excel).</summary>
    public static void EksporCsv(Window? w, string namaFile, DataGrid g)
    {
        if (g.ItemsSource is not IEnumerable isi) return;
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = namaFile + ".csv", Filter = "CSV (Excel)|*.csv" };
        if (dlg.ShowDialog(w) != true) return;
        var sb = new StringBuilder();
        var kolom = g.Columns.OfType<DataGridBoundColumn>().ToList();
        sb.AppendLine(string.Join(';', kolom.Select(c => c.Header?.ToString())));
        foreach (var baris in isi)
        {
            var nilai = kolom.Select(c =>
            {
                var path = (c.Binding as Binding)?.Path.Path;
                var v = path is null ? null : baris?.GetType().GetProperty(path)?.GetValue(baris);
                var s = v switch { decimal d => d.ToString(Format.Indonesia), DateTime t => t.ToString("dd-MM-yyyy HH:mm"), _ => v?.ToString() ?? "" };
                return s.Contains(';') || s.Contains('"') ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
            });
            sb.AppendLine(string.Join(';', nilai));
        }
        File.WriteAllText(dlg.FileName, sb.ToString(), new UTF8Encoding(true));
        Dialog.Info(w, "Tersimpan: " + dlg.FileName);
    }

    public static DockPanel Tumpuk(UIElement atas, UIElement isi, UIElement? bawah = null)
    {
        var d = new DockPanel();
        DockPanel.SetDock(atas, Dock.Top);
        d.Children.Add(atas);
        if (bawah is not null) { DockPanel.SetDock(bawah, Dock.Bottom); d.Children.Add(bawah); }
        d.Children.Add(isi);
        return d;
    }

    /// <summary>Dua kolom: kiri (lebar tetap) dan kanan (sisa).</summary>
    public static Grid DuaKolom(UIElement kiri, UIElement kanan, double lebarKiri = 420)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(lebarKiri) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(kanan, 2);
        g.Children.Add(kiri); g.Children.Add(kanan);
        return g;
    }

    /// <summary>Baris "label ...... nilai" untuk ringkasan.</summary>
    public static DockPanel Ringkas(string label, string nilai, bool tebal = false, System.Windows.Media.Brush? warna = null)
    {
        var d = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
        var n = new TextBlock { Text = nilai, FontFamily = Tema.Mono, FontWeight = tebal ? FontWeights.Bold : FontWeights.Normal, Foreground = warna ?? Tema.Navy };
        DockPanel.SetDock(n, Dock.Right);
        d.Children.Add(n);
        d.Children.Add(Rakit.Teks(label, 13, tebal));
        return d;
    }
}
