; 雀儿棒 Windows 安装脚本（Inno Setup 6.3+）
; 编译：ISCC.exe installer\QueErBang.iss
; 输出：dist\雀儿棒-Setup-1.6.1.exe

#define MyAppName "雀儿棒"
#define MyAppVersion "1.6.1"
#define MyAppPublisher "QueErBang"
#define MyAppExeName "QueErBang.exe"
#define BuildDir "..\src\QueErBang\bin\Release\net48"

[Setup]
AppId={{8F3B7E2A-5C41-4D9B-9A26-7E1D4C0B6A11}
AppName={#MyAppName}
AppVersion={#MyAppVersion}
AppVerName={#MyAppName} {#MyAppVersion}
AppPublisher={#MyAppPublisher}
VersionInfoDescription={#MyAppName} 安装程序
VersionInfoProductName={#MyAppName}
VersionInfoProductVersion={#MyAppVersion}
VersionInfoVersion=1.6.1.0
DefaultDirName={autopf}\QueErBang
DefaultGroupName={#MyAppName}
DisableProgramGroupPage=yes
PrivilegesRequired=lowest
OutputDir=..\dist
OutputBaseFilename=雀儿棒-Setup-1.6.1
SetupIconFile=..\src\QueErBang\Assets\app.ico
UninstallDisplayIcon={app}\{#MyAppExeName}
UninstallDisplayName={#MyAppName}
Compression=lzma2/ultra64
SolidCompression=yes
WizardStyle=modern
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.18362
DisableWelcomePage=no
SetupLogging=yes

[Languages]
Name: "chinesesimplified"; MessagesFile: "ChineseSimplified.isl"

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"

[Files]
Source: "{#BuildDir}\{#MyAppExeName}"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\{#MyAppExeName}.config"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#BuildDir}\*.dll"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\README.md"; DestDir: "{app}"; Flags: ignoreversion isreadme
Source: "..\THIRD-PARTY-NOTICES.md"; DestDir: "{app}"; Flags: ignoreversion
Source: "..\src\TSLib\LICENSE-OSL-3.0.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\licenses\RNNoise-BSD-3-Clause.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion
Source: "..\licenses\RNNoise.NET-MIT.txt"; DestDir: "{app}\licenses"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"
Name: "{autodesktop}\{#MyAppName}"; Filename: "{app}\{#MyAppExeName}"; Tasks: desktopicon

[Run]
Filename: "{app}\{#MyAppExeName}"; Description: "{cm:LaunchProgram,{#StringChange(MyAppName, '&', '&&')}}"; Flags: nowait postinstall skipifsilent

[Code]
function HasDotNet48(): Boolean;
var
  Release: Cardinal;
begin
  Result := RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full', 'Release', Release)
            and (Release >= 528040);
end;

function InitializeSetup(): Boolean;
var
  ErrorCode: Integer;
begin
  Result := True;
  if not HasDotNet48() then
  begin
    if MsgBox('雀儿棒需要 .NET Framework 4.8 或更高版本。' + #13#10 + #13#10 +
              'Windows 10 1903 及更高版本与 Windows 11 已内置该运行库；当前系统未检测到它。' + #13#10 +
              '点击“确定”打开微软官方下载页，安装后请重新运行本安装包。',
              mbError, MB_OKCANCEL) = IDOK then
      ShellExec('open', 'https://dotnet.microsoft.com/download/dotnet-framework/net48', '', '', SW_SHOWNORMAL, ewNoWait, ErrorCode);
    Result := False;
  end;
end;

