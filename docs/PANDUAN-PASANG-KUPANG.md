# Panduan Pasang PosToko — Toko Kupang (uji pertama)

Panduan ini untuk memasang PosToko di **dua komputer toko Kupang**:

| Komputer | Tugas | Internet |
|---|---|---|
| **BELAKANG** | server database (PostgreSQL 18) + Back Office + layanan Sync + backup harian + printer faktur | ✅ punya (WiFi / modem / kabel ISP) |
| **DEPAN** | aplikasi Kasir + printer struk + laci uang + scanner | ❌ tidak perlu — hanya lewat kabel LAN ke komputer belakang |

```
   [internet] ── WiFi/modem ──┐
                              │
                     ┌────────┴─────────┐   kabel LAN    ┌──────────────────┐
                     │ BELAKANG         │◄──────────────►│ DEPAN (kasir)    │
                     │ 192.168.10.1     │                │ 192.168.10.2     │
                     │ PostgreSQL 18    │                │ Kasir.exe        │
                     │ Back Office      │                │ printer struk    │
                     │ PosToko Sync     │                │ laci + scanner   │
                     └──────────────────┘                └──────────────────┘
```

> **Masa uji tanpa VPS.** Selama VPS pusat belum dipasang, data master (barang, harga, user) dibuat langsung di
> komputer belakang Kupang lewat shortcut **"Back Office PUSAT (masa uji)"**. Saat VPS siap, data itu dikirim ke VPS
> dengan satu perintah (bagian 7). Tidak ada yang perlu diketik ulang.

---

## 0. Yang perlu disiapkan

- 2 komputer **Windows 10/11 64-bit**, akun **Administrator** di keduanya.
- 1 **kabel LAN** (biasa/straight cukup; kartu LAN sekarang otomatis). Jika jauh / mau tambah komputer: pakai switch kecil.
- Printer **thermal 80 mm** (atau 58 mm) + **laci uang** (kabel RJ11 ke printer) + **scanner barcode USB** → di komputer depan.
- Printer **dot matrix** (mis. Epson LX-310, kertas continuous ½ folio) untuk faktur & surat jalan → di komputer belakang (opsional).
- **UPS** untuk komputer belakang (sangat disarankan — database ada di sini).
- File installer **`PosToko-Setup-x.y.z.exe`**:
  GitHub repo → tab **Actions** → **Build EXE** paling atas yang centang hijau → bagian **Artifacts** → unduh
  `PosToko-x.y.z` → ekstrak. (Atau dari halaman **Releases** bila sudah dibuat tag versi.)

Salin installer ke flashdisk — komputer depan tidak punya internet.

---

## 1. Komputer BELAKANG — pasang program

1. Pastikan komputer belakang **tersambung internet** (dibutuhkan untuk mengunduh PostgreSQL) dan kabel LAN sudah dicolok ke komputer depan.
2. Klik dua kali `PosToko-Setup-x.y.z.exe` → *Windows protected your PC* → **More info → Run anyway**.
3. Pilih jenis **"Komputer BELAKANG toko"** → Next → Install.
4. Di halaman terakhir **centang kedua** langkah:
   - *1. Atur IP kabel LAN komputer belakang (192.168.10.1)*
   - *2. Siapkan server toko*
   lalu **Finish**. Dua jendela biru (PowerShell) akan terbuka bergantian.

### 1a. Jendela "Atur IP kabel LAN"
Muncul daftar kartu jaringan. Pilih nomor kartu **Ethernet** (yang tersambung kabel ke komputer depan, **bukan** WiFi).
Hasil: kartu itu menjadi `192.168.10.1`, tanpa gateway (internet tetap lewat WiFi).

### 1b. Jendela "Siapkan server toko"
Jawab pertanyaannya:

| Pertanyaan | Jawaban untuk Kupang |
|---|---|
| Kode cabang server ini | `KPG` |
| VPS pusat SUDAH siap...? | `n` (masa uji) |
| Isi data CONTOH barang...? | `y` jika ingin latihan dulu dengan barang contoh (cat, kuas, thinner), `n` jika langsung isi barang asli |

Skrip lalu otomatis: memasang PostgreSQL 18, membuat database, membuat password acak, membuka port 5432 **hanya untuk
192.168.10.x**, menjadikan komputer ini sumber jam untuk PC kasir, memasang layanan **PosToko Sync**, menjadwalkan
**backup harian jam 21.00** ke `C:\PosToko\backup`, dan membuat shortcut di desktop.

Di akhir tampil isi file **`C:\PosToko\rahasia\untuk-PC-kasir.txt`** — **foto / catat**: IP server, kode cabang, dan
*password kasir*. Itu dipakai di langkah 3.

> Jika PostgreSQL gagal dipasang otomatis (winget tidak ada di Windows lama): unduh installer PostgreSQL 18 dari
> https://www.postgresql.org/download/windows/, pasang (catat password user *postgres*), simpan password itu di
> `C:\PosToko\rahasia\postgres-superuser.txt`, lalu jalankan lagi:
> `powershell -ExecutionPolicy Bypass -File C:\PosToko\skrip\Pasang-ServerToko.ps1`

### 1c. Pengaturan Windows komputer belakang
- **Settings → System → Power** → *Sleep: Never* (server tidak boleh tidur).
- **Settings → Windows Update → Advanced → Active hours** = jam buka toko.
- Pasang driver printer dot matrix, beri nama mis. `EPSON LX-310`. Buka `C:\PosToko\BackOffice\appsettings.json`,
  bagian `"Printer"` → `"NamaPrinterFaktur": "EPSON LX-310"` (harus sama persis dengan nama di *Printers & scanners*).

---

## 2. Komputer BELAKANG — isi data awal (masa uji)

1. Klik dua kali **"Back Office PUSAT (masa uji)"** di desktop → muncul pertanyaan Windows *Do you want to allow…* → **Yes**
   (mode PUSAT sengaja hanya untuk Administrator) → user **owner**, PIN **1234**.
2. **Pengaturan**: nama toko, NPWP, status PKP & PPN, catatan kaki struk/faktur, rekening, alamat & telp **Kupang** → **Simpan**.
3. **User & Hak Akses**: ganti PIN semua user awal (owner 1234, adminkpg 3333, yanti 4444, …), tambah kasir/admin Kupang sendiri,
   nonaktifkan user yang tidak dipakai. Atur matriks hak akses bila perlu.
4. **Supplier & Hutang** → tambah supplier.
5. **Barang & Harga** → **+ Barang Baru** untuk tiap barang: kode, nama, kategori, satuan dasar (mis. KLG), stok minimum;
   tab *Satuan & Harga*: tambah CRT (isi 4), DZ (isi 12), barcode tiap satuan, harga Eceran / Grosir A / Grosir B;
   tab *Harga Cabang & Bertingkat*: harga khusus Kupang & harga bertingkat bila ada → **Simpan F10**.
6. **Stok awal** — pilih salah satu:
   - **Stok Opname** (di Back Office **KPG** biasa, bukan masa uji) → *+ Opname Baru* → isi hitung fisik → *Ajukan* →
     buka lagi **Back Office PUSAT (masa uji)** → *Stok Opname* → *Setujui & posting*.
     (HPP awal = 0; HPP terbentuk dari penerimaan barang berikutnya.)
   - **Impor CSV dengan HPP** (mis. dari data POSX): buat file `C:\PosToko\stok_awal.csv` berisi `kode;qty;hpp`
     (qty dalam satuan dasar), lalu di Command Prompt:
     ```
     "C:\Program Files\PostgreSQL\18\bin\psql.exe" -h localhost -U postgres -d postoko -v cabang=KPG -v file="C:/PosToko/stok_awal.csv" -f C:\PosToko\database\08_impor_saldo_awal.sql
     ```
     (password *postgres* ada di `C:\PosToko\rahasia\postgres-superuser.txt`)

> Shortcut **"Back Office KPG"** = pemakaian harian pegawai Kupang (tanpa HPP & laba).
> Shortcut **"Back Office PUSAT (masa uji)"** = hanya untuk Owner selama VPS belum ada. Setelah VPS siap, shortcut ini dihapus.

---

## 3. Komputer DEPAN — pasang Kasir

1. Colok **printer thermal** (pasang drivernya, beri nama mis. `POS-80`, *Print test page*), **laci** ke port RJ11 printer,
   **scanner** ke USB (scanner bekerja seperti keyboard).
2. Jalankan `PosToko-Setup-x.y.z.exe` dari flashdisk → **"Komputer DEPAN toko (Kasir)"** → Install.
3. Di halaman terakhir **centang kedua** langkah → Finish:
   - *1. Atur IP kabel LAN komputer depan* → pilih kartu Ethernet → jadi `192.168.10.2`.
   - *2. Sambungkan kasir ke komputer belakang* → isi:
     | Pertanyaan | Isi |
     |---|---|
     | IP komputer belakang | `192.168.10.1` |
     | Kode cabang | `KPG` |
     | Password kasir | dari `untuk-PC-kasir.txt` (langkah 1b) |
     | Nomor printer struk | pilih `POS-80` dari daftar |
4. Skrip mengecek koneksi ke komputer belakang, menulis konfigurasi, menyamakan jam dengan komputer belakang,
   dan membuat shortcut **Kasir** (desktop + otomatis jalan saat Windows menyala).
5. Settings → Power → *Sleep: Never*.

---

## 4. Uji coba di toko (centang satu per satu)

**Kasir (komputer depan)** — login `yanti` (atau kasir baru), modal awal misal 500.000 → **Buka Shift**.

- [ ] Scan barcode kaleng → 1 KLG; scan barcode karton → 1 CRT; `3*kode` + Enter → qty 3
- [ ] **F9** ganti satuan, **F3** ubah qty, harga bertingkat turun saat qty mencapai batas
- [ ] **F2** cari barang dengan nama → pilih satuan (←→) → jumlah → Enter
- [ ] **F7** pilih pelanggan grosir → harga semua baris berubah ke Grosir
- [ ] **F4** diskon (kasir: muncul permintaan PIN supervisor → PIN adminkpg)
- [ ] **Del** hapus baris (PIN supervisor)
- [ ] **F5** tunda nota → layani pembeli lain → **F6** panggil kembali
- [ ] **F12** bayar tunai → struk keluar & laci terbuka → kembalian benar
- [ ] Bayar campur: QRIS sebagian (F4) + tunai sisa (F1)
- [ ] Di layar bayar tekan **F7** → diskon seluruh nota (mis. `10000` atau `5%`) → PIN supervisor bila kasir → total di layar bayar berkurang
- [ ] Bayar **kredit** (F6 di layar bayar, butuh pelanggan dengan limit) → struk menunjukkan sisa piutang
- [ ] **Ctrl+P** cetak ulang struk terakhir (tertulis CETAK ULANG)
- [ ] **F8** retur: ketik nomor nota dari struk → isi qty retur → PIN supervisor → uang kembali dicetak
- [ ] **Ctrl+K** kas keluar dari laci (mis. bensin)
- [ ] Cabut kabel LAN sebentar → muncul pesan server tidak terhubung → colok lagi → jualan normal
- [ ] **F11** tutup shift → hitung uang per pecahan → selisih 0 → laporan shift tercetak → kembali ke layar login

**Back Office KPG (komputer belakang)** — login `adminkpg`.

- [ ] **Beranda** menampilkan omzet hari ini & stok menipis; tidak ada angka laba/HPP
- [ ] **Faktur Penjualan** → pelanggan (F2) → barang → **F10** → pratinjau faktur → cetak dot matrix → surat jalan
- [ ] **Pelanggan & Piutang** → *Terima Pembayaran* → kwitansi → kartu piutang saldo berkurang
- [ ] **Penerimaan Barang** (butuh PO dari Back Office PUSAT masa uji: *Pesanan Beli (PO)* → cabang Kupang) → isi terima → stok bertambah
- [ ] **Stok Opname** → hitung `2 CRT + 1` → ajukan → setujui dari Back Office PUSAT → stok berubah
- [ ] **Kas Masuk / Keluar** → catat biaya listrik
- [ ] **Laporan → Laporan Harian** cocok dengan laporan tutup shift kasir
- [ ] **Back Office PUSAT (masa uji)** → **Laporan → Laba Rugi** & **Nilai Persediaan** tampil (hanya di mode Pusat)

---

## 5. Masalah umum

| Masalah | Periksa |
|---|---|
| Kasir: *belum bisa tersambung ke server toko* | komputer belakang menyala? Di komputer depan buka Command Prompt: `ping 192.168.10.1`. Tidak membalas → kabel / IP (jalankan lagi `C:\PosToko\skrip\Atur-IpLan.ps1`). Membalas tapi tetap gagal → di komputer belakang: Services → *postgresql-x64-18* harus *Running*. |
| *Password database salah* | jalankan lagi `Pasang-Kasir.ps1` dengan password dari `untuk-PC-kasir.txt` |
| Struk tidak keluar | nama printer di `C:\PosToko\Kasir\appsettings.Local.json` harus persis sama dengan nama di *Printers & scanners*; kertas; kabel |
| Laci tidak terbuka | kabel laci di port RJ11 **printer** (bukan telepon); centang *Buka laci uang* di layar bayar |
| Jam nota salah | nomor & tanggal nota memakai jam **komputer belakang** — perbaiki jam komputer belakang (internet) |
| *Stok tidak cukup* | stok sistem kurang; periksa fisik, lalu lakukan stok opname |
| *... belum punya harga jual* | isi harga barang itu di Back Office PUSAT |
| Lupa PIN | Owner ganti di *User & Hak Akses* |

---

## 6. Backup

- Otomatis tiap hari **21.00** → `C:\PosToko\backup\postoko-tanggal.dump` (14 hari terakhir).
- Seminggu sekali salin folder `C:\PosToko\backup` ke flashdisk / Google Drive / Synology.
- Backup manual kapan saja: klik kanan **PowerShell → Run as administrator**:
  `powershell -ExecutionPolicy Bypass -File C:\PosToko\skrip\Cadangkan.ps1`

---

## 7. Saat VPS pusat sudah siap

1. Pasang VPS sesuai README **Tutorial C1**, tetapi **jangan** jalankan `05_seed_pusat.sql` di VPS
   (data master datang dari Kupang). Jalankan `07_identitas_server.sql -v cabang=PST`.
2. Di komputer belakang Kupang, buka `C:\PosToko\Sync\appsettings.Local.json` (Notepad, Run as administrator), ubah
   `"Pusat"` menjadi:
   `Host=IP-VPS;Port=5432;Database=postoko;Username=app_sync;Password=PASSWORD-SYNC-VPS;SSL Mode=Require;Trust Server Certificate=true;Timeout=15`
3. Command Prompt (Administrator):
   ```
   cd C:\PosToko\Sync
   PosToko.Sync.exe kirim-master
   sc config PosTokoSync start= delayed-auto
   sc start PosTokoSync
   ```
   `kirim-master` **sekali saja**: menyalin barang, harga, user, PO, pengaturan dari Kupang ke VPS, lalu menjalankan sinkron pertama.
4. Pasang Back Office di Surabaya (mode PUSAT, ke VPS). Mulai saat ini master diubah dari Surabaya.
5. Di komputer belakang Kupang hapus shortcut **"Back Office PUSAT (masa uji)"** dan file
   `C:\PosToko\BackOffice\appsettings.PusatLokal.json`.
6. Betun: pasang seperti Kupang tetapi jawab **VPS sudah siap = y** (data master turun otomatis dari VPS).

---

## 8. Pembaruan: admin toko boleh mengubah harga khusus cabangnya

Mulai installer yang memuat `database/09_harga_cabang.sql`:
- **BO toko** (mis. `adminkpg`): Barang & Harga → klik dua kali barang → isi kolom kuning *Harga khusus KPG* → **Simpan F10**.
  Kosongkan kolom = kembali memakai harga umum. Langsung dipakai kasir, lalu naik ke VPS/Surabaya lewat sinkron.
- **BO Pusat** tetap bisa mengubah harga khusus cabang (tab *Harga Cabang & Bertingkat*). Yang terakhir menyimpan yang berlaku.
- Harga **umum** (semua cabang) tetap hanya dari BO Pusat.
- Izin baru **"Ubah harga khusus cabang sendiri"** (HARGA_CABANG): bawaan YA untuk Owner & Admin. Bisa dimatikan per peran
  di BO Pusat → User & Hak Akses.

Memasang pembaruan pada server yang sudah berjalan:
1. **VPS** (Terminal Mac → `ssh root@IP-VPS`), salin file dulu dengan `scp database/09_harga_cabang.sql root@IP-VPS:/tmp/`, lalu:
   `sudo -u postgres psql -d postoko -v ON_ERROR_STOP=1 -f /tmp/09_harga_cabang.sql`
2. **Server toko** (komputer belakang): jalankan installer baru → "Komputer BELAKANG toko" → Install. Lalu PowerShell (Administrator):
   `powershell -ExecutionPolicy Bypass -File C:\PosToko\skrip\Pasang-ServerToko.ps1 -Cabang KPG` (database tidak diubah, hanya
   diperbarui; isi lagi IP VPS & password app_sync bila ditanya).
