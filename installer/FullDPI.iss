#define AppName "FullDPI"
#define AppVersion "1.5.0"
#define PublishDir "..\artifacts\publish-v1.5.0"
#ifnexist PublishDir + "\FullDPI.exe"
  #error "Önce scripts/Publish.ps1 çalıştırılmalıdır."
#endif

[Setup]
AppId={{588819A3-64D1-49A4-97EC-04B5FADAB1CE}
AppName={#AppName}
AppVersion={#AppVersion}
AppPublisher=FullDPI
DefaultDirName={autopf}\FullDPI
DefaultGroupName=FullDPI
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=..\artifacts\installer
OutputBaseFilename=FullDPI-{#AppVersion}-Setup
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
SetupIconFile=..\src\FullDPI\Assets\FullDPI.ico
UninstallDisplayIcon={app}\FullDPI.exe
CloseApplications=yes
RestartApplications=no
SetupLogging=yes

[Languages]
Name: "turkish"; MessagesFile: "compiler:Languages\Turkish.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[Tasks]
Name: "desktopicon"; Description: "Masaüstü kısayolu oluştur"; Flags: checkedonce

[Files]
Source: "{#PublishDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{autoprograms}\FullDPI"; Filename: "{app}\FullDPI.exe"
Name: "{autodesktop}\FullDPI"; Filename: "{app}\FullDPI.exe"; Tasks: desktopicon

[Run]
Filename: "{app}\FullDPI.exe"; Description: "FullDPI uygulamasını aç"; Flags: nowait postinstall skipifsilent runascurrentuser

[Code]
function CleanupInstalled(RemoveStartup: Boolean): Boolean;
var
  ResultCode: Integer;
  AppExe: String;
  Args: String;
begin
  Result := True;
  AppExe := ExpandConstant('{app}\FullDPI.exe');
  Args := '--cleanup';
  if not RemoveStartup then Args := Args + ' --keep-startup';
  if FileExists(AppExe) then begin
    Result := Exec(AppExe, Args, ExpandConstant('{app}'), SW_HIDE,
      ewWaitUntilTerminated, ResultCode);
    if Result then Result := ResultCode = 0;
  end;
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  Result := '';
  if not CleanupInstalled(False) then
    Result := 'FullDPI temizliği tamamlanamadı. Uygulamayı kapatıp tekrar deneyin. ProgramData\FullDPI\diagnostics.log dosyasını inceleyin.';
end;

function InitializeUninstall(): Boolean;
begin
  Result := CleanupInstalled(True);
  if not Result then
    MsgBox('Ağ temizliği başarısız. Dosyalar silinmedi. FullDPI ile bağlantıyı kesip kaldırmayı yeniden deneyin. Tanılama: ProgramData\FullDPI\diagnostics.log', mbError, MB_OK);
end;
