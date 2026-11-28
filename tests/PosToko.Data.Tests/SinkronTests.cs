using Dapper;
using Npgsql;
using PosToko.Core;
using PosToko.Core.Models;
using PosToko.Sync;

namespace PosToko.Data.Tests;

/// <summary>
/// Sinkron dengan 3 database terpisah (VPS, Betun, Kupang) seperti pemasangan sungguhan,
/// memakai MesinSinkron yang sama dengan PosToko.Sync.exe.
/// </summary>
public class SinkronTests
{
    private static MesinSinkron Mesin(DatabaseUji lokal, DatabaseUji vps, string kode) =>
        new(new PengaturanSinkron
        {
            KodeCabang = kode, Lokal = lokal.KoneksiSebagai("app_sync"), Pusat = vps.KoneksiSebagai("app_sync"), UkuranBatch = 50,
        });

    [SkippableFact]
    public async Task Alur_lengkap_VPS_Betun_Kupang()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        await using var vps = await DatabaseUji.BuatAsync("PST");
        await using var btn = await DatabaseUji.BuatAsync("BTN", master: false);
        await using var kpg = await DatabaseUji.BuatAsync("KPG", master: false);
        var sBtn = Mesin(btn, vps, "BTN");
        var sKpg = Mesin(kpg, vps, "KPG");

        // 1. Sinkron pertama: master turun
        var h = await sKpg.SatuPutaranAsync();
        Assert.True(h.Terima > 50);
        await sBtn.SatuPutaranAsync();
        Assert.Equal(7, await kpg.SkalarAsync<int>("SELECT count(*) FROM pos.barang"));
        Assert.Equal("yanti", (await new PenggunaRepository(kpg.SebagaiDb("app_kasir")).LoginAsync("yanti", "4444")).Username);

        // 2. Stok awal di Kupang; server Kupang menolak mengubah stok Betun
        await kpg.SaldoAwalContohAsync("KPG");
        var tolak = await Assert.ThrowsAsync<PostgresException>(() => kpg.SaldoAwalAsync("BTN", ("KUS-3IN", 1, 1)));
        Assert.Equal("P0005", tolak.SqlState);
        await btn.SaldoAwalContohAsync("BTN");

        // 3. Kasir Kupang jual (kredit ke pelanggan Kupang) -> naik ke VPS
        var kasir = kpg.SebagaiDb("app_kasir");
        var toko = await new OrganisasiRepository(kasir).MuatTokoAsync("KPG", "T01");
        var yanti = await new PenggunaRepository(kasir).LoginAsync("yanti", "4444");
        var shift = await new ShiftRepository(kasir, toko).BukaAsync(yanti.Id, "Shift 1", 100_000);
        var barang = await new BarangRepository(kasir).MuatSemuaAsync(toko.CabangId);
        var cat = barang.Single(b => b.Kode == "CTI-05-PTH");
        var n = new Nota(toko.CabangId);
        n.Tambah(cat, "KLG", 2);
        Assert.Equal(97_000m, n.Items[0].Harga);                                                 // harga khusus Kupang
        var plg = (await new PelangganRepository(kasir).CariAsync("Karya", toko.CabangId)).Single();
        n.PilihPelanggan(plg.Id, plg.LevelKode, plg.Nama);                                       // Grosir A 90.000
        var (jualId, jualNo) = await new PenjualanRepository(kasir, toko).SimpanAsync(n, [], new InfoSimpanNota("POS", "KREDIT", yanti.Id, shift));
        h = await sKpg.SatuPutaranAsync();
        Assert.True(h.Kirim > 0);
        Assert.Equal(jualNo, await vps.SkalarAsync<string>("SELECT no FROM pos.penjualan WHERE id = @jualId", new { jualId }));
        Assert.Equal(16m, await vps.StokAsync("KPG", "CTI-05-PTH"));
        Assert.Equal(180_000m, await vps.SkalarAsync<decimal>("SELECT sisa FROM pos.v_piutang WHERE penjualan_id = @jualId", new { jualId }));

        // 4. Owner (VPS) catat pembayaran transfer untuk faktur Kupang -> turun ke Kupang
        var pusat = vps.SebagaiDb("app_backoffice");
        var owner = await new PenggunaRepository(pusat).LoginAsync("owner", "1234");
        var kpgDiVps = await new OrganisasiRepository(pusat).MuatTokoAsync("KPG");
        await new PembayaranRepository(pusat).TerimaPiutangAsync(kpgDiVps, plg.Id, 80_000, "TRANSFER", "BRI", null, null, owner.Id, pemilik: "PST");
        await sKpg.SatuPutaranAsync();
        Assert.Equal(100_000m, await kpg.SkalarAsync<decimal>("SELECT sisa FROM pos.v_piutang WHERE penjualan_id = @jualId", new { jualId }));

        // 5. PO dari Pusat untuk Kupang -> turun -> diterima toko -> hutang muncul di VPS
        var sup = (await new SupplierRepository(pusat).DaftarAsync(null, true)).Single();
        var (poId, _) = await new PembelianRepository(pusat).SimpanPoAsync(DatabaseUji.Kpg, sup.Id, null, 30, null,
            [new(cat.Id, "CRT", 4, 5, 320_000)], 11, owner.Id);
        await sKpg.SatuPutaranAsync();
        var boKpg = kpg.SebagaiDb("app_bo_toko");
        var poToko = (await new PembelianRepository(boKpg).AmbilPoAsync(poId, false))!;
        var adminKpg = await new PenggunaRepository(boKpg).LoginAsync("adminkpg", "3333");
        await new PembelianRepository(boKpg).TerimaDariPoAsync(poId, DatabaseUji.GudangKpg,
            [new(poToko.Baris[0].Id, 5, null, null)], "INV-9", null, null, "KREDIT", adminKpg.Id, "KPG");
        await sKpg.SatuPutaranAsync();
        Assert.Equal(36m, await vps.StokAsync("KPG", "CTI-05-PTH"));
        Assert.Equal(1_776_000m, (await new SupplierRepository(pusat).HutangAsync(sup.Id)).Single().Sisa);
        Assert.Equal("SELESAI", await vps.SkalarAsync<string>("SELECT status_gabungan FROM pos.v_po WHERE id = @poId", new { poId }));

        // 6. Mutasi Kupang -> Betun
        var kpgToko = await new OrganisasiRepository(boKpg).MuatTokoAsync("KPG");
        var (mid, _) = await new MutasiRepository(boKpg).BuatAsync(kpgToko, DatabaseUji.GudangBtn, null, null, null,
            [new(cat.Id, "CRT", 4, 2, null)], true, adminKpg.Id);
        await sKpg.SatuPutaranAsync();
        await sBtn.SatuPutaranAsync();
        var boBtn = btn.SebagaiDb("app_bo_toko");
        var m = (await new MutasiRepository(boBtn).AmbilAsync(mid))!;
        Assert.Equal("DIKIRIM", m.Status);
        var btnToko = await new OrganisasiRepository(boBtn).MuatTokoAsync("BTN");
        var adminBtn = await new PenggunaRepository(boBtn).LoginAsync("adminbtn", "1111");
        await new MutasiRepository(boBtn).TerimaAsync(btnToko, mid, [new(m.Baris[0].MutasiDetailId, 2, null)], null, adminBtn.Id);
        Assert.Equal(53m, await btn.StokAsync("BTN", "CTI-05-PTH"));                              // 45 + 8
        await sBtn.SatuPutaranAsync();
        await sKpg.SatuPutaranAsync();
        Assert.Equal("SELESAI", (await new MutasiRepository(boKpg).AmbilAsync(mid))!.Status);
        Assert.Equal(53m, await vps.StokAsync("BTN", "CTI-05-PTH"));

        // 7. Opname Kupang diajukan -> Owner setujui di VPS -> stok Kupang berubah di server Kupang
        var op = new OpnameRepository(boKpg);
        var oid = await op.MulaiAsync(DatabaseUji.GudangKpg, null, null, adminKpg.Id);
        var baris = (await op.BarisAsync(oid, false)).Single(b => b.Kode == "CTI-05-PTH");
        Assert.Equal(28m, baris.QtySistem);                                                      // 18 - 2 + 20 - 8
        await op.SimpanHitungAsync(oid, [new(baris.Id, 27, "6 CRT + 3", null)], adminKpg.Id);
        await op.AjukanAsync(oid, adminKpg.Id, "KPG");
        await sKpg.SatuPutaranAsync();
        await new OpnameRepository(pusat).PutuskanAsync(oid, true, "OK", owner.Id);
        Assert.Equal(28m, await vps.StokAsync("KPG", "CTI-05-PTH"));                              // VPS TIDAK memposting sendiri
        h = await sKpg.SatuPutaranAsync();
        Assert.Equal(1, h.PersetujuanDiproses);
        Assert.Equal(27m, await kpg.StokAsync("KPG", "CTI-05-PTH"));
        await sKpg.SatuPutaranAsync();
        Assert.Equal(27m, await vps.StokAsync("KPG", "CTI-05-PTH"));
        Assert.Equal("DIPOSTING", await vps.SkalarAsync<string>("SELECT status FROM pos.opname WHERE id = @oid", new { oid }));

        // 8. Owner ubah harga & hak akses -> turun ke toko
        var edit = (await new BarangRepository(pusat).MuatEditAsync(cat.Id))!;
        edit.HargaCabang = [.. edit.HargaCabang.Where(x => x.Satuan != "KLG"), new(DatabaseUji.Kpg, "ECER", "KLG", 99_000)];
        await new BarangRepository(pusat).SimpanAsync(edit, owner.Id);
        await new PenggunaRepository(pusat).UbahIzinAsync("KASIR", Izin.KasirDiskon, ModeIzin.Ya, owner.Id);
        await sKpg.SatuPutaranAsync();
        var catBaru = (await new BarangRepository(kasir).MuatSatuAsync(cat.Id, toko.CabangId))!;
        Assert.Equal(99_000m, Core.Services.PenentuHarga.Tentukan(catBaru, "KLG", "ECER", toko.CabangId, 1));
        Assert.True((await new PenggunaRepository(kasir).LoginAsync("yanti", "4444")).Boleh(Izin.KasirDiskon));

        // 9. Tanpa perubahan: tidak ada yang disalin
        h = await sKpg.SatuPutaranAsync();
        Assert.Equal(new HasilSinkron(0, 0, 0), h);

        // 10. Salah isi appsettings (Kupang mengaku Betun) ditolak
        await Assert.ThrowsAsync<InvalidOperationException>(() => Mesin(kpg, vps, "BTN").SatuPutaranAsync());
        // VPS menolak mengubah stok toko
        var ex = await Assert.ThrowsAsync<PostgresException>(() => vps.SaldoAwalAsync("KPG", ("KUS-3IN", 1, 1)));
        Assert.Equal("P0005", ex.SqlState);
    }

    [SkippableFact]
    public async Task Kupang_dulu_tanpa_VPS_lalu_kirim_master_ke_VPS_baru()
    {
        Skip.IfNot(DatabaseUji.Tersedia, "PostgreSQL uji tidak tersedia");
        // Masa uji: server Kupang memegang master (05 dijalankan di Kupang), BO mode PUSAT dipakai di Kupang
        await using var kpg = await DatabaseUji.BuatAsync("KPG", master: true);
        await kpg.SaldoAwalContohAsync("KPG");
        var pusatLokal = kpg.SebagaiDb("app_backoffice");
        var owner = await new PenggunaRepository(pusatLokal).LoginAsync("owner", "1234");
        var sup = (await new SupplierRepository(pusatLokal).DaftarAsync(null, true)).Single();
        var cat = (await new BarangRepository(pusatLokal).MuatSemuaAsync(DatabaseUji.Kpg)).Single(b => b.Kode == "CTI-05-PTH");
        var (_, poNo) = await new PembelianRepository(pusatLokal).SimpanPoAsync(DatabaseUji.Kpg, sup.Id, null, 0, null, [new(cat.Id, "KLG", 1, 10, 80_000)], 11, owner.Id);
        Assert.EndsWith("-0001", poNo);

        // VPS baru: hanya struktur (01-04), TANPA 05
        await using var vps = await DatabaseUji.BuatAsync("PST", master: false);
        var mesin = Mesin(kpg, vps, "KPG");
        var n = await mesin.KirimMasterAwalAsync();
        Assert.True(n > 50);
        await mesin.SatuPutaranAsync();
        Assert.Equal(7, await vps.SkalarAsync<int>("SELECT count(*) FROM pos.barang"));
        Assert.Equal(18m, await vps.StokAsync("KPG", "CTI-05-PTH"));
        Assert.Equal(1, await vps.SkalarAsync<int>("SELECT count(*) FROM pos.pesanan_beli"));

        // Nomor PO di VPS melanjutkan, tidak dobel
        var pusat = vps.SebagaiDb("app_backoffice");
        var (_, poNo2) = await new PembelianRepository(pusat).SimpanPoAsync(DatabaseUji.Kpg, sup.Id, null, 0, null, [new(cat.Id, "KLG", 1, 5, 80_000)], 11, owner.Id);
        Assert.EndsWith("-0002", poNo2);
        await mesin.SatuPutaranAsync();
        Assert.Equal(2, await kpg.SkalarAsync<int>("SELECT count(*) FROM pos.pesanan_beli"));
    }
}
