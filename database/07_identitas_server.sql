-- =====================================================================
--  PosToko — Identitas server. Jalankan SEKALI di setiap server:
--     VPS        : psql -v cabang=PST -f 07_identitas_server.sql
--     Server toko: psql -v cabang=KPG -f 07_identitas_server.sql   (atau BTN)
--  Setelah diisi, server ini menolak perubahan stok cabang lain (aturan kepemilikan sinkron).
-- =====================================================================
SET search_path TO pos, public;
INSERT INTO server_identitas (cabang_kode) VALUES (upper(:'cabang'))
ON CONFLICT (satu) DO UPDATE SET cabang_kode = EXCLUDED.cabang_kode;
SELECT 'Server ini: ' || cabang_kode AS identitas FROM server_identitas;
