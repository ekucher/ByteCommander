; Інсталятор Byte Commander (Inno Setup 6.7+). Збирає його Build-Installer.ps1, який передає AppVersion і SourceDir.
; Файл зберігається в UTF-8 з BOM: інакше компілятор прочитає кирилицю неправильно.

#ifndef AppVersion
  #error Не вказано AppVersion. Запускайте installer\Build-Installer.ps1
#endif
#ifndef SourceDir
  #error Не вказано SourceDir. Запускайте installer\Build-Installer.ps1
#endif
#ifndef OutputDir
  #define OutputDir "..\dist"
#endif

; У властивостях файлу допустимі лише числа: «0.7.0-beta» → «0.7.0».
#define NumericVersion Pos("-", AppVersion) > 0 ? Copy(AppVersion, 1, Pos("-", AppVersion) - 1) : AppVersion
#define AppName "Byte Commander"
#define AppExe "ByteCommander.exe"
#define AppUrl "https://github.com/ekucher/ByteCommander"

[Setup]
; AppId — ознака програми для оновлення поверх старої версії. Не змінювати.
AppId={{8E0B6C5D-3C0B-4C39-9B6E-5B7C1E6A42D1}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher=ekucher
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}/issues
AppUpdatesURL={#AppUrl}/releases/latest
AppCopyright=Copyright (c) 2026 ekucher. MIT License.
VersionInfoVersion={#NumericVersion}
VersionInfoProductTextVersion={#AppVersion}

; Без прав адміністратора — лише для себе; «для всіх» можна вибрати у вікні чи ключем /ALLUSERS.
PrivilegesRequired=lowest
PrivilegesRequiredOverridesAllowed=dialog commandline
DefaultDirName={autopf}\{#AppName}
DisableProgramGroupPage=yes
; Після видалення тека лишається з buttonbars.json, і повторне встановлення не повинне про неї питати.
DirExistsWarning=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
; Найстаріша Windows, яку підтримує .NET 10: Windows 10 1607 / Server 2016.
MinVersion=10.0.14393

; Запущену програму інсталятор пропонує закрити, інакше її файл не замінити.
CloseApplications=yes
RestartApplications=no

WizardStyle=modern dynamic windows11
WizardImageFile=images\side.png
WizardSmallImageFile=images\logo.png
; Без цього в темній темі з'явилися б стандартні картинки Inno Setup.
WizardImageFileDynamicDark=images\side.png
WizardSmallImageFileDynamicDark=images\logo.png
SetupIconFile=..\app.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

Compression=lzma2/max
SolidCompression=yes
OutputDir={#OutputDir}
OutputBaseFilename=ByteCommander-{#AppVersion}-win-x64-setup

[Languages]
Name: "uk"; MessagesFile: "compiler:Languages\Ukrainian.isl"
Name: "en"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
uk.StillRunning=Byte Commander ще працює. Закрийте його й натисніть «Повторити».
en.StillRunning=Byte Commander is still running. Close it and click Retry.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; Flags: unchecked

[Files]
; ignoreversion: повернення до старішої версії теж має замінити файл.
Source: "{#SourceDir}\{#AppExe}"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchProgram,{#AppName}}"; Flags: nowait postinstall skipifsilent

; Налаштування (%APPDATA%\ByteCommander і buttonbars.json поруч із програмою) під час видалення навмисно лишаються.

[Code]
{ Файл запущеної програми Windows не дає відкрити для запису. }
function IsRunning(): Boolean;
var
  Exe: String;
  Stream: TFileStream;
begin
  Result := False;
  Exe := ExpandConstant('{app}\{#AppExe}');
  if not FileExists(Exe) then Exit;
  try
    Stream := TFileStream.Create(Exe, fmOpenReadWrite or fmShareDenyNone);
    Stream.Free;
  except
    Result := True;
  end;
end;

{ Інакше видалення прибрало б ярлики, а сама програма лишилася б на диску. }
function InitializeUninstall(): Boolean;
begin
  Result := True;
  while Result and IsRunning() do
    Result := SuppressibleMsgBox(CustomMessage('StillRunning'), mbError, MB_RETRYCANCEL, IDCANCEL) = IDRETRY;
end;
