namespace PosToko.Core.Models;

// Data dokumen yang SUDAH TERSIMPAN, dibaca ulang dari database untuk dicetak / ditampilkan.
// Struk & faktur selalu dicetak dari data tersimpan, supaya yang tercetak pasti sama dengan yang tercatat.

public sealed class BarisDokumen
{
    public Guid Id { get; set; }                  // id baris detail (dipakai retur)
    public Guid BarangId { get; set; }
    public string Kode { get; set; } = "";
    public string Nama { get; set; } = "";
    public decimal Qty { get; set; }
    public string Satuan { get; set; } = "";
    public decimal Isi { get; set; } = 1;
    public string SatuanDasar { get; set; } = "";
    public decimal Harga { get; set; }
    public decimal Diskon { get; set; }
    public string? DiskonTeks { get; set; }
    public decimal Jumlah { get; set; }
    public bool KenaPpn { get; set; } = true;
    public decimal QtySudahRetur { get; set; }    // dalam satuan baris ini
    public string? Keterangan { get; set; }
    public decimal QtyDasar => Qty * Isi;
}

public sealed class BayarDokumen
{
    public string Metode { get; set; } = "";
    public decimal Jumlah { get; set; }
    public string? Referensi { get; set; }
}

/// <summary>Nota kasir / faktur penjualan yang sudah tersimpan.</summary>
public sealed class DokumenJual
{
    public Guid Id { get; set; }
    public string No { get; set; } = "";
    public string Jenis { get; set; } = "POS";
    public string Status { get; set; } = "";
    public DateTime Tanggal { get; set; }
    public string CabangKode { get; set; } = "";
    public Guid CabangId { get; set; }
    public Guid GudangId { get; set; }
    public string Gudang { get; set; } = "";
    public string Kasir { get; set; } = "";
    public string? Shift { get; set; }
    public Guid? PelangganId { get; set; }
    public string Pelanggan { get; set; } = "Umum";
    public string? PelangganAlamat { get; set; }
    public string LevelKode { get; set; } = "ECER";
    public string? Salesman { get; set; }
    public string CaraBayar { get; set; } = "TUNAI";
    public DateTime? JatuhTempo { get; set; }
    public decimal Subtotal { get; set; }
    public decimal DiskonNota { get; set; }
    public decimal Dpp { get; set; }
    public decimal Ppn { get; set; }
    public decimal Total { get; set; }
    public decimal Kembalian { get; set; }
    public bool HargaTermasukPpn { get; set; }
    public string? NoSeriPajak { get; set; }
    public string? Keterangan { get; set; }
    public int DicetakKali { get; set; }
    public List<BarisDokumen> Baris { get; set; } = new();
    public List<BayarDokumen> Bayar { get; set; } = new();

    public decimal TotalDiskonBaris => Baris.Sum(b => b.Diskon);
    public decimal Dibayar => Bayar.Sum(b => b.Jumlah);
    public decimal SisaPiutang => CaraBayar == "KREDIT" ? Math.Max(0, Total - Dibayar) : 0;
    public int TempoHari => JatuhTempo is { } jt ? (int)(jt.Date - Tanggal.Date).TotalDays : 0;
}

/// <summary>Nota retur penjualan.</summary>
public sealed class DokumenRetur
{
    public Guid Id { get; set; }
    public string No { get; set; } = "";
    public DateTime Tanggal { get; set; }
    public string RefNo { get; set; } = "";
    public string Pelanggan { get; set; } = "Umum";
    public string? PelangganAlamat { get; set; }
    public string Penyelesaian { get; set; } = "";
    public string Gudang { get; set; } = "";
    public bool HargaTermasukPpn { get; set; }
    public decimal Subtotal { get; set; }
    public decimal Ppn { get; set; }
    public decimal Total { get; set; }
    public List<BarisDokumen> Baris { get; set; } = new();

    public string PenyelesaianTeks => Penyelesaian switch
    {
        "POTONG_TAGIHAN" => "Potong piutang", "UANG_KEMBALI" => "Uang dikembalikan", "TUKAR_BARANG" => "Tukar barang", _ => Penyelesaian,
    };
}

/// <summary>PO ke supplier / bukti penerimaan barang.</summary>
public sealed class DokumenBeli
{
    public Guid Id { get; set; }
    public string No { get; set; } = "";
    public string Jenis { get; set; } = "PO";          // PO atau BPB
    public DateTime Tanggal { get; set; }
    public string Supplier { get; set; } = "";
    public string? SupplierAlamat { get; set; }
    public string CabangKode { get; set; } = "";
    public string Gudang { get; set; } = "";
    public string? RefNo { get; set; }                 // BPB: no PO
    public string? NoFakturSupplier { get; set; }
    public DateTime? KirimPalingLambat { get; set; }
    public DateTime? JatuhTempo { get; set; }
    public int TempoHari { get; set; }
    public string? Kendaraan { get; set; }
    public string? DiperiksaOleh { get; set; }
    public string Status { get; set; } = "";
    public bool DenganHarga { get; set; }              // false = dicetak/ditampilkan tanpa harga (toko)
    public decimal Subtotal { get; set; }
    public decimal Ppn { get; set; }
    public decimal Total { get; set; }
    public List<BarisBeli> Baris { get; set; } = new();
}

public sealed class BarisBeli
{
    public Guid Id { get; set; }                       // id pesanan_beli_detail / pembelian_detail
    public Guid BarangId { get; set; }
    public string Kode { get; set; } = "";
    public string Nama { get; set; } = "";
    public string Satuan { get; set; } = "";
    public decimal Isi { get; set; } = 1;
    public string SatuanDasar { get; set; } = "";
    public decimal QtyPesan { get; set; }
    public decimal QtyDiterima { get; set; }           // PO: sudah diterima; BPB: diterima di dokumen ini
    public decimal Harga { get; set; }
    public decimal Jumlah { get; set; }
    public string? Catatan { get; set; }
    public string? ExpBatch { get; set; }
    public decimal SisaPesan => Math.Max(0, QtyPesan - QtyDiterima);
}

/// <summary>Kwitansi pembayaran piutang / bukti bayar hutang.</summary>
public sealed class DokumenKwitansi
{
    public string No { get; set; } = "";
    public DateTime Tanggal { get; set; }
    public string Dari { get; set; } = "";
    public string Metode { get; set; } = "";
    public string? Referensi { get; set; }
    public decimal Jumlah { get; set; }
    public string Untuk { get; set; } = "";
    public decimal SisaPiutang { get; set; }
    public string Kota { get; set; } = "";
}

/// <summary>Surat jalan mutasi antar cabang.</summary>
public sealed class DokumenMutasi
{
    public Guid Id { get; set; }
    public string No { get; set; } = "";
    public string Dari { get; set; } = "";
    public string Ke { get; set; } = "";
    public string DariKode { get; set; } = "";
    public string KeKode { get; set; } = "";
    public string Status { get; set; } = "";
    public DateTime? TglKirim { get; set; }
    public DateTime? TglTerima { get; set; }
    public string? Kendaraan { get; set; }
    public string? Sopir { get; set; }
    public string? Keterangan { get; set; }
    public List<BarisMutasi> Baris { get; set; } = new();
}

public sealed class BarisMutasi
{
    public Guid MutasiDetailId { get; set; }
    public Guid BarangId { get; set; }
    public string Kode { get; set; } = "";
    public string Nama { get; set; } = "";
    public string Satuan { get; set; } = "";
    public decimal Isi { get; set; } = 1;
    public decimal QtyKirim { get; set; }
    public decimal? QtyTerima { get; set; }
    public string? KeteranganTerima { get; set; }
    public decimal? Selisih => QtyTerima is null ? null : QtyTerima - QtyKirim;
}

/// <summary>Kop nota: nama toko, alamat, telp, NPWP, catatan kaki.</summary>
public sealed record KopToko(string NamaToko, string Alamat, string Telp, string? Npwp, string CatatanKaki)
{
    public string CatatanFaktur { get; init; } = "";
    public string Rekening { get; init; } = "";
    public string Kota { get; init; } = "";
}
