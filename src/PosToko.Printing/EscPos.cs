using System.Text;

namespace PosToko.Printing;

/// <summary>
/// Penyusun perintah ESC/POS (bahasa printer thermal Epson, Xprinter, dll).
/// Hasilnya byte[] yang dikirim apa adanya ke printer lewat RawPrinter.
/// </summary>
public sealed class EscPos
{
    private readonly List<byte> _buf = new();
    private static readonly Encoding Enc = Encoding.Latin1;

    /// <summary>Lebar kertas dalam karakter: 80 mm = 48 karakter, 58 mm = 32 karakter (font A).</summary>
    public int Lebar { get; }

    /// <summary>Jarak antar baris (titik). Bawaan printer ±30–34; 26 = lebih rapat tapi tetap terbaca (font A tinggi 24).</summary>
    public const byte JarakBaris = 26;

    public EscPos(int lebarKarakter) { Lebar = lebarKarakter; Tambah(0x1B, 0x40, 0x1B, 0x33, JarakBaris); }   // ESC @ reset + ESC 3 n jarak baris

    private EscPos Tambah(params byte[] b) { _buf.AddRange(b); return this; }

    public EscPos Teks(string s) { _buf.AddRange(Enc.GetBytes(Bersihkan(s))); return this; }

    /// <summary>Printer thermal hanya kenal huruf dasar: ganti simbol Unicode supaya tidak jadi "?".</summary>
    public static string Bersihkan(string s) =>
        s.Replace('—', '-').Replace('–', '-').Replace('−', '-').Replace('·', '.').Replace('→', '>').Replace('×', 'x');
    public EscPos Baris(string s = "") => Teks(s).Tambah(0x0A);

    public EscPos Tengah() => Tambah(0x1B, 0x61, 1);
    public EscPos Kiri() => Tambah(0x1B, 0x61, 0);
    public EscPos Tebal(bool on = true) => Tambah(0x1B, 0x45, (byte)(on ? 1 : 0));
    /// <summary>Huruf 2x tinggi & lebar (untuk TOTAL).</summary>
    public EscPos Besar(bool on = true) => Tambah(0x1D, 0x21, (byte)(on ? 0x11 : 0x00));

    public EscPos Garis(char c = '-') => Baris(new string(c, Lebar));

    /// <summary>Kiri & kanan dalam satu baris: "Subtotal ........ 226.500"</summary>
    public EscPos KiriKanan(string kiri, string kanan, int lebar = 0)
    {
        lebar = lebar == 0 ? Lebar : lebar;
        if (kiri.Length + kanan.Length + 1 > lebar) kiri = kiri[..Math.Max(0, lebar - kanan.Length - 1)];
        var spasi = Math.Max(1, lebar - kiri.Length - kanan.Length);
        return Baris(kiri + new string(' ', spasi) + kanan);
    }

    /// <summary>GS V 66 0: printer sendiri menggulung kertas pas sampai pisau lalu memotong — tanpa baris kosong tambahan.</summary>
    public EscPos Potong() => Tambah(0x1D, 0x56, 0x42, 0x00);

    /// <summary>Buka laci uang (laci tersambung ke printer lewat kabel RJ11).</summary>
    public EscPos BukaLaci() => Tambah(0x1B, 0x70, 0x00, 0x19, 0xFA);

    public byte[] Hasil() => _buf.ToArray();
}
