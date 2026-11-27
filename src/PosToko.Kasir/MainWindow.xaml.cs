using System.Windows;
using System.Windows.Input;
using PosToko.Kasir.ViewModels;

namespace PosToko.Kasir;

/// <summary>
/// Layar penjualan. Kode di sini HANYA meneruskan tombol keyboard ke ViewModel.
/// Logika kasir ada di ViewModels/PenjualanViewModel.cs.
/// </summary>
public partial class MainWindow : Window
{
    private readonly PenjualanViewModel _vm;

    public MainWindow(PenjualanViewModel vm)
    {
        InitializeComponent();
        DataContext = _vm = vm;
        Loaded += (_, _) => KolomScan.Focus();
    }

    // Semua shortcut kasir. Kursor selalu dikembalikan ke kolom scan.
    private async void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.F2: Cari_Click(this, e); break;
            case Key.F3: _vm.UbahQty(); break;
            case Key.F9: _vm.GantiSatuan(); break;
            case Key.Delete: _vm.HapusBaris(); break;
            case Key.F12: await BayarAsync(); break;
            case Key.Up: Pindah(-1); break;
            case Key.Down: Pindah(+1); break;
            default: return;
        }
        e.Handled = true;
        KolomScan.Focus();
    }

    private void KolomScan_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) { _vm.Scan(); e.Handled = true; }
    }

    private void Pindah(int arah)
    {
        if (_vm.Baris.Count == 0) return;
        var idx = _vm.Dipilih is null ? _vm.Baris.Count : _vm.Baris.IndexOf(_vm.Dipilih);
        idx = Math.Clamp(idx + arah, 0, _vm.Baris.Count - 1);
        _vm.Dipilih = _vm.Baris[idx];
    }

    private void Cari_Click(object sender, RoutedEventArgs e) =>
        MessageBox.Show("Layar Cari Barang (F2) belum dibuat di kerangka ini.\nLihat mockup 'Kasir — Cari Barang'.", "Kasir");
    private void Qty_Click(object sender, RoutedEventArgs e) { _vm.UbahQty(); KolomScan.Focus(); }
    private void Satuan_Click(object sender, RoutedEventArgs e) { _vm.GantiSatuan(); KolomScan.Focus(); }
    private void Hapus_Click(object sender, RoutedEventArgs e) { _vm.HapusBaris(); KolomScan.Focus(); }
    private async void Bayar_Click(object sender, RoutedEventArgs e) => await BayarAsync();

    private async Task BayarAsync()
    {
        if (_vm.Baris.Count == 0) return;
        var w = new BayarWindow(_vm.Total) { Owner = this };
        if (w.ShowDialog() == true) await _vm.SelesaikanAsync(w.Pembayaran);
        KolomScan.Focus();
    }
}
