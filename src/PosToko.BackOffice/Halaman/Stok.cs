using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Data;
using PosToko.Printing;
using PosToko.Ui;

namespace PosToko.BackOffice.Halaman;

/// <summary>
/// Mutasi antar cabang (mockup BO-Mutasi): Draft → Dikirim (stok asal berkurang) → Diterima (stok tujuan bertambah) → Selesai.
/// Selisih (pecah/hilang di jalan) tercatat per baris.
/// </summary>
public sealed class MutasiHalaman : HalamanDasar
{
    public sealed class BarisKirim : BarisVm
    {
        public required Barang Barang { get; init; }
        public string Kode => Barang.Kode;
        public string Nama => Barang.Nama;
        private List<string>? _daftar;
        public List<string> DaftarSatuan => _daftar ??= Barang.Satuan.OrderBy(s => s.Isi).Select(s => s.Satuan).ToList();
        private string _satuan = "";
        public string Satuan { get => _satuan; set { if (!string.IsNullOrEmpty(value)) _satuan = value; } }
        public string Qty { get; set; } = "1";
        public string Keterangan { get; set; } = "";
        public string Stok { get; init; } = "";
    }
    public sealed class BarisTerimaVm : BarisVm
    {
        public required BarisMutasi M { get; init; }
        public string Nama => M.Nama;
        public string Satuan => M.Satuan;
        public string Dikirim => Format.Angka(M.QtyKirim);
        public string Diterima { get; set; } = "";
        public string Keterangan { get; set; } = "";
    }

    private readonly ObservableCollection<BarisKirim> _kirim = new();
    private readonly DataGrid _gKirim = Rakit.Tabel(true);
    private readonly ComboBox _ke = Rakit.Combo(null, 220, nameof(Pilihan.Nama));
    private readonly TextBox _kendaraan = Rakit.Kotak(null, 140), _sopir = Rakit.Kotak(null, 160), _ket = Rakit.Kotak(null, 260), _kode = Rakit.Kotak(null, 240);
    private readonly DataGrid _daftar = Rakit.Tabel();
    private readonly DataGrid _detail = Rakit.Tabel();
    private readonly StackPanel _langkah = new() { Orientation = Orientation.Horizontal };
    private readonly TextBlock _infoDetail = Rakit.Teks("", 13, true);
    private DokumenMutasi? _dok;

    public MutasiHalaman(KonteksBo k) : base(k)
    {
        _daftar.Kolom("No", nameof(MutasiRepository.BarisDaftar.No), 150);
        _daftar.Kolom("Arah", nameof(MutasiRepository.BarisDaftar.Arah), 100);
        _daftar.Kolom("Status", nameof(MutasiRepository.BarisDaftar.StatusTeks), 90);
        _daftar.Kolom("Dibuat", nameof(MutasiRepository.BarisDaftar.Dibuat), 100, format: "dd-MM-yy");
        _daftar.SelectionChanged += async (_, _) => await Aman(DetailAsync);
        _detail.Kolom("Barang", nameof(BarisMutasi.Nama));
        _detail.Kolom("Satuan", nameof(BarisMutasi.Satuan), 70);
        _detail.Kolom("Dikirim", nameof(BarisMutasi.QtyKirim), 80, true, format: "#,0.###");
        _detail.Kolom("Diterima", nameof(BarisMutasi.QtyTerima), 80, true, format: "#,0.###");
        _detail.Kolom("Selisih", nameof(BarisMutasi.Selisih), 70, true, format: "#,0.###");
        _detail.Kolom("Keterangan", nameof(BarisMutasi.KeteranganTerima), 160);

        var tombolDetail = Rakit.Baris(Rakit.Tombol("Cetak Surat Jalan Mutasi", async () => await CetakAsync()));
        if (!k.ModePusat)
        {
            tombolDetail.Children.Insert(0, Rakit.Tombol("Kirim Sekarang", async () => await KirimDraftAsync()));
            tombolDetail.Children.Insert(0, Rakit.Tombol("Konfirmasi Terima", async () => await TerimaAsync(), utama: true));
        }
        var kanan = new StackPanel();
        kanan.Children.Add(_langkah);
        kanan.Children.Add(_infoDetail);
        kanan.Children.Add(_detail);
        kanan.Children.Add(tombolDetail);
        kanan.Children.Add(Rakit.Teks("Selisih dicatat sebagai barang rusak/hilang dalam perjalanan dan masuk laporan laba rugi Pusat.", 12, warna: Tema.Redup));
        var daftarSp = Bantu.DuaKolom(Bantu.Tumpuk(Rakit.Baris(Rakit.Tombol("Muat ulang", async () => await Aman(MuatAsync))), _daftar), kanan, 470);

        if (k.ModePusat) { Content = Rakit.Halaman("Mutasi Antar Cabang", null, daftarSp, Status); return; }

        _gKirim.ItemsSource = _kirim;
        _gKirim.Kolom("Kode", nameof(BarisKirim.Kode), 110);
        _gKirim.Kolom("Barang", nameof(BarisKirim.Nama));
        _gKirim.Kolom("Stok", nameof(BarisKirim.Stok), 120, true);
        _gKirim.KolomPilihan("Satuan", nameof(BarisKirim.Satuan), nameof(BarisKirim.DaftarSatuan), 90);
        _gKirim.Kolom("Qty kirim", nameof(BarisKirim.Qty), 90, true, true);
        _gKirim.Kolom("Keterangan", nameof(BarisKirim.Keterangan), 200, bisaUbah: true);
        _gKirim.PreviewKeyDown += (_, e) => { if (e.Key == Key.Delete && _gKirim.SelectedItem is BarisKirim b && Keyboard.FocusedElement is not TextBox) { _kirim.Remove(b); e.Handled = true; } };
        _kode.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await TambahAsync(); } };
        var header = Rakit.Form(Rakit.Isian("Dari", Rakit.Teks(k.Toko!.NamaCabang, 14, true), 160), Rakit.Isian("Ke cabang", _ke, 230),
                                Rakit.Isian("Kendaraan", _kendaraan, 150), Rakit.Isian("Sopir", _sopir, 170), Rakit.Isian("Keterangan", _ket, 270));
        var masuk = Rakit.Baris(Rakit.Teks("Kode / barcode  "), _kode, Rakit.Tombol("Tambah", async () => await TambahAsync()));
        var bawah = Rakit.Baris(Rakit.Tombol("Kirim Sekarang (stok berkurang)", async () => await BuatAsync(true), utama: true),
                                Rakit.Tombol("Simpan Draft", async () => await BuatAsync(false)), Rakit.Tombol("Kosongkan", () => _kirim.Clear()));
        var baru = Bantu.Tumpuk(new StackPanel { Children = { header, masuk } }, _gKirim, bawah);
        var tab = new TabControl();
        tab.Items.Add(new TabItem { Header = "Daftar & Terima Mutasi", Content = new Border { Padding = new Thickness(10), Child = daftarSp } });
        tab.Items.Add(new TabItem { Header = "+ Mutasi Keluar Baru", Content = new Border { Padding = new Thickness(10), Child = baru } });
        Content = Rakit.Halaman("Mutasi Antar Cabang", null, tab, Status);
    }

    protected override async Task MuatAsync()
    {
        var gudang = K.ModePusat ? (await new OrganisasiRepository(K.Db).GudangAsync(K.FilterCabang)).Select(g => g.Id).FirstOrDefault() : K.Toko!.GudangId;
        _daftar.ItemsSource = await new MutasiRepository(K.Db).DaftarAsync(K.ModePusat && K.FilterCabang is null ? null : gudang);
        if (!K.ModePusat && _ke.ItemsSource is null)
            _ke.ItemsSource = (await new OrganisasiRepository(K.Db).GudangAsync()).Where(g => g.Id != K.Toko!.GudangId).ToList();
        if (_ke.SelectedIndex < 0 && _ke.Items.Count > 0) _ke.SelectedIndex = 0;
        var masuk = (_daftar.ItemsSource as List<MutasiRepository.BarisDaftar>)?.Count(m => m.Status == "DIKIRIM" && m.KeGudangId == K.Toko?.GudangId) ?? 0;
        Status.Pesan(masuk > 0 ? $"{masuk} mutasi masuk menunggu konfirmasi terima" : "");
    }

    private async Task DetailAsync()
    {
        _langkah.Children.Clear();
        if (_daftar.SelectedItem is not MutasiRepository.BarisDaftar m) { _dok = null; _detail.ItemsSource = null; return; }
        _dok = await new MutasiRepository(K.Db).AmbilAsync(m.Id);
        var urutan = new[] { ("DRAFT", "1 · Draft"), ("DIKIRIM", "2 · Dikirim"), ("SELESAI", "3 · Diterima & selesai") };
        var posisi = Array.FindIndex(urutan, u => u.Item1 == _dok!.Status);
        for (var i = 0; i < urutan.Length; i++)
        {
            var b = Rakit.Tombol(urutan[i].Item2, null, utama: i <= posisi);
            b.IsHitTestVisible = false;
            _langkah.Children.Add(b);
        }
        _infoDetail.Text = $"{_dok!.No} · {_dok.Dari} → {_dok.Ke} · kirim {(_dok.TglKirim?.ToString("dd-MM-yyyy HH:mm") ?? "-")} · " +
                           $"terima {(_dok.TglTerima?.ToString("dd-MM-yyyy HH:mm") ?? "-")} · {_dok.Kendaraan} {_dok.Sopir}";
        _detail.ItemsSource = _dok.Baris;
    }

    private async Task TambahAsync()
    {
        await Aman(async () =>
        {
            var h = await Bantu.CariBarangAsync(Jendela, K, K.Toko!.CabangId, _kode.Text);
            if (h is not { } x) return;
            var stok = (await new BarangRepository(K.Db).StokAsync(K.Toko.GudangId, [x.Barang.Id])).GetValueOrDefault(x.Barang.Id);
            _kirim.Add(new BarisKirim { Barang = x.Barang, Satuan = x.Barang.Satuan.OrderByDescending(s => s.Isi).First().Satuan, Stok = KonversiSatuan.Teks(x.Barang, stok) });
            _kode.Text = "";
        });
        _kode.Focus();
    }

    private async Task BuatAsync(bool kirim)
    {
        _gKirim.CommitEdit(DataGridEditingUnit.Row, true);
        if (_ke.SelectedItem is not Pilihan ke) { Status.Pesan("Pilih cabang tujuan", true); return; }
        if (kirim && !Dialog.Tanya(Jendela, $"Kirim {_kirim.Count} barang ke {ke.Nama}? Stok {K.Toko!.NamaCabang} langsung berkurang.")) return;
        await Aman(async () =>
        {
            var baris = _kirim.Select(b => new MutasiRepository.BarisKirim(b.Barang.Id, b.Satuan, b.Barang.IsiDari(b.Satuan), Angka.Parse(b.Qty),
                string.IsNullOrWhiteSpace(b.Keterangan) ? null : b.Keterangan)).ToList();
            var (id, no) = await new MutasiRepository(K.Db).BuatAsync(K.Toko!, ke.Id, _kendaraan.Text, _sopir.Text, _ket.Text, baris, kirim, K.Pengguna.Id);
            _kirim.Clear();
            Status.Pesan($"Mutasi {no} " + (kirim ? "dikirim. Cabang tujuan akan melihatnya setelah sinkron." : "disimpan sebagai draft."));
            await MuatAsync();
            if (kirim)
            {
                var dok = await new MutasiRepository(K.Db).AmbilAsync(id);
                PratinjauWindow.Tampil(Jendela, "Surat Jalan " + no, DokumenTeks.SuratJalanMutasi(await K.KopAsync(), dok!), K.Printer);
            }
        });
    }

    private async Task KirimDraftAsync()
    {
        if (_dok is null || _dok.Status != "DRAFT" || _dok.DariKode != K.Toko!.CabangKode) { Status.Pesan("Pilih mutasi DRAFT milik cabang ini", true); return; }
        if (!Dialog.Tanya(Jendela, $"Kirim {_dok.No}? Stok langsung berkurang.")) return;
        await Aman(async () => { await new MutasiRepository(K.Db).KirimAsync(_dok.Id, K.Pengguna.Id, K.Toko.CabangKode); await MuatAsync(); }, "Mutasi dikirim");
    }

    private async Task TerimaAsync()
    {
        if (_dok is null || _dok.Status != "DIKIRIM" || _dok.KeKode != K.Toko!.CabangKode) { Status.Pesan("Pilih mutasi berstatus Dikirim yang tujuannya cabang ini", true); return; }
        var baris = new ObservableCollection<BarisTerimaVm>(_dok.Baris.Select(b => new BarisTerimaVm { M = b, Diterima = Format.Angka(b.QtyKirim) }));
        var g = Rakit.Tabel(true);
        g.ItemsSource = baris; g.Height = 300;
        g.Kolom("Barang", nameof(BarisTerimaVm.Nama));
        g.Kolom("Satuan", nameof(BarisTerimaVm.Satuan), 70);
        g.Kolom("Dikirim", nameof(BarisTerimaVm.Dikirim), 80, true);
        g.Kolom("Diterima", nameof(BarisTerimaVm.Diterima), 90, true, true);
        g.Kolom("Keterangan (mis. 1 pecah)", nameof(BarisTerimaVm.Keterangan), 200, bisaUbah: true);
        var sp = new StackPanel();
        sp.Children.Add(Rakit.Teks($"{_dok.No} dari {_dok.Dari}. Hitung barang yang datang, ubah kolom Diterima jika ada yang kurang/pecah.", 13));
        sp.Children.Add(g);
        var w = Dialog.Jendela(Jendela, "Konfirmasi Terima Mutasi", sp, 760, teksOk: "Konfirmasi Terima");
        if (w.ShowDialog() != true) return;
        g.CommitEdit(DataGridEditingUnit.Row, true);
        await Aman(async () =>
        {
            var isi = baris.Select(b => new MutasiRepository.BarisTerima(b.M.MutasiDetailId, Angka.Parse(b.Diterima), string.IsNullOrWhiteSpace(b.Keterangan) ? null : b.Keterangan)).ToList();
            await new MutasiRepository(K.Db).TerimaAsync(K.Toko, _dok.Id, isi, null, K.Pengguna.Id);
            await MuatAsync();
        }, "Mutasi diterima, stok bertambah");
    }

    private async Task CetakAsync()
    {
        if (_dok is null) return;
        await Aman(async () => PratinjauWindow.Tampil(Jendela, "Surat Jalan " + _dok.No, DokumenTeks.SuratJalanMutasi(await K.KopAsync(), _dok), K.Printer));
    }
}

/// <summary>
/// Stok opname (mockup BO-Opname). Toko: mulai (stok sistem dikunci), isi hitung fisik (boleh campur satuan "11 CRT + 1 KLG"),
/// ajukan ke Owner. Pusat: lihat nilai selisih, setujui / tolak. Posting stok terjadi di server toko.
/// </summary>
public sealed class OpnameHalaman : HalamanDasar
{
    public sealed class BarisHitung : BarisVm
    {
        public required OpnameRepository.BarisOpname O { get; init; }
        public required Barang? Barang { get; init; }
        public string Kode => O.Kode;
        public string Nama => O.Nama;
        public string Sistem => O.StokSistemTeks;
        private string _fisik = "";
        public string Fisik
        {
            get => _fisik;
            set { _fisik = value; Hitung(); UbahSemua(); }
        }
        public string Keterangan { get; set; } = "";
        public decimal? QtyFisik { get; private set; }
        public string Selisih { get; private set; } = "";
        public string Nilai => O.NilaiSelisih == 0 ? "" : Format.Angka(O.NilaiSelisih);

        public void Hitung()
        {
            if (string.IsNullOrWhiteSpace(_fisik)) { QtyFisik = null; Selisih = "belum"; return; }
            try
            {
                QtyFisik = Barang is null ? Angka.Parse(_fisik) : ParserQty.KeDasar(Barang, _fisik);
                var s = QtyFisik.Value - O.QtySistem;
                Selisih = s == 0 ? "0" : (s > 0 ? "+" : "−") + Format.Angka(Math.Abs(s)) + " " + O.SatuanDasar;
            }
            catch (AturanBisnisException) { QtyFisik = null; Selisih = "format?"; }
        }
    }

    private readonly DataGrid _riwayat = Rakit.Tabel();
    private readonly DataGrid _hitung = Rakit.Tabel(true);
    private readonly ObservableCollection<BarisHitung> _baris = new();
    private readonly TextBlock _ringkas = Rakit.Teks("", 13, true);
    private readonly ComboBox _kategori = Rakit.Combo(null, 200, nameof(Pilihan.Nama));
    private OpnameRepository.HeaderOpname? _h;

    public OpnameHalaman(KonteksBo k) : base(k)
    {
        _riwayat.Kolom("No", nameof(OpnameRepository.HeaderOpname.No), 150);
        _riwayat.Kolom("Cab", nameof(OpnameRepository.HeaderOpname.CabangKode), 45);
        _riwayat.Kolom("Tanggal", nameof(OpnameRepository.HeaderOpname.Tanggal), 85, format: "dd-MM-yy");
        _riwayat.Kolom("Status", nameof(OpnameRepository.HeaderOpname.Status), 90);
        _riwayat.Kolom("Ringkasan", nameof(OpnameRepository.HeaderOpname.Ringkasan));
        _riwayat.SelectionChanged += async (_, _) => await Aman(BukaAsync);
        _hitung.ItemsSource = _baris;
        _hitung.Kolom("Kode", nameof(BarisHitung.Kode), 110);
        _hitung.Kolom("Nama barang", nameof(BarisHitung.Nama));
        _hitung.Kolom("Stok sistem", nameof(BarisHitung.Sistem), 120, true);
        _hitung.Kolom("Hitung fisik", nameof(BarisHitung.Fisik), 140, bisaUbah: !k.ModePusat);
        _hitung.Kolom("Selisih", nameof(BarisHitung.Selisih), 100, true);
        if (k.BolehLihatHpp) _hitung.Kolom("Nilai selisih", nameof(BarisHitung.Nilai), 110, true);
        _hitung.Kolom("Keterangan", nameof(BarisHitung.Keterangan), 170, bisaUbah: !k.ModePusat);

        var kiri = new StackPanel();
        var alat = new WrapPanel();
        if (!k.ModePusat)
        {
            alat.Children.Add(_kategori);
            alat.Children.Add(Rakit.Tombol("+ Opname Baru", async () => await MulaiAsync(), utama: true));
            alat.Children.Add(Rakit.Tombol("Proses persetujuan", async () => await Aman(async () =>
            {
                var n = await new OpnameRepository(K.Db).ProsesPersetujuanAsync();
                await MuatAsync();
                Status.Pesan(n == 0 ? "Belum ada persetujuan baru dari Owner (tunggu sinkron)." : $"{n} opname diproses.");
            })));
        }
        alat.Children.Add(Rakit.Tombol("Muat ulang", async () => await Aman(MuatAsync)));
        kiri.Children.Add(alat);
        var kiriDp = Bantu.Tumpuk(kiri, _riwayat);

        var tombol = new WrapPanel();
        if (k.ModePusat)
        {
            tombol.Children.Add(Rakit.Tombol("Setujui & posting", async () => await PutuskanAsync(true), utama: true));
            tombol.Children.Add(Rakit.Tombol("Tolak (kembalikan ke toko)", async () => await PutuskanAsync(false)));
        }
        else
        {
            tombol.Children.Add(Rakit.Tombol("Simpan Sementara", async () => await SimpanAsync()));
            tombol.Children.Add(Rakit.Tombol("Ajukan Penyesuaian ke Owner", async () => await AjukanAsync(), utama: true));
        }
        tombol.Children.Add(Rakit.Tombol("Cetak Lembar Hitung", Cetak));
        var kanan = Bantu.Tumpuk(new StackPanel
        {
            Children =
            {
                _ringkas,
                Rakit.Teks(k.ModePusat ? "Setujui = stok toko disamakan dengan hitungan fisik (diposting di server toko saat sinkron)."
                                       : "Hitung fisik boleh campur satuan: \"11 CRT + 1 KLG\", \"3 DZ 4\", atau angka saja (satuan dasar). Kosong = belum dihitung.",
                           12, warna: Tema.Redup),
            },
        }, _hitung, tombol);
        Content = Rakit.Halaman("Stok Opname", null, Bantu.DuaKolom(kiriDp, kanan, 440), Status);
    }

    protected override async Task MuatAsync()
    {
        if (!K.ModePusat && _kategori.ItemsSource is null)
        {
            var kat = await new BarangRepository(K.Db).KategoriAsync();
            kat.Insert(0, new Pilihan { Id = Guid.Empty, Nama = "Semua kategori" });
            _kategori.ItemsSource = kat; _kategori.SelectedIndex = 0;
        }
        var gudang = K.ModePusat ? (K.FilterCabang is { } c ? (await new OrganisasiRepository(K.Db).GudangAsync(c)).Select(g => (Guid?)g.Id).FirstOrDefault() : null) : K.Toko!.GudangId;
        var daftar = await new OpnameRepository(K.Db).DaftarAsync(gudang, null);
        _riwayat.ItemsSource = daftar;
        if (K.ModePusat)
        {
            var tunggu = daftar.Count(d => d.Status == "DIAJUKAN" && d.Keputusan is null);
            Status.Pesan(tunggu > 0 ? $"{tunggu} opname menunggu persetujuan Owner" : "Tidak ada opname yang menunggu persetujuan");
        }
    }

    private async Task BukaAsync()
    {
        _baris.Clear();
        _h = _riwayat.SelectedItem as OpnameRepository.HeaderOpname;
        if (_h is null) { _ringkas.Text = ""; return; }
        var repo = new OpnameRepository(K.Db);
        var isi = await repo.BarisAsync(_h.Id, K.BolehLihatHpp);
        var barang = (await new BarangRepository(K.Db).MuatSemuaAsync(K.Toko?.CabangId ?? Guid.Empty)).ToDictionary(b => b.Id);
        foreach (var o in isi)
        {
            var b = new BarisHitung { O = o, Barang = barang.GetValueOrDefault(o.BarangId), Keterangan = o.Keterangan ?? "" };
            b.Fisik = o.FisikTeks ?? (o.QtyFisik is { } q ? Format.Angka(q) : "");
            _baris.Add(b);
        }
        _hitung.IsReadOnly = K.ModePusat || _h.Status != "HITUNG";
        Ringkas();
    }

    private void Ringkas()
    {
        if (_h is null) return;
        var dihitung = _baris.Count(b => b.QtyFisik is not null);
        var selisih = _baris.Where(b => b.QtyFisik is not null && b.QtyFisik != b.O.QtySistem).ToList();
        var nilai = K.BolehLihatHpp ? $" · nilai {Format.Rupiah(selisih.Sum(s => s.O.NilaiSelisih))}" : "";
        _ringkas.Text = $"{_h.No} · {_h.Gudang} · {_h.Status}{(_h.Keputusan is { } kp ? " · keputusan Owner: " + kp : "")} — " +
                        $"{dihitung} dari {_baris.Count} barang dihitung · {selisih.Count} selisih{nilai}";
    }

    private async Task MulaiAsync()
    {
        var kat = _kategori.SelectedItem is Pilihan p && p.Id != Guid.Empty ? new[] { p.Id } : null;
        var ket = Dialog.Input(Jendela, "Opname Baru", $"Keterangan (kategori: {(_kategori.SelectedItem as Pilihan)?.Nama}). Stok sistem dikunci sekarang.", "Opname " + DateTime.Today.ToString("MMMM yyyy", Format.Indonesia));
        if (ket is null) return;
        await Aman(async () =>
        {
            var id = await new OpnameRepository(K.Db).MulaiAsync(K.Toko!.GudangId, kat, ket, K.Pengguna.Id);
            await MuatAsync();
            _riwayat.SelectedItem = (_riwayat.ItemsSource as List<OpnameRepository.HeaderOpname>)?.FirstOrDefault(h => h.Id == id);
        }, "Opname dimulai. Isi kolom Hitung fisik.");
    }

    private async Task<bool> SimpanAsync()
    {
        _hitung.CommitEdit(DataGridEditingUnit.Row, true);
        if (_h is null || _h.Status != "HITUNG") { Status.Pesan("Pilih opname berstatus HITUNG", true); return false; }
        var salah = _baris.FirstOrDefault(b => b.Selisih == "format?");
        if (salah is not null) { Status.Pesan($"Hitung fisik {salah.Nama} tidak bisa dibaca: '{salah.Fisik}'", true); return false; }
        return await Aman(async () =>
        {
            await new OpnameRepository(K.Db).SimpanHitungAsync(_h.Id, _baris.Select(b => new OpnameRepository.IsiHitung(b.O.Id, b.QtyFisik,
                string.IsNullOrWhiteSpace(b.Fisik) ? null : b.Fisik, string.IsNullOrWhiteSpace(b.Keterangan) ? null : b.Keterangan)).ToList(), K.Pengguna.Id);
            Ringkas();
        }, "Hitungan tersimpan");
    }

    private async Task AjukanAsync()
    {
        if (!await SimpanAsync() || _h is null) return;
        if (!Dialog.Tanya(Jendela, $"Ajukan {_h.No} ke Owner? Setelah diajukan hitungan tidak bisa diubah. Barang yang belum dihitung dilewati.")) return;
        await Aman(async () => { await new OpnameRepository(K.Db).AjukanAsync(_h.Id, K.Pengguna.Id, K.Toko!.CabangKode); await MuatAsync(); },
                   "Opname diajukan. Stok disesuaikan setelah Owner menyetujui.");
    }

    private async Task PutuskanAsync(bool setuju)
    {
        if (_h is null || _h.Status != "DIAJUKAN") { Status.Pesan("Pilih opname berstatus DIAJUKAN", true); return; }
        if (!K.Pengguna.Boleh(Izin.OpnamePosting)) { Status.Pesan("Tidak punya izin posting opname", true); return; }
        var catatan = Dialog.Input(Jendela, setuju ? "Setujui Opname" : "Tolak Opname", setuju ? "Catatan (boleh kosong)" : "Alasan penolakan / yang perlu dihitung ulang");
        if (catatan is null) return;
        await Aman(async () => { await new OpnameRepository(K.Db).PutuskanAsync(_h.Id, setuju, catatan, K.Pengguna.Id); await MuatAsync(); },
                   setuju ? "Disetujui. Stok toko disesuaikan saat sinkron berikutnya." : "Ditolak. Toko bisa menghitung ulang.");
    }

    private void Cetak()
    {
        if (_h is null) return;
        var o = new List<string> { $"LEMBAR HITUNG STOK OPNAME — {_h.No}", $"{_h.Gudang} · {_h.Tanggal:dd-MM-yyyy} · {_h.Kategori ?? "semua kategori"}", new string('=', 80),
            $"{"Kode",-13}{"Nama barang",-38}{"Satuan",-8}{"Hitung fisik",-21}", new string('-', 80) };
        o.AddRange(_baris.Select(b => $"{Teks2.Kiri(b.Kode, 12)} {Teks2.Kiri(b.Nama, 37)} {Teks2.Kiri(b.O.SatuanDasar, 7)} ....................."));
        o.Add(new string('-', 80)); o.Add("Dihitung oleh: ..................    Diperiksa: ..................");
        PratinjauWindow.Tampil(Jendela, "Lembar Hitung " + _h.No, o, K.Printer);
    }
}

/// <summary>Kas masuk / keluar (biaya toko). Biaya masuk laporan laba rugi Pusat.</summary>
public sealed class KasHalaman : HalamanDasar
{
    private readonly DataGrid _daftar = Rakit.Tabel();
    private readonly DatePicker _dari = Rakit.Tanggal(DateTime.Today.AddDays(-30)), _sampai = Rakit.Tanggal();
    private readonly ComboBox _jenis = Rakit.Combo(new[] { "KELUAR", "MASUK" }, 110);
    private readonly ComboBox _kategori = Rakit.Combo(KasRepository.KategoriKeluar, 220);
    private readonly TextBox _jumlah = Rakit.Kotak(null, 130, true), _ket = Rakit.Kotak(null, 300);
    private readonly DatePicker _tgl = Rakit.Tanggal();

    public KasHalaman(KonteksBo k) : base(k)
    {
        _daftar.Kolom("No", nameof(KasRepository.BarisKas.No), 150);
        _daftar.Kolom("Tanggal", nameof(KasRepository.BarisKas.TanggalTeks), 90);
        _daftar.Kolom("Cab", nameof(KasRepository.BarisKas.Cabang), 50);
        _daftar.Kolom("Kategori", nameof(KasRepository.BarisKas.Kategori), 180);
        _daftar.Kolom("Jumlah", nameof(KasRepository.BarisKas.JumlahTeks), 120, true);
        _daftar.Kolom("Keterangan", nameof(KasRepository.BarisKas.Keterangan));
        _daftar.Kolom("Shift", nameof(KasRepository.BarisKas.Shift), 70);
        _daftar.Kolom("Oleh", nameof(KasRepository.BarisKas.Oleh), 100);
        _jenis.SelectedIndex = 0; _kategori.SelectedIndex = 0;
        _jenis.SelectionChanged += (_, _) => { _kategori.ItemsSource = _jenis.SelectedIndex == 1 ? KasRepository.KategoriMasuk : KasRepository.KategoriKeluar; _kategori.SelectedIndex = 0; };
        var alat = Rakit.Baris(Rakit.Teks("Dari "), _dari, Rakit.Teks(" s/d "), _sampai, Rakit.Tombol("Tampilkan", async () => await Aman(MuatAsync)),
                               Rakit.Tombol("CSV", () => Bantu.EksporCsv(Jendela, "kas", _daftar)));
        UIElement atas = alat;
        if (!k.ModePusat)
        {
            alat.Children.Add(Rakit.Tombol("Batalkan baris", async () => await BatalAsync()));
            var form = Rakit.Kartu(Rakit.Form(Rakit.Isian("Tanggal", _tgl, 140), Rakit.Isian("Jenis", _jenis, 120), Rakit.Isian("Kategori", _kategori, 230),
                Rakit.Isian("Jumlah (Rp)", _jumlah, 140), Rakit.Isian("Keterangan", _ket, 310),
                Rakit.Isian(" ", Rakit.Tombol("Simpan", async () => await SimpanAsync(), utama: true), 110)));
            atas = new StackPanel { Children = { form, alat } };
        }
        Content = Rakit.Halaman("Kas Masuk / Keluar", null, Bantu.Tumpuk(atas, _daftar), Status);
    }

    protected override async Task MuatAsync()
    {
        var d = await new KasRepository(K.Db).DaftarAsync(K.FilterCabang, _dari.SelectedDate ?? DateTime.Today, _sampai.SelectedDate ?? DateTime.Today);
        _daftar.ItemsSource = d;
        Status.Pesan($"Keluar {Format.Rupiah(d.Where(x => x.Jenis == "KELUAR").Sum(x => x.Jumlah))} · Masuk {Format.Rupiah(d.Where(x => x.Jenis == "MASUK").Sum(x => x.Jumlah))}");
    }

    private async Task SimpanAsync()
    {
        if (!Angka.TryParse(_jumlah.Text, out var j)) { Status.Pesan("Isi jumlah", true); return; }
        await Aman(async () =>
        {
            var (_, no) = await new KasRepository(K.Db).SimpanAsync(K.Toko!, (string)_jenis.SelectedItem, (string)_kategori.SelectedItem, j, _ket.Text, null, K.Pengguna.Id, _tgl.SelectedDate);
            _jumlah.Text = ""; _ket.Text = "";
            await MuatAsync();
            Status.Pesan($"Kas {no} tersimpan");
        });
    }

    private async Task BatalAsync()
    {
        if (_daftar.SelectedItem is not KasRepository.BarisKas b) return;
        if (!Dialog.Tanya(Jendela, $"Batalkan {b.No} ({b.JumlahTeks})?")) return;
        await Aman(async () => { await new KasRepository(K.Db).BatalAsync(b.Id, K.Pengguna.Id, K.Toko!.CabangKode); await MuatAsync(); }, "Dibatalkan");
    }
}
