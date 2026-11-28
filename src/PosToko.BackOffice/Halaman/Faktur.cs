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
/// Faktur Penjualan grosir (mockup BO-Faktur). Harga otomatis sesuai level pelanggan, harga BELUM termasuk PPN
/// (PPN 11% ditambahkan), bisa kredit dengan jatuh tempo. Setelah simpan: cetak faktur + surat jalan.
/// Mode PUSAT: hanya daftar faktur semua cabang.
/// </summary>
public sealed class FakturHalaman : HalamanDasar
{
    public sealed class BarisFaktur(NotaItem item, Nota nota, Action segarkan, Action<string> error, decimal stok) : BarisVm
    {
        public NotaItem Item { get; } = item;
        public string Kode => Item.Barang.Kode;
        public string Nama => Item.Barang.Nama;
        private List<string>? _daftar;
        public List<string> DaftarSatuan => _daftar ??= Item.Barang.SatuanJual.Select(s => s.Satuan).ToList();
        public decimal StokDasar { get; set; } = stok;
        public string Stok => KonversiSatuan.Teks(Item.Barang, StokDasar);
        public bool Kurang => nota.Items.Where(i => i.Barang.Id == Item.Barang.Id).Sum(i => i.QtyDasar) > StokDasar;
        public string Jumlah => Format.Angka(Item.Jumlah);

        private void Coba(Action a) { try { a(); } catch (AturanBisnisException ex) { error(ex.Message); } UbahSemua(); segarkan(); }

        public string Satuan { get => Item.Satuan; set { if (value != null && value != Item.Satuan) Coba(() => nota.GantiSatuan(Item, value)); } }
        public string Qty { get => Format.Angka(Item.Qty); set => Coba(() => nota.UbahQty(Item, Angka.Parse(value))); }
        public string Harga { get => Format.Angka(Item.Harga); set => Coba(() => nota.UbahHarga(Item, Angka.Parse(value))); }
        public string Disc { get => Item.DiskonTeks ?? (Item.Diskon > 0 ? Format.Angka(Item.Diskon) : ""); set => Coba(() => nota.BeriDiskon(Item, value ?? "")); }
    }

    private Nota _nota = null!;
    private readonly ObservableCollection<BarisFaktur> _baris = new();
    private readonly Dictionary<Guid, decimal> _stok = new();
    private BarisPelanggan? _pelanggan;
    private readonly TextBlock _pelangganTeks = Rakit.Teks("Umum · Eceran", 14, true);
    private readonly ComboBox _salesman = Rakit.Combo(null, 160, nameof(Pilihan.Nama));
    private readonly ComboBox _cara = Rakit.Combo(new[] { "Kredit", "Tunai" }, 120);
    private readonly TextBlock _jatuhTempo = Rakit.Teks("-", 13);
    private readonly TextBox _diskonNota = Rakit.Kotak("0", 70, true);
    private readonly TextBox _ket = Rakit.Kotak(null, 300);
    private readonly TextBox _kode = Rakit.Kotak(null, 280);
    private readonly DataGrid _grid = Rakit.Tabel(true);
    private readonly StackPanel _periksa = new();
    private readonly StackPanel _total = new();
    private readonly DataGrid _daftar = Rakit.Tabel();
    private readonly DatePicker _dari = Rakit.Tanggal(DateTime.Today.AddDays(-7)), _sampai = Rakit.Tanggal();
    private readonly TextBox _cari = Rakit.Kotak(null, 200);

    public FakturHalaman(KonteksBo k) : base(k)
    {
        NotaBaru();
        _daftar.Kolom("No", nameof(PenjualanRepository.BarisDaftar.No), 170);
        _daftar.Kolom("Tanggal", nameof(PenjualanRepository.BarisDaftar.TanggalTeks), 110);
        _daftar.Kolom("Jenis", nameof(PenjualanRepository.BarisDaftar.Jenis), 70);
        _daftar.Kolom("Cab", nameof(PenjualanRepository.BarisDaftar.Cabang), 50);
        _daftar.Kolom("Pelanggan", nameof(PenjualanRepository.BarisDaftar.Pelanggan));
        _daftar.Kolom("Bayar", nameof(PenjualanRepository.BarisDaftar.CaraBayar), 70);
        _daftar.Kolom("Total", nameof(PenjualanRepository.BarisDaftar.TotalTeks), 120, true);
        _daftar.Kolom("Status", nameof(PenjualanRepository.BarisDaftar.Status), 80);
        _daftar.Kolom("Oleh", nameof(PenjualanRepository.BarisDaftar.Oleh), 100);
        _daftar.MouseDoubleClick += async (_, _) => await LihatAsync();
        var jenis = Rakit.Combo(new[] { "Faktur", "Nota kasir", "Semua" }, 120); jenis.SelectedIndex = 0;
        jenis.SelectionChanged += async (_, _) => await Aman(() => DaftarAsync(jenis));
        _cari.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Aman(() => DaftarAsync(jenis)); };
        var alatDaftar = Rakit.Baris(Rakit.Teks("Dari "), _dari, Rakit.Teks(" s/d "), _sampai, new Border { Width = 8 }, jenis, new Border { Width = 8 },
            _cari, Rakit.Tombol("Tampilkan", async () => await Aman(() => DaftarAsync(jenis))),
            Rakit.Tombol("Lihat / Cetak", async () => await LihatAsync()), Rakit.Tombol("Batalkan", async () => await BatalAsync()),
            Rakit.Tombol("CSV", () => Bantu.EksporCsv(Jendela, "penjualan", _daftar)));
        var daftarSp = Bantu.Tumpuk(alatDaftar, _daftar);
        Loaded += async (_, _) => await Aman(() => DaftarAsync(jenis));

        if (k.ModePusat)
        {
            Content = Rakit.Halaman("Faktur & Nota Penjualan", null, daftarSp, Status);
            return;
        }

        // ---------------- faktur baru (mode TOKO)
        _grid.ItemsSource = _baris;
        _grid.Kolom("Kode", nameof(BarisFaktur.Kode), 110);
        _grid.Kolom("Nama barang", nameof(BarisFaktur.Nama));
        _grid.KolomPilihan("Satuan (F9)", nameof(BarisFaktur.Satuan), nameof(BarisFaktur.DaftarSatuan), 90);
        _grid.Kolom("Stok", nameof(BarisFaktur.Stok), 110, true);
        _grid.Kolom("Qty", nameof(BarisFaktur.Qty), 70, true, true);
        _grid.Kolom("Harga", nameof(BarisFaktur.Harga), 110, true, true);
        _grid.Kolom("Disc", nameof(BarisFaktur.Disc), 80, true, true);
        _grid.Kolom("Jumlah", nameof(BarisFaktur.Jumlah), 120, true);
        _grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && _grid.SelectedItem is BarisFaktur b && !(Keyboard.FocusedElement is TextBox))
            { _nota.Hapus(b.Item); _baris.Remove(b); Segarkan(); e.Handled = true; }
            if (e.Key == Key.F9 && _grid.SelectedItem is BarisFaktur f) { f.Satuan = Nota.SatuanBerikutnya(f.Item); e.Handled = true; }
        };
        _kode.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { e.Handled = true; await TambahAsync(); } };
        _cara.SelectedIndex = 0;
        _cara.SelectionChanged += (_, _) => Segarkan();
        _diskonNota.TextChanged += (_, _) => Segarkan();

        var header = Rakit.Form(
            Rakit.Isian("Pelanggan (F2)", Rakit.Baris(_pelangganTeks, new Border { Width = 8 }, Rakit.Tombol("Pilih", async () => await PilihPelangganAsync())), 330),
            Rakit.Isian("Salesman", _salesman, 170), Rakit.Isian("Cara bayar", _cara, 130), Rakit.Isian("Jatuh tempo", _jatuhTempo, 150),
            Rakit.Isian("Diskon nota %", _diskonNota, 110), Rakit.Isian("Keterangan", _ket, 310));
        var masuk = Rakit.Baris(Rakit.Teks("Kode / barcode  "), _kode, Rakit.Tombol("Tambah", async () => await TambahAsync()),
            Rakit.Teks("  Enter tambah · F9 ganti satuan · Del hapus baris · harga otomatis sesuai level pelanggan", 12, warna: Tema.Redup));
        var kanan = new StackPanel { Width = 300 };
        kanan.Children.Add(Rakit.Kartu(new StackPanel { Children = { Rakit.Label("Periksa sebelum simpan"), _periksa } }));
        kanan.Children.Add(Rakit.Kartu(_total));
        var simpan = Rakit.Tombol("Simpan  F10", async () => await SimpanAsync(), utama: true);
        simpan.Height = 42; simpan.HorizontalAlignment = HorizontalAlignment.Stretch;
        kanan.Children.Add(simpan);
        kanan.Children.Add(Rakit.Tombol("Faktur baru (kosongkan)", () => { if (Dialog.Tanya(Jendela, "Kosongkan faktur?")) NotaBaru(); }));
        var tengah = new DockPanel();
        DockPanel.SetDock(kanan, Dock.Right);
        kanan.Margin = new Thickness(12, 0, 0, 0);
        tengah.Children.Add(kanan); tengah.Children.Add(_grid);
        var baru = Bantu.Tumpuk(new StackPanel { Children = { header, masuk } }, tengah);

        var tab = new TabControl();
        tab.Items.Add(new TabItem { Header = "Faktur Baru", Content = new Border { Padding = new Thickness(10), Child = baru } });
        tab.Items.Add(new TabItem { Header = "Daftar Faktur & Nota", Content = new Border { Padding = new Thickness(10), Child = daftarSp } });
        Content = Rakit.Halaman("Faktur Penjualan", null, tab, Status);
        PreviewKeyDown += async (_, e) =>
        {
            if (e.Key == Key.F10) { e.Handled = true; await SimpanAsync(); }
            if (e.Key == Key.F2) { e.Handled = true; await PilihPelangganAsync(); }
        };
    }

    protected override async Task MuatAsync()
    {
        if (K.ModePusat) return;
        _salesman.ItemsSource = new[] { new Pilihan { Nama = "-" } }.Concat(await new PelangganRepository(K.Db).SalesmanAsync(K.Toko!.CabangId)).ToList();
        _salesman.SelectedIndex = 0;
        _kode.Focus();
    }

    private void NotaBaru()
    {
        _nota = new Nota(K.Toko?.CabangId ?? Guid.Empty, "ECER", hargaTermasukPpn: false, ppnPersen: K.PpnPersen);
        _pelanggan = null;
        _baris.Clear();
        _pelangganTeks.Text = "Umum · Eceran";
        _ket.Text = ""; _diskonNota.Text = "0";
        Segarkan();
    }

    private async Task PilihPelangganAsync()
    {
        var daftar = await new PelangganRepository(K.Db).CariAsync(null, K.Toko!.CabangId, maks: 1000);
        var p = Dialog.Pilih(Jendela, "Pilih Pelanggan (F2)", daftar, x => $"{x.Nama,-34} {x.LevelNama,-10} piutang {x.PiutangTeks}");
        if (p is null) return;
        try
        {
            _nota.PilihPelanggan(p.Id, p.LevelKode, p.Nama);
            _pelanggan = p;
            _pelangganTeks.Text = $"{p.Nama} · {p.LevelNama}";
            if (p.SalesmanId is { } s) _salesman.SelectedItem = (_salesman.ItemsSource as List<Pilihan>)?.FirstOrDefault(x => x.Id == s);
            _cara.SelectedIndex = p.LimitKredit > 0 ? 0 : 1;
            foreach (var b in _baris) b.Segarkan();
            Segarkan();
        }
        catch (AturanBisnisException ex) { Status.Pesan(ex.Message, true); }
    }

    private async Task TambahAsync()
    {
        await Aman(async () =>
        {
            var teks = _kode.Text.Trim();
            decimal qty = 1;
            if (teks.Contains('*')) { qty = Angka.Parse(teks[..teks.IndexOf('*')]); teks = teks[(teks.IndexOf('*') + 1)..]; }
            var hasil = await Bantu.CariBarangAsync(Jendela, K, K.Toko!.CabangId, teks);
            if (hasil is not { } h) return;
            var item = _nota.Tambah(h.Barang, h.Satuan, qty);
            if (!_stok.ContainsKey(h.Barang.Id))
                _stok[h.Barang.Id] = (await new BarangRepository(K.Db).StokAsync(K.Toko.GudangId, [h.Barang.Id])).GetValueOrDefault(h.Barang.Id);
            if (_baris.FirstOrDefault(b => b.Item == item) is { } ada) ada.Segarkan();
            else _baris.Add(new BarisFaktur(item, _nota, Segarkan, s => Status.Pesan(s, true), _stok[h.Barang.Id]));
            _kode.Text = "";
            Segarkan();
        });
        _kode.Focus();
    }

    private void Segarkan()
    {
        _nota.DiskonNotaPersen = Angka.TryParse(_diskonNota.Text, out var d) && d > 0 ? d : null;
        RingkasanNota r;
        try { r = _nota.Hitung(); } catch (AturanBisnisException ex) { Status.Pesan(ex.Message, true); return; }
        var kredit = _cara.SelectedIndex == 0;
        _jatuhTempo.Text = kredit && _pelanggan is { } p ? $"{DateTime.Today.AddDays(p.TempoHari):dd-MM-yyyy} · {p.TempoHari} hari" : "-";
        _periksa.Children.Clear();
        void Cek(bool ok, string teks) => _periksa.Children.Add(Rakit.Teks((ok ? "✓ " : "! ") + teks, 12.5, !ok, ok ? Tema.Hijau : Tema.Merah));
        var kurang = _baris.Where(b => b.Kurang).Select(b => b.Nama).Distinct().ToList();
        Cek(kurang.Count == 0, kurang.Count == 0 ? "Stok cukup untuk semua baris" : "Stok kurang: " + string.Join(", ", kurang));
        if (kredit)
        {
            if (_pelanggan is null) Cek(false, "Faktur kredit wajib memilih pelanggan");
            else Cek(r.Total <= _pelanggan.SisaLimit, $"Sisa limit kredit {_pelanggan.Nama}: {Format.Rupiah(_pelanggan.SisaLimit)}");
        }
        Cek(true, "Harga di bawah HPP otomatis ditolak saat simpan");
        _total.Children.Clear();
        _total.Children.Add(Bantu.Ringkas($"Subtotal ({r.JumlahBaris} baris)", Format.Angka(r.Subtotal)));
        _total.Children.Add(Bantu.Ringkas("Diskon nota", Format.Angka(r.DiskonNota)));
        _total.Children.Add(Bantu.Ringkas($"PPN {Format.Angka(K.PpnPersen)}%", Format.Angka(r.Ppn)));
        _total.Children.Add(Bantu.Ringkas("TOTAL", Format.Rupiah(r.Total), true));
    }

    private async Task SimpanAsync()
    {
        _grid.CommitEdit(DataGridEditingUnit.Row, true);
        if (_nota.Items.Count == 0) { Status.Pesan("Faktur belum ada barangnya", true); return; }
        var kredit = _cara.SelectedIndex == 0;
        var bayar = new List<Pembayaran>();
        var total = _nota.Hitung().Total;
        if (!kredit)
        {
            var metode = Dialog.Pilih(Jendela, $"Faktur tunai {Format.Rupiah(total)} — dibayar dengan", new[] { "TUNAI", "TRANSFER", "QRIS", "DEBIT" }, m => Pembayaran.NamaMetode(m));
            if (metode is null) return;
            bayar.Add(new Pembayaran(metode, total));
        }
        else if (!Dialog.Tanya(Jendela, $"Simpan faktur KREDIT {Format.Rupiah(total)} untuk {_pelanggan?.Nama ?? "?"}?")) return;
        await Aman(async () =>
        {
            var salesman = (_salesman.SelectedItem as Pilihan)?.Id is { } s && s != Guid.Empty ? s : (Guid?)null;
            var repo = new PenjualanRepository(K.Db, K.Toko!);
            var (id, no) = await repo.SimpanAsync(_nota, bayar, new InfoSimpanNota("FAKTUR", kredit ? "KREDIT" : "TUNAI", K.Pengguna.Id,
                SalesmanId: salesman, Keterangan: string.IsNullOrWhiteSpace(_ket.Text) ? null : _ket.Text));
            NotaBaru();
            _stok.Clear();
            Status.Pesan($"Faktur {no} tersimpan");
            await CetakAsync(id, true);
        });
    }

    private async Task CetakAsync(Guid id, bool tawarSuratJalan)
    {
        var dok = await new PenjualanRepository(K.Db, K.TokoAtauKosong).AmbilAsync(id) ?? throw new AturanBisnisException("Tidak ditemukan");
        var kop = await K.KopAsync(dok.CabangId);
        if (dok.Jenis == "POS")
        {
            var baris = StrukKasir.Teks(kop, dok, 48, salinan: true).Select(b => b.Isi).ToList();
            PratinjauWindow.Tampil(Jendela, "Nota " + dok.No, baris, K.Printer);
            return;
        }
        if (PratinjauWindow.Tampil(Jendela, "Faktur " + dok.No, DokumenTeks.Faktur(kop, dok), K.Printer))
            await new PenjualanRepository(K.Db, K.TokoAtauKosong).CatatCetakAsync(id);
        if (tawarSuratJalan || Dialog.Tanya(Jendela, "Cetak surat jalan juga?"))
        {
            var kend = Dialog.Input(Jendela, "Surat Jalan", "Kendaraan (no. polisi) — boleh kosong");
            if (kend is null) return;
            var sopir = Dialog.Input(Jendela, "Surat Jalan", "Nama sopir — boleh kosong") ?? "";
            PratinjauWindow.Tampil(Jendela, "Surat Jalan " + dok.No, DokumenTeks.SuratJalan(kop, dok, kend.Length == 0 ? null : kend, sopir.Length == 0 ? null : sopir), K.Printer);
        }
    }

    private async Task DaftarAsync(ComboBox jenis)
    {
        var j = jenis.SelectedIndex switch { 0 => "FAKTUR", 1 => "POS", _ => null };
        var d = await new PenjualanRepository(K.Db, K.TokoAtauKosong)
            .DaftarAsync(K.FilterCabang, _dari.SelectedDate ?? DateTime.Today, _sampai.SelectedDate ?? DateTime.Today, j, _cari.Text);
        _daftar.ItemsSource = d;
        Status.Pesan($"{d.Count} dokumen · total {Format.Rupiah(d.Where(x => x.Status == "SELESAI").Sum(x => x.Total))}");
    }

    private async Task LihatAsync()
    {
        if (_daftar.SelectedItem is PenjualanRepository.BarisDaftar b) await Aman(() => CetakAsync(b.Id, false));
    }

    private async Task BatalAsync()
    {
        if (_daftar.SelectedItem is not PenjualanRepository.BarisDaftar b || b.Status != "SELESAI") return;
        if (K.ModePusat) { Status.Pesan("Pembatalan dilakukan di cabang yang membuat nota/faktur", true); return; }
        if (!K.Pengguna.Boleh(Izin.KasirHapusItem)) { Status.Pesan("Tidak punya izin membatalkan", true); return; }
        var alasan = Dialog.Input(Jendela, "Batalkan " + b.No, "Alasan pembatalan (stok akan dikembalikan)");
        if (string.IsNullOrWhiteSpace(alasan)) return;
        await Aman(async () =>
        {
            await new PenjualanRepository(K.Db, K.Toko!).BatalAsync(b.Id, K.Pengguna.Id, null, alasan);
            _daftar.ItemsSource = null;
        }, $"{b.No} dibatalkan, stok dikembalikan");
    }
}

