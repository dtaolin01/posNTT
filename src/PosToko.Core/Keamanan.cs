using System.Security.Cryptography;
using System.Text;

using PosToko.Core.Models;

namespace PosToko.Core;

/// <summary>
/// Hash PIN dengan PBKDF2-SHA256. PIN asli TIDAK pernah disimpan.
/// Format: PBKDF2$iterasi$salt(base64)$hash(base64) — sama dengan yang dibuat database/05_seed_pusat.sql.
/// </summary>
public static class PinHash
{
    private const int Iterasi = 100_000;

    public static string Buat(string pin)
    {
        ValidasiPin(pin);
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, Iterasi, HashAlgorithmName.SHA256, 32);
        return $"PBKDF2${Iterasi}${Convert.ToBase64String(salt)}${Convert.ToBase64String(hash)}";
    }

    public static bool Cocok(string pin, string? simpanan)
    {
        if (string.IsNullOrEmpty(pin) || string.IsNullOrEmpty(simpanan)) return false;
        var bagian = simpanan.Split('$');
        if (bagian.Length != 4 || bagian[0] != "PBKDF2" || !int.TryParse(bagian[1], out var iter)) return false;
        try
        {
            var salt = Convert.FromBase64String(bagian[2]);
            var harap = Convert.FromBase64String(bagian[3]);
            var hasil = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(pin), salt, iter, HashAlgorithmName.SHA256, harap.Length);
            return CryptographicOperations.FixedTimeEquals(hasil, harap);
        }
        catch (FormatException) { return false; }
    }

    /// <summary>PIN 4–8 angka.</summary>
    public static void ValidasiPin(string pin)
    {
        if (pin.Length is < 4 or > 8 || !pin.All(char.IsAsciiDigit))
            throw new AturanBisnisException("PIN harus 4 sampai 8 angka");
    }
}
