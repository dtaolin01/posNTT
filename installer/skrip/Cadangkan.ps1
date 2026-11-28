<#
  PosToko - Backup database server toko (dijalankan Task Scheduler tiap hari 21.00 oleh Pasang-ServerToko.ps1).
  Hasil: C:\PosToko\backup\postoko-YYYY-MM-DD_HHmm.dump  (disimpan 14 hari)
  Salin juga ke flashdisk / Google Drive / Synology seminggu sekali.

  Memulihkan (hati-hati, menimpa data):
    pg_restore -h localhost -U postgres -d postoko --clean --if-exists C:\PosToko\backup\postoko-....dump
#>
$ErrorActionPreference = "Stop"
$Root = Split-Path -Parent $PSScriptRoot
$tujuan = Join-Path $Root "backup"
New-Item -ItemType Directory -Force -Path $tujuan | Out-Null
$pgDump = Get-ChildItem "C:\Program Files\PostgreSQL\*\bin\pg_dump.exe" | Sort-Object FullName -Descending | Select-Object -First 1
$env:PGPASSWORD = (Get-Content (Join-Path $Root "rahasia\postgres-superuser.txt") -Raw).Trim()
$file = Join-Path $tujuan ("postoko-{0:yyyy-MM-dd_HHmm}.dump" -f (Get-Date))
& $pgDump.FullName -h localhost -U postgres -Fc -f $file postoko
if ($LASTEXITCODE -ne 0) { throw "pg_dump gagal" }
Get-ChildItem $tujuan -Filter "postoko-*.dump" | Where-Object { $_.LastWriteTime -lt (Get-Date).AddDays(-14) } | Remove-Item
Write-Host "Backup: $file"
