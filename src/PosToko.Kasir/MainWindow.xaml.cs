using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Data;
using PosToko.Kasir.ViewModels;
using PosToko.Ui;

namespace PosToko.Kasir;

/// <summary>
/// Layar penjualan. Kode di sini HANYA meneruskan tombol keyboard ke ViewModel dan membuka jendela lain.
/// Logika kasir ada di ViewModels/PenjualanViewModel.cs.
/// </summary>
public partial class MainWindow : Window
{
    private readonly PenjualanViewModel _vm;
    private readonly DispatcherTimer _jam = new() { Interval = TimeSpan.FromSeconds(20) };
    private bool _sibuk;

    /// <summary>true = kasir menutup shift (kembali ke layar login).</summary>
    public bool ShiftDitutup { get; private set; }
    public bool KeluarSaja { get; private set; }

    public MainWindow(PenjualanViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Title = "Kasir — " + vm.Konteks.Toko.NamaCabang;
        foreach (var t in new[] { "7", "8", "9", "4", "5", "6", "1", "2", "3", "0", "00", "⌫" })
        {
            var b = new Button { Content = t, Height = 48, FontSize = 18, Margin = new Thickness(3), Focusable = false, Background = System.Windows.Media.Brushes.White };
            b.Click += (_, _) =>
            {
                vm.Input = t == "⌫" ? (vm.Input.Length > 0 ? vm.Input[..^1] : "") : vm.Input + t;
                Fokus();
            };
            Keypad.Children.Add(b);
        }
        _jam.Tick += (_, _) => vm.Jam = DateTime.Now.ToString("ddd, dd MMM yyyy HH:mm", Format.Indonesia);
        vm.Jam = DateTime.Now.ToString("ddd, dd MMM yyyy HH:mm", Format.Indonesia);
        _jam.Start();
        Loaded += (_, _) => Fokus();
        Closing += (_, e) =>
        {
            if (ShiftDitutup || KeluarSaja) return;
            if (_vm.Baris.Count > 0 && !Dialog.Tanya(this, "Nota yang sedang berjalan belum dibayar dan akan hilang. Keluar dari kasir?\n(Shift tetap terbuka.)"))
                e.Cancel = true;
            else KeluarSaja = true;
        };
    }

    private void Fokus() { KolomScan.Focus(); KolomScan.CaretIndex = KolomScan.Text.Length; }

    // Semua shortcut kasir. Kursor selalu dikembalikan ke kolom scan.
    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_sibuk) { e.Handled = true; return; }
        var ctrl = Keyboard.Modifiers == ModifierKeys.Control;
        switch (e.Key)
        {
            case Key.F2: await CariAsync(); break;
            case Key.F3: _vm.UbahQty(); break;
            case Key.F4: await DiskonAsync(); break;
            case Key.F5: await TundaAsync(); break;
            case Key.F6: await PanggilAsync(); break;
            case Key.F7: await PelangganAsync(); break;
            case Key.F8: Retur(); break;
            case Key.F9: _vm.GantiSatuan(); break;
            case Key.F11: TutupShift(); break;
            case Key.F12: await BayarAsync(); break;
            case Key.Delete: await HapusAsync(); break;
            case Key.Up: Pindah(-1); break;
            case Key.Down: Pindah(+1); break;
            case Key.Escape: _vm.Input = ""; break;
            case Key.P when ctrl: await CetakUlangAsync(); break;
            case Key.K when ctrl: await KasLaciDialog.TampilAsync(this, _vm.Konteks, _vm.Sesi); break;
            case Key.L when ctrl: BukaLaci(); break;
            default: return;
        }
        e.Handled = true;
        Fokus();
    }

    private async void KolomScan_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        e.Handled = true;
        if (_vm.Input.Trim().Length == 0 && _vm.Baris.Count > 0) { await BayarAsync(); return; }  // Enter kosong = bayar
        await _vm.ScanAsync();
    }

    private void Pindah(int arah)
    {
        if (_vm.Baris.Count == 0) return;
        var idx = _vm.Dipilih is null ? _vm.Baris.Count : _vm.Baris.IndexOf(_vm.Dipilih);
        idx = Math.Clamp(idx + arah, 0, _vm.Baris.Count - 1);
        _vm.Dipilih = _vm.Baris[idx];
        Tabel.ScrollIntoView(_vm.Dipilih);
    }

    private async Task Sibuk(Func<Task> aksi)
    {
        _sibuk = true;
        try { await aksi(); }
        catch (AturanBisnisException ex) { _vm.Error(ex.Message); }
        catch (Exception ex) { _vm.Error("Kesalahan: " + ex.Message); }
        finally { _sibuk = false; Fokus(); }
    }

    private async Task CariAsync()
    {
        var w = new CariWindow(this, _vm, _vm.Input.Trim());
        if (w.ShowDialog() == true && w.Hasil is { } h)
        {
            _vm.Input = "";
            await Sibuk(() => _vm.TambahAsync(h.Barang, h.Satuan, h.Qty));
        }
    }

    private async Task DiskonAsync()
    {
        if (_vm.BarisAktif is not { } baris) { _vm.Error("Pilih baris dulu (↑/↓)"); return; }
        var teks = _vm.Input.Trim().Length > 0 ? _vm.Input.Trim()
                 : Dialog.Input(this, "Diskon (F4)", $"Diskon untuk {baris.Nama}: rupiah (5000), persen (10%), atau bertingkat (3%+1%)");
        if (teks is null) return;
        var (boleh, spv) = await Izinkan.CekAsync(this, _vm.Konteks, _vm.Sesi.Kasir, Izin.KasirDiskon, "Diskon manual");
        if (!boleh) return;
        _vm.BeriDiskon(baris, teks, spv);
        _vm.Input = "";
    }

    private async Task HapusAsync()
    {
        if (_vm.Dipilih is not { } baris) { _vm.Error("Pilih baris yang mau dihapus (↑/↓)"); return; }
        var (boleh, spv) = await Izinkan.CekAsync(this, _vm.Konteks, _vm.Sesi.Kasir, Izin.KasirHapusItem, "Hapus item");
        if (boleh) _vm.HapusBaris(baris, spv);
    }

    private async Task TundaAsync()
    {
        if (_vm.Baris.Count == 0) { _vm.Error("Nota kosong"); return; }
        var label = Dialog.Input(this, "Tunda Nota (F5)", "Tanda pengenal pembeli (boleh kosong), mis. \"Bpk. topi merah\"");
        if (label is null) return;
        await Sibuk(() => _vm.TundaAsync(label.Length == 0 ? null : label));
    }

    private async Task PanggilAsync()
    {
        await Sibuk(async () =>
        {
            var daftar = await new TundaRepository(_vm.Konteks.Db, _vm.Konteks.Toko).DaftarAsync();
            if (daftar.Count == 0) { _vm.Info("Tidak ada nota tunda."); return; }
            var pilih = Dialog.Pilih(this, "Panggil Nota Tunda (F6)", daftar,
                t => $"{t.Jam}  {t.Label ?? t.Pelanggan,-24}  {t.JumlahBaris} baris  {t.TotalTeks}  ({t.Kasir})");
            if (pilih is not null) await _vm.PanggilAsync(pilih);
        });
    }

    private async Task PelangganAsync()
    {
        var p = await PilihPelangganDialog.TampilAsync(this, _vm.Konteks, _vm.Sesi.Kasir);
        if (p is null) return;
        _vm.PilihPelanggan(p.Id == Guid.Empty ? null : p);
    }

    private void Retur()
    {
        if (_vm.Baris.Count > 0) { _vm.Error("Selesaikan / tunda dulu nota yang sedang berjalan sebelum retur"); return; }
        new ReturWindow(this, _vm.Konteks, _vm.Sesi).ShowDialog();
    }

    private void TutupShift()
    {
        if (_vm.Baris.Count > 0) { _vm.Error("Masih ada nota berjalan. Bayar atau tunda (F5) dulu."); return; }
        var w = new TutupShiftWindow(this, _vm.Konteks, _vm.Sesi);
        if (w.ShowDialog() == true && w.Ditutup) { ShiftDitutup = true; Close(); }
    }

    private async Task BayarAsync()
    {
        if (_vm.Baris.Count == 0) return;
        while (true)
        {
            var w = new BayarWindow(this, _vm.Total, "nota baru", _vm.Pelanggan, _vm.Nota.PelangganId is not null, _vm.Konteks.Printer.BukaLaci, _vm.DiskonNota);
            var hasil = w.ShowDialog();
            if (w.MintaDiskon) { await DiskonNotaAsync(); continue; }   // F7 di layar bayar -> isi diskon -> layar bayar dibuka lagi
            if (hasil != true) return;
            await Sibuk(() => _vm.SelesaikanAsync(w.Pembayaran, w.CaraBayar, w.CetakStruk, w.BukaLaci));
            return;
        }
    }

    private async Task DiskonNotaAsync()
    {
        var teks = Dialog.Input(this, "Diskon Nota (F7)",
            $"Diskon untuk seluruh belanja: rupiah (10000), persen (5%), atau bertingkat (3%+1%). Kosong / 0 = tanpa diskon",
            _vm.DiskonNota > 0 ? Format.Angka(_vm.DiskonNota) : "");
        if (teks is null) return;
        var (boleh, spv) = await Izinkan.CekAsync(this, _vm.Konteks, _vm.Sesi.Kasir, Izin.KasirDiskon, "Diskon nota");
        if (!boleh) return;
        _vm.BeriDiskonNota(teks, spv);
    }

    private async Task CetakUlangAsync()
    {
        await Sibuk(async () =>
        {
            var no = Dialog.Input(this, "Cetak Ulang Struk", "Nomor nota (kosongkan = nota terakhir)");
            if (no is null) return;
            Guid id;
            if (no.Length == 0)
                id = _vm.NotaTerakhirId ?? throw new AturanBisnisException("Belum ada nota di sesi ini. Ketik nomornya.");
            else
                id = (await new PenjualanRepository(_vm.Konteks.Db, _vm.Konteks.Toko).AmbilAsync(null, no))?.Id
                     ?? throw new AturanBisnisException($"Nota {no} tidak ditemukan");
            await _vm.CetakUlangAsync(id);
        });
    }

    private void BukaLaci()
    {
        var gagal = _vm.CetakStruk(new DokumenJual(), cetak: false, laci: true, salinan: false);
        if (gagal is not null) _vm.Error("Laci gagal dibuka: " + gagal);
        else _ = new LogRepository(_vm.Konteks.Db).CatatAsync(_vm.Sesi.Kasir.Id, null, _vm.Konteks.Toko.CabangKode, "BUKA_LACI", null);
    }

    private async void Cari_Click(object sender, RoutedEventArgs e) => await CariAsync();
    private void Qty_Click(object sender, RoutedEventArgs e) { _vm.UbahQty(); Fokus(); }
    private void Satuan_Click(object sender, RoutedEventArgs e) { _vm.GantiSatuan(); Fokus(); }
    private async void Diskon_Click(object sender, RoutedEventArgs e) { await DiskonAsync(); Fokus(); }
    private async void Tunda_Click(object sender, RoutedEventArgs e) => await TundaAsync();
    private async void Panggil_Click(object sender, RoutedEventArgs e) => await PanggilAsync();
    private async void Pelanggan_Click(object sender, RoutedEventArgs e) { await PelangganAsync(); Fokus(); }
    private void Retur_Click(object sender, RoutedEventArgs e) { Retur(); Fokus(); }
    private async void Hapus_Click(object sender, RoutedEventArgs e) { await HapusAsync(); Fokus(); }
    private void TutupShift_Click(object sender, RoutedEventArgs e) => TutupShift();
    private async void Bayar_Click(object sender, RoutedEventArgs e) => await BayarAsync();
}
