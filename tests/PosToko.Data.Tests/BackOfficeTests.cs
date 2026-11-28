using Dapper;
using Npgsql;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Core.Services;
using PosToko.Printing;

namespace PosToko.Data.Tests;

/// <summary>Back office mode TOKO (app_bo_toko, tanpa HPP) dan mode PUSAT (app_backoffice).</summary>
public class BackOfficeTests
{
    private static readonly KopToko Kop = new("[NAMA TOKO]", "[Alamat toko, kota]", "[nomor]", "[npwp]", "Barang yang sudah dibeli tidak dapat ditukar.")
        { CatatanFaktur = "Barang yang sudah dibeli tidak dapat dikembalikan.", Rekening = "[Bank] [No. rekening]" };

    [SkippableFact]
    public async Task Toko_tidak_bisa_membaca_HPP_harga_beli_dan_laba()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        await using var u = await DatabaseUji.BuatAsync();
        await u.SaldoAwalContohAsync("BTN");
        foreach (var peran in new[] { "app_bo_toko", "app_kasir" })
        {
            await using var c = new NpgsqlConnection(u.KoneksiSebagai(peran));
            await c.OpenAsync();
            Assert.True(await c.ExecuteScalarAsync<long>("SELECT count(*) FROM pos.stok") > 0);            // qty boleh
            Assert.True(await c.ExecuteScalarAsync<long>("SELECT count(*) FROM pos.v_stok_toko") > 0);
            foreach (var sql in new[] { "SELECT hpp FROM pos.stok", "SELECT * FROM pos.stok", "SELECT hpp FROM pos.penjualan_detail",
                                        "SELECT harga FROM pos.pembelian_detail", "SELECT total FROM pos.pembelian", "SELECT * FROM pos.v_stok",
                                        "SELECT laba_kotor FROM pos.v_penjualan_harian", "SELECT harga FROM pos.pesanan_beli_detail",
                                        "SELECT * FROM pos.v_hutang" })
            {
                var ex = await Assert.ThrowsAsync<PostgresException>(() => c.ExecuteScalarAsync(sql));
                Assert.Equal("42501", ex.SqlState);
            }
            // tidak bisa ubah harga / posting stok langsung / hapus data
            await Assert.ThrowsAsync<PostgresException>(() => c.ExecuteAsync("UPDATE pos.harga_jual SET harga = 1"));
            await Assert.ThrowsAsync<PostgresException>(() => c.ExecuteAsync(
                "SELECT pos.fn_posting_stok(gudang_id, barang_id, 100, 0, 'OPNAME', 'X', NULL) FROM pos.stok LIMIT 1"));
            await Assert.ThrowsAsync<PostgresException>(() => c.ExecuteAsync("DELETE FROM pos.penjualan"));
        }
        // Laporan laba lewat repository juga ditolak untuk toko
        var lap = new LaporanRepository(u.SebagaiDb("app_bo_toko"));
        await Assert.ThrowsAsync<AturanBisnisException>(() => lap.LabaRugiAsync(DateTime.Today, DateTime.Today, null));
        Assert.NotNull(await lap.HarianAsync(DatabaseUji.Btn, DateTime.Today));                            // harian boleh
    }

    [SkippableFact]
    public async Task Faktur_grosir_retur_potong_piutang_kwitansi_dan_kartu_piutang()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        await using var u = await DatabaseUji.BuatAsync();
        await u.SaldoAwalContohAsync("BTN");
        var bo = u.SebagaiDb("app_bo_toko");
        var toko = await new OrganisasiRepository(bo).MuatTokoAsync("BTN");
        var admin = await new PenggunaRepository(bo).LoginAsync("adminbtn", "1111");
        var barang = await new BarangRepository(bo).MuatSemuaAsync(toko.CabangId);
        Barang B(string k) => barang.Single(b => b.Kode == k);
        var plg = (await new PelangganRepository(bo).CariAsync("Sinar", toko.CabangId)).Single();

        // Faktur mockup: Grosir A, harga belum PPN, total 5.673.210
        var f = new Nota(toko.CabangId, "GROSIR_A", hargaTermasukPpn: false);
        f.PilihPelanggan(plg.Id, plg.LevelKode, plg.Nama);
        f.Tambah(B("CTI-05-PTH"), "CRT", 5); f.Tambah(B("CKB-01-PTH"), "DZ", 2); f.Tambah(B("THN-A-1L"), "KLG", 12);
        f.Tambah(B("ROL-9IN"), "DZ", 2); f.Tambah(B("DMP-500"), "PCS", 6);
        Assert.Equal(5_673_210m, f.Hitung().Total);
        var jual = new PenjualanRepository(bo, toko);
        var (fid, fno) = await jual.SimpanAsync(f, [], new InfoSimpanNota("FAKTUR", "KREDIT", admin.Id, Keterangan: "Kirim pakai truk"));
        Assert.StartsWith("BTN-FJ-", fno);
        var dok = (await jual.AmbilAsync(fid))!;
        var cetak = DokumenTeks.Faktur(Kop, dok);
        Assert.All(cetak, b => Assert.True(b.Length <= DokumenTeks.Lebar, b));
        Assert.Contains(cetak, b => b.Contains("5.673.210"));
        Assert.Contains("Lima juta enam ratus", string.Join(" ", cetak));
        var sj = DokumenTeks.SuratJalan(Kop, dok, "DH 1234 XY", "Yosef");
        Assert.DoesNotContain(sj, b => b.Contains("355.000"));                                            // surat jalan tanpa harga
        Assert.Contains(sj, b => b.Contains("= 20 KLG"));

        // Retur 1 CRT cat, potong tagihan: 355.000 + PPN 11% = 394.050
        var crt = dok.Baris.Single(b => b.Satuan == "CRT");
        var (rid, _) = await new ReturRepository(bo, toko).SimpanJualAsync(fid, [new(crt.Id, 1, "Penyok")], "POTONG_TAGIHAN", admin.Id, null, null, null);
        var retur = (await new ReturRepository(bo, toko).AmbilAsync(rid))!;
        Assert.Equal(394_050m, retur.Total);
        Assert.All(DokumenTeks.Retur(Kop, retur), b => Assert.True(b.Length <= DokumenTeks.Lebar, b));

        // Terima pembayaran sebagian lalu lunas (FIFO), kwitansi
        var bayar = new PembayaranRepository(bo);
        await bayar.TerimaPiutangAsync(toko, plg.Id, 1_000_000, "TRANSFER", "BRI 123", null, null, admin.Id);
        await Assert.ThrowsAsync<AturanBisnisException>(() =>
            bayar.TerimaPiutangAsync(toko, plg.Id, 99_000_000, "TUNAI", null, null, null, admin.Id));       // melebihi sisa
        var sisa = (await new PelangganRepository(bo).PiutangAsync(plg.Id, null)).Single().Sisa;
        Assert.Equal(5_673_210m - 394_050m - 1_000_000m, sisa);
        var (kid, kno) = await bayar.TerimaPiutangAsync(toko, plg.Id, sisa, "TUNAI", null, null, null, admin.Id);
        Assert.StartsWith("BTN-KW-", kno);
        var kw = await bayar.KwitansiAsync(kid);
        Assert.Equal(0m, kw.SisaPiutang);
        Assert.Contains(fno, kw.Untuk);
        Assert.Contains(DokumenTeks.Kwitansi(Kop, kw), b => b.Contains("LUNAS"));

        var kartu = await new PelangganRepository(bo).KartuAsync(plg.Id, DateTime.Today.AddDays(-1), DateTime.Today.AddDays(1));
        Assert.Equal(4, kartu.Count);                                                                     // faktur, retur, 2x bayar
        Assert.Equal(0m, kartu[^1].Saldo);
        Assert.Equal(new PelangganRepository.UmurPiutang(0, 0, 0, 0), await new PelangganRepository(bo).UmurAsync(plg.Id, null));

        // Faktur yang sudah dibayar tidak bisa dibatalkan
        await Assert.ThrowsAsync<AturanBisnisException>(() => jual.BatalAsync(fid, admin.Id, null, "salah"));
    }

    [SkippableFact]
    public async Task User_admin_kantor_pusat_bercabang_PST()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        await using var u = await DatabaseUji.BuatAsync();
        var pusat = u.SebagaiDb("app_backoffice");
        var repo = new PenggunaRepository(pusat);
        var owner = await repo.LoginAsync("owner", "1234");
        var pst = (await new OrganisasiRepository(pusat).CabangAsync(termasukPusat: true)).Single(c => c.Kode == "PST");
        Assert.DoesNotContain(await new OrganisasiRepository(pusat).CabangAsync(), c => c.Kode == "PST");

        await Assert.ThrowsAsync<AturanBisnisException>(() => repo.SimpanAsync(null, "adminsby", "Admin SBY", "ADMIN", null, true, "7777", owner.Id));
        await repo.SimpanAsync(null, "adminsby", "Admin SBY", "ADMIN", pst.Id, true, "7777", owner.Id);

        var a = await repo.LoginAsync("adminsby", "7777");             // BO Pusat (tanpa cabang toko)
        Assert.Equal("PST", a.CabangKode);
        Assert.False(a.Boleh(Izin.AdminSistem));
        await Assert.ThrowsAsync<AturanBisnisException>(() => repo.LoginAsync("adminsby", "7777", DatabaseUji.Btn)); // tidak bisa di BO toko
        Assert.DoesNotContain(await repo.DaftarLoginAsync(DatabaseUji.Btn), p => p.Kode == "adminsby");
    }

    [SkippableFact]
    public async Task PO_pusat_penerimaan_toko_tanpa_harga_hutang_dan_bayar_hutang()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        await using var u = await DatabaseUji.BuatAsync();
        await u.SaldoAwalContohAsync("BTN");
        var pusat = u.SebagaiDb("app_backoffice");
        var owner = await new PenggunaRepository(pusat).LoginAsync("owner", "1234");
        var barang = await new BarangRepository(pusat).MuatSemuaAsync(DatabaseUji.Btn);
        Guid B(string k) => barang.Single(b => b.Kode == k).Id;
        var sup = (await new SupplierRepository(pusat).DaftarAsync(null, true)).Single();

        // PO sesuai mockup penerimaan
        var po = new PembelianRepository(pusat);
        var (poId, poNo) = await po.SimpanPoAsync(DatabaseUji.Btn, sup.Id, DateTime.Today.AddDays(7), 30, null,
            [new(B("CTI-05-PTH"), "CRT", 4, 10, 320_000), new(B("THN-A-1L"), "DZ", 12, 5, 300_000), new(B("KUS-3IN"), "DZ", 12, 5, 80_000)],
            11, owner.Id);
        Assert.StartsWith("PST-PO-", poNo);
        var poDok = (await po.AmbilPoAsync(poId, true))!;
        Assert.Equal(5_100_000m, poDok.Subtotal);
        Assert.All(DokumenTeks.Po(Kop, poDok), b => Assert.True(b.Length <= DokumenTeks.Lebar, b));

        // Toko menerima (user app_bo_toko). Thinner kurang 1 DZ.
        var bo = u.SebagaiDb("app_bo_toko");
        var gudang = await new PenggunaRepository(bo).LoginAsync("gudangbtn", "5555");
        var poToko = (await new PembelianRepository(bo).AmbilPoAsync(poId, false))!;
        Assert.All(poToko.Baris, b => Assert.Equal(0m, b.Harga));                                         // toko tidak melihat harga
        var hppLama = await u.SkalarAsync<decimal>("SELECT hpp FROM pos.v_stok WHERE kode = 'CTI-05-PTH' AND cabang_kode = 'BTN'");
        var (bpbId, bpbNo) = await new PembelianRepository(bo).TerimaDariPoAsync(poId, DatabaseUji.GudangBtn,
            poToko.Baris.Select(b => new PembelianRepository.BarisTerima(b.Id, b.Nama.StartsWith("Thinner") ? 4 : b.QtyPesan,
                b.Nama.StartsWith("Thinner") ? "Kurang 1 DZ" : null, null)).ToList(),
            "INV-001", "DH 1 AB", "Gudang BTN", "KREDIT", gudang.Id, "BTN");
        Assert.StartsWith("BTN-BPB-", bpbNo);
        Assert.Equal(85m, await u.StokAsync("BTN", "CTI-05-PTH"));                                       // 45 + 40
        Assert.Equal(88m, await u.StokAsync("BTN", "THN-A-1L"));                                         // 40 + 48
        var hppBaru = await u.SkalarAsync<decimal>("SELECT hpp FROM pos.v_stok WHERE kode = 'CTI-05-PTH' AND cabang_kode = 'BTN'");
        Assert.Equal(Math.Round((45 * hppLama + 40 * 80_000m) / 85, 4), hppBaru);
        var bpb = (await new PembelianRepository(bo).AmbilPenerimaanAsync(bpbId, false))!;
        Assert.Contains(DokumenTeks.BuktiTerima(Kop, bpb), b => b.Contains("dicatat sebagai sisa PO"));

        // PO jadi SEBAGIAN; terima lagi melebihi sisa jauh ditolak
        Assert.Equal("SEBAGIAN", (await po.DaftarPoAsync(null, false, true)).Single().StatusGabungan);
        var thinner = poToko.Baris.Single(b => b.Nama.StartsWith("Thinner"));
        await Assert.ThrowsAsync<AturanBisnisException>(() => new PembelianRepository(bo).TerimaDariPoAsync(poId, DatabaseUji.GudangBtn,
            [new(thinner.Id, 5, null, null)], null, null, null, "KREDIT", gudang.Id, "BTN"));
        // gudang cabang lain tidak bisa menerima PO Betun
        await Assert.ThrowsAsync<AturanBisnisException>(() => new PembelianRepository(bo).TerimaDariPoAsync(poId, DatabaseUji.GudangKpg,
            [new(thinner.Id, 1, null, null)], null, null, null, "KREDIT", gudang.Id, "KPG"));

        // Hutang: 10 x 320.000 + 4 x 300.000 + 5 x 80.000 = 4.800.000 + PPN 11% = 5.328.000
        var hutang = await new SupplierRepository(pusat).HutangAsync(sup.Id);
        Assert.Equal(5_328_000m, hutang.Single().Sisa);
        await new PembayaranRepository(pusat).BayarHutangAsync(sup.Id, 5_328_000, "TRANSFER", "BCA", null, owner.Id);
        Assert.Empty(await new SupplierRepository(pusat).HutangAsync(sup.Id));

        // Pusat menutup PO yang sisa tidak dikirim
        await po.UbahStatusPoAsync(poId, "SELESAI", owner.Id);
        Assert.Empty(await po.DaftarPoAsync(DatabaseUji.Btn, true, false));
    }

    [SkippableFact]
    public async Task Mutasi_kirim_terima_dengan_selisih_dan_opname_dengan_persetujuan_owner()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        await using var u = await DatabaseUji.BuatAsync();
        await u.SaldoAwalContohAsync("BTN");
        await u.SaldoAwalContohAsync("KPG");
        var bo = u.SebagaiDb("app_bo_toko");
        var btn = await new OrganisasiRepository(bo).MuatTokoAsync("BTN");
        var kpg = await new OrganisasiRepository(bo).MuatTokoAsync("KPG");
        var adminBtn = await new PenggunaRepository(bo).LoginAsync("adminbtn", "1111");
        var adminKpg = await new PenggunaRepository(bo).LoginAsync("adminkpg", "3333");
        var barang = await new BarangRepository(bo).MuatSemuaAsync(btn.CabangId);
        Barang B(string k) => barang.Single(b => b.Kode == k);

        // Mutasi mockup: 3 CRT cat, 12 thinner, 10 dempul; 1 dempul pecah di jalan
        var mut = new MutasiRepository(bo);
        var (mid, mno) = await mut.BuatAsync(btn, kpg.GudangId, "DH 9 ZZ", "Sopir", null,
            [new(B("CTI-05-PTH").Id, "CRT", 4, 3, null), new(B("THN-A-1L").Id, "KLG", 1, 12, null), new(B("DMP-500").Id, "PCS", 1, 10, null)],
            kirimSekarang: true, adminBtn.Id);
        Assert.StartsWith("BTN-MT-", mno);
        Assert.Equal(33m, await u.StokAsync("BTN", "CTI-05-PTH"));
        var m = (await mut.AmbilAsync(mid))!;
        Assert.Equal("DIKIRIM", m.Status);
        Assert.All(DokumenTeks.SuratJalanMutasi(Kop, m), b => Assert.True(b.Length <= DokumenTeks.Lebar, b));
        await Assert.ThrowsAsync<AturanBisnisException>(() =>                                             // Betun tidak bisa "menerima" kirimannya sendiri
            mut.TerimaAsync(btn, mid, m.Baris.Select(b => new MutasiRepository.BarisTerima(b.MutasiDetailId, b.QtyKirim, null)).ToList(), null, adminBtn.Id));
        await mut.TerimaAsync(kpg, mid, m.Baris.Select(b => new MutasiRepository.BarisTerima(b.MutasiDetailId,
            b.Kode == "DMP-500" ? 9 : b.QtyKirim, b.Kode == "DMP-500" ? "1 pecah di jalan" : null)).ToList(), null, adminKpg.Id);
        Assert.Equal(30m, await u.StokAsync("KPG", "CTI-05-PTH"));                                       // 18 + 12
        Assert.Equal(12m, await u.StokAsync("KPG", "DMP-500"));                                          // 3 + 9
        var daftar = await mut.DaftarAsync(kpg.GudangId);
        Assert.Equal("Selisih", daftar.Single().StatusTeks);

        // Opname Kupang: hitung campur satuan, ajukan, owner setujui -> stok disesuaikan
        var op = new OpnameRepository(bo);
        var oid = await op.MulaiAsync(kpg.GudangId, null, "Opname akhir bulan", adminKpg.Id);
        var baris = await op.BarisAsync(oid, false);
        var catBaris = baris.Single(b => b.Kode == "CTI-05-PTH");
        Assert.Equal(30m, catBaris.QtySistem);
        var fisik = ParserQty.KeDasar(B("CTI-05-PTH"), "7 CRT + 1 KLG");                                 // 29 -> selisih -1
        await op.SimpanHitungAsync(oid, [new(catBaris.Id, fisik, "7 CRT + 1 KLG", "Kaleng penyok")], adminKpg.Id);
        await op.AjukanAsync(oid, adminKpg.Id, "KPG");
        await Assert.ThrowsAsync<AturanBisnisException>(() => op.SimpanHitungAsync(oid, [new(catBaris.Id, 30, null, null)], adminKpg.Id));
        // toko tidak boleh memposting / memutuskan sendiri
        await Assert.ThrowsAsync<AturanBisnisException>(() => op.PutuskanAsync(oid, true, null, adminKpg.Id));
        Assert.Equal(30m, await u.StokAsync("KPG", "CTI-05-PTH"));

        var pusat = u.SebagaiDb("app_backoffice");
        var owner = await new PenggunaRepository(pusat).LoginAsync("owner", "1234");
        var nilai = await new OpnameRepository(pusat).BarisAsync(oid, true);
        Assert.True(nilai.Single(b => b.Kode == "CTI-05-PTH").NilaiSelisih < 0);
        await new OpnameRepository(pusat).PutuskanAsync(oid, true, "OK", owner.Id);
        Assert.Equal(29m, await u.StokAsync("KPG", "CTI-05-PTH"));
        Assert.Equal("DIPOSTING", (await op.HeaderAsync(oid))!.Status);

        // Laba rugi Pusat ikut mencatat selisih opname & mutasi
        var lr = await new LaporanRepository(pusat).LabaRugiAsync(DateTime.Today, DateTime.Today, null);
        Assert.True(lr.SelisihStok < 0);
        Assert.Equal(-27_000m, lr.SelisihMutasi);                                                        // 1 dempul HPP 27.000
    }

    [SkippableFact]
    public async Task Master_barang_harga_user_hak_akses_pengaturan_laporan_pusat()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        await using var u = await DatabaseUji.BuatAsync();
        await u.SaldoAwalContohAsync("BTN");
        var pusat = u.SebagaiDb("app_backoffice");
        var owner = await new PenggunaRepository(pusat).LoginAsync("owner", "1234");
        var repo = new BarangRepository(pusat);

        // Barang baru dengan 2 satuan, harga 3 level, harga khusus Kupang, harga bertingkat
        var kat = await repo.TambahKategoriAsync("Lem");
        var e = new BarangRepository.BarangEdit
        {
            Kode = "lem-01", Nama = "Lem Kayu 1 kg", KategoriId = kat, SatuanDasar = "PCS", StokMinimum = 5,
            Satuan =
            [
                new() { Satuan = "PCS", Isi = 1, Barcode = "899000111", Harga = { ["ECER"] = 25_000, ["GROSIR_A"] = 23_000 } },
                new() { Satuan = "DZ", Isi = 12, Barcode = "899000112", Harga = { ["ECER"] = 290_000 } },
            ],
            HargaCabang = [new(DatabaseUji.Kpg, "ECER", "PCS", 26_000)],
            Bertingkat = [new(null, "ECER", "PCS", 6, 24_000)],
        };
        var id = await repo.SimpanAsync(e, owner.Id);
        var b = (await repo.MuatSatuAsync(id, DatabaseUji.Kpg))!;
        Assert.Equal("LEM-01", b.Kode);
        Assert.Equal(26_000m, PenentuHarga.Tentukan(b, "PCS", "ECER", DatabaseUji.Kpg, 1));
        Assert.Equal(24_000m, PenentuHarga.Tentukan(b, "PCS", "ECER", DatabaseUji.Btn, 6));
        Assert.Equal(290_000m, PenentuHarga.Tentukan(b, "DZ", "GROSIR_A", DatabaseUji.Btn, 1));            // grosir tanpa harga -> eceran

        // Ubah harga eceran -> riwayat tercatat dengan nama user
        var edit = (await repo.MuatEditAsync(id))!;
        edit.Satuan[0].Harga["ECER"] = 27_000;
        await repo.SimpanAsync(edit, owner.Id);
        var riwayat = await repo.RiwayatHargaAsync(id);
        Assert.Contains(riwayat, r => r.HargaLama == 25_000 && r.HargaBaru == 27_000 && r.Oleh == "Owner");
        Assert.DoesNotContain(riwayat, r => r.HargaLama == 23_000 && r.HargaBaru == 23_000);             // harga yang tidak berubah tidak dicatat

        edit.Satuan.Add(new() { Satuan = "CRT", Isi = 24, Barcode = "899000111" });                       // barcode dobel
        await Assert.ThrowsAsync<AturanBisnisException>(() => repo.SimpanAsync(edit, owner.Id));

        // Toko & kasir tidak bisa mengubah master
        await Assert.ThrowsAsync<AturanBisnisException>(() => new BarangRepository(u.SebagaiDb("app_bo_toko")).SimpanAsync(edit, owner.Id));

        // User & hak akses
        var users = new PenggunaRepository(pusat);
        var baru = await users.SimpanAsync(null, "Rina", "Rina", "KASIR", DatabaseUji.Kpg, true, "8888", owner.Id);
        Assert.Equal("rina", (await users.LoginAsync("RINA", "8888")).Username);
        await users.SimpanAsync(baru, "rina", "Rina K", "KASIR", DatabaseUji.Kpg, true, "8889", owner.Id);
        await Assert.ThrowsAsync<AturanBisnisException>(() => users.LoginAsync("rina", "8888"));
        await users.UbahIzinAsync("KASIR", Izin.KasirDiskon, ModeIzin.Ya, owner.Id);
        Assert.True((await users.LoginAsync("rina", "8889")).Boleh(Izin.KasirDiskon));
        await Assert.ThrowsAsync<AturanBisnisException>(() => users.UbahIzinAsync("OWNER", Izin.LihatHpp, ModeIzin.Tidak, owner.Id));
        await Assert.ThrowsAsync<AturanBisnisException>(() => users.SimpanAsync(null, "x", "x", "KASIR", null, true, "1234", owner.Id)); // kasir tanpa cabang

        // Pengaturan
        var set = new PengaturanRepository(pusat);
        await set.SimpanAsync("pembulatan_total", null, 100, owner.Id);
        await set.SimpanAsync("nama_toko", DatabaseUji.Kpg, "TOKO KUPANG", owner.Id);
        var p = await set.SemuaAsync(DatabaseUji.Kpg);
        Assert.Equal(100m, PengaturanRepository.Angka(p, "pembulatan_total", 0));
        Assert.Equal("TOKO KUPANG", PengaturanRepository.Teks(p, "nama_toko"));
        Assert.Equal("[NAMA TOKO]", PengaturanRepository.Teks(await set.SemuaAsync(DatabaseUji.Btn), "nama_toko"));
        Assert.False(PengaturanRepository.Bool(p, "stok_boleh_minus", true));

        // Jual sesuatu lalu cek laporan Pusat: laba = penjualan tanpa PPN - HPP
        var kasir = u.SebagaiDb("app_kasir");
        var toko = await new OrganisasiRepository(kasir).MuatTokoAsync("BTN", "T01");
        var maria = await new PenggunaRepository(kasir).LoginAsync("maria", "2222");
        var shift = await new ShiftRepository(kasir, toko).BukaAsync(maria.Id, "Shift 1", 0);
        var semua = await new BarangRepository(kasir).MuatSemuaAsync(toko.CabangId);
        var n = new Nota(toko.CabangId); n.Tambah(semua.Single(x => x.Kode == "CTI-05-PTH"), "KLG", 2);     // 190.000
        await new PenjualanRepository(kasir, toko).SimpanAsync(n, [new Pembayaran("TUNAI", 200_000)], new InfoSimpanNota("POS", "TUNAI", maria.Id, shift));
        await new KasRepository(u.SebagaiDb("app_bo_toko")).SimpanAsync(await new OrganisasiRepository(pusat).MuatTokoAsync("BTN"),
            "KELUAR", "Listrik / Air / Internet", 50_000, null, null, owner.Id);

        var lap = new LaporanRepository(pusat);
        var lr = await lap.LabaRugiAsync(DateTime.Today, DateTime.Today, DatabaseUji.Btn);
        Assert.Equal(190_000m - 18_829m, lr.PenjualanKotor);                                             // PPN 11/111 dari 190.000
        Assert.Equal(160_000m, lr.Hpp);
        Assert.Equal(lr.PenjualanKotor - 160_000m, lr.LabaKotor);
        Assert.Equal(lr.LabaKotor - 50_000m, lr.LabaBersih);
        var harian = await new LaporanRepository(u.SebagaiDb("app_bo_toko")).HarianAsync(DatabaseUji.Btn, DateTime.Today);
        Assert.Equal(1, harian.NotaKasir);
        Assert.Equal(190_000m, harian.Omzet);
        Assert.Equal(190_000m, harian.PerMetode.Single().Jumlah);                                        // tunai bersih setelah kembalian
        Assert.Equal(50_000m, harian.KasKeluar);
        var ring = await lap.RingkasHariIniAsync(null, true);
        Assert.Equal(190_000m, ring.Omzet);
        Assert.Equal(lr.LabaKotor, ring.LabaKotor);
        Assert.NotEmpty(await lap.StokMenipisAsync(null));                                               // kuas 5 <= minimum 12
        Assert.Single(await lap.PenjualanPerBarangAsync(DateTime.Today, DateTime.Today, null, true));
        Assert.NotEmpty(await new LogRepository(pusat).TerakhirAsync(null));
        Assert.Equal(2, (await lap.NilaiPersediaanAsync()).Count + 1);                                   // hanya BTN yang punya stok
    }
}
