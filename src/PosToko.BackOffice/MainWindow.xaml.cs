using System.Windows;
using System.Windows.Controls;
using PosToko.BackOffice.Halaman;

namespace PosToko.BackOffice;

/// <summary>
/// Kerangka back office: menu samping + area isi. Setiap menu membuka satu UserControl di folder Halaman.
/// Halaman yang sudah dibuat di kerangka ini: Barang & Harga. Yang lain menampilkan penanda "belum dibuat".
/// </summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        TeksStatus.Text = "● Tersambung";
        Isi.Content = new BarangHalaman();   // halaman awal
    }

    private void Menu_Checked(object sender, RoutedEventArgs e)
    {
        if (Isi is null) return;   // terpanggil saat XAML dimuat
        var tag = (string)((RadioButton)sender).Tag;
        Isi.Content = tag switch
        {
            "Barang" => new BarangHalaman(),
            _ => new BelumDibuat(tag),
        };
    }
}
