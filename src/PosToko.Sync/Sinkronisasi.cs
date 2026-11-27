using System.Text.Json;
using Microsoft.Extensions.Options;
using Npgsql;

namespace PosToko.Sync;

public sealed class PengaturanSinkron
{
    public string KodeCabang { get; set; } = "";
    public string Lokal { get; set; } = "";
    public string Pusat { get; set; } = "";
    public int IntervalDetik { get; set; } = 15;
    public int UkuranBatch { get; set; } = 500;
}

/// <summary>
/// Cara kerja sinkron (diuji dengan database/uji_sinkron.py — logikanya sama persis):
///
///  ATURAN KEPEMILIKAN: setiap baris hanya diubah oleh cabang pemiliknya (kolom cabang_asal).
///    - Data master (barang, harga, user, ...) milik 'PST' -> diubah dari back office yang tersambung ke VPS.
///    - Transaksi (nota, stok, mutasi, ...) milik cabang yang membuatnya ('BTN', 'KPG').
///
///  KIRIM  (toko -> VPS)  : baris milik cabang ini yang rev-nya > rev terakhir yang sudah dikirim.
///  TERIMA (VPS -> toko)  : data master + data antar-cabang (mutasi) milik cabang LAIN.
///
///  Penyalinan memakai INSERT ... ON CONFLICT DO UPDATE (upsert), jadi aman diulang
///  kalau koneksi putus di tengah jalan.
/// </summary>
public sealed class SinkronWorker(IOptions<PengaturanSinkron> opsi, ILogger<SinkronWorker> log) : BackgroundService
{
    // Urutan PENTING: tabel induk dulu, baru anak (karena foreign key).
    public static readonly string[] Master =
    [
        "cabang", "gudang", "terminal", "kategori", "merek", "supplier", "barang", "barang_satuan",
        "harga_jual", "harga_bertingkat", "salesman", "pelanggan", "pengguna", "pengaturan",
    ];
    public static readonly string[] Transaksi =
    [
        "stok", "stok_kartu", "shift_kasir", "kas", "pesanan_jual", "pesanan_jual_detail",
        "penjualan", "penjualan_detail", "penjualan_bayar", "pesanan_beli", "pesanan_beli_detail",
        "pembelian", "pembelian_detail", "retur", "retur_detail", "pembayaran", "pembayaran_alokasi",
        "mutasi", "mutasi_detail", "mutasi_terima", "mutasi_terima_detail", "opname", "opname_detail", "log_aktivitas",
    ];
    /// <summary>Transaksi cabang lain yang perlu diketahui toko ini (mutasi masuk, pelanggan baru).</summary>
    public static readonly HashSet<string> AntarCabang =
        ["mutasi", "mutasi_detail", "mutasi_terima", "mutasi_terima_detail", "pelanggan"];

    private readonly PengaturanSinkron _o = opsi.Value;
    private readonly Dictionary<string, string> _cacheUpsert = new();

    protected override async Task ExecuteAsync(CancellationToken stop)
    {
        log.LogInformation("Sinkron cabang {Kode} dimulai, interval {Detik} detik", _o.KodeCabang, _o.IntervalDetik);
        while (!stop.IsCancellationRequested)
        {
            try
            {
                await using var lokal = new NpgsqlConnection(_o.Lokal);
                await using var pusat = new NpgsqlConnection(_o.Pusat);
                await lokal.OpenAsync(stop);
                await pusat.OpenAsync(stop);

                var terima = 0;
                foreach (var t in Master.Concat(Transaksi).Where(t => Master.Contains(t) || AntarCabang.Contains(t)))
                    terima += await SalinAsync(pusat, lokal, lokal, t, "TERIMA", "cabang_asal <> @kode", stop);

                var kirim = 0;
                foreach (var t in Master.Concat(Transaksi))
                    kirim += await SalinAsync(lokal, pusat, lokal, t, "KIRIM", "cabang_asal = @kode", stop);

                if (terima + kirim > 0) log.LogInformation("Sinkron: terima {T} baris, kirim {K} baris", terima, kirim);
            }
            catch (Exception ex) when (!stop.IsCancellationRequested)
            {
                // Internet putus = hal biasa di toko. Coba lagi di putaran berikutnya.
                log.LogWarning("Sinkron gagal, dicoba lagi nanti: {Pesan}", ex.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(_o.IntervalDetik), stop);
        }
    }

    /// <summary>Salin satu tabel dari 'sumber' ke 'tujuan', mencatat posisi di sync_status milik 'status'.</summary>
    private async Task<int> SalinAsync(NpgsqlConnection sumber, NpgsqlConnection tujuan, NpgsqlConnection status,
                                       string tabel, string arah, string filter, CancellationToken ct)
    {
        var total = 0;
        while (true)
        {
            var revTerakhir = await RevTerakhirAsync(status, arah, tabel, ct);

            // 1. Ambil baris yang berubah
            var baris = new List<(long Rev, string Json)>();
            await using (var cmd = new NpgsqlCommand(
                $"SELECT rev, row_to_json(x)::text FROM pos.{tabel} x WHERE rev > @rev AND {filter} ORDER BY rev LIMIT @n", sumber))
            {
                cmd.Parameters.AddWithValue("rev", revTerakhir);
                cmd.Parameters.AddWithValue("kode", _o.KodeCabang);
                cmd.Parameters.AddWithValue("n", _o.UkuranBatch);
                await using var r = await cmd.ExecuteReaderAsync(ct);
                while (await r.ReadAsync(ct)) baris.Add((r.GetInt64(0), r.GetString(1)));
            }
            if (baris.Count == 0) return total;

            // 2. Upsert ke tujuan dalam satu transaksi
            var sql = await SqlUpsertAsync(tujuan, tabel, ct);
            await using (var tx = await tujuan.BeginTransactionAsync(ct))
            {
                foreach (var (_, json) in baris)
                {
                    await using var up = new NpgsqlCommand(sql, tujuan, tx);
                    up.Parameters.AddWithValue("j", NpgsqlTypes.NpgsqlDbType.Jsonb, json);
                    await up.ExecuteNonQueryAsync(ct);
                }
                await tx.CommitAsync(ct);
            }

            // 3. Catat posisi terakhir (baru setelah tujuan berhasil commit)
            await SimpanRevAsync(status, arah, tabel, baris[^1].Rev, ct);
            total += baris.Count;
            if (baris.Count < _o.UkuranBatch) return total;
        }
    }

    /// <summary>
    /// Buat SQL upsert otomatis dari struktur tabel tujuan:
    /// INSERT INTO pos.t (kolom...) SELECT kolom... FROM jsonb_populate_record(NULL::pos.t, @j)
    /// ON CONFLICT (primary key) DO UPDATE SET kolom = EXCLUDED.kolom ...
    /// Kolom 'rev' dan kolom GENERATED dilewati (diisi ulang oleh database tujuan).
    /// </summary>
    private async Task<string> SqlUpsertAsync(NpgsqlConnection conn, string tabel, CancellationToken ct)
    {
        if (_cacheUpsert.TryGetValue(tabel, out var ada)) return ada;

        var kolom = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT column_name FROM information_schema.columns
             WHERE table_schema = 'pos' AND table_name = @t AND column_name <> 'rev' AND is_generated = 'NEVER'
             ORDER BY ordinal_position
            """, conn))
        {
            cmd.Parameters.AddWithValue("t", tabel);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) kolom.Add(r.GetString(0));
        }

        var pk = new List<string>();
        await using (var cmd = new NpgsqlCommand("""
            SELECT a.attname FROM pg_index i
              JOIN pg_attribute a ON a.attrelid = i.indrelid AND a.attnum = ANY(i.indkey)
             WHERE i.indrelid = ('pos.' || @t)::regclass AND i.indisprimary
            """, conn))
        {
            cmd.Parameters.AddWithValue("t", tabel);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct)) pk.Add(r.GetString(0));
        }

        var daftar = string.Join(", ", kolom);
        var ubah = string.Join(", ", kolom.Where(k => !pk.Contains(k)).Select(k => $"{k} = EXCLUDED.{k}"));
        var sql = $"""
            INSERT INTO pos.{tabel} ({daftar})
            SELECT {daftar} FROM jsonb_populate_record(NULL::pos.{tabel}, @j)
            ON CONFLICT ({string.Join(", ", pk)}) DO UPDATE SET {ubah}
            """;
        _cacheUpsert[tabel] = sql;
        return sql;
    }

    private static async Task<long> RevTerakhirAsync(NpgsqlConnection c, string arah, string tabel, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(
            "SELECT rev_terakhir FROM pos.sync_status WHERE tujuan = 'VPS' AND arah = @a AND tabel = @t", c);
        cmd.Parameters.AddWithValue("a", arah);
        cmd.Parameters.AddWithValue("t", tabel);
        return (long?)await cmd.ExecuteScalarAsync(ct) ?? 0;
    }

    private static async Task SimpanRevAsync(NpgsqlConnection c, string arah, string tabel, long rev, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("""
            INSERT INTO pos.sync_status (tujuan, arah, tabel, rev_terakhir) VALUES ('VPS', @a, @t, @r)
            ON CONFLICT (tujuan, arah, tabel) DO UPDATE SET rev_terakhir = @r, waktu = now()
            """, c);
        cmd.Parameters.AddWithValue("a", arah);
        cmd.Parameters.AddWithValue("t", tabel);
        cmd.Parameters.AddWithValue("r", rev);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
