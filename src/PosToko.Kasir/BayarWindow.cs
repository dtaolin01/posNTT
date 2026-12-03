using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Ui;

namespace PosToko.Kasir;

/// <summary>
/// Layar Pembayaran (mockup Kasir-Pembayaran): bisa lebih dari satu cara bayar (tunai + QRIS, dst),
/// tombol nominal cepat, dan F6 = kredit/piutang (sisa jadi piutang pelanggan, uang yang dimasukkan = uang muka).
///   F1 Tunai · F2 Debit · F3 Kartu Kredit · F4 QRIS · F5 Transfer · F6 Kredit (piutang) · F7 Diskon nota
///   ketik jumlah + Enter = tambah pembayaran · Enter di kolom kosong = uang pas / selesai
///   Del = hapus pembayaran terakhir · Esc = kembali
/// </summary>
public sealed class BayarWindow : Window
{
    private static readonly (Key Tombol, string Kode, string Nama)[] Metode =
        [(Key.F1, "TUNAI", "Tunai"), (Key.F2, "DEBIT", "Kartu Debit"), (Key.F3, "KREDIT", "Kartu Kredit"),
         (Key.F4, "QRIS", "QRIS"), (Key.F5, "TRANSFER", "Transfer")];

    private readonly decimal _total;
    private readonly bool _bolehPiutang;
    private readonly ObservableCollection<string> _daftarTeks = new();
    private readonly List<Pembayaran> _bayar = new();
    private string _metode = "TUNAI";
    private bool _kredit;

    private readonly TextBox _jumlah = Rakit.Kotak(angka: true);
    private readonly TextBox _ref = Rakit.Kotak();
    private readonly TextBlock _judulJumlah = Rakit.Label("Jumlah dibayar — Tunai");
    private readonly TextBlock _dibayar = Angka();
    private readonly TextBlock _kembali = Angka();
    private readonly TextBlock _labelKembali = Rakit.Label("Kembalian");
    private readonly TextBlock _pesan = Rakit.Teks("", 13, true, Tema.Merah);
    private readonly WrapPanel _cepat = new();
    private readonly StackPanel _tombolMetode = new();
    private readonly CheckBox _cetak = Rakit.Cek("Cetak struk", true);
    private readonly CheckBox _laci = Rakit.Cek("Buka laci uang", true);

    public List<Pembayaran> Pembayaran => _bayar;
    public string CaraBayar => _kredit ? "KREDIT" : "TUNAI";
    public bool CetakStruk => _cetak.IsChecked == true;
    public bool BukaLaci => _laci.IsChecked == true;
    /// <summary>Kasir menekan F7: tutup layar bayar, isi diskon nota, lalu layar bayar dibuka lagi dengan total baru.</summary>
    public bool MintaDiskon { get; private set; }

    private static TextBlock Angka() => new() { FontSize = 26, FontWeight = FontWeights.Bold, FontFamily = Tema.Mono, HorizontalAlignment = HorizontalAlignment.Right };

    public BayarWindow(Window pemilik, decimal total, string noNotaBerikut, string pelanggan, bool adaPelanggan, bool bukaLaciDefault, decimal diskonNota = 0)
    {
        _total = total; _bolehPiutang = adaPelanggan;
        Owner = pemilik; Title = "Pembayaran";
        Width = 900; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 14;
        _laci.IsChecked = bukaLaciDefault;
        _jumlah.FontSize = 26; _jumlah.Height = 50; _jumlah.FontFamily = Tema.Mono;

        // --- kiri
        var kiri = new StackPanel();
        kiri.Children.Add(Rakit.Label("Cara bayar (bisa lebih dari satu)"));
        kiri.Children.Add(_tombolMetode);
        kiri.Children.Add(_judulJumlah);
        kiri.Children.Add(_jumlah);
        kiri.Children.Add(Rakit.Label("No. referensi / approval (non-tunai, boleh kosong)"));
        kiri.Children.Add(_ref);
        kiri.Children.Add(Rakit.Label("Nominal cepat"));
        kiri.Children.Add(_cepat);
        kiri.Children.Add(Rakit.Label("Pembayaran dimasukkan (Del = hapus terakhir)"));
        kiri.Children.Add(new ListBox { ItemsSource = _daftarTeks, Height = 110, FontSize = 15, FontFamily = Tema.Mono, Focusable = false });
        var kartuKiri = Rakit.Kartu(kiri, 16);
        kartuKiri.Width = 520; kartuKiri.Margin = new Thickness(0, 0, 14, 0);

        // --- kanan
        var kanan = new StackPanel();
        kanan.Children.Add(Rakit.Label("Pelanggan"));
        kanan.Children.Add(Rakit.Teks(pelanggan, 14, true));
        kanan.Children.Add(Rakit.Label("Total belanja"));
        kanan.Children.Add(new TextBlock { Text = Format.Rupiah(total), FontSize = 34, FontWeight = FontWeights.Bold, FontFamily = Tema.Mono,
                                           Foreground = Tema.Navy, HorizontalAlignment = HorizontalAlignment.Right });
        if (diskonNota > 0)
            kanan.Children.Add(new TextBlock { Text = "sudah dipotong diskon " + Format.Rupiah(diskonNota), Foreground = Tema.Hijau,
                                               FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Right });
        var diskon = Rakit.Tombol(diskonNota > 0 ? "F7  Ubah diskon nota" : "F7  Diskon nota", MintaDiskonNota);
        diskon.HorizontalAlignment = HorizontalAlignment.Stretch; diskon.Focusable = false; diskon.Margin = new Thickness(0, 8, 0, 4);
        kanan.Children.Add(diskon);
        kanan.Children.Add(Rakit.Label("Dibayar")); kanan.Children.Add(_dibayar);
        kanan.Children.Add(_labelKembali); kanan.Children.Add(_kembali);
        kanan.Children.Add(new Border { Height = 10 });
        kanan.Children.Add(_cetak); kanan.Children.Add(_laci);
        var selesai = Rakit.Tombol("Enter   SELESAI", null, utama: true);
        selesai.Height = 56; selesai.FontSize = 18; selesai.HorizontalAlignment = HorizontalAlignment.Stretch; selesai.Margin = new Thickness(0, 12, 0, 6);
        selesai.Background = Tema.Hijau; selesai.BorderBrush = Tema.Hijau; selesai.Focusable = false;
        selesai.Click += (_, _) => Enter();
        kanan.Children.Add(selesai);
        var kembali = Rakit.Tombol("Esc  Kembali", Close);
        kembali.HorizontalAlignment = HorizontalAlignment.Stretch; kembali.Focusable = false;
        kanan.Children.Add(kembali);
        kanan.Children.Add(_pesan);
        var kartuKanan = Rakit.Kartu(kanan, 16);
        kartuKanan.Width = 320;

        var isi = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
        isi.Children.Add(kartuKiri); isi.Children.Add(kartuKanan);
        var d = new DockPanel();
        var atas = new Border { Background = Tema.Navy, Padding = new Thickness(14, 8, 14, 8),
            Child = new TextBlock { Text = "Pembayaran — " + noNotaBerikut, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold } };
        DockPanel.SetDock(atas, Dock.Top);
        d.Children.Add(atas); d.Children.Add(isi);
        Content = d;

        PreviewKeyDown += TombolDitekan;
        Loaded += (_, _) => { Segarkan(); _jumlah.Focus(); };
    }

    private decimal Sisa => HitungBayar.Sisa(_total, _bayar);

    private void MintaDiskonNota() { MintaDiskon = true; Close(); }

    private void Segarkan()
    {
        _tombolMetode.Children.Clear();
        var baris = new WrapPanel();
        foreach (var (tombol, kode, nama) in Metode)
            baris.Children.Add(TombolMetode($"{tombol}  {nama}", !_kredit && _metode == kode || _kredit && _metode == kode, () => PilihMetode(kode)));
        baris.Children.Add(TombolMetode("F6  Kredit (piutang)", _kredit, () => UbahKredit()));
        _tombolMetode.Children.Add(baris);

        _judulJumlah.Text = ("Jumlah dibayar — " + Metode.First(m => m.Kode == _metode).Nama + (_kredit ? " (uang muka)" : "")).ToUpperInvariant();
        _daftarTeks.Clear();
        foreach (var b in _bayar) _daftarTeks.Add($"{Core.Models.Pembayaran.NamaMetode(b.Metode),-14} {Format.Rupiah(b.Jumlah),16}" + (b.Referensi is { } r ? "  " + r : ""));
        var dibayar = _bayar.Sum(b => b.Jumlah);
        _dibayar.Text = Format.Rupiah(dibayar);
        if (_kredit)
        {
            _labelKembali.Text = "SISA JADI PIUTANG";
            _kembali.Text = Format.Rupiah(Math.Max(0, _total - dibayar));
            _kembali.Foreground = Tema.Merah;
        }
        else if (Sisa > 0)
        {
            _labelKembali.Text = "KURANG";
            _kembali.Text = Format.Rupiah(Sisa);
            _kembali.Foreground = Tema.Merah;
        }
        else
        {
            _labelKembali.Text = "KEMBALIAN";
            _kembali.Text = Format.Rupiah(dibayar - _total);
            _kembali.Foreground = Tema.Hijau;
        }

        // nominal cepat: uang pas + pembulatan ke atas pecahan umum
        _cepat.Children.Clear();
        var sisa = _kredit ? 0 : Sisa;
        var usul = new SortedSet<decimal>();
        if (sisa > 0)
        {
            usul.Add(sisa);
            foreach (var p in new decimal[] { 10_000, 50_000, 100_000 }) usul.Add(Math.Ceiling(sisa / p) * p);
        }
        foreach (var n in usul.Take(4))
        {
            var t = Rakit.Tombol(n == sisa ? "Uang Pas" : Format.Angka(n), () => { _jumlah.Text = Format.Angka(n); Tambah(); });
            t.Height = 40; t.Margin = new Thickness(0, 0, 8, 8); t.Focusable = false;
            _cepat.Children.Add(t);
        }
    }

    private static Button TombolMetode(string teks, bool aktif, Action klik)
    {
        var b = Rakit.Tombol(teks, klik, utama: aktif);
        b.Height = 40; b.Margin = new Thickness(0, 0, 8, 8); b.Focusable = false;
        return b;
    }

    private void PilihMetode(string kode) { _metode = kode; Segarkan(); _jumlah.Focus(); }

    private void UbahKredit()
    {
        if (!_kredit && !_bolehPiutang) { _pesan.Text = "Pilih pelanggan dulu (F7 di layar jualan) untuk penjualan kredit."; return; }
        _kredit = !_kredit;
        _pesan.Text = _kredit ? "Kredit: uang yang dimasukkan dihitung uang muka. Sisa jadi piutang." : "";
        Segarkan();
        _jumlah.Focus();
    }

    private bool Tambah()
    {
        _pesan.Text = "";
        if (!Core.Services.Angka.TryParse(_jumlah.Text, out var n) || n <= 0) return false;
        if (_metode != "TUNAI")
        {
            var batas = _kredit ? _total - _bayar.Sum(b => b.Jumlah) : Sisa;
            if (batas <= 0) { _pesan.Text = "Sudah lunas. Non-tunai tidak boleh melebihi total."; return false; }
            if (n > batas) n = batas;   // non-tunai tidak ada kembalian
        }
        _bayar.Add(new Pembayaran(_metode, n, string.IsNullOrWhiteSpace(_ref.Text) ? null : _ref.Text.Trim()));
        _jumlah.Text = ""; _ref.Text = "";
        if (_metode != "TUNAI") _metode = "TUNAI";        // sisa biasanya tunai
        Segarkan();
        return true;
    }

    private void Enter()
    {
        if (_jumlah.Text.Trim().Length > 0) { Tambah(); if (_kredit || Sisa > 0) return; }
        try
        {
            if (_kredit)
            {
                HitungBayar.SisaPiutang(_total, _bayar);
            }
            else
            {
                if (Sisa > 0)
                {
                    if (_metode != "TUNAI") { _pesan.Text = $"Masih kurang {Format.Rupiah(Sisa)}"; return; }
                    _bayar.Add(new Pembayaran("TUNAI", Sisa));        // Enter di kolom kosong = uang pas
                }
                HitungBayar.Kembalian(_total, _bayar);
            }
            DialogResult = true;
        }
        catch (AturanBisnisException ex) { _pesan.Text = ex.Message; Segarkan(); }
    }

    private void TombolDitekan(object sender, KeyEventArgs e)
    {
        var m = Metode.FirstOrDefault(x => x.Tombol == e.Key);
        if (m.Kode is not null) { PilihMetode(m.Kode); e.Handled = true; return; }
        switch (e.Key)
        {
            case Key.F6: UbahKredit(); e.Handled = true; break;
            case Key.F7: MintaDiskonNota(); e.Handled = true; break;
            case Key.Enter: Enter(); e.Handled = true; break;
            case Key.Escape: Close(); e.Handled = true; break;
            case Key.Delete when _bayar.Count > 0 && _jumlah.Text.Length == 0:
                _bayar.RemoveAt(_bayar.Count - 1); Segarkan(); e.Handled = true; break;
        }
    }
}
