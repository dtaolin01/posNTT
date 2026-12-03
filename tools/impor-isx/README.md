# Impor data ISX / POSX ke PosToko

Dump MySQL dari ISX (`G:\ISXBackup\allbackup_*.sql`) diubah menjadi file SQL PostgreSQL. Tidak butuh MySQL.

```bash
python3 muat_dump.py allbackup_03-12-2026_1144.sql isx.db     # 1. dump -> SQLite (tabel user/password dilewati)
python3 buat_impor.py isx.db keluaran/                         # 2. SQLite -> SQL + laporan
```

Hasil di `keluaran/` (JANGAN di-commit, berisi data bisnis):

| File | Dijalankan di | Isi |
|---|---|---|
| `1_satuan_SEMUA_SERVER.sql` | VPS **dan** setiap server toko, lebih dulu | satuan ISX (tabel satuan tidak disinkron) |
| `2_master_VPS.sql` | VPS saja | kategori, supplier, barang, satuan, harga ECER; data contoh di-soft-delete |
| `stok_awal_KPG.csv` | server toko, lewat `database/08_impor_saldo_awal.sql` | kode;qty;hpp — qty diisi dari hitung fisik |
| `daftar_hitung_stok_KPG.csv` | dicetak untuk hitung fisik | kategori, kode, nama, satuan |
| `laporan.md` | dibaca owner | jumlah data + daftar yang perlu dicek |

Aturan konversi:
- Kode barang = kode satuan dasar ISX (`cSTDcode`); kode satuan lain disimpan sebagai **barcode** (bisa diketik di kasir).
- Satuan dasar = satuan berisi 1; bila lebih dari satu, yang punya harga lalu yang paling sering terjual.
- Harga ISX `nSTDprice` -> harga ECER umum. Harga 0 tapi terjual sejak 2025 -> harga penjualan terakhir.
- Barang tanpa harga sama sekali -> diimpor **nonaktif**.
- HPP = `nstkpokok` (atau `nSTKbuy`), dikosongkan bila lebih besar dari harga jual satuan dasar.
- ID tetap (uuid5 dari ID ISX) + `ON CONFLICT DO UPDATE` -> aman dijalankan ulang saat peralihan final.
