#ifndef Arch
  #error Arch must be x86 or x64
#endif
#ifndef StageDir
  #error StageDir is required
#endif
#ifndef OutputDir
  #error OutputDir is required
#endif
#if Arch == "x64"
  #define StableAppId "{{6396D432-5A34-4224-B4C2-EEAB81D7FA68}"
#elif Arch == "x86"
  #define StableAppId "{{BCE8AA6E-6CE1-4C98-A20E-61D3240B4C88}"
#else
  #error Unsupported architecture
#endif

[Setup]
AppId={#StableAppId}
AppName=Sonara
AppVersion=0.8.1
AppVerName=Sonara 0.8.1
AppPublisher=Sonara
AppPublisherURL=https://github.com/shurshick/Sonara-Desktop
AppSupportURL=https://github.com/shurshick/Sonara-Desktop/issues
AppUpdatesURL=https://github.com/shurshick/Sonara-Desktop/releases
LicenseFile={#StageDir}\LICENSE
DefaultDirName={autopf}\Sonara
DefaultGroupName=Sonara
UsePreviousGroup=no
OutputDir={#OutputDir}
OutputBaseFilename=WebRadio-Setup-{#Arch}
SetupIconFile=..\assets\sonara-0.6.2.ico
UninstallDisplayIcon={app}\assets\sonara-0.6.2.ico
MinVersion=6.1sp1
PrivilegesRequired=admin
Compression=lzma2
SolidCompression=yes
WizardStyle=modern
UsePreviousAppDir=yes
CloseApplications=yes
RestartApplications=no
AppMutex=Local\WebRadio-5E0C7F7B-58D4-40C7-889A-199E64EB2DB8
Uninstallable=yes
VersionInfoVersion=0.8.1.0
#if Arch == "x64"
ArchitecturesAllowed=x64os
ArchitecturesInstallIn64BitMode=x64os
#else
ArchitecturesAllowed=x86compatible
#endif

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"

[Tasks]
Name: "desktopicon"; Description: "Создать ярлык на рабочем столе"; Flags: unchecked

[Files]
Source: "{#StageDir}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs

[Icons]
Name: "{group}\Sonara"; Filename: "{app}\WebRadio.App.exe"; IconFilename: "{app}\assets\sonara-0.6.2.ico"
Name: "{autodesktop}\Sonara"; Filename: "{app}\WebRadio.App.exe"; IconFilename: "{app}\assets\sonara-0.6.2.ico"; Tasks: desktopicon

[Run]
Filename: "{app}\WebRadio.App.exe"; Description: "Запустить Sonara"; Flags: nowait postinstall skipifsilent

[Code]
var
  PreviousIconGroup: String;

function IsOwnedLegacyShortcut(const ShortcutPath: String): Boolean;
var
  Shell, Shortcut: Variant;
begin
  Result := False;
  if not FileExists(ShortcutPath) then exit;
  try
    Shell := CreateOleObject('WScript.Shell');
    Shortcut := Shell.CreateShortcut(ShortcutPath);
    Result := CompareText(Shortcut.TargetPath, ExpandConstant('{app}\WebRadio.App.exe')) = 0;
  except
    Log('Cannot inspect legacy shortcut: ' + ShortcutPath);
  end;
end;

procedure DeleteOwnedLegacyShortcut(const ShortcutPath: String);
begin
  if IsOwnedLegacyShortcut(ShortcutPath) then
    if not DeleteFile(ShortcutPath) then Log('Cannot remove legacy shortcut: ' + ShortcutPath);
end;

procedure InitializeWizard;
begin
#if Arch == "x64"
  RegQueryStringValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{6396D432-5A34-4224-B4C2-EEAB81D7FA68}_is1', 'Inno Setup: Icon Group', PreviousIconGroup);
#else
  RegQueryStringValue(HKLM32, 'Software\Microsoft\Windows\CurrentVersion\Uninstall\{BCE8AA6E-6CE1-4C98-A20E-61D3240B4C88}_is1', 'Inno Setup: Icon Group', PreviousIconGroup);
#endif
  if IsOwnedLegacyShortcut(ExpandConstant('{commondesktop}\Web Radio.lnk')) or
     IsOwnedLegacyShortcut(ExpandConstant('{userdesktop}\Web Radio.lnk')) then WizardSelectTasks('desktopicon');
end;

procedure CleanLegacyMenuGroup(const Root, GroupName: String);
begin
  if (GroupName = '') or (Pos('..', GroupName) > 0) or (Pos(':', GroupName) > 0) then exit;
  DeleteOwnedLegacyShortcut(Root + '\' + GroupName + '\Web Radio.lnk');
  // RemoveDir only removes an empty folder; other shortcuts are retained.
  if CompareText(GroupName, WizardGroupValue) <> 0 then RemoveDir(Root + '\' + GroupName);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if CurStep <> ssPostInstall then exit;
  DeleteOwnedLegacyShortcut(ExpandConstant('{commondesktop}\Web Radio.lnk'));
  DeleteOwnedLegacyShortcut(ExpandConstant('{userdesktop}\Web Radio.lnk'));
  CleanLegacyMenuGroup(ExpandConstant('{commonprograms}'), 'Web Radio');
  CleanLegacyMenuGroup(ExpandConstant('{userprograms}'), 'Web Radio');
  CleanLegacyMenuGroup(ExpandConstant('{commonprograms}'), PreviousIconGroup);
  CleanLegacyMenuGroup(ExpandConstant('{userprograms}'), PreviousIconGroup);
end;

function InitializeSetup: Boolean;
var
  Release: Cardinal;
begin
  if (GetWindowsVersion shr 24 = 6) and (((GetWindowsVersion shr 16) and $FF) = 2) then
  begin
    MsgBox('Windows 8.0 не поддерживается этой сборкой: требуется .NET Framework 4.8. Используйте Windows 8.1 или более новую систему.', mbError, MB_OK);
    Result := False;
    exit;
  end;
  Result := RegQueryDWordValue(HKLM32,
    'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
    and (Release >= 528040);
  if not Result then
    MsgBox('Для Sonara требуется .NET Framework 4.8 или новее. Установите его с сайта Microsoft и повторите установку.',
      mbError, MB_OK);
end;
