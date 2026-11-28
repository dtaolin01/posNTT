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

/// <summary>Pesanan Beli (PO) ke supplier — dibuat Pusat, turun ke toko tujuan lewat sinkron.</summary>
public sealed class PoHalaman : HalamanDasar
{
    public sealed class BarisPo : BarisVm
    {
        public required Barang Barang { get; init; }
        public string Kode => Barang.Kode;
        public string Nama => Barang.Nama;
        private List<string>? _daftar;
        public List<string> DaftarSatuan => _daftar ??= Barang.Satuan.OrderBy(s => s.Isi).Select(s => s.Satuan).ToList();
        private string _satuan = "";
        public string Satuan { get => _satuan; set { if (string.IsNullOrEmpty(value)) return; _satuan = value; UbahSemua(); } }
        private string _qty = "1", _harga = "";
        public string Qty { get => _qty; set { _qty = value; UbahSemua(); } }
        public string Harga { get => _harga; set { _harga = value; UbahSemua(); } }
        public decimal NilaiQty => Angka.TryParse(Qty, out var q) ? q : 0;
        public decimal NilaiHarga => Angka.TryParse(Harga, out var h) ? h : 0;
        public string Jumlah => Format.Angka(Format.BulatRupiah(NilaiQty * NilaiHarga));
        public string Isi => $"= {Format.Angka(Barang.IsiDari(Satuan))} {Barang.SatuanDasar}";
    }

    private readonly ObservableCollection<BarisPo> _baris = new();
    private readonly ComboBox _cabang = Rakit.Combo(null, 150, nameof(Pilihan.Nama));
    private readonly ComboBox _supplier = Rakit.Combo(null, 260);
    private readonly DatePicker _kirim = Rakit.Tanggal(DateTime.Today.AddDays(7));
    private readonly TextBox _tempo = Rakit.Kotak("30", 70, true);
    private readonly TextBox _ket = Rakit.Kotak(null, 280);
    private readonly TextBox _kode = Rakit.Kotak(null, 260);
    private readonly DataGrid _grid = Rakit.Tabel(true);
    private readonly TextBlock _total = Rakit.Teks("", 15, true);
    private readonly DataGrid _daftar = Rakit.Tabel();
    private readonly CheckBox _terbuka = Rakit.Cek("Hanya yang belum selesai", true);

    public PoHalaman(KonteksBo k) : base(k)
    {
        _grid.ItemsSource = _baris;
        _grid.Kolom("Kode", nameof(BarisPo.Kode), 110);
        _grid.Kolom("Nama barang", nameof(BarisPo.Nama));
        _grid.KolomPilihan("Satuan beli", nameof(BarisPo.Satuan), nameof(BarisPo.DaftarSatuan), 100);
        _grid.Kolom("Isi", nameof(BarisPo.Isi), 100);
        _grid.Kolom("Qty", nameof(BarisPo.Qty), 80, true, true);
        _grid.Kolom("Harga / satuan beli", nameof(BarisPo.Harga), 140, true, true);
        _grid.Kolom("Jumlah", nameof(BarisPo.Jumlah), 130, true);
        _grid.CellEditEnding += (_, _) => Dispatcher.InvokeAsync(HitungTotal);
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && _grid.SelectedItem is BarisPo b && Keyboard.FocusedElement is not TextBox) { _baris.Remove(b); HitungTotal(); e.Handled = true; }
        };
        _kode.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await TambahAsync(); } };
        _supplier.SelectionChanged += (_, _) => { if (_supplier.SelectedItem is SupplierRepository.BarisSupplier s) _tempo.Text = s.TempoHari.ToString(); };

        var header = Rakit.Form(Rakit.Isian("Kirim ke cabang", _cabang, 160), Rakit.Isian("Supplier", _supplier, 270),
                                Rakit.Isian("Kirim paling lambat", _kirim, 150), Rakit.Isian("Tempo bayar (hari)", _tempo, 120), Rakit.Isian("Keterangan", _ket, 290));
        var masuk = Rakit.Baris(Rakit.Teks("Kode / barcode  "), _kode, Rakit.Tombol("Tambah", async () => await TambahAsync()),
                                Rakit.Teks("  Harga terisi dari harga beli terakhir · Del hapus baris", 12, warna: Tema.Redup));
        var bawah = Rakit.Baris(_total, new Border { Width = 20 }, Rakit.Tombol("Simpan & Cetak PO  F10", async () => await SimpanAsync(), utama: true),
                                Rakit.Tombol("Kosongkan", () => { _baris.Clear(); HitungTotal(); }));
        var baru = Bantu.Tumpuk(new StackPanel { Children = { header, masuk } }, _grid, bawah);

        _daftar.Kolom("No", nameof(PembelianRepository.BarisPo.No), 160);
        _daftar.Kolom("Tanggal", nameof(PembelianRepository.BarisPo.Tanggal), 100, format: "dd-MM-yyyy");
        _daftar.Kolom("Cabang", nameof(PembelianRepository.BarisPo.CabangKode), 70);
        _daftar.Kolom("Supplier", nameof(PembelianRepository.BarisPo.Supplier));
        _daftar.Kolom("Kirim paling lambat", nameof(PembelianRepository.BarisPo.KirimPalingLambat), 140, format: "dd-MM-yyyy");
        _daftar.Kolom("Total", nameof(PembelianRepository.BarisPo.Total), 130, true, format: "#,0");
        _daftar.Kolom("Status", nameof(PembelianRepository.BarisPo.StatusGabungan), 100);
        _daftar.MouseDoubleClick += async (_, _) => await LihatAsync();
        _terbuka.Checked += async (_, _) => await Aman(DaftarAsync);
        _terbuka.Unchecked += async (_, _) => await Aman(DaftarAsync);
        var alat = Rakit.Baris(_terbuka, Rakit.Tombol("Muat ulang", async () => await Aman(DaftarAsync)), Rakit.Tombol("Lihat / Cetak", async () => await LihatAsync()),
            Rakit.Tombol("Tutup PO (sisa tidak dikirim)", async () => await StatusAsync("SELESAI")), Rakit.Tombol("Batalkan PO", async () => await StatusAsync("BATAL")));
        var tab = new TabControl();
        tab.Items.Add(new TabItem { Header = "PO Baru", Content = new Border { Padding = new Thickness(10), Child = baru } });
        tab.Items.Add(new TabItem { Header = "Daftar PO", Content = new Border { Padding = new Thickness(10), Child = Bantu.Tumpuk(alat, _daftar) } });
        Content = Rakit.Halaman("Pesanan Beli (PO)", null, tab, Status);
        PreviewKeyDown += async (_, e) => { if (e.Key == Key.F10) { e.Handled = true; await SimpanAsync(); } };
        HitungTotal();
    }

    protected override async Task MuatAsync()
    {
        _cabang.ItemsSource = K.Cabang;
        _cabang.SelectedItem = K.Cabang.FirstOrDefault(c => c.Id == K.FilterCabang) ?? K.Cabang.FirstOrDefault();
        _supplier.ItemsSource = (await new SupplierRepository(K.Db).DaftarAsync(null, false)).Where(s => s.Aktif).ToList();
        if (_supplier.SelectedIndex < 0 && _supplier.Items.Count > 0) _supplier.SelectedIndex = 0;
        await DaftarAsync();
    }

    private async Task DaftarAsync() => _daftar.ItemsSource = await new PembelianRepository(K.Db).DaftarPoAsync(K.FilterCabang, _terbuka.IsChecked == true, true);

    private void HitungTotal()
    {
        var sub = _baris.Sum(b => Format.BulatRupiah(b.NilaiQty * b.NilaiHarga));
        var ppn = Format.BulatRupiah(sub * K.PpnPersen / 100);
        _total.Text = $"Subtotal {Format.Angka(sub)}  ·  PPN {Format.Angka(ppn)}  ·  TOTAL {Format.Rupiah(sub + ppn)}";
    }

    private async Task TambahAsync()
    {
        await Aman(async () =>
        {
            var cab = (_cabang.SelectedItem as Pilihan)?.Id ?? Guid.Empty;
            var h = await Bantu.CariBarangAsync(Jendela, K, cab, _kode.Text);
            if (h is not { } x) return;
            var beli = (await new BarangRepository(K.Db).HppAsync(x.Barang.Id)).Where(i => i.BeliTerakhir is not null).Select(i => i.BeliTerakhir!.Value).FirstOrDefault();
            var satuanBesar = x.Barang.Satuan.OrderByDescending(s => s.Isi).First();
            var b = new BarisPo { Barang = x.Barang, Satuan = satuanBesar.Satuan, Harga = beli > 0 ? Format.Angka(Math.Round(beli * satuanBesar.Isi)) : "" };
            _baris.Add(b);
            _kode.Text = "";
            HitungTotal();
            _grid.SelectedItem = b;
        });
        _kode.Focus();
    }

    private async Task SimpanAsync()
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_cabang.SelectedItem is not Pilihan cab || _supplier.SelectedItem is not SupplierRepository.BarisSupplier sup) { Status.Pesan("Pilih cabang & supplier", true); return; }
        await Aman(async () =>
        {
            var baris = _baris.Select(b => new PembelianRepository.BarisPoBaru(b.Barang.Id, b.Satuan, b.Barang.IsiDari(b.Satuan), b.NilaiQty, b.NilaiHarga)).ToList();
            var (id, no) = await new PembelianRepository(K.Db).SimpanPoAsync(cab.Id, sup.Id, _kirim.SelectedDate, int.TryParse(_tempo.Text, out var t) ? t : 0,
                string.IsNullOrWhiteSpace(_ket.Text) ? null : _ket.Text, baris, K.PpnPersen, K.Pengguna.Id);
            _baris.Clear(); HitungTotal();
            Status.Pesan($"PO {no} tersimpan. Akan muncul di toko {cab.Kode} setelah sinkron.");
            await CetakAsync(id);
            await DaftarAsync();
        });
    }

    private async Task CetakAsync(Guid id)
    {
        var po = await new PembelianRepository(K.Db).AmbilPoAsync(id, true) ?? throw new AturanBisnisException("PO tidak ditemukan");
        PratinjauWindow.Tampil(Jendela, "PO " + po.No, DokumenTeks.Po(await K.KopAsync(), po), K.Printer);
    }

    private async Task LihatAsync()
    {
        if (_daftar.SelectedItem is PembelianRepository.BarisPo p) await Aman(() => CetakAsync(p.Id));
    }

    private async Task StatusAsync(string status)
    {
        if (_daftar.SelectedItem is not PembelianRepository.BarisPo p) return;
        if (!Dialog.Tanya(Jendela, status == "BATAL" ? $"Batalkan PO {p.No}?" : $"Tutup PO {p.No}? Sisa barang dianggap tidak akan dikirim.")) return;
        await Aman(async () => { await new PembelianRepository(K.Db).UbahStatusPoAsync(p.Id, status, K.Pengguna.Id); await DaftarAsync(); }, "Status PO diubah");
    }
}

/// <summary>
/// Penerimaan Barang (mockup BO-Pembelian). Di TOKO: pilih PO dari Pusat, isi jumlah yang benar-benar datang.
/// Harga beli tidak terlihat di toko — diambil dari PO oleh database. Stok &amp; HPP terhitung otomatis.
/// Di PUSAT: daftar penerimaan semua cabang lengkap dengan nilai.
/// </summary>
public sealed class PenerimaanHalaman : HalamanDasar
{
    public sealed class BarisTerima : BarisVm
    {
        public required BarisBeli Po { get; init; }
        public string Nama => Po.Nama;
        public string Satuan => Po.Satuan;
        public string Pesan => Format.Angka(Po.QtyPesan);
        public string Sudah => Po.QtyDiterima > 0 ? Format.Angka(Po.QtyDiterima) : "";
        public string Sisa => Format.Angka(Po.SisaPesan);
        private string _terima = "";
        public string Terima { get => _terima; set { _terima = value; UbahSemua(); } }
        public string StokMasuk => Angka.TryParse(Terima, out var q) && q > 0 ? $"+{Format.Angka(q * Po.Isi)} {Po.SatuanDasar}" : "";
        public string Catatan { get; set; } = "";
        public string Exp { get; set; } = "";
    }

    private readonly ComboBox _po = Rakit.Combo(null, 420);
    private readonly ObservableCollection<BarisTerima> _baris = new();
    private readonly DataGrid _grid = Rakit.Tabel(true);
    private readonly TextBox _noFaktur = Rakit.Kotak(null, 160), _kendaraan = Rakit.Kotak(null, 130), _diperiksa = Rakit.Kotak(null, 160);
    private readonly ComboBox _cara = Rakit.Combo(new[] { "Kredit", "Tunai" }, 110);
    private readonly DataGrid _daftar = Rakit.Tabel();
    private readonly DatePicker _dari = Rakit.Tanggal(DateTime.Today.AddDays(-30)), _sampai = Rakit.Tanggal();
    private DokumenBeli? _dok;

    public PenerimaanHalaman(KonteksBo k) : base(k)
    {
        _daftar.Kolom("No", nameof(PembelianRepository.BarisPenerimaan.No), 160);
        _daftar.Kolom("Tanggal", nameof(PembelianRepository.BarisPenerimaan.Tanggal), 100, format: "dd-MM-yyyy");
        _daftar.Kolom("Cab", nameof(PembelianRepository.BarisPenerimaan.Cabang), 50);
        _daftar.Kolom("Supplier", nameof(PembelianRepository.BarisPenerimaan.Supplier));
        _daftar.Kolom("Ref PO", nameof(PembelianRepository.BarisPenerimaan.NoPo), 150);
        _daftar.Kolom("Faktur supplier", nameof(PembelianRepository.BarisPenerimaan.NoFakturSupplier), 130);
        _daftar.Kolom("Baris", nameof(PembelianRepository.BarisPenerimaan.JumlahBaris), 60, true);
        if (k.ModePusat) _daftar.Kolom("Total", nameof(PembelianRepository.BarisPenerimaan.Total), 120, true, format: "#,0");
        _daftar.MouseDoubleClick += async (_, _) => await LihatAsync();
        var alatDaftar = Rakit.Baris(Rakit.Teks("Dari "), _dari, Rakit.Teks(" s/d "), _sampai, Rakit.Tombol("Tampilkan", async () => await Aman(DaftarAsync)),
                                     Rakit.Tombol("Lihat / Cetak", async () => await LihatAsync()), Rakit.Tombol("CSV", () => Bantu.EksporCsv(Jendela, "penerimaan", _daftar)));
        var daftarSp = Bantu.Tumpuk(alatDaftar, _daftar);
        if (k.ModePusat)
        {
            Content = Rakit.Halaman("Penerimaan Barang", null, Bantu.Tumpuk(
                Rakit.Teks("Penerimaan dicatat di toko yang menerima barang (stok milik toko). Pusat membuat PO-nya.", 12, warna: Tema.Redup), daftarSp), Status);
            return;
        }

        _grid.ItemsSource = _baris;
        _grid.Kolom("Barang", nameof(BarisTerima.Nama));
        _grid.Kolom("Sat. beli", nameof(BarisTerima.Satuan), 80);
        _grid.Kolom("Pesan", nameof(BarisTerima.Pesan), 70, true);
        _grid.Kolom("Sdh diterima", nameof(BarisTerima.Sudah), 100, true);
        _grid.Kolom("Sisa", nameof(BarisTerima.Sisa), 70, true);
        _grid.Kolom("Terima", nameof(BarisTerima.Terima), 80, true, true);
        _grid.Kolom("Stok masuk", nameof(BarisTerima.StokMasuk), 110, true);
        _grid.Kolom("Catatan", nameof(BarisTerima.Catatan), 170, bisaUbah: true);
        _grid.Kolom("Exp / batch", nameof(BarisTerima.Exp), 100, bisaUbah: true);
        _po.SelectionChanged += async (_, _) => await Aman(MuatPoAsync);
        _cara.SelectedIndex = 0;
        _diperiksa.Text = k.Pengguna.Nama;
        var header = Rakit.Form(Rakit.Isian("Ambil dari PO", _po, 430), Rakit.Isian("No. faktur supplier", _noFaktur, 170),
            Rakit.Isian("Kendaraan", _kendaraan, 140), Rakit.Isian("Diperiksa oleh", _diperiksa, 170), Rakit.Isian("Cara bayar", _cara, 120));
        var info = Rakit.Teks("Setelah disimpan: stok bertambah otomatis (satuan dasar), HPP dihitung ulang, hutang ke supplier tercatat di Pusat. " +
                              "Kurang kirim = sisa PO, bisa diterima lagi nanti.", 12, warna: Tema.Redup);
        var bawah = Rakit.Baris(Rakit.Tombol("Simpan & Cetak Bukti Terima  F10", async () => await SimpanAsync(), utama: true),
                                Rakit.Tombol("Isi semua = sisa", () => { foreach (var b in _baris) b.Terima = b.Sisa; }),
                                Rakit.Tombol("Muat ulang daftar PO", async () => await Aman(MuatAsync)));
        var baru = Bantu.Tumpuk(new StackPanel { Children = { header, info } }, _grid, bawah);
        var tab = new TabControl();
        tab.Items.Add(new TabItem { Header = "Terima Barang", Content = new Border { Padding = new Thickness(10), Child = baru } });
        tab.Items.Add(new TabItem { Header = "Daftar Penerimaan", Content = new Border { Padding = new Thickness(10), Child = daftarSp } });
        Content = Rakit.Halaman("Penerimaan Barang dari Supplier", null, tab, Status);
        PreviewKeyDown += async (_, e) => { if (e.Key == Key.F10) { e.Handled = true; await SimpanAsync(); } };
    }

    protected override async Task MuatAsync()
    {
        if (!K.ModePusat)
        {
            var po = await new PembelianRepository(K.Db).DaftarPoAsync(K.Toko!.CabangId, true, false);
            _po.ItemsSource = po;
            if (po.Count == 0) Status.Pesan("Belum ada PO terbuka untuk cabang ini. PO dibuat oleh Pusat lalu turun lewat sinkron.");
        }
        await DaftarAsync();
    }

    private async Task DaftarAsync() =>
        _daftar.ItemsSource = await new PembelianRepository(K.Db).DaftarPenerimaanAsync(K.FilterCabang, _dari.SelectedDate ?? DateTime.Today, _sampai.SelectedDate ?? DateTime.Today, K.BolehLihatHpp);

    private async Task MuatPoAsync()
    {
        _baris.Clear();
        if (_po.SelectedItem is not PembelianRepository.BarisPo p) return;
        _dok = await new PembelianRepository(K.Db).AmbilPoAsync(p.Id, false);
        foreach (var b in _dok!.Baris) _baris.Add(new BarisTerima { Po = b, Terima = b.SisaPesan > 0 ? Format.Angka(b.SisaPesan) : "" });
        Status.Pesan($"PO {p.No} · {p.Supplier} · {_baris.Count} barang. Ubah kolom Terima sesuai barang yang datang.");
    }

    private async Task SimpanAsync()
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_dok is null) { Status.Pesan("Pilih PO dulu", true); return; }
        var isi = new List<PembelianRepository.BarisTerima>();
        foreach (var b in _baris)
        {
            if (string.IsNullOrWhiteSpace(b.Terima)) continue;
            if (!Angka.TryParse(b.Terima, out var q) || q < 0) { Status.Pesan($"Jumlah terima {b.Nama} bukan angka", true); return; }
            if (q > 0) isi.Add(new(b.Po.Id, q, string.IsNullOrWhiteSpace(b.Catatan) ? null : b.Catatan, string.IsNullOrWhiteSpace(b.Exp) ? null : b.Exp));
        }
        if (!Dialog.Tanya(Jendela, $"Simpan penerimaan {isi.Count} barang dari PO {_dok.No}? Stok langsung bertambah.")) return;
        await Aman(async () =>
        {
            var (id, no) = await new PembelianRepository(K.Db).TerimaDariPoAsync(_dok.Id, K.Toko!.GudangId, isi, _noFaktur.Text, _kendaraan.Text, _diperiksa.Text,
                _cara.SelectedIndex == 0 ? "KREDIT" : "TUNAI", K.Pengguna.Id, K.Toko.CabangKode);
            Status.Pesan($"Penerimaan {no} tersimpan, stok bertambah.");
            var dok = await new PembelianRepository(K.Db).AmbilPenerimaanAsync(id, false);
            PratinjauWindow.Tampil(Jendela, "Bukti Terima " + no, DokumenTeks.BuktiTerima(await K.KopAsync(), dok!), K.Printer);
            _noFaktur.Text = ""; _kendaraan.Text = "";
            await MuatAsync();
            _baris.Clear(); _dok = null;
        });
    }

    private async Task LihatAsync()
    {
        if (_daftar.SelectedItem is not PembelianRepository.BarisPenerimaan p) return;
        await Aman(async () =>
        {
            var dok = await new PembelianRepository(K.Db).AmbilPenerimaanAsync(p.Id, K.BolehLihatHpp) ?? throw new AturanBisnisException("Tidak ditemukan");
            var baris = DokumenTeks.BuktiTerima(await K.KopAsync(), dok);
            if (dok.DenganHarga)
            {
                baris.Add("");
                baris.Add("NILAI (hanya Pusat):");
                baris.AddRange(dok.Baris.Select(b => $"  {Teks2.Kiri(b.Nama, 40)} {Format.Angka(b.QtyDiterima),6} {b.Satuan,-4} x {Format.Angka(b.Harga),10} = {Format.Angka(b.Jumlah),12}"));
                baris.Add($"  Subtotal {Format.Angka(dok.Subtotal)} · PPN {Format.Angka(dok.Ppn)} · TOTAL {Format.Angka(dok.Total)}");
            }
            PratinjauWindow.Tampil(Jendela, "Penerimaan " + dok.No, baris, K.Printer);
        });
    }
}
