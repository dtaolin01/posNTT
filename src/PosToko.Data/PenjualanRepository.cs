using Dapper;
using Npgsql;
using PosToko.Core.Models;

namespace PosToko.Data;

/// <summary>Data tambahan saat menyimpan nota (di luar isi keranjang).</summary>
public sealed record InfoSimpanNota(
    string Jenis,                 // "POS" (kasir) atau "FAKTUR" (grosir)
    string CaraBayar,             // "TUNAI" atau "KREDIT"
    Guid? PenggunaId,
    Guid? ShiftId = null,
    Guid? SalesmanId = null,
    DateOnly? JatuhTempo = null,
    string? Keterangan = null);

/// <summary>Menyimpan nota kasir & faktur. Semua langkah dalam SATU transaksi database.</summary>
public sealed class PenjualanRepository(Db db, KonteksToko toko)
{
    /// <summary>
    /// Simpan nota lalu selesaikan (stok berkurang). Jika ada aturan yang dilanggar
    /// (stok kurang, di bawah HPP, bayar kurang, limit kredit), SEMUA dibatalkan dan
    /// AturanBisnisException dilempar dengan pesan yang bisa ditampilkan ke kasir.
    /// </summary>
    /// <returns>Nomor nota, mis. BTN-T01-261127-0042</returns>
    public async Task<string> SimpanAsync(Nota nota, IReadOnlyList<Pembayaran> bayar, InfoSimpanNota info, CancellationToken ct = default)
    {
        if (nota.Items.Count == 0) throw new AturanBisnisException("Nota masih kosong");
        var r = nota.Hitung();

        await using var conn = await db.BukaAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        try
        {
            // dipakai trigger riwayat harga & log
            await conn.ExecuteAsync("SELECT set_config('pos.pengguna_id', @id, true)", new { id = info.PenggunaId?.ToString() ?? "" }, tx);

            var sekarang = DateTime.Now;
            var (kodeJenis, periode) = info.Jenis == "POS"
                ? (toko.TerminalKode, sekarang.ToString("yyMMdd"))
                : ("FJ", sekarang.ToString("yyMM"));
            var no = await conn.ExecuteScalarAsync<string>(
                "SELECT fn_no_dokumen(@cabang, @jenis, @periode)",
                new { cabang = toko.CabangKode, jenis = kodeJenis, periode }, tx);

            var id = await conn.ExecuteScalarAsync<Guid>("""
                INSERT INTO penjualan (no, jenis, cabang_id, gudang_id, terminal_id, shift_id, pelanggan_id, level_kode,
                       salesman_id, cara_bayar, jatuh_tempo, subtotal, diskon_nota, dpp, ppn, total,
                       harga_termasuk_ppn, keterangan, dibuat_oleh, cabang_asal)
                VALUES (@no, @Jenis, @CabangId, @GudangId, @TerminalId, @ShiftId, @PelangganId, @LevelKode,
                       @SalesmanId, @CaraBayar, @JatuhTempo, @Subtotal, @DiskonNota, @Dpp, @Ppn, @Total,
                       @HargaTermasukPpn, @Keterangan, @PenggunaId, @CabangKode)
                RETURNING id
                """, new
            {
                no, info.Jenis, toko.CabangId, toko.GudangId, toko.TerminalId, info.ShiftId, nota.PelangganId, nota.LevelKode,
                info.SalesmanId, info.CaraBayar, JatuhTempo = info.JatuhTempo?.ToDateTime(TimeOnly.MinValue),
                r.Subtotal, r.DiskonNota, r.Dpp, r.Ppn, r.Total, nota.HargaTermasukPpn, info.Keterangan,
                info.PenggunaId, toko.CabangKode,
            }, tx);

            var urut = 0;
            foreach (var i in nota.Items)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO penjualan_detail (penjualan_id, urut, barang_id, satuan, isi, qty, harga, diskon, jumlah, cabang_asal)
                    VALUES (@id, @urut, @BarangId, @Satuan, @Isi, @Qty, @Harga, @Diskon, @Jumlah, @CabangKode)
                    """, new { id, urut = ++urut, BarangId = i.Barang.Id, i.Satuan, i.Isi, i.Qty, i.Harga, i.Diskon, i.Jumlah, toko.CabangKode }, tx);
            }

            foreach (var b in bayar)
            {
                await conn.ExecuteAsync("""
                    INSERT INTO penjualan_bayar (penjualan_id, metode, jumlah, referensi, cabang_asal)
                    VALUES (@id, @Metode, @Jumlah, @Referensi, @CabangKode)
                    """, new { id, b.Metode, b.Jumlah, b.Referensi, toko.CabangKode }, tx);
            }

            // Kurangi stok + semua pengecekan dilakukan di database (lihat 02_functions.sql)
            await conn.ExecuteAsync("SELECT fn_selesaikan_penjualan(@id)", new { id }, tx);
            await tx.CommitAsync(ct);
            return no!;
        }
        catch (PostgresException ex)
        {
            await tx.RollbackAsync(ct);
            throw Db.Terjemahkan(ex);
        }
    }
}

/// <summary>Buka & tutup shift kasir.</summary>
public sealed class ShiftRepository(Db db, KonteksToko toko)
{
    public async Task<Guid> BukaAsync(Guid penggunaId, string namaShift, decimal modalAwal, CancellationToken ct = default)
    {
        await using var conn = await db.BukaAsync(ct);
        try
        {
            return await conn.ExecuteScalarAsync<Guid>("""
                INSERT INTO shift_kasir (terminal_id, pengguna_id, nama_shift, modal_awal, cabang_asal)
                VALUES (@TerminalId, @penggunaId, @namaShift, @modalAwal, @CabangKode) RETURNING id
                """, new { toko.TerminalId, penggunaId, namaShift, modalAwal, toko.CabangKode });
        }
        catch (PostgresException ex) when (ex.SqlState == "23505")
        {
            throw new AturanBisnisException("Terminal ini masih punya shift yang belum ditutup");
        }
    }

    /// <summary>Ringkasan untuk layar Tutup Shift: uang yang seharusnya ada di laci.</summary>
    public async Task<decimal> SeharusnyaDiLaciAsync(Guid shiftId, CancellationToken ct = default)
    {
        await using var conn = await db.BukaAsync(ct);
        return await conn.ExecuteScalarAsync<decimal>("""
            SELECT s.modal_awal
                 + COALESCE((SELECT sum(b.jumlah) FROM penjualan p
                              JOIN penjualan_bayar b ON b.penjualan_id = p.id
                             WHERE p.shift_id = s.id AND p.status = 'SELESAI' AND b.metode = 'TUNAI'), 0)
                 - COALESCE((SELECT sum(GREATEST(x.dibayar - p.total, 0)) FROM penjualan p   -- kembalian
                              CROSS JOIN LATERAL (SELECT COALESCE(sum(jumlah), 0) AS dibayar
                                                    FROM penjualan_bayar WHERE penjualan_id = p.id) x
                             WHERE p.shift_id = s.id AND p.status = 'SELESAI'), 0)
                 + COALESCE((SELECT sum(CASE jenis WHEN 'MASUK' THEN jumlah ELSE -jumlah END) FROM kas k
                             WHERE k.shift_id = s.id AND k.dihapus_pada IS NULL), 0)
              FROM shift_kasir s WHERE s.id = @shiftId
            """, new { shiftId });
    }

    public async Task TutupAsync(Guid shiftId, decimal uangFisik, IDictionary<int, int> rincianPecahan, CancellationToken ct = default)
    {
        await using var conn = await db.BukaAsync(ct);
        await conn.ExecuteAsync("""
            UPDATE shift_kasir SET status = 'TUTUP', tutup_pada = now(), uang_fisik = @uangFisik,
                   rincian_uang = @rincian::jsonb
             WHERE id = @shiftId AND status = 'BUKA'
            """, new { shiftId, uangFisik, rincian = System.Text.Json.JsonSerializer.Serialize(rincianPecahan) });
    }
}
