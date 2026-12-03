using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Ui;

namespace PosToko.BackOffice.Halaman;

/// <summary>Barang &amp; Harga (mockup BO-Barang). Toko: lihat saja. Pusat: tambah/ubah barang, satuan, barcode, harga.</summary>
public sealed class BarangHalaman : HalamanDasar
{
    public sealed class Baris
    {
        public required Barang B { get; init; }
        public string Kode => B.Kode;
        public string Nama => B.Nama + (B.Aktif ? "" : " (nonaktif)");
        public string Kategori => B.Kategori ?? "";
        public string Satuan => string.Join(" · ", B.SatuanJual.Select(s => s.Satuan));
        public string Eceran { get; init; } = "";
        public string Grosir { get; init; } = "";
        public string Stok { get; set; } = "";
    }

    private readonly TextBox _cari = Rakit.Kotak(null, 260);
    private readonly ComboBox _kategori = Rakit.Combo(null, 180, nameof(Pilihan.Nama));
    private readonly CheckBox _nonaktif = Rakit.Cek("Tampilkan nonaktif");
    private readonly DataGrid _tabel = Rakit.Tabel();
    private readonly bool _bolehUbah;
    private readonly bool _bolehHargaCabang;   // BO toko: ubah harga khusus cabang sendiri

    public BarangHalaman(KonteksBo k) : base(k)
    {
        _bolehUbah = k.ModePusat && k.Pengguna.Boleh(Izin.HargaUbah);
        _bolehHargaCabang = !k.ModePusat && k.Toko is not null && k.Pengguna.Boleh(Izin.HargaCabang);
        _tabel.Kolom("Kode", nameof(Baris.Kode), 120);
        _tabel.Kolom("Nama barang", nameof(Baris.Nama));
        _tabel.Kolom("Kategori", nameof(Baris.Kategori), 120);
        _tabel.Kolom("Satuan", nameof(Baris.Satuan), 120);
        _tabel.Kolom("Eceran /sat. dasar", nameof(Baris.Eceran), 120, true);
        _tabel.Kolom("Grosir A /sat. dasar", nameof(Baris.Grosir), 130, true);
        _tabel.Kolom("Stok per cabang", nameof(Baris.Stok), 260);
        _tabel.MouseDoubleClick += async (_, _) => await BukaAsync();

        var cariT = Rakit.Tombol("Cari", async () => await Aman(MuatAsync));
        _cari.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Aman(MuatAsync); };
        _kategori.SelectionChanged += async (_, _) => await Aman(MuatAsync);
        _nonaktif.Checked += async (_, _) => await Aman(MuatAsync);
        _nonaktif.Unchecked += async (_, _) => await Aman(MuatAsync);
        var alat = Rakit.Baris(Rakit.Teks("Cari  "), _cari, new Border { Width = 6 }, _kategori, new Border { Width = 8 }, _nonaktif, cariT,
                               Rakit.Tombol(_bolehUbah ? "Ubah (Enter)" : _bolehHargaCabang ? $"Ubah Harga {k.Toko!.CabangKode} (Enter)" : "Lihat (Enter)", async () => await BukaAsync()),
                               Rakit.Tombol("Ekspor CSV", () => Bantu.EksporCsv(Jendela, "barang", _tabel)));
        if (_bolehUbah) alat.Children.Insert(0, Rakit.Tombol("+ Barang Baru", async () => await BukaAsync(baru: true), utama: true));
        _tabel.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await BukaAsync(); } };
        var info = Rakit.Teks(k.ModePusat ? "Klik dua kali barang untuk ubah satuan, barcode & harga. Harga baru langsung turun ke kasir lewat sinkron."
                                          : _bolehHargaCabang
                                              ? $"Data barang & harga umum diatur dari Pusat (Surabaya). Klik dua kali barang untuk mengubah harga khusus {k.Toko!.CabangKode}."
                                              : "Data barang & harga diatur dari Pusat (Surabaya). Di toko hanya bisa dilihat.", 12, warna: Tema.Redup);
        Content = Rakit.Halaman("Barang & Harga", null, Bantu.Tumpuk(new StackPanel { Children = { alat, info } }, _tabel), Status);
    }

    protected override async Task MuatAsync()
    {
        var repo = new BarangRepository(K.Db);
        if (_kategori.ItemsSource is null)
        {
            var kat = await repo.KategoriAsync();
            kat.Insert(0, new Pilihan { Id = Guid.Empty, Nama = "Semua kategori" });
            _kategori.ItemsSource = kat; _kategori.SelectedIndex = 0;
        }
        var cabangHarga = K.FilterCabang ?? K.Cabang.FirstOrDefault()?.Id ?? Guid.Empty;
        var kategori = _kategori.SelectedItem is Pilihan p && p.Id != Guid.Empty ? p.Id : (Guid?)null;
        var daftar = await repo.DaftarAsync(_cari.Text, kategori, _nonaktif.IsChecked == true, cabangHarga, 1000);
        var stok = await repo.StokPerCabangAsync(daftar.Select(b => b.Id));
        _tabel.ItemsSource = daftar.Select(b => new Baris
        {
            B = b,
            Eceran = Format.Angka(PenentuHarga.Tentukan(b, b.SatuanDasar, "ECER", cabangHarga, 1) ?? 0),
            Grosir = Format.Angka(PenentuHarga.Tentukan(b, b.SatuanDasar, "GROSIR_A", cabangHarga, 1) ?? 0),
            Stok = stok.GetValueOrDefault(b.Id, "—"),
        }).ToList();
        Status.Pesan($"{daftar.Count} barang · harga {NamaCabang(cabangHarga)}");
    }

    private async Task BukaAsync(bool baru = false)
    {
        var b = (_tabel.SelectedItem as Baris)?.B;
        if (!baru && b is null) return;
        if (_bolehHargaCabang)
        {
            if (b is null) return;
            var hc = new HargaCabangWindow(Jendela, K, b);
            if (hc.ShowDialog() == true) await Aman(MuatAsync, $"Harga khusus {K.Toko!.CabangKode} tersimpan. Kasir memakai harga baru, Surabaya menerima lewat sinkron.");
            return;
        }
        if (!_bolehUbah)
        {
            if (b is null) return;
            var stok = (_tabel.SelectedItem as Baris)!.Stok;
            var teks = $"{b.Kode} · {b.Nama}\nSatuan dasar: {b.SatuanDasar} · stok minimum {Format.Angka(b.StokMinimum)}\n\n" +
                       string.Join("\n", b.SatuanJual.Select(s => $"{s.Satuan,-5} isi {Format.Angka(s.Isi),-4} barcode {s.Barcode ?? "-",-15} " +
                           string.Join("  ", new[] { "ECER", "GROSIR_A", "GROSIR_B" }.Select(l => $"{l}: {Format.Angka(PenentuHarga.Tentukan(b, s.Satuan, l, K.FilterCabang ?? Guid.Empty, 1) ?? 0)}")))) +
                       $"\n\nStok: {stok}";
            Dialog.Info(Jendela, teks, "Barang");
            return;
        }
        var w = new BarangFormWindow(Jendela, K, baru ? null : b!.Id);
        if (w.ShowDialog() == true) await Aman(MuatAsync, "Barang tersimpan");
    }
}

/// <summary>Form barang (mockup BO-BarangForm): info, satuan &amp; harga, harga khusus cabang, bertingkat, stok &amp; HPP, riwayat.</summary>
public sealed class BarangFormWindow : Window
{
    public sealed class SatuanVm : BarisVm
    {
        public string Satuan { get; set; } = "";
        public string Isi { get; set; } = "1";
        public string? Barcode { get; set; }
        public string Eceran { get; set; } = "";
        public string GrosirA { get; set; } = "";
        public string GrosirB { get; set; } = "";
        public bool BisaJual { get; set; } = true;
    }
    public sealed class HargaVm : BarisVm
    {
        public string Cabang { get; set; } = "Semua";
        public string Level { get; set; } = "ECER";
        public string Satuan { get; set; } = "";
        public string MinQty { get; set; } = "";
        public string Harga { get; set; } = "";
        // daftar pilihan untuk ComboBox di tabel (diisi saat form dibuka)
        public static List<string> PilihanCabang = ["Semua"];
        public List<string> DaftarCabang => PilihanCabang;
        public List<string> DaftarLevel => [.. SemuaLevel];
    }

    private static readonly string[] SemuaLevel = ["ECER", "GROSIR_A", "GROSIR_B"];
    private readonly KonteksBo _k;
    private readonly Guid? _id;
    private BarangRepository.BarangEdit _e = new();
    private readonly TextBox _kode = Rakit.Kotak(), _nama = Rakit.Kotak(), _min = Rakit.Kotak("0", angka: true);
    private readonly ComboBox _kat = Rakit.Combo(null, tampil: nameof(Pilihan.Nama)), _merek = Rakit.Combo(null, tampil: nameof(Pilihan.Nama)),
                              _supplier = Rakit.Combo(null, tampil: nameof(Pilihan.Nama)), _dasar = Rakit.Combo();
    private readonly CheckBox _ppn = Rakit.Cek("Kena PPN", true), _aktif = Rakit.Cek("Aktif dijual di kasir", true);
    private readonly ObservableCollection<SatuanVm> _satuan = new();
    private readonly ObservableCollection<HargaVm> _khusus = new(), _tingkat = new();
    private readonly DataGrid _gSatuan = Rakit.Tabel(true), _gKhusus = Rakit.Tabel(true), _gTingkat = Rakit.Tabel(true), _gHpp = Rakit.Tabel(), _gRiwayat = Rakit.Tabel();
    private readonly TextBlock _status = Rakit.Teks("", 13);

    public BarangFormWindow(Window? pemilik, KonteksBo k, Guid? id)
    {
        _k = k; _id = id;
        Owner = pemilik; Title = id is null ? "Barang Baru" : "Ubah Barang"; Width = 1000; Height = 700;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 13;

        _gSatuan.ItemsSource = _satuan;
        _gSatuan.Kolom("Satuan", nameof(SatuanVm.Satuan), 90, bisaUbah: true);
        _gSatuan.Kolom("Isi (sat. dasar)", nameof(SatuanVm.Isi), 110, true, true);
        _gSatuan.Kolom("Barcode", nameof(SatuanVm.Barcode), 160, bisaUbah: true);
        _gSatuan.Kolom("Eceran", nameof(SatuanVm.Eceran), 120, true, true);
        _gSatuan.Kolom("Grosir A", nameof(SatuanVm.GrosirA), 120, true, true);
        _gSatuan.Kolom("Grosir B", nameof(SatuanVm.GrosirB), 120, true, true);
        _gSatuan.KolomCek("Dijual", nameof(SatuanVm.BisaJual));
        foreach (var (g, data, tingkat) in new[] { (_gKhusus, _khusus, false), (_gTingkat, _tingkat, true) })
        {
            g.ItemsSource = data;
            g.KolomPilihan("Cabang", nameof(HargaVm.Cabang), nameof(HargaVm.DaftarCabang), 110);
            g.KolomPilihan("Level", nameof(HargaVm.Level), nameof(HargaVm.DaftarLevel), 120);
            g.Kolom("Satuan", nameof(HargaVm.Satuan), 90, bisaUbah: true);
            if (tingkat) g.Kolom("Beli min. (qty)", nameof(HargaVm.MinQty), 120, true, true);
            g.Kolom("Harga", nameof(HargaVm.Harga), 130, true, true);
        }
        _gHpp.Kolom("Cabang", nameof(BarangRepository.InfoHpp.Cabang), 80);
        _gHpp.Kolom("Stok", nameof(BarangRepository.InfoHpp.StokTeks), 160);
        _gHpp.Kolom("HPP rata-rata /sat. dasar", nameof(BarangRepository.InfoHpp.Hpp), 180, true, format: "#,0");
        _gHpp.Kolom("Beli terakhir /sat. dasar", nameof(BarangRepository.InfoHpp.BeliTerakhir), 180, true, format: "#,0");
        _gHpp.Kolom("Tgl beli", nameof(BarangRepository.InfoHpp.TglBeliTerakhir), 120, format: "dd-MM-yyyy");
        _gRiwayat.Kolom("Waktu", nameof(BarangRepository.BarisRiwayatHarga.WaktuTeks), 120);
        _gRiwayat.Kolom("Satuan", nameof(BarangRepository.BarisRiwayatHarga.Satuan), 70);
        _gRiwayat.Kolom("Level", nameof(BarangRepository.BarisRiwayatHarga.Level), 90);
        _gRiwayat.Kolom("Cabang", nameof(BarangRepository.BarisRiwayatHarga.Cabang), 70);
        _gRiwayat.Kolom("Harga lama", nameof(BarangRepository.BarisRiwayatHarga.HargaLama), 110, true, format: "#,0");
        _gRiwayat.Kolom("Harga baru", nameof(BarangRepository.BarisRiwayatHarga.HargaBaru), 110, true, format: "#,0");
        _gRiwayat.Kolom("Oleh", nameof(BarangRepository.BarisRiwayatHarga.Oleh));

        var info = Rakit.Form(
            Rakit.Isian("Kode", _kode, 160), Rakit.Isian("Nama barang", _nama, 380), Rakit.Isian("Kategori", _kat, 200),
            Rakit.Isian("Merek", _merek, 200), Rakit.Isian("Satuan dasar", _dasar, 140), Rakit.Isian("Stok minimum (sat. dasar)", _min, 160),
            Rakit.Isian("Supplier utama", _supplier, 260));
        var infoSp = new StackPanel();
        infoSp.Children.Add(info);
        infoSp.Children.Add(Rakit.Baris(_ppn, _aktif, Rakit.Tombol("+ Kategori", async () => await TambahPilihanAsync(true)),
                                        Rakit.Tombol("+ Merek", async () => await TambahPilihanAsync(false))));

        var satuanSp = Bantu.Tumpuk(Rakit.Teks("Stok selalu disimpan dalam satuan dasar. Contoh: CRT isi 4 → jual 1 CRT = stok berkurang 4 KLG. " +
                                                "Harga kosong = tidak dijual di level itu (grosir tanpa harga memakai harga eceran).", 12, warna: Tema.Redup),
            _gSatuan, Rakit.Baris(Rakit.Tombol("+ Tambah Satuan", () => _satuan.Add(new SatuanVm())),
                                  Rakit.Tombol("Hapus baris", () => { if (_gSatuan.SelectedItem is SatuanVm s) _satuan.Remove(s); })));
        var hargaSp = new StackPanel();
        hargaSp.Children.Add(Rakit.Judul("Harga khusus cabang", 15));
        hargaSp.Children.Add(Rakit.Teks("Mengalahkan harga umum untuk cabang itu, mis. Kupang lebih mahal karena ongkos kirim.", 12, warna: Tema.Redup));
        _gKhusus.Height = 170; hargaSp.Children.Add(_gKhusus);
        hargaSp.Children.Add(Rakit.Baris(Rakit.Tombol("+ Harga Cabang", () => _khusus.Add(new HargaVm { Cabang = "KPG", Satuan = _e.SatuanDasar })),
                                         Rakit.Tombol("Hapus baris", () => { if (_gKhusus.SelectedItem is HargaVm h) _khusus.Remove(h); })));
        hargaSp.Children.Add(Rakit.Judul("Harga bertingkat", 15));
        hargaSp.Children.Add(Rakit.Teks("Beli minimal X (dalam satuan itu) → harga per satuan turun. Contoh: beli ≥ 6 KLG = 92.000/KLG.", 12, warna: Tema.Redup));
        _gTingkat.Height = 170; hargaSp.Children.Add(_gTingkat);
        hargaSp.Children.Add(Rakit.Baris(Rakit.Tombol("+ Tingkat Harga", () => _tingkat.Add(new HargaVm { Cabang = "Semua", Satuan = _e.SatuanDasar })),
                                         Rakit.Tombol("Hapus baris", () => { if (_gTingkat.SelectedItem is HargaVm h) _tingkat.Remove(h); })));

        var tab = new TabControl();
        tab.Items.Add(new TabItem { Header = "Info Umum", Content = new Border { Padding = new Thickness(12), Child = infoSp } });
        tab.Items.Add(new TabItem { Header = "Satuan & Harga", Content = new Border { Padding = new Thickness(12), Child = satuanSp } });
        tab.Items.Add(new TabItem { Header = "Harga Cabang & Bertingkat", Content = new ScrollViewer { Padding = new Thickness(12), Content = hargaSp } });
        tab.Items.Add(new TabItem { Header = "Stok & HPP per Cabang", Content = new Border { Padding = new Thickness(12), Child = _gHpp } });
        tab.Items.Add(new TabItem { Header = "Riwayat Harga", Content = new Border { Padding = new Thickness(12), Child = _gRiwayat } });

        var bawah = Rakit.Baris(Rakit.Tombol("Simpan  F10", async () => await SimpanAsync(), utama: true), Rakit.Tombol("Tutup (Esc)", Close), _status);
        var d = new DockPanel { Margin = new Thickness(14) };
        DockPanel.SetDock(bawah, Dock.Bottom);
        bawah.Margin = new Thickness(0, 10, 0, 0);
        d.Children.Add(bawah); d.Children.Add(tab);
        Content = d;
        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F10) { e.Handled = true; await SimpanAsync(); }
            if (e.Key == Key.Escape) Close();
        };
        Loaded += async (_, _) => await Rakit.AmanAsync(MuatAsync, _status);
    }

    private async Task MuatAsync()
    {
        HargaVm.PilihanCabang = new[] { "Semua" }.Concat(_k.Cabang.Select(c => c.Kode)).ToList();
        var repo = new BarangRepository(_k.Db);
        _kat.ItemsSource = await repo.KategoriAsync();
        _merek.ItemsSource = await repo.MerekAsync();
        _dasar.ItemsSource = (await repo.SatuanAsync()).Select(s => s.Kode).ToList();
        _supplier.ItemsSource = (await new SupplierRepository(_k.Db).DaftarAsync(null, false)).Select(s => new Pilihan { Id = s.Id, Kode = s.Kode, Nama = s.Nama }).ToList();
        if (_id is { } id)
        {
            _e = await repo.MuatEditAsync(id) ?? throw new AturanBisnisException("Barang tidak ditemukan");
            _gHpp.ItemsSource = _k.BolehLihatHpp ? await repo.HppAsync(id) : null;
            _gRiwayat.ItemsSource = await repo.RiwayatHargaAsync(id);
        }
        else
        {
            _e = new BarangRepository.BarangEdit { SatuanDasar = "PCS", Satuan = [new() { Satuan = "PCS", Isi = 1 }] };
        }
        _kode.Text = _e.Kode; _nama.Text = _e.Nama; _min.Text = Format.Angka(_e.StokMinimum);
        _kat.SelectedItem = (_kat.ItemsSource as List<Pilihan>)!.FirstOrDefault(x => x.Id == _e.KategoriId);
        _merek.SelectedItem = (_merek.ItemsSource as List<Pilihan>)!.FirstOrDefault(x => x.Id == _e.MerekId);
        _supplier.SelectedItem = (_supplier.ItemsSource as List<Pilihan>)!.FirstOrDefault(x => x.Id == _e.SupplierId);
        _dasar.SelectedItem = _e.SatuanDasar;
        _ppn.IsChecked = _e.KenaPpn; _aktif.IsChecked = _e.Aktif;
        string H(Dictionary<string, decimal?> h, string l) => h.TryGetValue(l, out var v) && v is > 0 ? Format.Angka(v.Value) : "";
        _satuan.Clear();
        foreach (var s in _e.Satuan)
            _satuan.Add(new SatuanVm { Satuan = s.Satuan, Isi = Format.Angka(s.Isi), Barcode = s.Barcode, BisaJual = s.BisaJual,
                                      Eceran = H(s.Harga, "ECER"), GrosirA = H(s.Harga, "GROSIR_A"), GrosirB = H(s.Harga, "GROSIR_B") });
        string Kode(Guid? c) => c is null ? "Semua" : _k.Cabang.FirstOrDefault(x => x.Id == c)?.Kode ?? "?";
        _khusus.Clear();
        foreach (var h in _e.HargaCabang) _khusus.Add(new HargaVm { Cabang = Kode(h.CabangId), Level = h.LevelKode, Satuan = h.Satuan, Harga = Format.Angka(h.Harga) });
        _tingkat.Clear();
        foreach (var t in _e.Bertingkat) _tingkat.Add(new HargaVm { Cabang = Kode(t.CabangId), Level = t.LevelKode, Satuan = t.Satuan, MinQty = Format.Angka(t.MinQty), Harga = Format.Angka(t.Harga) });
    }

    private async Task TambahPilihanAsync(bool kategori)
    {
        var nama = Dialog.Input(this, kategori ? "Kategori Baru" : "Merek Baru", "Nama");
        if (string.IsNullOrWhiteSpace(nama)) return;
        await Rakit.AmanAsync(async () =>
        {
            var repo = new BarangRepository(_k.Db);
            var id = kategori ? await repo.TambahKategoriAsync(nama) : await repo.TambahMerekAsync(nama);
            var daftar = kategori ? await repo.KategoriAsync() : await repo.MerekAsync();
            var c = kategori ? _kat : _merek;
            c.ItemsSource = daftar; c.SelectedItem = daftar.FirstOrDefault(x => x.Id == id);
        }, _status);
    }

    private static decimal? Uang(string? s) => Angka.TryParse(s, out var v) && v > 0 ? v : null;

    private async Task SimpanAsync()
    {
        _gSatuan.CommitEdit(DataGridEditingUnit.Row, true);
        _gKhusus.CommitEdit(DataGridEditingUnit.Row, true);
        _gTingkat.CommitEdit(DataGridEditingUnit.Row, true);
        await Rakit.AmanAsync(async () =>
        {
            Guid? Cab(string kode) => kode == "Semua" ? null : _k.Cabang.FirstOrDefault(c => c.Kode == kode)?.Id;
            var e = new BarangRepository.BarangEdit
            {
                Id = _id ?? Guid.Empty, Kode = _kode.Text.Trim(), Nama = _nama.Text.Trim(),
                KategoriId = (_kat.SelectedItem as Pilihan)?.Id, MerekId = (_merek.SelectedItem as Pilihan)?.Id,
                SupplierId = (_supplier.SelectedItem as Pilihan)?.Id, SatuanDasar = _dasar.SelectedItem as string ?? "",
                StokMinimum = Angka.TryParse(_min.Text, out var m) ? m : 0, KenaPpn = _ppn.IsChecked == true, Aktif = _aktif.IsChecked == true,
                Satuan = _satuan.Where(s => !string.IsNullOrWhiteSpace(s.Satuan)).Select(s => new BarangRepository.SatuanEdit
                {
                    Satuan = s.Satuan.Trim().ToUpperInvariant(), Isi = Angka.Parse(s.Isi), Barcode = s.Barcode, BisaJual = s.BisaJual,
                    Harga = new() { ["ECER"] = Uang(s.Eceran), ["GROSIR_A"] = Uang(s.GrosirA), ["GROSIR_B"] = Uang(s.GrosirB) },
                }).ToList(),
                HargaCabang = _khusus.Where(h => Uang(h.Harga) is not null)
                                     .Select(h => new BarangRepository.HargaKhusus(Cab(h.Cabang), h.Level, h.Satuan.Trim().ToUpperInvariant(), Uang(h.Harga)!.Value)).ToList(),
                Bertingkat = _tingkat.Where(h => Uang(h.Harga) is not null && Uang(h.MinQty) is not null)
                                     .Select(h => new BarangRepository.Tingkat(Cab(h.Cabang), h.Level, h.Satuan.Trim().ToUpperInvariant(), Uang(h.MinQty)!.Value, Uang(h.Harga)!.Value)).ToList(),
            };
            if (e.HargaCabang.Any(h => h.CabangId is null)) throw new AturanBisnisException("Harga khusus cabang wajib memilih cabang (bukan Semua)");
            if (!e.Satuan.Any(s => s.Harga["ECER"] is not null)) throw new AturanBisnisException("Isi minimal satu harga eceran");
            await new BarangRepository(_k.Db).SimpanAsync(e, _k.Pengguna.Id);
            DialogResult = true;
        }, _status);
    }
}

/// <summary>
/// BO toko: harga khusus cabang ini per satuan &amp; level. Kosong = memakai harga umum dari Pusat.
/// Disimpan lewat fn_simpan_harga_cabang (izin HARGA_CABANG), lalu ikut sinkron ke VPS/Surabaya.
/// </summary>
public sealed class HargaCabangWindow : Window
{
    public sealed class Vm : BarisVm
    {
        public string Satuan { get; init; } = "";
        public string Level { get; init; } = "";
        public string Umum { get; init; } = "";
        public string Awal { get; init; } = "";
        public string Harga { get; set; } = "";
    }

    private readonly KonteksBo _k;
    private readonly Guid _id;
    private readonly ObservableCollection<Vm> _baris = new();
    private readonly DataGrid _g = Rakit.Tabel(true);
    private readonly TextBlock _status = Rakit.Teks("", 13);

    public HargaCabangWindow(Window? pemilik, KonteksBo k, Barang b)
    {
        _k = k; _id = b.Id;
        var cab = k.Toko!.CabangKode;
        Owner = pemilik; Title = $"Harga khusus {cab} · {b.Kode} · {b.Nama}"; Width = 760; Height = 540;
        WindowStartupLocation = WindowStartupLocation.CenterOwner; Background = Tema.Latar; FontFamily = new FontFamily("Segoe UI"); FontSize = 13;

        _g.ItemsSource = _baris;
        _g.Kolom("Satuan", nameof(Vm.Satuan), 90);
        _g.Kolom("Level", nameof(Vm.Level), 110);
        _g.Kolom("Harga umum (Pusat)", nameof(Vm.Umum), 170, true);
        _g.Kolom($"Harga khusus {cab}", nameof(Vm.Harga), 170, true, true);

        var atas = new StackPanel { Margin = new Thickness(0, 0, 0, 10) };
        atas.Children.Add(Rakit.Judul(b.Nama, 16));
        atas.Children.Add(Rakit.Teks($"Isi kolom kuning untuk harga yang hanya berlaku di {cab}. Kosongkan = memakai harga umum dari Pusat. " +
                                     "Harga berlaku di kasir langsung setelah disimpan, dan terlihat di Surabaya setelah sinkron.", 12, warna: Tema.Redup));
        var bawah = Rakit.Baris(Rakit.Tombol("Simpan  F10", async () => await SimpanAsync(), utama: true), Rakit.Tombol("Tutup (Esc)", Close), _status);
        bawah.Margin = new Thickness(0, 10, 0, 0);
        Content = new Border { Padding = new Thickness(14), Child = Bantu.Tumpuk(atas, _g, bawah) };

        KeyDown += async (_, e) =>
        {
            if (e.Key == Key.F10) { e.Handled = true; await SimpanAsync(); }
            if (e.Key == Key.Escape) Close();
        };
        Loaded += async (_, _) => await Rakit.AmanAsync(MuatAsync, _status);
    }

    private async Task MuatAsync()
    {
        var e = await new BarangRepository(_k.Db).MuatEditAsync(_id) ?? throw new AturanBisnisException("Barang tidak ditemukan");
        _baris.Clear();
        foreach (var s in e.Satuan.Where(s => s.BisaJual))
            foreach (var level in new[] { "ECER", "GROSIR_A", "GROSIR_B" })
            {
                var umum = s.Harga.TryGetValue(level, out var u) && u is > 0 ? Format.Angka(u.Value) : "—";
                var khusus = e.HargaCabang.FirstOrDefault(h => h.CabangId == _k.Toko!.CabangId && h.Satuan == s.Satuan && h.LevelKode == level);
                var awal = khusus is null ? "" : Format.Angka(khusus.Harga);
                _baris.Add(new Vm { Satuan = s.Satuan, Level = level, Umum = umum, Awal = awal, Harga = awal });
            }
    }

    private async Task SimpanAsync()
    {
        _g.CommitEdit(DataGridEditingUnit.Row, true);
        await Rakit.AmanAsync(async () =>
        {
            var ubah = new List<BarangRepository.HargaKhusus>();
            foreach (var v in _baris.Where(v => (v.Harga ?? "").Trim() != v.Awal))
            {
                var teks = (v.Harga ?? "").Trim();
                decimal harga = 0;
                if (teks.Length > 0 && (!Angka.TryParse(teks, out harga) || harga <= 0))
                    throw new AturanBisnisException($"Harga {v.Satuan} {v.Level} tidak valid: '{teks}'");
                ubah.Add(new BarangRepository.HargaKhusus(_k.Toko!.CabangId, v.Level, v.Satuan, harga));
            }
            if (ubah.Count == 0) { Close(); return; }
            await new BarangRepository(_k.Db).SimpanHargaCabangAsync(_id, ubah, _k.Pengguna.Id);
            DialogResult = true;
        }, _status);
    }
}

/// <summary>Saldo stok per cabang &amp; kartu stok (tanpa HPP — aman untuk toko).</summary>
public sealed class StokHalaman : HalamanDasar
{
    private readonly TextBox _cari = Rakit.Kotak(null, 240);
    private readonly CheckBox _menipis = Rakit.Cek("Hanya stok menipis");
    private readonly DataGrid _stok = Rakit.Tabel();
    private readonly DataGrid _kartu = Rakit.Tabel();
    private readonly DatePicker _dari = Rakit.Tanggal(DateTime.Today.AddDays(-30)), _sampai = Rakit.Tanggal();
    private readonly TextBlock _judulKartu = Rakit.Judul("Kartu stok", 15);

    public StokHalaman(KonteksBo k) : base(k)
    {
        _stok.Kolom("Kode", nameof(LaporanRepository.BarisStok.Kode), 110);
        _stok.Kolom("Nama", nameof(LaporanRepository.BarisStok.Nama));
        _stok.Kolom("Cab", nameof(LaporanRepository.BarisStok.Cabang), 50);
        _stok.Kolom("Stok", nameof(LaporanRepository.BarisStok.StokTeks), 130, true);
        _kartu.Kolom("Waktu", nameof(LaporanRepository.BarisKartuStok.WaktuTeks), 110);
        _kartu.Kolom("Jenis", nameof(LaporanRepository.BarisKartuStok.Jenis), 110);
        _kartu.Kolom("Masuk", nameof(LaporanRepository.BarisKartuStok.Masuk), 70, true, format: "#,0.###");
        _kartu.Kolom("Keluar", nameof(LaporanRepository.BarisKartuStok.Keluar), 70, true, format: "#,0.###");
        _kartu.Kolom("Saldo", nameof(LaporanRepository.BarisKartuStok.Saldo), 70, true, format: "#,0.###");
        _kartu.Kolom("Dokumen", nameof(LaporanRepository.BarisKartuStok.RefNo));
        _stok.SelectionChanged += async (_, _) => await Aman(KartuAsync);
        _cari.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Aman(MuatAsync); };
        _menipis.Checked += async (_, _) => await Aman(MuatAsync);
        _menipis.Unchecked += async (_, _) => await Aman(MuatAsync);
        var kanan = Bantu.Tumpuk(new StackPanel { Children = { _judulKartu, Rakit.Baris(Rakit.Teks("Dari "), _dari, Rakit.Teks("  s/d "), _sampai,
                                     Rakit.Tombol("Tampilkan", async () => await Aman(KartuAsync))) } }, _kartu);
        var kiri = Bantu.Tumpuk(Rakit.Baris(Rakit.Teks("Cari "), _cari, Rakit.Tombol("Cari", async () => await Aman(MuatAsync)), _menipis,
                                            Rakit.Tombol("CSV", () => Bantu.EksporCsv(Jendela, "stok", _stok))), _stok);
        Content = Rakit.Halaman("Stok & Kartu Stok", null, Bantu.DuaKolom(kiri, kanan, 560), Status);
    }

    protected override async Task MuatAsync()
    {
        _stok.ItemsSource = await new LaporanRepository(K.Db).StokAsync(K.FilterCabang, _cari.Text, _menipis.IsChecked == true);
        Status.Pesan($"{(_stok.ItemsSource as System.Collections.ICollection)?.Count} baris · {NamaCabang(K.FilterCabang)}");
    }

    private async Task KartuAsync()
    {
        if (_stok.SelectedItem is not LaporanRepository.BarisStok s) return;
        var gudang = (await new OrganisasiRepository(K.Db).GudangAsync()).FirstOrDefault(g => g.Kode == s.Cabang)
                     ?? throw new AturanBisnisException("Gudang tidak ditemukan");
        _judulKartu.Text = $"Kartu stok · {s.Nama} · {s.Cabang}";
        _kartu.ItemsSource = await new LaporanRepository(K.Db).KartuStokAsync(s.BarangId, gudang.Id, _dari.SelectedDate ?? DateTime.Today, _sampai.SelectedDate ?? DateTime.Today);
    }
}
