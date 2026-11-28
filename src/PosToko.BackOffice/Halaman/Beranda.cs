using System.Windows;
using System.Windows.Controls;
using PosToko.Core;
using PosToko.Data;
using PosToko.Ui;

namespace PosToko.BackOffice.Halaman;

/// <summary>Beranda (mockup BO-Beranda). Toko: tanpa laba &amp; hutang.</summary>
public sealed class BerandaHalaman : HalamanDasar
{
    private readonly WrapPanel _angka = new();
    private readonly DataGrid _perCabang = Rakit.Tabel();
    private readonly DataGrid _menipis = Rakit.Tabel();
    private readonly DataGrid _jatuhTempo = Rakit.Tabel();
    private readonly DataGrid _aktivitas = Rakit.Tabel();

    public BerandaHalaman(KonteksBo k) : base(k)
    {
        var jam = DateTime.Now.Hour;
        var salam = jam < 11 ? "pagi" : jam < 15 ? "siang" : jam < 18 ? "sore" : "malam";
        var atas = new StackPanel();
        atas.Children.Add(Rakit.Teks(DateTime.Today.ToString("dddd, dd MMMM yyyy", Format.Indonesia), 12, warna: Tema.Redup));
        atas.Children.Add(Rakit.Judul($"Selamat {salam}, {k.Pengguna.Nama}", 22));

        _perCabang.Kolom("Cabang", nameof(LaporanRepository.PerCabang.Cabang));
        _perCabang.Kolom("Nota", nameof(LaporanRepository.PerCabang.Nota), 60, true);
        _perCabang.Kolom("Omzet", nameof(LaporanRepository.PerCabang.OmzetTeks), 130, true);
        _perCabang.Kolom("Data terakhir masuk", nameof(LaporanRepository.PerCabang.DataTerakhirTeks), 150);
        _menipis.Kolom("Barang", nameof(LaporanRepository.StokMenipis.Nama));
        _menipis.Kolom("Cabang", nameof(LaporanRepository.StokMenipis.Cabang), 70);
        _menipis.Kolom("Sisa", nameof(LaporanRepository.StokMenipis.Sisa), 120, true);
        _jatuhTempo.Kolom("Nama", nameof(LaporanRepository.JatuhTempo.Nama));
        _jatuhTempo.Kolom("Jenis", nameof(LaporanRepository.JatuhTempo.Jenis), 80);
        _jatuhTempo.Kolom("No", nameof(LaporanRepository.JatuhTempo.No), 150);
        _jatuhTempo.Kolom("Tgl", nameof(LaporanRepository.JatuhTempo.Tgl), 70);
        _jatuhTempo.Kolom("Sisa", nameof(LaporanRepository.JatuhTempo.SisaTeks), 110, true);
        _aktivitas.Kolom("Jam", nameof(LogRepository.Baris.Jam), 90);
        _aktivitas.Kolom("User", nameof(LogRepository.Baris.User), 110);
        _aktivitas.Kolom("Cab", nameof(LogRepository.Baris.Cabang), 50);
        _aktivitas.Kolom("Aktivitas", nameof(LogRepository.Baris.Teks));
        foreach (var g in new[] { _perCabang, _menipis, _jatuhTempo, _aktivitas }) g.MaxHeight = 260;

        var aksi = new WrapPanel();
        void Aksi(string teks, string menu) => aksi.Children.Add(Rakit.Tombol(teks, () => (Jendela as MainWindow)?.BukaMenu(menu)));
        if (!k.ModePusat) { Aksi("+ Faktur Penjualan  F3", "Faktur Penjualan"); Aksi("+ Penerimaan Barang  F4", "Penerimaan Barang"); }
        Aksi("+ Mutasi Antar Cabang", "Mutasi Antar Cabang");
        if (k.ModePusat) { Aksi("+ Barang Baru", "Barang & Harga"); Aksi("+ PO ke Supplier", "Pesanan Beli (PO)"); }
        Aksi("Terima Pembayaran", "Pelanggan & Piutang");
        Aksi("Laporan  F9", "Laporan");

        var kiri = new StackPanel();
        kiri.Children.Add(_angka);
        kiri.Children.Add(Rakit.Kartu(Bungkus("Aksi cepat", aksi)));
        if (k.ModePusat) kiri.Children.Add(Rakit.Kartu(Bungkus("Per cabang hari ini", _perCabang)));
        kiri.Children.Add(Rakit.Kartu(Bungkus("Stok menipis", _menipis)));
        var kanan = new StackPanel();
        kanan.Children.Add(Rakit.Kartu(Bungkus("Jatuh tempo minggu ini", _jatuhTempo)));
        kanan.Children.Add(Rakit.Kartu(Bungkus("Aktivitas terakhir", _aktivitas)));

        var isi = new Grid();
        isi.ColumnDefinitions.Add(new ColumnDefinition());
        isi.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        isi.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumn(kanan, 2);
        isi.Children.Add(kiri); isi.Children.Add(kanan);
        var sv = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = isi };
        Content = Bantu.Tumpuk(atas, sv, Status);
    }

    private static StackPanel Bungkus(string judul, UIElement isi)
    {
        var sp = new StackPanel();
        sp.Children.Add(Rakit.Judul(judul, 15));
        sp.Children.Add(isi);
        return sp;
    }

    protected override async Task MuatAsync()
    {
        var lap = new LaporanRepository(K.Db);
        var c = K.FilterCabang;
        var r = await lap.RingkasHariIniAsync(c, K.BolehLihatHpp);
        _angka.Children.Clear();
        _angka.Children.Add(Rakit.KartuAngka("Omzet hari ini", Format.Rupiah(r.Omzet), $"{r.JumlahNota} nota · {NamaCabang(c)}"));
        if (K.BolehLihatHpp) _angka.Children.Add(Rakit.KartuAngka("Laba kotor hari ini", Format.Rupiah(r.LabaKotor), "Dari HPP rata-rata", Tema.Hijau));
        _angka.Children.Add(Rakit.KartuAngka("Piutang berjalan", Format.Rupiah(r.Piutang), $"{r.PiutangJatuhTempoMingguIni} jatuh tempo minggu ini"));
        if (K.ModePusat) _angka.Children.Add(Rakit.KartuAngka("Hutang supplier", Format.Rupiah(r.Hutang), $"{r.HutangJatuhTempoMingguIni} jatuh tempo minggu ini", Tema.Merah));
        if (K.ModePusat) _perCabang.ItemsSource = await lap.PerCabangHariIniAsync();
        _menipis.ItemsSource = await lap.StokMenipisAsync(c);
        _jatuhTempo.ItemsSource = await lap.JatuhTempoMingguIniAsync(c, K.ModePusat);
        _aktivitas.ItemsSource = await new LogRepository(K.Db).TerakhirAsync(c, 30);
        Status.Pesan("Diperbarui " + DateTime.Now.ToString("HH:mm"));
    }
}
