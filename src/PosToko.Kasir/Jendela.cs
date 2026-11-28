using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Kasir.ViewModels;
using PosToko.Printing;
using PosToko.Ui;

namespace PosToko.Kasir;

internal static class Gaya
{
    public static Window Jendela(Window pemilik, string judul, double lebar, double tinggi) => new()
    {
        Owner = pemilik, Title = judul, Width = lebar, Height = tinggi, WindowStartupLocation = WindowStartupLocation.CenterOwner,
        Background = Tema.Latar, FontFamily = new FontFamily("Segoe UI"), FontSize = 14, ShowInTaskbar = false,
    };
}

/// <summary>
/// F2 Cari Barang (mockup Kasir-CariBarang): ketik nama/kode, ↑↓ pilih barang, ←→ pilih satuan,
/// ketik angka untuk jumlah, Enter tambah ke nota, Esc tutup.
/// </summary>
public sealed class CariWindow : Window
{
    private sealed class Baris
    {
        public required Barang Barang { get; init; }
        public string Kode => Barang.Kode;
        public string Nama => Barang.Nama;
        public string Harga { get; init; } = "";
        public string Stok { get; set; } = "";
    }

    private readonly PenjualanViewModel _vm;
    private readonly TextBox _cari = Rakit.Kotak();
    private readonly TextBox _qty = Rakit.Kotak("1", 90, true);
    private readonly DataGrid _tabel = Rakit.Tabel();
    private readonly StackPanel _satuan = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _judulSatuan = Rakit.Teks("", 14, true);
    private int _idxSatuan;

    public (Barang Barang, string Satuan, decimal Qty)? Hasil { get; private set; }

    public CariWindow(Window pemilik, PenjualanViewModel vm, string awal)
    {
        _vm = vm;
        var w = this;
        Owner = pemilik; Title = "Cari Barang (F2)"; Width = 1000; Height = 640; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 14; ShowInTaskbar = false;
        _cari.Text = awal; _cari.FontSize = 18; _cari.Height = 40;
        _tabel.RowHeight = 36; _tabel.FontSize = 14;
        _tabel.Kolom("Kode", nameof(Baris.Kode), 130);
        _tabel.Kolom("Nama barang", nameof(Baris.Nama));
        _tabel.Kolom($"Harga {PenjualanViewModel.NamaLevel(vm.Nota.LevelKode)} per satuan", nameof(Baris.Harga), 330);
        _tabel.Kolom("Stok", nameof(Baris.Stok), 120, true);
        _qty.FontSize = 18; _qty.Height = 40;

        var bawah = new StackPanel();
        bawah.Children.Add(_judulSatuan);
        bawah.Children.Add(Rakit.Baris(_satuan, new Border { Width = 20 }, Rakit.Teks("JUMLAH  "), _qty, new Border { Width = 12 },
                                    Rakit.Tombol("Enter · Tambah", Tambah, utama: true)));
        bawah.Children.Add(Rakit.Teks("↑↓ pilih barang · ←→ pilih satuan · ketik angka untuk jumlah · Enter tambah ke nota · Esc tutup", 12, warna: Tema.Redup));
        var d = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(_cari, Dock.Top); DockPanel.SetDock(bawah, Dock.Bottom);
        _cari.Margin = new Thickness(0, 0, 0, 10); bawah.Margin = new Thickness(0, 10, 0, 0);
        d.Children.Add(_cari); d.Children.Add(bawah); d.Children.Add(_tabel);
        Content = d;

        _cari.TextChanged += (_, _) => Cari();
        _tabel.SelectionChanged += async (_, _) => await TampilSatuanAsync();
        PreviewKeyDown += (_, e) =>
        {
            switch (e.Key)
            {
                case Key.Escape: w.Close(); e.Handled = true; break;
                case Key.Enter: Tambah(); e.Handled = true; break;
                case Key.Down: Geser(+1); e.Handled = true; break;
                case Key.Up: Geser(-1); e.Handled = true; break;
                case Key.Left when !_cari.IsKeyboardFocused || _cari.Text.Length == 0: PilihSatuan(_idxSatuan - 1); e.Handled = true; break;
                case Key.Right when !_cari.IsKeyboardFocused || _cari.Text.Length == 0: PilihSatuan(_idxSatuan + 1); e.Handled = true; break;
                case >= Key.D0 and <= Key.D9 or >= Key.NumPad0 and <= Key.NumPad9 when !_cari.IsKeyboardFocused && !_qty.IsKeyboardFocused:
                    _qty.Focus(); _qty.Text = ""; break;
            }
        };
        Loaded += (_, _) => { Cari(); _cari.Focus(); _cari.CaretIndex = _cari.Text.Length; };
    }

    private void Cari()
    {
        var t = _cari.Text.Trim();
        var hasil = _vm.SemuaBarang
            .Where(b => t.Length == 0 || b.Nama.Contains(t, StringComparison.OrdinalIgnoreCase) || b.Kode.Contains(t, StringComparison.OrdinalIgnoreCase)
                        || b.Satuan.Any(s => s.Barcode == t))
            .OrderBy(b => b.Nama).Take(200)
            .Select(b => new Baris
            {
                Barang = b,
                Harga = string.Join("   ", b.SatuanJual.Select(s => $"{s.Satuan} {Format.Angka(PenentuHarga.Tentukan(b, s.Satuan, _vm.Nota.LevelKode, _vm.Konteks.Toko.CabangId, 1) ?? 0)}")),
            }).ToList();
        _tabel.ItemsSource = hasil;
        _tabel.SelectedIndex = hasil.Count > 0 ? 0 : -1;
        _ = IsiStokAsync(hasil);
    }

    private async Task IsiStokAsync(List<Baris> hasil)
    {
        try
        {
            var stok = await new BarangRepository(_vm.Konteks.Db).StokAsync(_vm.Konteks.Toko.GudangId, hasil.Select(h => h.Barang.Id));
            foreach (var h in hasil) h.Stok = KonversiSatuan.Teks(h.Barang, stok.GetValueOrDefault(h.Barang.Id), h.Barang.SatuanDasar);
            _tabel.Items.Refresh();
        }
        catch { /* stok tidak wajib untuk mencari */ }
    }

    private void Geser(int arah)
    {
        if (_tabel.Items.Count == 0) return;
        _tabel.SelectedIndex = Math.Clamp(_tabel.SelectedIndex + arah, 0, _tabel.Items.Count - 1);
        _tabel.ScrollIntoView(_tabel.SelectedItem);
    }

    private Barang? Terpilih => (_tabel.SelectedItem as Baris)?.Barang;

    private Task TampilSatuanAsync()
    {
        _idxSatuan = 0;
        if (Terpilih is { } b) _judulSatuan.Text = b.Nama + " — pilih satuan & jumlah";
        PilihSatuan(0);
        return Task.CompletedTask;
    }

    private void PilihSatuan(int idx)
    {
        _satuan.Children.Clear();
        if (Terpilih is not { } b) return;
        var daftar = b.SatuanJual;
        if (daftar.Count == 0) return;
        _idxSatuan = (idx % daftar.Count + daftar.Count) % daftar.Count;
        for (var i = 0; i < daftar.Count; i++)
        {
            var s = daftar[i];
            var harga = PenentuHarga.Tentukan(b, s.Satuan, _vm.Nota.LevelKode, _vm.Konteks.Toko.CabangId, 1);
            var teks = $"{s.Satuan}\n{(harga is null ? "tanpa harga" : Format.Rupiah(harga.Value))}" + (s.Isi > 1 ? $"\nisi {Format.Angka(s.Isi)}" : "");
            var j = i;
            var t = Rakit.Tombol(teks, () => PilihSatuan(j), utama: i == _idxSatuan);
            t.Height = 70; t.Width = 140; t.Focusable = false;
            _satuan.Children.Add(t);
        }
    }

    private void Tambah()
    {
        if (Terpilih is not { } b) return;
        var s = b.SatuanJual[Math.Clamp(_idxSatuan, 0, b.SatuanJual.Count - 1)];
        if (!Angka.TryParse(_qty.Text, out var q) || q <= 0) { _qty.Focus(); return; }
        Hasil = (b, s.Satuan, q);
        DialogResult = true;
    }
}

/// <summary>F7 Pilih pelanggan (harga ikut level pelanggan). Bisa daftar pelanggan baru.</summary>
public static class PilihPelangganDialog
{
    /// <returns>null = batal; BarisPelanggan dengan Id kosong = Umum</returns>
    public static async Task<BarisPelanggan?> TampilAsync(Window pemilik, KonteksKasir k, Pengguna kasir)
    {
        var w = Gaya.Jendela(pemilik, "Pilih Pelanggan (F7)", 860, 560);
        var cari = Rakit.Kotak(); cari.FontSize = 16; cari.Height = 36;
        var tabel = Rakit.Tabel();
        tabel.Kolom("Kode", nameof(BarisPelanggan.Kode), 120);
        tabel.Kolom("Nama", nameof(BarisPelanggan.Nama));
        tabel.Kolom("Telp", nameof(BarisPelanggan.Telp), 120);
        tabel.Kolom("Level", nameof(BarisPelanggan.LevelNama), 100);
        tabel.Kolom("Piutang", nameof(BarisPelanggan.PiutangTeks), 120, true);
        var status = Rakit.Teks("", 12, warna: Tema.Redup);
        BarisPelanggan? hasil = null;
        var umum = new BarisPelanggan { Id = Guid.Empty, Kode = "-", Nama = "Umum", LevelKode = "ECER", LevelNama = "Eceran" };

        async Task Muat()
        {
            var daftar = await new PelangganRepository(k.Db).CariAsync(cari.Text, k.Toko.CabangId, maks: 100);
            tabel.ItemsSource = new[] { umum }.Concat(daftar).ToList();
            tabel.SelectedIndex = cari.Text.Length > 0 && daftar.Count > 0 ? 1 : 0;
        }
        void Pilih() { if (tabel.SelectedItem is BarisPelanggan p) { hasil = p; w.DialogResult = true; } }
        async Task Baru()
        {
            var nama = Dialog.Input(w, "Pelanggan Baru", "Nama pelanggan", cari.Text);
            if (string.IsNullOrWhiteSpace(nama)) return;
            var telp = Dialog.Input(w, "Pelanggan Baru", "No. telp / WA (boleh kosong)") ?? "";
            await Rakit.AmanAsync(async () =>
            {
                var p = new BarisPelanggan { Nama = nama, Telp = telp, LevelKode = "ECER", CabangId = k.Toko.CabangId };
                var id = await new PelangganRepository(k.Db).SimpanAsync(p, false, k.Toko.CabangKode, kasir.Id);
                hasil = await new PelangganRepository(k.Db).AmbilAsync(id);
                w.DialogResult = true;
            }, status);
        }

        var tombol = Rakit.Baris(Rakit.Tombol("Enter · Pilih", Pilih, utama: true), Rakit.Tombol("Ins · Pelanggan baru", async () => await Baru()),
                              Rakit.Tombol("Esc · Batal", w.Close));
        var d = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(cari, Dock.Top); DockPanel.SetDock(tombol, Dock.Bottom); DockPanel.SetDock(status, Dock.Bottom);
        cari.Margin = new Thickness(0, 0, 0, 10); tombol.Margin = new Thickness(0, 10, 0, 0);
        d.Children.Add(cari); d.Children.Add(tombol); d.Children.Add(status); d.Children.Add(tabel);
        w.Content = d;

        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        timer.Tick += async (_, _) => { timer.Stop(); await Rakit.AmanAsync(Muat, status); };
        cari.TextChanged += (_, _) => { timer.Stop(); timer.Start(); };
        tabel.MouseDoubleClick += (_, _) => Pilih();
        w.PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.Enter) { Pilih(); e.Handled = true; }
            else if (e.Key == Key.Escape) { w.Close(); e.Handled = true; }
            else if (e.Key == Key.Insert) { e.Handled = true; await Baru(); }
            else if (e.Key == Key.Down) { tabel.SelectedIndex = Math.Min(tabel.Items.Count - 1, tabel.SelectedIndex + 1); e.Handled = true; }
            else if (e.Key == Key.Up) { tabel.SelectedIndex = Math.Max(0, tabel.SelectedIndex - 1); e.Handled = true; }
        };
        w.Loaded += async (_, _) => { cari.Focus(); await Rakit.AmanAsync(Muat, status); };
        return w.ShowDialog() == true ? hasil : null;
    }
}

/// <summary>F8 Retur: cari nota (scan/ketik nomor), isi jumlah yang dikembalikan per baris. Butuh izin RETUR_JUAL.</summary>
public sealed class ReturWindow : Window
{
    private sealed class BarisRetur
    {
        public required BarisDokumen Asal { get; init; }
        public string Nama => Asal.Nama;
        public string Dibeli => $"{Format.Angka(Asal.Qty)} {Asal.Satuan}";
        public string SudahRetur => Asal.QtySudahRetur > 0 ? Format.Angka(Asal.QtySudahRetur) : "";
        public string Harga => Format.Angka(Asal.Jumlah / Asal.Qty);
        public string Qty { get; set; } = "";
        public string Alasan { get; set; } = "";
        public bool KembaliKeStok { get; set; } = true;
    }

    private readonly KonteksKasir _k;
    private readonly SesiKasir _sesi;
    private readonly TextBox _no = Rakit.Kotak();
    private readonly DataGrid _tabel = Rakit.Tabel(bisaUbah: true);
    private readonly TextBlock _info = Rakit.Teks("Scan / ketik nomor nota lalu Enter. Nomor ada di bagian atas struk.", 13, warna: Tema.Redup);
    private DokumenJual? _nota;

    public ReturWindow(Window pemilik, KonteksKasir k, SesiKasir sesi)
    {
        _k = k; _sesi = sesi;
        Owner = pemilik; Title = "Retur Penjualan (F8)"; Width = 1000; Height = 620; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 14; ShowInTaskbar = false;
        _no.FontSize = 16; _no.Height = 36; _no.Width = 360;
        _tabel.Kolom("Barang", nameof(BarisRetur.Nama));
        _tabel.Kolom("Dibeli", nameof(BarisRetur.Dibeli), 110, true);
        _tabel.Kolom("Sdh retur", nameof(BarisRetur.SudahRetur), 90, true);
        _tabel.Kolom("Harga bersih", nameof(BarisRetur.Harga), 120, true);
        _tabel.Kolom("Qty retur", nameof(BarisRetur.Qty), 100, true, bisaUbah: true);
        _tabel.Kolom("Alasan", nameof(BarisRetur.Alasan), 180, bisaUbah: true);
        _tabel.KolomCek("Masuk stok", nameof(BarisRetur.KembaliKeStok), 100);

        var atas = Rakit.Baris(Rakit.Teks("No. nota  "), _no, Rakit.Tombol("Cari", async () => await CariAsync()));
        var bawah = Rakit.Baris(Rakit.Tombol("Simpan Retur", async () => await SimpanAsync(), utama: true), Rakit.Tombol("Tutup (Esc)", Close));
        var d = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(atas, Dock.Top); DockPanel.SetDock(_info, Dock.Top); DockPanel.SetDock(bawah, Dock.Bottom);
        _info.Margin = new Thickness(0, 0, 0, 10);
        d.Children.Add(atas); d.Children.Add(_info); d.Children.Add(bawah); d.Children.Add(_tabel);
        Content = d;
        _no.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await CariAsync(); } };
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += (_, _) => _no.Focus();
    }

    private async Task CariAsync() => await Rakit.AmanAsync(async () =>
    {
        _nota = await new PenjualanRepository(_k.Db, _k.Toko).AmbilAsync(null, _no.Text)
                ?? throw new AturanBisnisException($"Nota {_no.Text} tidak ditemukan");
        if (_nota.Status != "SELESAI") throw new AturanBisnisException($"Nota {_nota.No} berstatus {_nota.Status}");
        _info.Pesan($"{_nota.No} · {_nota.Tanggal:dd-MM-yyyy HH:mm} · {_nota.Pelanggan} · Total {Format.Rupiah(_nota.Total)} · " +
                    (_nota.CaraBayar == "KREDIT" ? "KREDIT: nilai retur memotong piutang" : "TUNAI: uang dikembalikan dari laci"));
        _tabel.ItemsSource = _nota.Baris.Select(b => new BarisRetur { Asal = b }).ToList();
    }, _info);

    private async Task SimpanAsync()
    {
        _tabel.CommitEdit(DataGridEditingUnit.Row, true);
        if (_nota is null || _tabel.ItemsSource is not List<BarisRetur> baris) return;
        var isi = new List<ReturRepository.BarisRetur>();
        foreach (var b in baris.Where(b => !string.IsNullOrWhiteSpace(b.Qty)))
        {
            if (!Angka.TryParse(b.Qty, out var q) || q < 0) { _info.Pesan($"Qty retur {b.Nama} bukan angka", true); return; }
            if (q > b.Asal.Qty - b.Asal.QtySudahRetur) { _info.Pesan($"Retur {b.Nama} melebihi sisa ({Format.Angka(b.Asal.Qty - b.Asal.QtySudahRetur)})", true); return; }
            if (q > 0) isi.Add(new(b.Asal.Id, q, string.IsNullOrWhiteSpace(b.Alasan) ? null : b.Alasan, b.KembaliKeStok));
        }
        if (isi.Count == 0) { _info.Pesan("Isi kolom Qty retur", true); return; }
        var (boleh, spv) = await Izinkan.CekAsync(this, _k, _sesi.Kasir, Izin.ReturJual, "Retur penjualan");
        if (!boleh) return;
        var penyelesaian = _nota.CaraBayar == "KREDIT" ? "POTONG_TAGIHAN" : "UANG_KEMBALI";
        await Rakit.AmanAsync(async () =>
        {
            var repo = new ReturRepository(_k.Db, _k.Toko);
            var (id, no) = await repo.SimpanJualAsync(_nota.Id, isi, penyelesaian, _sesi.Kasir.Id, _sesi.ShiftId, spv, null, _k.PpnPersen > 0 ? _k.PpnPersen : 11);
            var r = (await repo.AmbilAsync(id))!;
            if (!string.IsNullOrEmpty(_k.Printer.NamaPrinterStruk) && OperatingSystem.IsWindows())
            {
                try
                {
                    var p = new EscPos(_k.Printer.Kertas80mm ? 48 : 32);
                    p.Tengah().Tebal().Baris(_k.Kop.NamaToko).Baris("NOTA RETUR").Tebal(false).Kiri();
                    p.Baris("No  : " + r.No).Baris("Ref : " + r.RefNo).Baris("Tgl : " + r.Tanggal.ToString("dd-MM-yyyy HH:mm")).Garis();
                    foreach (var b in r.Baris) p.Baris(b.Nama).KiriKanan($"  {Format.Angka(b.Qty)} {b.Satuan} x {Format.Angka(b.Harga)}", Format.Angka(b.Jumlah));
                    p.Garis().Tebal().KiriKanan(penyelesaian == "UANG_KEMBALI" ? "UANG KEMBALI" : "POTONG PIUTANG", Format.Angka(r.Total)).Tebal(false);
                    p.Baris().Baris("Kasir: " + _sesi.Kasir.Nama).Potong();
                    if (penyelesaian == "UANG_KEMBALI" && _k.Printer.BukaLaci) p.BukaLaci();
                    RawPrinter.Kirim(_k.Printer.NamaPrinterStruk, p.Hasil(), "Retur " + r.No);
                }
                catch (Exception ex) { Dialog.Error(this, "Retur tersimpan, tetapi struk retur gagal dicetak: " + ex.Message); }
            }
            Dialog.Info(this, $"Retur {no} tersimpan.\n" + (penyelesaian == "UANG_KEMBALI"
                ? $"Kembalikan uang {Format.Rupiah(r.Total)} ke pelanggan." : $"Piutang pelanggan berkurang {Format.Rupiah(r.Total)}."));
            DialogResult = true;
        }, _info);
    }
}

/// <summary>F11 Tutup Shift (mockup Kasir-TutupShift): hitung uang per pecahan, bandingkan dengan seharusnya.</summary>
public sealed class TutupShiftWindow : Window
{
    private readonly KonteksKasir _k;
    private readonly SesiKasir _sesi;
    private readonly Dictionary<int, TextBox> _lembar = new();
    private readonly Dictionary<int, TextBlock> _nilai = new();
    private readonly TextBox _koin = Rakit.Kotak("0", 120, true);
    private readonly TextBlock _totalFisik = new() { FontSize = 20, FontWeight = FontWeights.Bold, FontFamily = Tema.Mono };
    private readonly StackPanel _ringkasan = new();
    private readonly TextBlock _status = Rakit.Teks("", 13);
    private RingkasanShift? _r;

    public bool Ditutup { get; private set; }

    public TutupShiftWindow(Window pemilik, KonteksKasir k, SesiKasir sesi)
    {
        _k = k; _sesi = sesi;
        Owner = pemilik; Title = "Tutup Shift"; Width = 980; SizeToContent = SizeToContent.Height; WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 14; ShowInTaskbar = false; ResizeMode = ResizeMode.NoResize;

        var hitung = new Grid();
        hitung.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) });
        hitung.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
        hitung.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var r = 0;
        void Tambah(UIElement a, UIElement b, UIElement c)
        {
            hitung.RowDefinitions.Add(new RowDefinition { Height = new GridLength(38) });
            Grid.SetRow(a, r); Grid.SetRow(b, r); Grid.SetRow(c, r);
            Grid.SetColumn(b, 1); Grid.SetColumn(c, 2);
            hitung.Children.Add(a); hitung.Children.Add(b); hitung.Children.Add(c);
            r++;
        }
        Tambah(Rakit.Label("Pecahan"), Rakit.Label("Jumlah lembar"), Rakit.Label("Nilai"));
        foreach (var p in PecahanUang.Kertas)
        {
            var t = Rakit.Kotak("", 110, true);
            var n = new TextBlock { FontFamily = Tema.Mono, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            t.TextChanged += (_, _) => Hitung();
            _lembar[p] = t; _nilai[p] = n;
            Tambah(Rakit.Teks(Format.Rupiah(p)), t, n);
        }
        _koin.TextChanged += (_, _) => Hitung();
        Tambah(Rakit.Teks("Koin (Rp)"), _koin, new TextBlock());
        Tambah(Rakit.Teks("Total uang fisik", 14, true), new TextBlock(), _totalFisik);
        _totalFisik.HorizontalAlignment = HorizontalAlignment.Right;
        var kiri = new StackPanel();
        kiri.Children.Add(Rakit.Judul("Hitung Uang di Laci", 17));
        kiri.Children.Add(hitung);
        var kartuKiri = Rakit.Kartu(kiri, 16);
        kartuKiri.Width = 470; kartuKiri.Margin = new Thickness(0, 0, 14, 0);

        var kanan = new StackPanel();
        kanan.Children.Add(Rakit.Judul($"Ringkasan {sesi.NamaShift} · {sesi.Kasir.Nama}", 17));
        kanan.Children.Add(_ringkasan);
        kanan.Children.Add(Rakit.Teks("Selisih tercatat atas nama kasir dan bisa dilihat di laporan.", 12, warna: Tema.Redup));
        var tutup = Rakit.Tombol("Tutup Shift & Keluar", async () => await TutupAsync(), utama: true);
        tutup.Height = 44; tutup.HorizontalAlignment = HorizontalAlignment.Stretch; tutup.Margin = new Thickness(0, 12, 0, 6);
        kanan.Children.Add(tutup);
        kanan.Children.Add(Rakit.Baris(Rakit.Tombol("Cetak Laporan Shift", Cetak), Rakit.Tombol("‹ Kembali jualan (Esc)", Close)));
        kanan.Children.Add(_status);
        var kartuKanan = Rakit.Kartu(kanan, 16);
        kartuKanan.Width = 440;

        var isi = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(16) };
        isi.Children.Add(kartuKiri); isi.Children.Add(kartuKanan);
        Content = isi;
        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Loaded += async (_, _) =>
        {
            await Rakit.AmanAsync(async () => { _r = await new ShiftRepository(k.Db, k.Toko).RingkasanAsync(sesi.ShiftId); Hitung(); }, _status);
            _lembar[100_000].Focus();
            var tunda = (await new TundaRepository(k.Db, k.Toko).DaftarAsync()).Count;
            if (tunda > 0) _status.Pesan($"Perhatian: masih ada {tunda} nota tunda di terminal ini.", true);
        };
    }

    private decimal Fisik()
    {
        var lembar = _lembar.ToDictionary(p => p.Key, p => int.TryParse(p.Value.Text, out var n) ? n : 0);
        return PecahanUang.Total(lembar, Angka.TryParse(_koin.Text, out var k) ? k : 0);
    }

    private void Hitung()
    {
        foreach (var (p, t) in _lembar) _nilai[p].Text = int.TryParse(t.Text, out var n) && n > 0 ? Format.Angka(p * (decimal)n) : "";
        var fisik = Fisik();
        _totalFisik.Text = Format.Rupiah(fisik);
        if (_r is null) return;
        _r.UangFisik = fisik;
        _ringkasan.Children.Clear();
        void B(string a, decimal v, bool tebal = false, Brush? warna = null)
        {
            var g = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
            var kanan = new TextBlock { Text = Format.Rupiah(v), FontFamily = Tema.Mono, FontWeight = tebal ? FontWeights.Bold : FontWeights.Normal, Foreground = warna ?? Brushes.Black };
            DockPanel.SetDock(kanan, Dock.Right);
            g.Children.Add(kanan);
            g.Children.Add(Rakit.Teks(a, 13.5, tebal));
            _ringkasan.Children.Add(g);
        }
        _ringkasan.Children.Add(Rakit.Teks($"Jumlah nota: {_r.JumlahNota}" + (_r.JumlahBatal > 0 ? $" · batal {_r.JumlahBatal}" : ""), 13.5));
        B("Penjualan bersih", _r.PenjualanBersih);
        B("Tunai (setelah kembalian)", _r.TunaiBersih);
        B("Debit / Kartu Kredit", _r.Kartu);
        B("QRIS / Transfer", _r.QrisTransfer);
        if (_r.Piutang > 0) B("Kredit (piutang)", _r.Piutang);
        _ringkasan.Children.Add(new Separator());
        B("Modal awal", _r.ModalAwal);
        B("+ Tunai masuk", _r.TunaiBersih);
        if (_r.KasMasuk > 0) B("+ Kas masuk", _r.KasMasuk);
        B("− Kas keluar", _r.KasKeluar);
        if (_r.ReturTunai > 0) B("− Retur uang kembali", _r.ReturTunai);
        B("Seharusnya di laci", _r.SeharusnyaDiLaci, true);
        B("Uang fisik", fisik, true);
        var s = _r.Selisih ?? 0;
        B("SELISIH", s, true, s == 0 ? Tema.Hijau : Tema.Merah);
    }

    private void Cetak()
    {
        if (_r is null) return;
        try
        {
            if (!OperatingSystem.IsWindows() || string.IsNullOrEmpty(_k.Printer.NamaPrinterStruk)) throw new AturanBisnisException("Printer struk belum diatur");
            RawPrinter.Kirim(_k.Printer.NamaPrinterStruk, StrukKasir.BuatLaporanShift(_k.Kop, _r, _k.Toko.TerminalKode, _k.Printer.Kertas80mm), "Laporan Shift");
        }
        catch (Exception ex) { _status.Pesan("Gagal cetak: " + ex.Message, true); }
    }

    private async Task TutupAsync()
    {
        if (_r is null) return;
        var fisik = Fisik();
        var selisih = fisik - _r.SeharusnyaDiLaci;
        if (!Dialog.Tanya(this, $"Tutup {_sesi.NamaShift}?\n\nUang fisik {Format.Rupiah(fisik)}\nSeharusnya {Format.Rupiah(_r.SeharusnyaDiLaci)}\nSelisih {Format.Rupiah(selisih)}\n\nSetelah ditutup, shift tidak bisa dibuka lagi.")) return;
        var ok = await Rakit.AmanAsync(async () =>
        {
            var lembar = _lembar.ToDictionary(p => p.Key, p => int.TryParse(p.Value.Text, out var n) ? n : 0);
            await new ShiftRepository(_k.Db, _k.Toko).TutupAsync(_sesi.ShiftId, fisik, lembar, Angka.TryParse(_koin.Text, out var k) ? k : 0, _sesi.Kasir.Id);
            _r = await new ShiftRepository(_k.Db, _k.Toko).RingkasanAsync(_sesi.ShiftId);
        }, _status);
        if (!ok) return;
        Cetak();
        Ditutup = true;
        DialogResult = true;
    }
}

/// <summary>Kas keluar / masuk dari laci (mis. beli bensin, upah bongkar) — tercatat di shift.</summary>
public static class KasLaciDialog
{
    public static async Task TampilAsync(Window pemilik, KonteksKasir k, SesiKasir sesi)
    {
        var jenis = Rakit.Combo(new[] { "KELUAR", "MASUK" }); jenis.SelectedIndex = 0;
        var kategori = Rakit.Combo(KasRepository.KategoriKeluar); kategori.SelectedIndex = 0;
        var jumlah = Rakit.Kotak(angka: true);
        var ket = Rakit.Kotak();
        jenis.SelectionChanged += (_, _) =>
        {
            kategori.ItemsSource = jenis.SelectedItem as string == "MASUK" ? KasRepository.KategoriMasuk : KasRepository.KategoriKeluar;
            kategori.SelectedIndex = 0;
        };
        var sp = new StackPanel();
        sp.Children.Add(Rakit.Label("Jenis")); sp.Children.Add(jenis);
        sp.Children.Add(Rakit.Label("Kategori")); sp.Children.Add(kategori);
        sp.Children.Add(Rakit.Label("Jumlah (Rp)")); sp.Children.Add(jumlah);
        sp.Children.Add(Rakit.Label("Keterangan")); sp.Children.Add(ket);
        var w = Dialog.Jendela(pemilik, "Kas Laci", sp, 400, () => Angka.TryParse(jumlah.Text, out var n) && n > 0);
        w.Loaded += (_, _) => jumlah.Focus();
        if (w.ShowDialog() != true) return;
        await Rakit.AmanAsync(async () =>
        {
            var (_, no) = await new KasRepository(k.Db).SimpanAsync(k.Toko, (string)jenis.SelectedItem, (string)kategori.SelectedItem,
                Angka.Parse(jumlah.Text), ket.Text, sesi.ShiftId, sesi.Kasir.Id);
            Dialog.Info(pemilik, $"Kas {no} tercatat.");
        }, pemilik: pemilik);
    }
}
