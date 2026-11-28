using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Printing;

namespace PosToko.Data.Tests;

/// <summary>Alur kasir lengkap di database sungguhan, memakai user database app_kasir (seperti PC depan).</summary>
public class KasirTests
{
    private static async Task<(DatabaseUji U, Db Kasir, KonteksToko Toko)> SiapkanAsync(string cabang = "BTN")
    {
        var u = await DatabaseUji.BuatAsync();
        await u.SaldoAwalContohAsync(cabang);
        var kasir = u.SebagaiDb("app_kasir");
        var toko = await new OrganisasiRepository(kasir).MuatTokoAsync(cabang, "T01");
        return (u, kasir, toko);
    }

    [SkippableFact]
    public async Task Login_PIN_dan_PIN_supervisor()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        var (u, kasir, toko) = await SiapkanAsync();
        await using var _ = u;
        var repo = new PenggunaRepository(kasir);

        var maria = await repo.LoginAsync("maria", "2222", toko.CabangId);
        Assert.Equal("KASIR", maria.PeranKode);
        Assert.Equal(ModeIzin.Spv, maria.Mode(Izin.KasirDiskon));
        Assert.True(maria.Boleh(Izin.KasirJual));

        await Assert.ThrowsAsync<AturanBisnisException>(() => repo.LoginAsync("maria", "9999", toko.CabangId));
        // kasir Kupang tidak bisa login di Betun
        await Assert.ThrowsAsync<AturanBisnisException>(() => repo.LoginAsync("yanti", "4444", toko.CabangId));
        // owner boleh di mana saja
        Assert.Equal("OWNER", (await repo.LoginAsync("OWNER", "1234", toko.CabangId)).PeranKode);

        var spv = await repo.VerifikasiSpvAsync("1111", Izin.KasirDiskon, toko.CabangId);
        Assert.Equal("adminbtn", spv.Username);
        await Assert.ThrowsAsync<AturanBisnisException>(() => repo.VerifikasiSpvAsync("2222", Izin.KasirDiskon, toko.CabangId)); // PIN kasir sendiri
        await Assert.ThrowsAsync<AturanBisnisException>(() => repo.VerifikasiSpvAsync("3333", Izin.KasirDiskon, toko.CabangId)); // admin cabang lain

        var daftar = await repo.DaftarLoginAsync(toko.CabangId, Izin.KasirJual);
        Assert.Contains(daftar, d => d.Kode == "maria");
        Assert.DoesNotContain(daftar, d => d.Kode == "yanti");
    }

    [SkippableFact]
    public async Task Shift_jual_multi_satuan_bayar_campur_retur_dan_tutup_shift()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        var (u, kasir, toko) = await SiapkanAsync();
        await using var _ = u;
        var maria = await new PenggunaRepository(kasir).LoginAsync("maria", "2222");
        var shiftRepo = new ShiftRepository(kasir, toko);
        var shift = await shiftRepo.BukaAsync(maria.Id, "Shift 1", 500_000);
        await Assert.ThrowsAsync<AturanBisnisException>(() => shiftRepo.BukaAsync(maria.Id, "Shift 1", 0)); // satu terminal satu shift
        Assert.Equal(shift, (await shiftRepo.ShiftBukaAsync()).Id);

        var barang = await new BarangRepository(kasir).MuatSemuaAsync(toko.CabangId);
        Barang B(string kode) => barang.Single(b => b.Kode == kode);
        var jual = new PenjualanRepository(kasir, toko);

        // Nota 1 sesuai mockup: 1 CRT + 1 KLG cat, 2 kuas, 2 thinner, 10 amplas = 568.000, bayar tunai 600.000
        var n1 = new Nota(toko.CabangId);
        n1.Tambah(B("CTI-05-PTH"), "CRT");
        n1.Tambah(B("CTI-05-PTH"), "KLG");
        n1.Tambah(B("KUS-3IN"), "PCS", 2);
        n1.Tambah(B("THN-A-1L"), "KLG", 2);
        n1.Tambah(B("AMP-120"), "LBR", 10);
        Assert.Equal(568_000m, n1.Hitung().Total);
        var (id1, no1) = await jual.SimpanAsync(n1, [new Pembayaran("TUNAI", 600_000)], new InfoSimpanNota("POS", "TUNAI", maria.Id, shift));
        Assert.StartsWith("BTN-T01-", no1);
        Assert.Equal(40m, await u.StokAsync("BTN", "CTI-05-PTH"));        // 45 - 4 - 1

        var d1 = (await jual.AmbilAsync(id1))!;
        Assert.Equal(32_000m, d1.Kembalian);
        Assert.Equal(56_288m, d1.Ppn);
        Assert.Equal(5, d1.Baris.Count);
        var struk = StrukKasir.Teks(new KopToko("TOKO UJI", "Jl. Uji", "0812", null, "Terima kasih"), d1, 48);
        Assert.All(struk, b => Assert.True(b.Isi.Length <= 48, b.Isi));
        Assert.Contains(struk, b => b.Isi.StartsWith("TOTAL") && b.Isi.EndsWith("568.000"));
        Assert.Contains(struk, b => b.Isi.StartsWith("Kembali") && b.Isi.EndsWith("32.000"));

        // Nota 2: harga bertingkat 6 KLG -> 92.000, bayar campur QRIS 300.000 + tunai 300.000
        var n2 = new Nota(toko.CabangId);
        var cat = n2.Tambah(B("CTI-05-PTH"), "KLG", 6);
        Assert.Equal(92_000m, cat.Harga);
        Assert.Equal(552_000m, n2.Hitung().Total);
        var (id2, _) = await jual.SimpanAsync(n2, [new Pembayaran("QRIS", 300_000, "REF123"), new Pembayaran("TUNAI", 300_000)],
                                             new InfoSimpanNota("POS", "TUNAI", maria.Id, shift));
        Assert.Equal(48_000m, (await jual.AmbilAsync(id2))!.Kembalian);

        // Non-tunai melebihi total ditolak
        var n3 = new Nota(toko.CabangId); n3.Tambah(B("KUS-3IN"), "PCS");
        await Assert.ThrowsAsync<AturanBisnisException>(() =>
            jual.SimpanAsync(n3, [new Pembayaran("DEBIT", 10_000)], new InfoSimpanNota("POS", "TUNAI", maria.Id, shift)));

        // Stok tidak cukup ditolak, stok tidak berubah
        var n4 = new Nota(toko.CabangId); n4.Tambah(B("KUS-3IN"), "PCS", 10);    // stok kuas tinggal 3
        var ex = await Assert.ThrowsAsync<AturanBisnisException>(() =>
            jual.SimpanAsync(n4, [new Pembayaran("TUNAI", 100_000)], new InfoSimpanNota("POS", "TUNAI", maria.Id, shift)));
        Assert.Contains("Stok tidak cukup", ex.Message);
        Assert.Equal(3m, await u.StokAsync("BTN", "KUS-3IN"));

        // Di bawah HPP ditolak: kuas HPP 6.700, dijual manual 5.000
        var n5 = new Nota(toko.CabangId); var kuas = n5.Tambah(B("KUS-3IN"), "PCS"); n5.UbahHarga(kuas, 5_000);
        ex = await Assert.ThrowsAsync<AturanBisnisException>(() =>
            jual.SimpanAsync(n5, [new Pembayaran("TUNAI", 5_000)], new InfoSimpanNota("POS", "TUNAI", maria.Id, shift)));
        Assert.Contains("di bawah modal", ex.Message);

        // Retur sebagian nota 1 (2 thinner -> retur 1), uang kembali dari laci, butuh SPV
        var spv = await new PenggunaRepository(kasir).VerifikasiSpvAsync("1111", Izin.ReturJual, toko.CabangId);
        var thinner = d1.Baris.Single(b => b.Kode == "THN-A-1L");
        var retur = new ReturRepository(kasir, toko);
        var (rid, rno) = await retur.SimpanJualAsync(id1, [new(thinner.Id, 1, "Bocor")], "UANG_KEMBALI", maria.Id, shift, spv.Id, null);
        Assert.StartsWith("BTN-RJ-", rno);
        Assert.Equal(39m, await u.StokAsync("BTN", "THN-A-1L"));           // 40 - 2 + 1
        Assert.Equal(30_000m, (await retur.AmbilAsync(rid))!.Total);
        // retur melebihi yang dibeli ditolak
        await Assert.ThrowsAsync<AturanBisnisException>(() =>
            retur.SimpanJualAsync(id1, [new(thinner.Id, 2, "x")], "UANG_KEMBALI", maria.Id, shift, spv.Id, null));
        Assert.Equal(1m, (await jual.AmbilAsync(id1))!.Baris.Single(b => b.Kode == "THN-A-1L").QtySudahRetur);

        // Kas keluar dari laci
        await new KasRepository(kasir).SimpanAsync(toko, "KELUAR", "Bensin / Transport", 20_000, "Antar barang", shift, maria.Id);

        // Ringkasan tutup shift: modal 500.000 + tunai (600.000 - 32.000 + 300.000 - 48.000) - kas 20.000 - retur 30.000
        var r = await shiftRepo.RingkasanAsync(shift);
        Assert.Equal(2, r.JumlahNota);
        Assert.Equal(1_120_000m, r.PenjualanBersih);
        Assert.Equal(820_000m, r.TunaiBersih);
        Assert.Equal(300_000m, r.QrisTransfer);
        Assert.Equal(30_000m, r.ReturTunai);
        Assert.Equal(1_270_000m, r.SeharusnyaDiLaci);

        var lembar = new Dictionary<int, int> { [100_000] = 12, [50_000] = 1, [20_000] = 1 };
        var fisik = PecahanUang.Total(lembar, 0);                          // 1.270.000
        await shiftRepo.TutupAsync(shift, fisik, lembar, 0, maria.Id);
        r = await shiftRepo.RingkasanAsync(shift);
        Assert.Equal(0m, r.Selisih);
        Assert.All(StrukKasir.TeksLaporanShift(new KopToko("TOKO", "", "", null, ""), r, "T01", 32), b => Assert.True(b.Isi.Length <= 32, b.Isi));
        await Assert.ThrowsAsync<AturanBisnisException>(() => shiftRepo.TutupAsync(shift, 0, lembar, 0, maria.Id));
    }

    [SkippableFact]
    public async Task Tunda_panggil_pelanggan_grosir_dan_kredit_dengan_uang_muka()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        var (u, kasir, toko) = await SiapkanAsync();
        await using var _ = u;
        var maria = await new PenggunaRepository(kasir).LoginAsync("maria", "2222");
        var shift = await new ShiftRepository(kasir, toko).BukaAsync(maria.Id, "Shift 1", 0);
        var barang = await new BarangRepository(kasir).MuatSemuaAsync(toko.CabangId);
        var cat = barang.Single(b => b.Kode == "CTI-05-PTH");

        // Tunda nota (F5) lalu panggil (F6)
        var n = new Nota(toko.CabangId);
        n.Tambah(cat, "KLG", 8);                                           // bertingkat: 8 x 92.000
        n.BeriDiskon(n.Items[0], "5%");
        var tunda = new TundaRepository(kasir, toko);
        await tunda.SimpanAsync(n, "Bpk. topi merah", maria.Id);
        var daftar = await tunda.DaftarAsync();
        Assert.Single(daftar);
        Assert.Equal(699_200m, daftar[0].Total);
        var (info, isi) = await tunda.PanggilAsync(daftar[0].Id);
        Assert.Equal("Bpk. topi merah", info.Label);
        await Assert.ThrowsAsync<AturanBisnisException>(() => tunda.PanggilAsync(daftar[0].Id));    // sekali pakai
        var n2 = new Nota(toko.CabangId);
        Assert.Empty(n2.Pulihkan(isi, id => barang.FirstOrDefault(b => b.Id == id)));
        Assert.Equal(699_200m, n2.Hitung().Total);
        Assert.Equal("5%", n2.Items[0].DiskonTeks);

        // F7 pelanggan grosir -> harga turun ke Grosir A
        var plg = (await new PelangganRepository(kasir).CariAsync("Sinar", toko.CabangId)).Single();
        n2.PilihPelanggan(plg.Id, plg.LevelKode, plg.Nama);
        Assert.Equal(90_000m, n2.Items[0].Harga);
        Assert.Equal(684_000m, n2.Hitung().Total);                         // diskon 5% ikut harga baru
        n2.BeriDiskon(n2.Items[0], "0");                                   // grosir tanpa diskon (diskon bisa di bawah HPP)
        var total = n2.Hitung().Total;

        // Kredit dengan uang muka 100.000 tunai -> sisa jadi piutang
        var jual = new PenjualanRepository(kasir, toko);
        var (id, no) = await jual.SimpanAsync(n2, [new Pembayaran("TUNAI", 100_000)], new InfoSimpanNota("POS", "KREDIT", maria.Id, shift));
        var d = (await jual.AmbilAsync(id))!;
        Assert.Equal(720_000m, total);
        Assert.Equal(620_000m, d.SisaPiutang);
        Assert.NotNull(d.JatuhTempo);
        var piutang = await new PelangganRepository(kasir).PiutangAsync(plg.Id, null);
        Assert.Equal(620_000m, piutang.Single().Sisa);
        var r = await new ShiftRepository(kasir, toko).RingkasanAsync(shift);
        Assert.Equal(620_000m, r.Piutang);
        Assert.Equal(100_000m, r.TunaiBersih);

        // Kredit tanpa pelanggan ditolak
        var n3 = new Nota(toko.CabangId); n3.Tambah(cat, "KLG");
        await Assert.ThrowsAsync<AturanBisnisException>(() => jual.SimpanAsync(n3, [], new InfoSimpanNota("POS", "KREDIT", maria.Id, shift)));
    }
}
