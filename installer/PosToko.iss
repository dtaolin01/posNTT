; =====================================================================
;  PosToko — Installer Windows (Inno Setup 6)
;  Dibuat otomatis oleh GitHub Actions (.github/workflows/build-exe.yml).
;  Manual: pasang Inno Setup 6, jalankan publish (lihat README Tutorial B), lalu:
;     iscc /DVersi=0.2.0 /DSumber=..\publish installer\PosToko.iss
;
;  Satu installer untuk semua komputer. Saat memasang, pilih jenisnya:
;    - Komputer BELAKANG toko  : Back Office + Sync + database + skrip server
;    - Komputer DEPAN (kasir)  : Kasir
;    - Kantor Pusat Surabaya   : Back Office saja (mode PUSAT, tersambung VPS)
; =====================================================================
#ifndef Versi
  #define Versi "0.2.0"
#endif
#ifndef Sumber
  #define Sumber "..\publish"
#endif

[Setup]
AppId={{6B7B0B39-2E1C-4C6E-9E43-7C1F0D4A1B22}
AppName=PosToko
AppVersion={#Versi}
AppPublisher=[NAMA TOKO]
DefaultDirName=C:\PosToko
DisableDirPage=yes
DefaultGroupName=PosToko
DisableProgramGroupPage=yes
OutputBaseFilename=PosToko-Setup-{#Versi}
OutputDir=..\publish\installer
Compression=lzma2/max
SolidCompression=yes
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
WizardStyle=modern
UninstallDisplayName=PosToko {#Versi}

[Languages]
; Bahasa Indonesia tidak termasuk paket resmi Inno Setup, jadi tampilan installer berbahasa Inggris.
Name: "en"; MessagesFile: "compiler:Default.isl"

[Types]
Name: "belakang"; Description: "Komputer BELAKANG toko (server database + Back Office + Sync)"
Name: "depan"; Description: "Komputer DEPAN toko (Kasir)"
Name: "pusat"; Description: "Kantor Pusat Surabaya (Back Office mode PUSAT)"
Name: "custom"; Description: "Pilih sendiri"; Flags: iscustom

[Components]
Name: "kasir"; Description: "Aplikasi Kasir"; Types: depan
Name: "backoffice"; Description: "Back Office"; Types: belakang pusat
Name: "sync"; Description: "Layanan Sinkron (PosToko Sync)"; Types: belakang
Name: "database"; Description: "File database & skrip pemasangan server"; Types: belakang

[Files]
Source: "{#Sumber}\Kasir\*"; DestDir: "{app}\Kasir"; Components: kasir; Flags: recursesubdirs ignoreversion; Excludes: "appsettings.Local.json"
Source: "{#Sumber}\BackOffice\*"; DestDir: "{app}\BackOffice"; Components: backoffice; Flags: recursesubdirs ignoreversion; Excludes: "appsettings.Local.json,appsettings.PusatLokal.json"
Source: "{#Sumber}\Sync\*"; DestDir: "{app}\Sync"; Components: sync; Flags: recursesubdirs ignoreversion; Excludes: "appsettings.Local.json"
Source: "{#Sumber}\database\*"; DestDir: "{app}\database"; Components: database; Flags: recursesubdirs ignoreversion
Source: "{#Sumber}\skrip\*"; DestDir: "{app}\skrip"; Flags: recursesubdirs ignoreversion
Source: "{#Sumber}\docs\*"; DestDir: "{app}\docs"; Flags: recursesubdirs ignoreversion skipifsourcedoesntexist

[Dirs]
Name: "{app}\backup"; Components: database

[Icons]
Name: "{commondesktop}\Kasir"; Filename: "{app}\Kasir\Kasir.exe"; WorkingDir: "{app}\Kasir"; Components: kasir
Name: "{commondesktop}\Back Office"; Filename: "{app}\BackOffice\BackOffice.exe"; WorkingDir: "{app}\BackOffice"; Components: backoffice
Name: "{group}\Panduan pemasangan Kupang"; Filename: "{app}\docs\PANDUAN-PASANG-KUPANG.md"
Name: "{group}\Uninstall PosToko"; Filename: "{uninstallexe}"

[Run]
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -NoExit -File ""{app}\skrip\Atur-IpLan.ps1"" -Peran belakang"; \
  Description: "1. Atur IP kabel LAN komputer belakang (192.168.10.1)"; Components: database; Flags: postinstall unchecked runascurrentuser
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -NoExit -File ""{app}\skrip\Pasang-ServerToko.ps1"""; \
  Description: "2. Siapkan server toko (PostgreSQL, database, Sync, backup)"; Components: database; Flags: postinstall runascurrentuser
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -NoExit -File ""{app}\skrip\Atur-IpLan.ps1"" -Peran depan"; \
  Description: "1. Atur IP kabel LAN komputer depan (192.168.10.2)"; Components: kasir; Flags: postinstall unchecked runascurrentuser
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -NoExit -File ""{app}\skrip\Pasang-Kasir.ps1"""; \
  Description: "2. Sambungkan kasir ke komputer belakang"; Components: kasir; Flags: postinstall runascurrentuser

[UninstallRun]
Filename: "sc.exe"; Parameters: "stop PosTokoSync"; Flags: runhidden; RunOnceId: "StopSync"
Filename: "sc.exe"; Parameters: "delete PosTokoSync"; Flags: runhidden; RunOnceId: "DeleteSync"

[UninstallDelete]
; database, backup & rahasia SENGAJA tidak dihapus

[Code]
// Hentikan layanan Sync sebelum file ditimpa (saat update versi)
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Kode: Integer;
begin
  Exec('sc.exe', 'stop PosTokoSync', '', SW_HIDE, ewWaitUntilTerminated, Kode);
  Result := '';
end;

procedure CurStepChanged(CurStep: TSetupStep);
var
  Kode: Integer;
begin
  if (CurStep = ssPostInstall) and WizardIsComponentSelected('sync') then
    Exec('sc.exe', 'start PosTokoSync', '', SW_HIDE, ewNoWait, Kode);
end;
