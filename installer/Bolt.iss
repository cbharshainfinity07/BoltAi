; Bolt's installer (Inno Setup 6). installer/build.ps1 fills installer\stage first; .github/workflows/installer.yml runs both.
; Installs for the current Windows user only, so it never asks for an administrator.
#ifndef Version
  #define Version "0.1.0"
#endif

[Setup]
AppId={{6E1B7C52-3B0E-4B57-9C0B-2B6A7D0B0175}
AppName=Bolt
AppVersion={#Version}
AppPublisher=Bolt (open source)
AppPublisherURL=https://github.com/cbharshainfinity07/BoltAi
AppSupportURL=https://github.com/cbharshainfinity07/BoltAi/issues
VersionInfoVersion={#Version}
PrivilegesRequired=lowest
DefaultDirName={localappdata}\Programs\Bolt
DisableDirPage=yes
DisableProgramGroupPage=yes
DisableWelcomePage=no
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
SetupIconFile=..\src\Bolt.Shell\Package\Assets\bolt.ico
UninstallDisplayIcon={app}\Bolt.exe
UninstallDisplayName=Bolt
WizardStyle=modern
OutputDir=out
OutputBaseFilename=BoltSetup
Compression=lzma2/fast
SolidCompression=no
CloseApplications=no

[Messages]
WelcomeLabel2=This puts Bolt on your PC, just for you.%n%nBolt listens for "Hey Bolt" on this PC only. Your voice never leaves it.%n%nClick Next to continue.
FinishedLabel=Bolt is ready. Say "Hey Bolt" and ask for something, like "what time is it".%n%nTo let it answer anything, add your own free Groq key in Settings, under Bolt AI.

[Tasks]
Name: "better"; Description: "Hear better in noisy rooms (downloads about 650 MB more)"; Check: Roomy
Name: "signin"; Description: "Start Bolt when I sign in to Windows"; Flags: unchecked
Name: "desktop"; Description: "Put Bolt on the desktop"; Flags: unchecked

[InstallDelete]
; an update must not leave old packages beside the new ones; downloaded models stay
Type: filesandordirs; Name: "{app}\agent\python"

[Files]
Source: "stage\agent\models\*"; DestDir: "{app}\agent\models"; Flags: recursesubdirs createallsubdirs ignoreversion nocompression
Source: "stage\*"; DestDir: "{app}"; Excludes: "\agent\models\*"; Flags: recursesubdirs createallsubdirs ignoreversion

[Icons]
Name: "{autoprograms}\Bolt"; Filename: "{app}\Bolt.exe"
Name: "{autodesktop}\Bolt"; Filename: "{app}\Bolt.exe"; Tasks: desktop
Name: "{userstartup}\Bolt"; Filename: "{app}\Bolt.exe"; Tasks: signin

[Run]
Filename: "{app}\agent\python\python.exe"; Parameters: "-I ""{app}\agent\setup_models.py"" --only-parakeet --parakeet"; WorkingDir: "{app}\agent"; StatusMsg: "Downloading the better speech model (about 650 MB)..."; Flags: runhidden; Tasks: better; Check: NeedsBetter
Filename: "{app}\Bolt.exe"; Parameters: "--welcome"; Description: "Start Bolt"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
Type: filesandordirs; Name: "{app}\agent"

[Code]
function InstalledMemoryKb(var Kb: Int64): Boolean;
  external 'GetPhysicallyInstalledSystemMemory@kernel32.dll stdcall';

{ The same rule as agent/pc.py: the second speech model needs a PC with 12 GB of memory or more. /ROOMY=1 and /ROOMY=0 are for tests. }
function Roomy: Boolean;
var Kb: Int64;
    Told: String;
begin
  Told := ExpandConstant('{param:ROOMY|}');
  if Told <> '' then Result := Told = '1'
  else Result := InstalledMemoryKb(Kb) and (Kb >= 12 * 1024 * 1024);
end;

function NeedsBetter: Boolean;
begin
  Result := not FileExists(ExpandConstant('{app}\agent\models\parakeet\encoder-model.int8.onnx'));
end;

procedure StopBolt;
var Code: Integer;
begin
  Exec(ExpandConstant('{sys}\taskkill.exe'), '/IM Bolt.exe /T /F', '', SW_HIDE, ewWaitUntilTerminated, Code);
  if Code = 0 then Sleep(1500);
end;

function PrepareToInstall(var NeedsRestart: Boolean): String;
begin
  StopBolt;
  Result := '';
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var Data: String;
begin
  if Step = usUninstall then StopBolt;
  Data := ExpandConstant('{localappdata}\Bolt');
  if (Step = usPostUninstall) and DirExists(Data) and not UninstallSilent then
    if MsgBox('Also delete what Bolt remembers (your facts, notes, keys and settings)?' + #13#10#13#10 + 'Choose No to keep it for the next time you install Bolt.', mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
      DelTree(Data, True, True, True);
end;
