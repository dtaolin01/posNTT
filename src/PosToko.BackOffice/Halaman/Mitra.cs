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

/// <summary>Pelanggan &amp; Piutang (mockup BO-Pelanggan): daftar, info, umur piutang, kartu piutang, terima pembayaran.</summary>
public sealed class PelangganHalaman : HalamanDasar
{
    private readonly TextBox _cari = Rakit.Kotak(null, 220);
    private readonly DataGrid _daftar = Rakit.Tabel();
    private readonly DataGrid _kartu = Rakit.Tabel();
    private readonly DataGrid _faktur = Rakit.Tabel();
    private readonly StackPanel _info = new();
    private readonly WrapPanel _umur = new();
    private readonly DatePicker _dari = Rakit.Tanggal(DateTime.Today.AddMonths(-2)), _sampai = Rakit.Tanggal();

    public PelangganHalaman(KonteksBo k) : base(k)
    {
        _daftar.Kolom("Nama", nameof(BarisPelanggan.Nama));
        _daftar.Kolom("Cab", nameof(BarisPelanggan.CabangKode), 55);
        _daftar.Kolom("Level", nameof(BarisPelanggan.LevelNama), 80);
        _daftar.Kolom("Piutang", nameof(BarisPelanggan.PiutangTeks), 110, true);
        _daftar.SelectionChanged += async (_, _) => await Aman(DetailAsync);
        _daftar.MouseDoubleClick += async (_, _) => await UbahAsync(false);
        _kartu.Kolom("Tanggal", nameof(PelangganRepository.BarisKartu.TanggalTeks), 90);
        _kartu.Kolom("No. bukti", nameof(PelangganRepository.BarisKartu.NoBukti), 150);
        _kartu.Kolom("Keterangan", nameof(PelangganRepository.BarisKartu.Keterangan));
        _kartu.Kolom("Tagihan", nameof(PelangganRepository.BarisKartu.TagihanTeks), 110, true);
        _kartu.Kolom("Bayar", nameof(PelangganRepository.BarisKartu.BayarTeks), 110, true);
        _kartu.Kolom("Saldo", nameof(PelangganRepository.BarisKartu.SaldoTeks), 110, true);
        _faktur.Kolom("Faktur belum lunas", nameof(PelangganRepository.BarisPiutang.No));
        _faktur.Kolom("Cab", nameof(PelangganRepository.BarisPiutang.Cabang), 50);
        _faktur.Kolom("Jatuh tempo", nameof(PelangganRepository.BarisPiutang.JatuhTempoTeks), 100);
        _faktur.Kolom("Sisa", nameof(PelangganRepository.BarisPiutang.Sisa), 120, true, format: "#,0");
        _faktur.Kolom("Lewat (hari)", nameof(PelangganRepository.BarisPiutang.HariLewat), 90, true);
        _faktur.Height = 150; _kartu.MinHeight = 200;
        _cari.KeyDown += async (_, e) => { if (e.Key == Key.Enter) await Aman(MuatAsync); };

        var kiri = Bantu.Tumpuk(Rakit.Baris(_cari, Rakit.Tombol("Cari", async () => await Aman(MuatAsync))), _daftar);
        var kanan = new StackPanel();
        kanan.Children.Add(Rakit.Kartu(_info));
        kanan.Children.Add(_umur);
        kanan.Children.Add(_faktur);
        kanan.Children.Add(Rakit.Baris(Rakit.Judul("Kartu piutang", 15), new Border { Width = 20 }, _dari, Rakit.Teks(" s/d "), _sampai,
                                       Rakit.Tombol("Tampilkan", async () => await Aman(DetailAsync)),
                                       Rakit.Tombol("Cetak", CetakKartu)));
        kanan.Children.Add(_kartu);
        var alat = Rakit.Baris(Rakit.Tombol("Terima Pembayaran", async () => await TerimaAsync(), utama: true),
                               Rakit.Tombol("+ Pelanggan Baru", async () => await UbahAsync(true)),
                               Rakit.Tombol("Ubah", async () => await UbahAsync(false)));
        Content = Rakit.Halaman("Pelanggan & Piutang", alat,
            Bantu.DuaKolom(kiri, new ScrollViewer { Content = kanan, VerticalScrollBarVisibility = ScrollBarVisibility.Auto }, 460), Status);
    }

    private BarisPelanggan? Terpilih => _daftar.SelectedItem as BarisPelanggan;

    protected override async Task MuatAsync()
    {
        var id = Terpilih?.Id;
        var daftar = await new PelangganRepository(K.Db).CariAsync(_cari.Text, K.FilterCabang, hanyaAktif: false, maks: 500);
        _daftar.ItemsSource = daftar;
        _daftar.SelectedItem = daftar.FirstOrDefault(d => d.Id == id) ?? daftar.FirstOrDefault();
        Status.Pesan($"{daftar.Count} pelanggan · total piutang {Format.Rupiah(daftar.Sum(d => d.Piutang))}");
    }

    private async Task DetailAsync()
    {
        _info.Children.Clear(); _umur.Children.Clear();
        if (Terpilih is not { } p) return;
        _info.Children.Add(Rakit.Judul(p.Nama, 18));
        _info.Children.Add(Rakit.Teks($"{p.Kode} · {p.Alamat ?? "[alamat]"} · {p.Telp ?? "[telp]"} · {p.LevelNama} · Cabang {p.CabangKode}" +
                                      (p.CabangAsal == "PST" ? " · dikelola Pusat" : ""), 12.5, warna: Tema.Redup));
        _info.Children.Add(Rakit.Teks($"Limit kredit {Format.Rupiah(p.LimitKredit)} · Tempo {p.TempoHari} hari · Salesman {p.Salesman ?? "-"} · " +
                                      $"Sisa limit {Format.Rupiah(p.SisaLimit)}", 13, true));
        var repo = new PelangganRepository(K.Db);
        var u = await repo.UmurAsync(p.Id, null);
        _umur.Children.Add(Rakit.KartuAngka("Belum jatuh tempo", Format.Angka(u.BelumJatuhTempo)));
        _umur.Children.Add(Rakit.KartuAngka("1–30 hari", Format.Angka(u.Hari1_30), warna: u.Hari1_30 > 0 ? Tema.Merah : null));
        _umur.Children.Add(Rakit.KartuAngka("31–60 hari", Format.Angka(u.Hari31_60), warna: u.Hari31_60 > 0 ? Tema.Merah : null));
        _umur.Children.Add(Rakit.KartuAngka("> 60 hari", Format.Angka(u.Lebih60), warna: u.Lebih60 > 0 ? Tema.Merah : null));
        _faktur.ItemsSource = await repo.PiutangAsync(p.Id, null);
        _kartu.ItemsSource = await repo.KartuAsync(p.Id, _dari.SelectedDate ?? DateTime.Today.AddMonths(-2), _sampai.SelectedDate ?? DateTime.Today);
    }

    private async Task UbahAsync(bool baru)
    {
        var p = baru ? new BarisPelanggan { CabangId = K.Toko?.CabangId, LevelKode = "ECER" } : Terpilih;
        if (p is null) return;
        if (!baru && !K.ModePusat && p.CabangAsal != K.KodeCabangSaya)
        { Dialog.Info(Jendela, "Pelanggan ini dikelola Pusat (limit kredit diatur Owner). Minta Owner mengubahnya dari BO Surabaya."); return; }
        var repo = new PelangganRepository(K.Db);
        var level = await repo.LevelAsync();
        var sales = await repo.SalesmanAsync(K.FilterCabang);
        var nama = Rakit.Kotak(p.Nama); var alamat = Rakit.Kotak(p.Alamat); var telp = Rakit.Kotak(p.Telp); var npwp = Rakit.Kotak(p.Npwp);
        var lv = Rakit.Combo(level, tampil: nameof(Pilihan.Nama)); lv.SelectedItem = level.FirstOrDefault(l => l.Kode == p.LevelKode);
        var sl = Rakit.Combo(new[] { new Pilihan { Nama = "-" } }.Concat(sales).ToList(), tampil: nameof(Pilihan.Nama));
        sl.SelectedItem = (sl.ItemsSource as List<Pilihan>)!.FirstOrDefault(s => s.Id == p.SalesmanId) ?? (sl.ItemsSource as List<Pilihan>)![0];
        var cab = Rakit.Combo(new[] { new Pilihan { Nama = "Semua cabang" } }.Concat(K.Cabang).ToList(), tampil: nameof(Pilihan.Nama));
        cab.SelectedItem = (cab.ItemsSource as List<Pilihan>)!.FirstOrDefault(c => c.Id == p.CabangId) ?? (cab.ItemsSource as List<Pilihan>)![0];
        cab.IsEnabled = K.ModePusat;
        var limit = Rakit.Kotak(Format.Angka(p.LimitKredit), angka: true); var tempo = Rakit.Kotak(p.TempoHari.ToString(), angka: true);
        limit.IsEnabled = tempo.IsEnabled = K.ModePusat;
        var aktif = Rakit.Cek("Aktif", p.Aktif);
        var form = Rakit.Form(Rakit.Isian("Nama", nama, 360), Rakit.Isian("Telp / WA", telp, 180), Rakit.Isian("Alamat", alamat, 552),
            Rakit.Isian("Level harga", lv, 180), Rakit.Isian("Salesman", sl, 180), Rakit.Isian("Cabang", cab, 168),
            Rakit.Isian("Limit kredit (Rp)" + (K.ModePusat ? "" : " — diatur Pusat"), limit, 180), Rakit.Isian("Tempo (hari)", tempo, 120),
            Rakit.Isian("NPWP", npwp, 228), aktif);
        var w = Dialog.Jendela(Jendela, baru ? "Pelanggan Baru" : "Ubah Pelanggan", form, 620);
        if (w.ShowDialog() != true) return;
        await Aman(async () =>
        {
            var e = new BarisPelanggan
            {
                Id = baru ? Guid.Empty : p.Id, Nama = nama.Text.Trim(), Alamat = alamat.Text, Telp = telp.Text, Npwp = npwp.Text,
                LevelKode = (lv.SelectedItem as Pilihan)?.Kode ?? "ECER", SalesmanId = (sl.SelectedItem as Pilihan)?.Id is { } s && s != Guid.Empty ? s : null,
                CabangId = K.ModePusat ? ((cab.SelectedItem as Pilihan)?.Id is { } c && c != Guid.Empty ? c : null) : K.Toko!.CabangId,
                LimitKredit = Angka.TryParse(limit.Text, out var l) ? l : 0, TempoHari = int.TryParse(tempo.Text, out var t) ? t : 0, Aktif = aktif.IsChecked == true,
            };
            await repo.SimpanAsync(e, K.ModePusat, K.KodeCabangSaya, K.Pengguna.Id);
            await MuatAsync();
        }, "Pelanggan tersimpan");
    }

    private async Task TerimaAsync()
    {
        if (Terpilih is not { } p) { Status.Pesan("Pilih pelanggan dulu", true); return; }
        var repo = new PelangganRepository(K.Db);
        var faktur = await repo.PiutangAsync(p.Id, K.ModePusat ? null : K.Toko!.CabangId);
        if (faktur.Count == 0) { Status.Pesan($"{p.Nama} tidak punya piutang" + (K.ModePusat ? "" : " di cabang ini"), true); return; }
        var cabangKode = faktur.Select(f => f.Cabang).Distinct().ToList();
        string kode;
        if (cabangKode.Count == 1) kode = cabangKode[0];
        else
        {
            var pil = Dialog.Pilih(Jendela, "Faktur cabang mana yang dibayar?", cabangKode, c => $"{c} · sisa {Format.Rupiah(faktur.Where(f => f.Cabang == c).Sum(f => f.Sisa))}");
            if (pil is null) return;
            kode = pil;
        }
        var sisa = faktur.Where(f => f.Cabang == kode).Sum(f => f.Sisa);
        var jumlah = Rakit.Kotak(Format.Angka(sisa), angka: true);
        var metode = Rakit.Combo(new[] { "TUNAI", "TRANSFER", "GIRO", "QRIS" }); metode.SelectedIndex = K.ModePusat ? 1 : 0;
        var refT = Rakit.Kotak(); var ket = Rakit.Kotak();
        var sp = new StackPanel();
        sp.Children.Add(Rakit.Teks($"{p.Nama} · faktur cabang {kode} · sisa piutang {Format.Rupiah(sisa)}\nDibagi otomatis ke faktur paling lama jatuh tempo.", 13, true));
        sp.Children.Add(Rakit.Label("Jumlah dibayar")); sp.Children.Add(jumlah);
        sp.Children.Add(Rakit.Label("Cara bayar")); sp.Children.Add(metode);
        sp.Children.Add(Rakit.Label("Referensi (bank / no. giro)")); sp.Children.Add(refT);
        sp.Children.Add(Rakit.Label("Keterangan")); sp.Children.Add(ket);
        if (Dialog.Jendela(Jendela, "Terima Pembayaran Piutang", sp, 460).ShowDialog() != true) return;
        await Aman(async () =>
        {
            var toko = K.ModePusat ? await K.TokoUntukAsync(kode) : K.Toko!;
            var (id, no) = await new PembayaranRepository(K.Db).TerimaPiutangAsync(toko, p.Id, Angka.Parse(jumlah.Text), (string)metode.SelectedItem,
                refT.Text, ket.Text, null, K.Pengguna.Id, K.ModePusat ? "PST" : null);
            var kw = await new PembayaranRepository(K.Db).KwitansiAsync(id);
            var kop = await K.KopAsync(toko.CabangId);
            kw.Kota = kop.Kota;
            PratinjauWindow.Tampil(Jendela, "Kwitansi " + no, DokumenTeks.Kwitansi(kop, kw), K.Printer);
            await MuatAsync();
        }, "Pembayaran tersimpan");
    }

    private void CetakKartu()
    {
        if (Terpilih is not { } p || _kartu.ItemsSource is not List<PelangganRepository.BarisKartu> baris) return;
        var o = new List<string> { $"KARTU PIUTANG — {p.Nama} ({p.Kode})", $"Periode {_dari.SelectedDate:dd-MM-yyyy} s/d {_sampai.SelectedDate:dd-MM-yyyy}", new string('=', 80),
            $"{"Tanggal",-11}{"No. bukti",-22}{"Keterangan",-17}{"Tagihan",10}{"Bayar",10}{"Saldo",10}", new string('-', 80) };
        o.AddRange(baris.Select(b => $"{b.TanggalTeks,-11}{Teks2.Kiri(b.NoBukti, 21)} {Teks2.Kiri(b.Keterangan, 16)} {b.TagihanTeks,10}{b.BayarTeks,10}{b.SaldoTeks,10}"));
        PratinjauWindow.Tampil(Jendela, "Kartu Piutang", o, K.Printer);
    }
}

/// <summary>Supplier &amp; Hutang (BO Pusat): daftar supplier, sisa hutang per penerimaan, bayar hutang.</summary>
public sealed class SupplierHalaman : HalamanDasar
{
    private readonly DataGrid _daftar = Rakit.Tabel();
    private readonly DataGrid _hutang = Rakit.Tabel();

    public SupplierHalaman(KonteksBo k) : base(k)
    {
        _daftar.Kolom("Kode", nameof(SupplierRepository.BarisSupplier.Kode), 90);
        _daftar.Kolom("Nama", nameof(SupplierRepository.BarisSupplier.Nama));
        _daftar.Kolom("Tempo", nameof(SupplierRepository.BarisSupplier.TempoHari), 60, true);
        _daftar.Kolom("Hutang", nameof(SupplierRepository.BarisSupplier.HutangTeks), 120, true);
        _daftar.SelectionChanged += async (_, _) => await Aman(HutangAsync);
        _daftar.MouseDoubleClick += async (_, _) => await UbahAsync(false);
        _hutang.Kolom("No. penerimaan", nameof(SupplierRepository.BarisHutang.No), 150);
        _hutang.Kolom("Cab", nameof(SupplierRepository.BarisHutang.Cabang), 50);
        _hutang.Kolom("Faktur supplier", nameof(SupplierRepository.BarisHutang.NoFakturSupplier), 130);
        _hutang.Kolom("Tanggal", nameof(SupplierRepository.BarisHutang.Tanggal), 90, format: "dd-MM-yyyy");
        _hutang.Kolom("Jatuh tempo", nameof(SupplierRepository.BarisHutang.JatuhTempo), 95, format: "dd-MM-yyyy");
        _hutang.Kolom("Total", nameof(SupplierRepository.BarisHutang.Total), 110, true, format: "#,0");
        _hutang.Kolom("Sisa", nameof(SupplierRepository.BarisHutang.Sisa), 110, true, format: "#,0");
        _hutang.Kolom("Lewat", nameof(SupplierRepository.BarisHutang.HariLewat), 60, true);
        var alat = Rakit.Baris(Rakit.Tombol("Bayar Hutang", async () => await BayarAsync(), utama: true),
                               Rakit.Tombol("+ Supplier Baru", async () => await UbahAsync(true)), Rakit.Tombol("Ubah", async () => await UbahAsync(false)));
        Content = Rakit.Halaman("Supplier & Hutang", alat, Bantu.DuaKolom(_daftar, _hutang, 480), Status);
    }

    protected override async Task MuatAsync()
    {
        var d = await new SupplierRepository(K.Db).DaftarAsync(null, true);
        _daftar.ItemsSource = d;
        Status.Pesan($"{d.Count} supplier · total hutang {Format.Rupiah(d.Sum(x => x.Hutang))}");
        if (d.Count > 0 && _daftar.SelectedIndex < 0) _daftar.SelectedIndex = 0;
    }

    private async Task HutangAsync()
    {
        if (_daftar.SelectedItem is SupplierRepository.BarisSupplier s) _hutang.ItemsSource = await new SupplierRepository(K.Db).HutangAsync(s.Id);
    }

    private async Task UbahAsync(bool baru)
    {
        var s = baru ? new SupplierRepository.BarisSupplier() : _daftar.SelectedItem as SupplierRepository.BarisSupplier;
        if (s is null) return;
        var kode = Rakit.Kotak(s.Kode); var nama = Rakit.Kotak(s.Nama); var alamat = Rakit.Kotak(s.Alamat); var telp = Rakit.Kotak(s.Telp);
        var tempo = Rakit.Kotak(s.TempoHari.ToString(), angka: true); var aktif = Rakit.Cek("Aktif", s.Aktif);
        kode.IsEnabled = baru;
        var form = Rakit.Form(Rakit.Isian("Kode (kosong = otomatis)", kode, 170), Rakit.Isian("Nama", nama, 330), Rakit.Isian("Alamat", alamat, 512),
                              Rakit.Isian("Telp", telp, 200), Rakit.Isian("Tempo bayar (hari)", tempo, 150), aktif);
        if (Dialog.Jendela(Jendela, baru ? "Supplier Baru" : "Ubah Supplier", form, 580).ShowDialog() != true) return;
        await Aman(async () =>
        {
            s.Kode = kode.Text; s.Nama = nama.Text; s.Alamat = alamat.Text; s.Telp = telp.Text;
            s.TempoHari = int.TryParse(tempo.Text, out var t) ? t : 0; s.Aktif = aktif.IsChecked == true;
            await new SupplierRepository(K.Db).SimpanAsync(s, K.Pengguna.Id);
            await MuatAsync();
        }, "Supplier tersimpan");
    }

    private async Task BayarAsync()
    {
        if (_daftar.SelectedItem is not SupplierRepository.BarisSupplier s || s.Hutang <= 0) { Status.Pesan("Pilih supplier yang punya hutang", true); return; }
        var jumlah = Rakit.Kotak(Format.Angka(s.Hutang), angka: true);
        var metode = Rakit.Combo(new[] { "TRANSFER", "TUNAI", "GIRO" }); metode.SelectedIndex = 0;
        var refT = Rakit.Kotak(); var ket = Rakit.Kotak();
        var sp = new StackPanel();
        sp.Children.Add(Rakit.Teks($"{s.Nama} · sisa hutang {Format.Rupiah(s.Hutang)}\nDibagi otomatis ke penerimaan paling lama jatuh tempo.", 13, true));
        sp.Children.Add(Rakit.Label("Jumlah")); sp.Children.Add(jumlah);
        sp.Children.Add(Rakit.Label("Cara bayar")); sp.Children.Add(metode);
        sp.Children.Add(Rakit.Label("Referensi")); sp.Children.Add(refT);
        sp.Children.Add(Rakit.Label("Keterangan")); sp.Children.Add(ket);
        if (Dialog.Jendela(Jendela, "Bayar Hutang", sp, 440).ShowDialog() != true) return;
        await Aman(async () =>
        {
            var (_, no) = await new PembayaranRepository(K.Db).BayarHutangAsync(s.Id, Angka.Parse(jumlah.Text), (string)metode.SelectedItem, refT.Text, ket.Text, K.Pengguna.Id);
            await MuatAsync();
            Status.Pesan($"Pembayaran {no} tersimpan");
        });
    }
}
