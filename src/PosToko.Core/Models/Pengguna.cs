namespace PosToko.Core.Models;

/// <summary>Kode izin (sama dengan tabel pos.izin di database/04_seed_referensi.sql).</summary>
public static class Izin
{
    public const string KasirJual = "KASIR_JUAL";
    public const string KasirDiskon = "KASIR_DISKON";
    public const string KasirHapusItem = "KASIR_HAPUS_ITEM";
    public const string ReturJual = "RETUR_JUAL";
    public const string FakturBuat = "FAKTUR_BUAT";
    public const string HargaUbah = "HARGA_UBAH";
    public const string HargaCabang = "HARGA_CABANG";   // ubah harga khusus cabang sendiri dari BO toko
    public const string LihatHpp = "LIHAT_HPP";
    public const string StokTerimaMutasi = "STOK_TERIMA_MUTASI";
    public const string OpnamePosting = "OPNAME_POSTING";
    public const string LaporanSemua = "LAPORAN_SEMUA";
    public const string AdminSistem = "ADMIN_SISTEM";
}

/// <summary>YA = boleh, SPV = boleh setelah PIN supervisor, TIDAK = dilarang.</summary>
public enum ModeIzin { Tidak, Spv, Ya }

/// <summary>User aplikasi yang sedang login, lengkap dengan hak aksesnya.</summary>
public sealed class Pengguna
{
    public Guid Id { get; init; }
    public string Username { get; init; } = "";
    public string Nama { get; init; } = "";
    public string PeranKode { get; init; } = "";
    public string PeranNama { get; init; } = "";
    public Guid? CabangId { get; init; }                 // null = semua cabang (Owner)
    public string? CabangKode { get; init; }
    public bool Aktif { get; init; } = true;
    public Dictionary<string, ModeIzin> HakAkses { get; init; } = new();

    public ModeIzin Mode(string izin) => HakAkses.GetValueOrDefault(izin, ModeIzin.Tidak);
    public bool Boleh(string izin) => Mode(izin) == ModeIzin.Ya;
    public bool BolehDenganSpv(string izin) => Mode(izin) != ModeIzin.Tidak;

    /// <summary>Boleh bekerja di cabang ini? (Owner: semua cabang)</summary>
    public bool BolehDiCabang(Guid cabangId) => CabangId is null || CabangId == cabangId;

    public static ModeIzin ParseMode(string s) => s switch { "YA" => ModeIzin.Ya, "SPV" => ModeIzin.Spv, _ => ModeIzin.Tidak };
    public static string TeksMode(ModeIzin m) => m switch { ModeIzin.Ya => "YA", ModeIzin.Spv => "SPV", _ => "TIDAK" };
}
