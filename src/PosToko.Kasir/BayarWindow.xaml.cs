using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PosToko.Core;
using PosToko.Core.Models;

namespace PosToko.Kasir;

/// <summary>
/// Layar bayar sederhana: satu cara bayar per nota.
/// Langkah berikutnya (sesuai mockup): beberapa cara bayar sekaligus + tombol nominal cepat.
/// </summary>
public partial class BayarWindow : Window
{
    private readonly decimal _total;
    public List<Pembayaran> Pembayaran { get; } = new();

    public BayarWindow(decimal total)
    {
        InitializeComponent();
        _total = total;
        TeksTotal.Text = Format.Rupiah(total);
        Loaded += (_, _) => KolomBayar.Focus();
        Hitung(this, null!);
    }

    private string Metode => ((ComboBoxItem)PilihMetode.SelectedItem).Content.ToString()!;

    private decimal Dibayar()
    {
        var angka = new string(KolomBayar.Text.Where(char.IsDigit).ToArray());
        return angka.Length == 0 ? _total : decimal.Parse(angka);   // kosong = uang pas
    }

    private void Hitung(object sender, RoutedEventArgs e)
    {
        if (TeksKembali is null) return;
        try
        {
            TeksKembali.Text = Format.Rupiah(HitungBayar.Kembalian(_total, [new Pembayaran(Metode, Dibayar())]));
        }
        catch (AturanBisnisException ex) { TeksKembali.Text = ex.Message; }
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var idx = e.Key switch { Key.F1 => 0, Key.F2 => 1, Key.F3 => 2, Key.F4 => 3, Key.F5 => 4, _ => -1 };
        if (idx >= 0) { PilihMetode.SelectedIndex = idx; e.Handled = true; }
        else if (e.Key == Key.Enter) { Selesai_Click(this, e); e.Handled = true; }
        else if (e.Key == Key.Escape) { DialogResult = false; }
    }

    private void Selesai_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var bayar = new Pembayaran(Metode, Dibayar());
            HitungBayar.Kembalian(_total, [bayar]);   // validasi: lempar error jika kurang
            Pembayaran.Add(bayar);
            DialogResult = true;
        }
        catch (AturanBisnisException ex) { MessageBox.Show(ex.Message, "Pembayaran"); }
    }
}
