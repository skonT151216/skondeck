; skondeck 설치 프로그램 (Inno Setup 6)
; GitHub Actions가 dotnet publish 결과(publish\skondeck.exe 한 파일)를 묶어 설치 파일을 만든다.
; 설정(%APPDATA%\skondeck\config.json, 백업, 아이콘)은 설치 폴더 밖에 있어서 업데이트·제거해도 지워지지 않는다.

#ifndef AppVersion
  #define AppVersion "0.8.0"
#endif

[Setup]
AppId={{3E8B2D41-6C7A-4F59-9B13-8D2A7C5E4F61}
AppName=skondeck
AppVersion={#AppVersion}
AppVerName=skondeck {#AppVersion}
AppPublisher=skondeck
DefaultDirName={localappdata}\Programs\skondeck
DefaultGroupName=skondeck
DisableProgramGroupPage=yes
DisableDirPage=yes
; 관리자 권한 없이 이 사용자에게만 설치(학교 노트북에서도 설치되게)
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
OutputDir=Output
OutputBaseFilename=skondeck_Setup_{#AppVersion}
SetupIconFile=src\app.ico
UninstallDisplayIcon={app}\skondeck.exe
Compression=lzma2/max
SolidCompression=yes
WizardStyle=modern
; 업데이트할 때 켜져 있는 skondeck을 닫고 설치한다
CloseApplications=force
RestartApplications=no

[Languages]
Name: "korean"; MessagesFile: "compiler:Languages\Korean.isl"

[Tasks]
Name: "startup"; Description: "Windows를 켤 때 skondeck도 켜기"; GroupDescription: "추가 작업:"
Name: "desktopicon"; Description: "바탕 화면에 바로가기 만들기"; GroupDescription: "추가 작업:"; Flags: unchecked

[Files]
Source: "publish\skondeck.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "src\사용법.txt"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{group}\skondeck"; Filename: "{app}\skondeck.exe"
Name: "{group}\skondeck 사용법"; Filename: "{app}\사용법.txt"
Name: "{group}\skondeck 제거"; Filename: "{uninstallexe}"
Name: "{autodesktop}\skondeck"; Filename: "{app}\skondeck.exe"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "skondeck"; \
  ValueData: """{app}\skondeck.exe"""; Flags: uninsdeletevalue; Tasks: startup; Check: not WizardSilent

[Run]
Filename: "{app}\skondeck.exe"; Description: "skondeck 실행"; Flags: nowait postinstall skipifsilent
; 자동 업데이트(조용한 설치) 뒤에는 skondeck을 다시 띄운다
Filename: "{app}\skondeck.exe"; Flags: nowait; Check: WizardSilent

[UninstallRun]
Filename: "{cmd}"; Parameters: "/C taskkill /IM skondeck.exe /F"; Flags: runhidden; RunOnceId: "StopSkondeck"

[Code]
// 직접 설치할 때 "Windows를 켤 때 skondeck도 켜기"를 끄고 설치하면 예전에 켜 둔 값을 지운다.
// 자동 업데이트(조용한 설치)는 이 값을 건드리지 않는다. 그래서 skondeck 안에서 켜고 끈 선택이 업데이트 뒤에도 그대로다.
procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and (not WizardSilent) and (not WizardIsTaskSelected('startup')) then
    RegDeleteValue(HKEY_CURRENT_USER, 'Software\Microsoft\Windows\CurrentVersion\Run', 'skondeck');
end;
