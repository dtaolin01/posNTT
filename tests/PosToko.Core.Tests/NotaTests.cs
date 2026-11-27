using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using Xunit;

namespace PosToko.Core.Tests;

/// <summary>
/// Tes memakai angka yang SAMA dengan mockup & skrip database/99_uji_coba.sql.
/// Jalankan: dotnet test
/// </summary>
public class NotaTests
{
    static readonly Guid Betun = Guid.NewGuid();
    static readonly Guid Kupang = Guid.NewGuid();

    static Barang CatTembok() => new()
    {
        Id = Guid.NewGuid(), Kode = "CTI-05-PTH", Nama = "Cat Tembok Interior 5 kg Putih", SatuanDasar = "KLG",
        Satuan = [new("KLG", 1, "8991234500011"), new("CRT", 4, "8991234500042"), new("DZ", 12, "8991234500127")],
        Harga =
        [
            new("KLG", "ECER", null, 95_000), new("CRT", "ECER", null, 375_000), new("DZ", "ECER", null, 1_100_000),
            new("KLG", "GROSIR_A", null, 90_000), new("CRT", "GROSIR_A", null, 355_000),
            new("KLG", "ECER", Kupang, 97_000),
        ],
        HargaBertingkat = [new("KLG", "ECER", null, 6, 92_000)],
    };

    static Barang Sederhana(string kode, string dasar, decimal harga) => new()
    {
        Id = Guid.NewGuid(), Kode = kode, Nama = kode, SatuanDasar = dasar,
        Satuan = [new(dasar, 1, null)], Harga = [new(dasar, "ECER", null, harga)],
    };

    [Fact]
    public void Harga_ikut_cabang_level_dan_tingkat()
    {
        var cat = CatTembok();
        Assert.Equal(95_000m, PenentuHarga.Tentukan(cat, "KLG", "ECER", Betun, 1));
        Assert.Equal(97_000m, PenentuHarga.Tentukan(cat, "KLG", "ECER", Kupang, 1));   // harga khusus Kupang
        Assert.Equal(92_000m, PenentuHarga.Tentukan(cat, "KLG", "ECER", Betun, 6));    // beli 6 -> lebih murah
        Assert.Equal(355_000m, PenentuHarga.Tentukan(cat, "CRT", "GROSIR_A", Betun, 1));
        Assert.Equal(1_100_000m, PenentuHarga.Tentukan(cat, "DZ", "GROSIR_A", Betun, 1)); // tidak ada grosir -> ECER
    }

    [Fact]
    public void Teks_stok_satuan_besar()
    {
        var cat = CatTembok();
        Assert.Equal("11 CRT 1 KLG", KonversiSatuan.Teks(cat, 45));
        Assert.Equal("3 DZ 9 KLG", KonversiSatuan.Teks(cat, 45, "DZ"));
        Assert.Equal("3 KLG", KonversiSatuan.Teks(cat, 3));
    }

    [Fact]
    public void Nota_kasir_sesuai_mockup_568000()
    {
        var nota = new Nota(Betun);
        var cat = CatTembok();
        nota.Tambah(cat, "CRT");
        nota.Tambah(cat, "KLG");
        nota.Tambah(Sederhana("KUS-3IN", "PCS", 9_000), "PCS", 2);
        nota.Tambah(Sederhana("THN-A-1L", "KLG", 30_000), "KLG", 2);
        nota.Tambah(Sederhana("AMP-120", "LBR", 2_000), "LBR", 10);

        var r = nota.Hitung();
        Assert.Equal(568_000m, r.Total);
        Assert.Equal(56_288m, r.Ppn);
        Assert.Equal(511_712m, r.Dpp);
        Assert.Equal(5, r.JumlahBaris);
        Assert.Equal(32_000m, HitungBayar.Kembalian(r.Total, [new Pembayaran("TUNAI", 600_000)]));
    }

    [Fact]
    public void Scan_dua_kali_jadi_satu_baris_dan_harga_bertingkat_aktif()
    {
        var nota = new Nota(Betun);
        var cat = CatTembok();
        for (var i = 0; i < 6; i++) nota.Tambah(cat, "KLG");
        Assert.Single(nota.Items);
        Assert.Equal(92_000m, nota.Items[0].Harga);
    }

    [Fact]
    public void F9_ganti_satuan_berputar()
    {
        var nota = new Nota(Betun);
        var baris = nota.Tambah(CatTembok(), "KLG");
        nota.GantiSatuan(baris, Nota.SatuanBerikutnya(baris));
        Assert.Equal("CRT", baris.Satuan);
        Assert.Equal(375_000m, baris.Harga);
        Assert.Equal(4m, baris.QtyDasar);
    }

    [Fact]
    public void Faktur_grosir_ppn_ditambahkan()
    {
        var nota = new Nota(Betun, "GROSIR_A", hargaTermasukPpn: false);
        nota.Tambah(CatTembok(), "CRT", 5);              // 1.775.000
        nota.Tambah(Sederhana("X", "PCS", 3_336_000), "PCS");   // sisa baris lain agar subtotal 5.111.000
        var r = nota.Hitung();
        Assert.Equal(5_111_000m, r.Subtotal);
        Assert.Equal(562_210m, r.Ppn);
        Assert.Equal(5_673_210m, r.Total);
    }

    [Fact]
    public void Bayar_kurang_ditolak()
    {
        Assert.Throws<AturanBisnisException>(() => HitungBayar.Kembalian(568_000, [new Pembayaran("TUNAI", 500_000)]));
        Assert.Throws<AturanBisnisException>(() => HitungBayar.Kembalian(100_000, [new Pembayaran("QRIS", 150_000)]));
    }

    [Theory]
    [InlineData(96_459L, "# Sembilan puluh enam ribu empat ratus lima puluh sembilan rupiah #")]
    [InlineData(5_248_367L, "# Lima juta dua ratus empat puluh delapan ribu tiga ratus enam puluh tujuh rupiah #")]
    [InlineData(1_100_000L, "# Satu juta seratus ribu rupiah #")]
    [InlineData(11_000L, "# Sebelas ribu rupiah #")]
    public void Terbilang_rupiah(long angka, string harapan) => Assert.Equal(harapan, Terbilang.Rupiah(angka));

    [Fact]
    public void Format_rupiah() => Assert.Equal("Rp 5.673.210", Format.Rupiah(5_673_210));
}
