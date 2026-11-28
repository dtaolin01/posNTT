using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using Xunit;

namespace PosToko.Core.Tests;

public class TambahanTests
{
    private static readonly Guid Betun = Guid.NewGuid();

    private static Barang Cat() => new()
    {
        Id = Guid.NewGuid(), Kode = "CTI-05-PTH", Nama = "Cat Tembok", SatuanDasar = "KLG",
        Satuan = [new("KLG", 1, "1"), new("CRT", 4, "4"), new("DZ", 12, null)],
        Harga = [new("KLG", "ECER", null, 95_000), new("CRT", "ECER", null, 375_000), new("DZ", "ECER", null, 1_100_000),
                 new("KLG", "GROSIR_A", null, 90_000)],
        HargaBertingkat = [new("KLG", "ECER", null, 6, 92_000)],
    };

    [Theory]
    [InlineData("1234")]
    [InlineData("00000000")]
    public void Pin_hash_cocok_dan_beda_setiap_kali(string pin)
    {
        var a = PinHash.Buat(pin);
        var b = PinHash.Buat(pin);
        Assert.NotEqual(a, b);                       // salt acak
        Assert.True(PinHash.Cocok(pin, a));
        Assert.False(PinHash.Cocok(pin + "1", a));
        Assert.False(PinHash.Cocok(pin, "GANTI_SAAT_LOGIN_PERTAMA"));
    }

    [Fact]
    public void Pin_dari_seed_database_cocok()
    {
        // baris owner di database/05_seed_pusat.sql
        Assert.True(PinHash.Cocok("1234", "PBKDF2$100000$DYnkdUNifJP+cSO2vl9iKw==$FWdGJWuZeus21sHZ/RR++xYI150iKT9cLsce7bYKJEQ="));
    }

    [Theory]
    [InlineData("12")] [InlineData("abcd")] [InlineData("123456789")]
    public void Pin_tidak_valid_ditolak(string pin) => Assert.Throws<AturanBisnisException>(() => PinHash.Buat(pin));

    [Theory]
    [InlineData(1_000_000, "5000", 5_000)]
    [InlineData(1_000_000, "10%", 100_000)]
    [InlineData(1_180_000, "3%+1%", 46_846)]     // seperti faktur mockup: 10 DUS x 118.000 -> 1.133.154
    [InlineData(1_000_000, "", 0)]
    [InlineData(1_000_000, "1.500", 1_500)]
    public void Diskon_rupiah_persen_bertingkat(decimal bruto, string teks, decimal harap) => Assert.Equal(harap, Diskon.Hitung(bruto, teks));

    [Theory]
    [InlineData("11 CRT + 1 KLG", 45)]
    [InlineData("3 DZ 4", 40)]
    [InlineData("45", 45)]
    [InlineData("2 crt", 8)]
    [InlineData("1,5", 1.5)]
    public void Hitung_fisik_campur_satuan(string teks, decimal harap) => Assert.Equal(harap, ParserQty.KeDasar(Cat(), teks));

    [Fact]
    public void Hitung_fisik_satuan_tak_dikenal_ditolak() => Assert.Throws<AturanBisnisException>(() => ParserQty.KeDasar(Cat(), "2 PAK"));

    [Theory]
    [InlineData("1.250.000", 1_250_000)]
    [InlineData("Rp 568.000", 568_000)]
    [InlineData("2,5", 2.5)]
    public void Baca_angka_gaya_indonesia(string teks, decimal harap) => Assert.Equal(harap, Angka.Parse(teks));

    [Fact]
    public void Diskon_persen_ikut_berubah_saat_qty_dan_level_berubah()
    {
        var nota = new Nota(Betun);
        var b = nota.Tambah(Cat(), "KLG", 2);
        nota.BeriDiskon(b, "10%");
        Assert.Equal(19_000m, b.Diskon);
        nota.UbahQty(b, 6);                          // bertingkat 92.000
        Assert.Equal(55_200m, b.Diskon);
        nota.PilihPelanggan(Guid.NewGuid(), "GROSIR_A", "Toko A");
        Assert.Equal(90_000m, b.Harga);
        Assert.Equal(54_000m, b.Diskon);
        Assert.Equal("Toko A", nota.PelangganNama);
        Assert.Throws<AturanBisnisException>(() => nota.BeriDiskon(b, "120%"));
    }

    [Fact]
    public void Ganti_satuan_tanpa_harga_dibatalkan_dan_baris_tetap()
    {
        var nota = new Nota(Betun, "GROSIR_B");      // GROSIR_B tidak punya harga -> ikut ECER
        var b = nota.Tambah(Cat(), "KLG");
        Assert.Equal(95_000m, b.Harga);
        var tanpaHarga = new Barang { Id = Guid.NewGuid(), Nama = "X", SatuanDasar = "PCS", Satuan = [new("PCS", 1, null)] };
        Assert.Throws<AturanBisnisException>(() => nota.Tambah(tanpaHarga, "PCS"));
        Assert.Single(nota.Items);                   // barang tanpa harga tidak masuk nota
    }

    [Fact]
    public void Pembulatan_total_ke_100_jadi_diskon()
    {
        var nota = new Nota(Betun) { PembulatanKe = 100 };
        var kuas = new Barang { Id = Guid.NewGuid(), Nama = "Kuas", SatuanDasar = "PCS", Satuan = [new("PCS", 1, null)],
                                Harga = [new("PCS", "ECER", null, 9_050)] };
        nota.Tambah(kuas, "PCS", 3);                 // 27.150
        var r = nota.Hitung();
        Assert.Equal(27_100m, r.Total);
        Assert.Equal(50m, r.Pembulatan);
        Assert.Equal(50m, r.DiskonNota);
    }

    [Fact]
    public void Diskon_nota_persen_faktur()
    {
        var nota = new Nota(Betun, "GROSIR_A", hargaTermasukPpn: false) { DiskonNotaPersen = 2 };
        nota.Tambah(Cat(), "KLG", 10);               // 900.000
        var r = nota.Hitung();
        Assert.Equal(18_000m, r.DiskonNota);
        Assert.Equal(882_000m, r.Dpp);
        Assert.Equal(97_020m, r.Ppn);
        Assert.Equal(979_020m, r.Total);
    }

    [Fact]
    public void Bayar_campur_dan_piutang()
    {
        Assert.Equal(48_000m, HitungBayar.Kembalian(552_000, [new Pembayaran("QRIS", 300_000), new Pembayaran("TUNAI", 300_000)]));
        Assert.Equal(252_000m, HitungBayar.Sisa(552_000, [new Pembayaran("QRIS", 300_000)]));
        Assert.Equal(452_000m, HitungBayar.SisaPiutang(552_000, [new Pembayaran("TUNAI", 100_000)]));
        Assert.Throws<AturanBisnisException>(() => HitungBayar.SisaPiutang(552_000, [new Pembayaran("TUNAI", 600_000)]));
        Assert.Throws<AturanBisnisException>(() => HitungBayar.Kembalian(10, [new Pembayaran("TUNAI", 0)]));
    }

    [Fact]
    public void Ringkasan_shift_hitung_laci_dan_selisih()
    {
        var r = new RingkasanShift { ModalAwal = 500_000, Tunai = 900_000, Kembalian = 80_000, KasMasuk = 0, KasKeluar = 20_000, ReturTunai = 30_000, UangFisik = 1_265_000 };
        Assert.Equal(1_270_000m, r.SeharusnyaDiLaci);
        Assert.Equal(-5_000m, r.Selisih);
        Assert.Equal(1_270_000m, PecahanUang.Total(new Dictionary<int, int> { [100_000] = 12, [50_000] = 1 }, 20_000));
    }

    [Fact]
    public void Izin_mode()
    {
        var p = new Pengguna { HakAkses = new() { [Izin.KasirJual] = ModeIzin.Ya, [Izin.KasirDiskon] = ModeIzin.Spv } };
        Assert.True(p.Boleh(Izin.KasirJual));
        Assert.False(p.Boleh(Izin.KasirDiskon));
        Assert.True(p.BolehDenganSpv(Izin.KasirDiskon));
        Assert.False(p.BolehDenganSpv(Izin.HargaUbah));
        Assert.True(new Pengguna { CabangId = null }.BolehDiCabang(Betun));
    }
}
