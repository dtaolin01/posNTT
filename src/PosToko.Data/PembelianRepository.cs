using System.Text.Json;
using Dapper;
using PosToko.Core;
using PosToko.Core.Models;

namespace PosToko.Data;

/// <summary>
/// PO ke supplier (dibuat Pusat) dan penerimaan barang (dicatat toko).
/// Toko TIDAK melihat harga beli: penerimaan toko memakai fungsi database fn_terima_dari_po yang mengambil harga dari PO.
/// </summary>
public sealed class PembelianRepository(Db db)
{
    public sealed record BarisPoBaru(Guid BarangId, string Satuan, decimal Isi, decimal Qty, decimal Harga);

    public Task<(Guid Id, string No)> SimpanPoAsync(Guid cabangId, Guid supplierId, DateTime? kirimPalingLambat, int tempoHari,
        string? keterangan, IReadOnlyList<BarisPoBaru> baris, decimal ppnPersen, Guid olehId, CancellationToken ct = default)
    {
        var isi = baris.Where(b => b.Qty > 0).ToList();
        if (isi.Count == 0) throw new AturanBisnisException("PO belum ada barangnya");
        if (isi.Any(b => b.Harga <= 0)) throw new AturanBisnisException("Harga beli wajib diisi untuk semua baris PO");
        return db.TransaksiAsync(olehId, async (c, t) =>
        {
            var subtotal = isi.Sum(b => Format.BulatRupiah(b.Qty * b.Harga));
            var ppn = Format.BulatRupiah(subtotal * ppnPersen / 100);
            var no = await c.ExecuteScalarAsync<string>("SELECT fn_no_otomatis('PST', 'PO', 'YYMM')", null, t);
            var id = await c.ExecuteScalarAsync<Guid>("""
                INSERT INTO pesanan_beli (no, cabang_id, supplier_id, kirim_paling_lambat, tempo_hari, subtotal, ppn, total,
                                          keterangan, dibuat_oleh, cabang_asal)
                VALUES (@no, @cabangId, @supplierId, @kirimPalingLambat::date, @tempoHari, @subtotal, @ppn, @total, @keterangan, @olehId, 'PST')
                RETURNING id
                """, new { no, cabangId, supplierId, kirimPalingLambat, tempoHari, subtotal, ppn, total = subtotal + ppn, keterangan, olehId }, t);
            foreach (var b in isi)
                await c.ExecuteAsync("""
                    INSERT INTO pesanan_beli_detail (pesanan_id, barang_id, satuan, isi, qty, harga, cabang_asal)
                    VALUES (@id, @BarangId, @Satuan, @Isi, @Qty, @Harga, 'PST')
                    """, new { id, b.BarangId, b.Satuan, b.Isi, b.Qty, b.Harga }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, "PST", "PO_SIMPAN", no, new { total = subtotal + ppn });
            return (id, no!);
        }, ct);
    }

    /// <summary>Tutup PO (sisa tidak akan dikirim) atau batalkan PO yang belum diterima sama sekali.</summary>
    public Task UbahStatusPoAsync(Guid id, string status, Guid olehId, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            var gab = await c.ExecuteScalarAsync<string>("SELECT status_gabungan FROM v_po WHERE id = @id", new { id }, t);
            if (status == "BATAL" && gab != "BUKA") throw new AturanBisnisException("PO yang sudah ada penerimaannya tidak bisa dibatalkan, pakai Tutup PO");
            await c.ExecuteAsync("UPDATE pesanan_beli SET status = @status WHERE id = @id", new { id, status }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, "PST", "PO_" + status, null);
        }, ct);

    public sealed class BarisPo
    {
        public Guid Id { get; set; }
        public string No { get; set; } = "";
        public string CabangKode { get; set; } = "";
        public DateTime Tanggal { get; set; }
        public string Supplier { get; set; } = "";
        public DateTime? KirimPalingLambat { get; set; }
        public string StatusGabungan { get; set; } = "";
        public decimal Total { get; set; }
        public override string ToString() => $"{No} · {Supplier} · {StatusGabungan}";
    }

    /// <summary>Daftar PO. Toko: denganHarga = false.</summary>
    public Task<List<BarisPo>> DaftarPoAsync(Guid? cabangId, bool hanyaTerbuka, bool denganHarga, CancellationToken ct = default) =>
        db.DaftarAsync<BarisPo>($"""
            SELECT v.id, v.no, v.cabang_kode, v.tanggal::timestamp AS tanggal, v.supplier, v.kirim_paling_lambat::timestamp AS kirim_paling_lambat,
                   v.status_gabungan, {(denganHarga ? "po.total" : "0::numeric")} AS total
              FROM v_po v JOIN pesanan_beli po ON po.id = v.id
             WHERE (@c::uuid IS NULL OR v.cabang_id = @c) AND (NOT @terbuka OR v.status_gabungan IN ('BUKA','SEBAGIAN'))
             ORDER BY v.tanggal DESC, v.no DESC LIMIT 300
            """, new { c = cabangId, terbuka = hanyaTerbuka }, ct);

    public async Task<DokumenBeli?> AmbilPoAsync(Guid id, bool denganHarga, CancellationToken ct = default)
    {
        await using var c = await db.BukaAsync(ct);
        var h = await c.QueryFirstOrDefaultAsync<DokumenBeli>($"""
            SELECT v.id, v.no, 'PO' AS jenis, v.tanggal::timestamp AS tanggal, v.supplier, s.alamat AS supplier_alamat,
                   v.cabang_kode, (SELECT g.nama FROM gudang g WHERE g.cabang_id = v.cabang_id ORDER BY g.kode = 'UTAMA' DESC LIMIT 1) AS gudang,
                   v.kirim_paling_lambat::timestamp AS kirim_paling_lambat, v.tempo_hari, v.status_gabungan AS status, v.keterangan AS catatan,
                   {(denganHarga ? "po.subtotal, po.ppn, po.total, true" : "0::numeric AS subtotal, 0::numeric AS ppn, 0::numeric AS total, false")} AS dengan_harga
              FROM v_po v JOIN supplier s ON s.id = v.supplier_id JOIN pesanan_beli po ON po.id = v.id
             WHERE v.id = @id
            """, new { id });
        if (h is null) return null;
        var harga = denganHarga ? "pd.harga AS harga, round(pd.qty * pd.harga, 2) AS jumlah" : "0::numeric AS harga, 0::numeric AS jumlah";
        h.Baris = (await c.QueryAsync<BarisBeli>($"""
            SELECT d.id, d.barang_id, d.kode, d.nama, d.satuan, d.isi, d.satuan_dasar, d.qty AS qty_pesan, d.diterima AS qty_diterima, {harga}
              FROM v_po_detail d JOIN pesanan_beli_detail pd ON pd.id = d.id
             WHERE d.pesanan_id = @id ORDER BY d.nama
            """, new { id })).ToList();
        return h;
    }

    public sealed record BarisTerima(Guid PesananDetailId, decimal Qty, string? Catatan, string? ExpBatch);

    /// <summary>Penerimaan barang di TOKO dari PO. Stok bertambah, HPP dihitung ulang, hutang tercatat (di VPS).</summary>
    public Task<(Guid Id, string No)> TerimaDariPoAsync(Guid poId, Guid gudangId, IReadOnlyList<BarisTerima> baris, string? noFakturSupplier,
        string? kendaraan, string? diperiksa, string caraBayar, Guid olehId, string cabangKode, CancellationToken ct = default) =>
        db.TransaksiAsync(olehId, async (c, t) =>
        {
            var json = JsonSerializer.Serialize(baris.Where(b => b.Qty > 0).Select(b => new
            {
                pesanan_detail_id = b.PesananDetailId, qty = b.Qty, catatan = b.Catatan, exp_batch = b.ExpBatch,
            }));
            var id = await c.ExecuteScalarAsync<Guid>(
                "SELECT fn_terima_dari_po(@poId, @gudangId, @json::jsonb, @noFakturSupplier, @kendaraan, @diperiksa, @olehId, @caraBayar)",
                new { poId, gudangId, json, noFakturSupplier, kendaraan, diperiksa, olehId, caraBayar }, t);
            var no = await c.ExecuteScalarAsync<string>("SELECT no FROM pembelian WHERE id = @id", new { id }, t);
            await LogRepository.CatatAsync(c, t, olehId, null, cabangKode, "TERIMA_BARANG", no);
            return (id, no!);
        }, ct);

    public sealed class BarisPenerimaan
    {
        public Guid Id { get; set; }
        public string No { get; set; } = "";
        public string Cabang { get; set; } = "";
        public DateTime Tanggal { get; set; }
        public string Supplier { get; set; } = "";
        public string? NoPo { get; set; }
        public string? NoFakturSupplier { get; set; }
        public string CaraBayar { get; set; } = "";
        public decimal Total { get; set; }
        public int JumlahBaris { get; set; }
    }

    public Task<List<BarisPenerimaan>> DaftarPenerimaanAsync(Guid? cabangId, DateTime dari, DateTime sampai, bool denganHarga, CancellationToken ct = default) =>
        db.DaftarAsync<BarisPenerimaan>($"""
            SELECT p.id, p.no, c.kode AS cabang, p.tanggal::timestamp AS tanggal, s.nama AS supplier, po.no AS no_po,
                   p.no_faktur_supplier, p.cara_bayar, {(denganHarga ? "p.total" : "0::numeric")} AS total,
                   (SELECT count(*) FROM pembelian_detail d WHERE d.pembelian_id = p.id)::int AS jumlah_baris
              FROM pembelian p JOIN cabang c ON c.id = p.cabang_id JOIN supplier s ON s.id = p.supplier_id
              LEFT JOIN pesanan_beli po ON po.id = p.pesanan_id
             WHERE p.status = 'SELESAI' AND (@cab::uuid IS NULL OR p.cabang_id = @cab)
               AND p.tanggal BETWEEN @dari::date AND @sampai::date
             ORDER BY p.tanggal DESC, p.no DESC
            """, new { cab = cabangId, dari, sampai }, ct);

    public async Task<DokumenBeli?> AmbilPenerimaanAsync(Guid id, bool denganHarga, CancellationToken ct = default)
    {
        await using var c = await db.BukaAsync(ct);
        var h = await c.QueryFirstOrDefaultAsync<DokumenBeli>($"""
            SELECT p.id, p.no, 'BPB' AS jenis, p.tanggal::timestamp AS tanggal, s.nama AS supplier, s.alamat AS supplier_alamat,
                   c.kode AS cabang_kode, g.nama AS gudang, po.no AS ref_no, p.no_faktur_supplier, p.jatuh_tempo::timestamp AS jatuh_tempo,
                   p.kendaraan, p.diperiksa_oleh, p.status,
                   {(denganHarga ? "p.subtotal, p.ppn, p.total, true" : "0::numeric AS subtotal, 0::numeric AS ppn, 0::numeric AS total, false")} AS dengan_harga
              FROM pembelian p JOIN supplier s ON s.id = p.supplier_id JOIN cabang c ON c.id = p.cabang_id
              JOIN gudang g ON g.id = p.gudang_id LEFT JOIN pesanan_beli po ON po.id = p.pesanan_id
             WHERE p.id = @id
            """, new { id });
        if (h is null) return null;
        h.Baris = (await c.QueryAsync<BarisBeli>($"""
            SELECT d.id, d.barang_id, b.kode, b.nama, d.satuan, d.isi, b.satuan_dasar,
                   COALESCE(pd.qty, d.qty) AS qty_pesan, d.qty AS qty_diterima,
                   {(denganHarga ? "d.harga AS harga, d.jumlah AS jumlah" : "0::numeric AS harga, 0::numeric AS jumlah")},
                   d.catatan, d.exp_batch
              FROM pembelian_detail d JOIN barang b ON b.id = d.barang_id
              LEFT JOIN pesanan_beli_detail pd ON pd.id = d.pesanan_detail_id
             WHERE d.pembelian_id = @id ORDER BY d.urut
            """, new { id })).ToList();
        return h;
    }
}
