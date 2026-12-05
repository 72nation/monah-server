; Monah Server installer · Andre Ross · 72Nation LLC
; Built by tools\release.ps1 (it stages the app into installer\stage\app first). Inno Setup 6.7+.

#ifndef AppVersion
  #define AppVersion "1.1.2"
#endif
#ifndef Stage
  #define Stage "stage\app"
#endif
; StoreBuild (iscc /DStoreBuild): the Microsoft Store variant. It downloads nothing during setup (Store rule):
; the Visual C++ runtime is bundled (installer\redist\vc_redist.x64.exe), and the app installs llama.cpp and
; ffmpeg itself on first start (Help -> Updates).
#define AppName "Monah Server"
#define AppExe "MonahServer.exe"
#define Company "72Nation LLC"

[Setup]
AppId={{6F1C2B7A-72A0-4E5D-9C1E-6D6F6E616831}
AppName={#AppName}
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
AppPublisher={#Company}
AppPublisherURL=https://72nation.com
AppSupportURL=mailto:ross@72nation.com
AppUpdatesURL=https://github.com/ross-sec/monah-server/releases
AppContact=ross@72nation.com
AppCopyright=© 2026 {#Company}
VersionInfoVersion={#AppVersion}.0
VersionInfoCompany={#Company}
VersionInfoDescription={#AppName} Setup
VersionInfoProductName={#AppName}
DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableProgramGroupPage=yes
PrivilegesRequired=admin
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0.19041
OutputDir=..\release
#ifdef StoreBuild
OutputBaseFilename=MonahServer-{#AppVersion}-Store-Setup
#else
OutputBaseFilename=MonahServer-{#AppVersion}-Setup
#endif
SetupIconFile=assets\72nation.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}
WizardStyle=modern
WizardImageFile=assets\wizard.bmp,assets\wizard@2x.bmp
WizardSmallImageFile=assets\small.bmp,assets\small@2x.bmp
WizardImageStretch=no
Compression=lzma2/ultra64
SolidCompression=yes
LZMAUseSeparateProcess=yes
CloseApplications=force
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no
ShowLanguageDialog=auto
SetupLogging=yes

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "he"; MessagesFile: "compiler:Languages\Hebrew.isl"

[CustomMessages]
en.SysTitle=System check
en.SysDesc=Monah Server checked this PC and chose the components that fit it.
en.SysInfo=Detected hardware and the components Setup will download (about the sizes shown). Everything is updated later by the app itself (Help → Updates).
en.Checking=Checking this PC…
en.Gpu=Graphics:
en.Driver=NVIDIA driver:
en.Build=llama.cpp build:
en.Will=Setup will download:
en.Nothing=Nothing: all components are already installed.
en.Llama=llama.cpp (the model server)
en.Cudart=CUDA runtime for llama.cpp
en.Ffmpeg=ffmpeg (audio and video conversion)
en.Vc=Microsoft Visual C++ runtime
en.NoDriver=An NVIDIA GPU was found but its driver is not installed. Install the NVIDIA driver for GPU acceleration; until then a Vulkan build is used.
en.NoDriverOpen=Open the NVIDIA driver download page
en.DlFailed=A component could not be downloaded:%n%n%1%n%nSetup continues; the app can install it later from Help → Updates.
en.InstallingVc=Installing the Visual C++ runtime…
en.InstallingDeps=Installing llama.cpp and ffmpeg…
en.Comfy=Install ComfyUI Desktop (image, edit and 3D generation; about 300 MB, then models on demand)
en.InstallingComfy=Installing ComfyUI Desktop…
en.Autostart=Start Monah Server with Windows (in the tray)
en.Extra=Additional options:
en.Launch=Start Monah Server
en.Credits=Monah Server is developed by Andre Ross · 72Nation LLC.
he.SysTitle=בדיקת מערכת
he.SysDesc=‏Monah Server בדק את המחשב ובחר את הרכיבים המתאימים לו.
he.SysInfo=החומרה שזוהתה והרכיבים שההתקנה תוריד. האפליקציה מעדכנת הכול בהמשך בעצמה (עזרה ← עדכונים).
he.Checking=בודק את המחשב…
he.Gpu=כרטיס מסך:
he.Driver=מנהל התקן NVIDIA:
he.Build=גרסת llama.cpp:
he.Will=ההתקנה תוריד:
he.Nothing=כלום: כל הרכיבים כבר מותקנים.
he.Llama=llama.cpp (שרת המודלים)
he.Cudart=סביבת CUDA עבור llama.cpp
he.Ffmpeg=ffmpeg (המרת שמע ווידאו)
he.Vc=סביבת Visual C++ של Microsoft
he.NoDriver=נמצא GPU של NVIDIA אך מנהל ההתקן שלו אינו מותקן. התקינו אותו להאצת GPU; עד אז נעשה שימוש בגרסת Vulkan.
he.NoDriverOpen=פתיחת דף ההורדה של מנהל ההתקן של NVIDIA
he.DlFailed=לא ניתן היה להוריד רכיב:%n%n%1%n%nההתקנה ממשיכה; האפליקציה תוכל להתקין אותו מעזרה ← עדכונים.
he.InstallingVc=מתקין את סביבת Visual C++…
he.InstallingDeps=מתקין את llama.cpp ו־ffmpeg…
he.Comfy=התקנת ComfyUI Desktop (יצירת תמונות, עריכה ותלת־ממד; כ־300MB, ומודלים לפי הצורך)
he.InstallingComfy=מתקין את ComfyUI Desktop…
he.Autostart=הפעלת Monah Server עם Windows (במגש המערכת)
he.Extra=אפשרויות נוספות:
he.Launch=הפעלת Monah Server
he.Credits=‏Monah Server פותח על ידי אנדרה רוס · 72Nation LLC.

[Tasks]
Name: "desktopicon"; Description: "{cm:CreateDesktopIcon}"; GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart"; Description: "{cm:Autostart}"; GroupDescription: "{cm:Extra}"
#ifndef StoreBuild
Name: "comfyui"; Description: "{cm:Comfy}"; GroupDescription: "{cm:Extra}"; Flags: unchecked; Check: not ComfyInstalled
#endif

[Files]
Source: "{#Stage}\*"; DestDir: "{app}"; Flags: ignoreversion recursesubdirs createallsubdirs
Source: "setup-deps.ps1"; DestDir: "{app}\setup"; Flags: ignoreversion
Source: "setup-deps.ps1"; Flags: dontcopy
#ifdef StoreBuild
Source: "redist\vc_redist.x64.exe"; DestDir: "{tmp}"; Flags: deleteafterinstall; Check: NeedVc
#endif

[Icons]
Name: "{autoprograms}\{#AppName}"; Filename: "{app}\{#AppExe}"; Comment: "{cm:Credits}"
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; Tasks: desktopicon

[Registry]
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: string; ValueName: "MonahServer"; ValueData: """{app}\{#AppExe}"" --tray"; Tasks: autostart; Flags: uninsdeletevalue

[Run]
#ifdef StoreBuild
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "{cm:InstallingVc}"; Check: NeedVc; Flags: waituntilterminated
#else
Filename: "{tmp}\vc_redist.x64.exe"; Parameters: "/install /quiet /norestart"; StatusMsg: "{cm:InstallingVc}"; Check: Downloaded('vc_redist.x64.exe'); Flags: waituntilterminated
Filename: "powershell.exe"; Parameters: "-NoProfile -ExecutionPolicy Bypass -File ""{app}\setup\setup-deps.ps1"" -Mode install -Dir ""{tmp}"" -Log ""{%TEMP}\monah-setup.log"""; StatusMsg: "{cm:InstallingDeps}"; Check: NeedDepsInstall; Flags: runhidden waituntilterminated runasoriginaluser
#endif
#ifndef StoreBuild
Filename: "winget.exe"; Parameters: "install --id Comfy.ComfyUI-Desktop -e --silent --accept-package-agreements --accept-source-agreements"; StatusMsg: "{cm:InstallingComfy}"; Tasks: comfyui; Flags: runhidden waituntilterminated runasoriginaluser
#endif
Filename: "https://www.nvidia.com/en-us/drivers/"; Description: "{cm:NoDriverOpen}"; Check: NeedDriver; Flags: postinstall shellexec skipifsilent unchecked
; The app is started through Explorer: a process Setup starts directly inherits Setup's RedirectionGuard, which
; breaks llama-server (Hugging Face cache links) and Windows notifications.
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#AppExe}"""; Description: "{cm:Launch}"; Flags: postinstall nowait skipifsilent runasoriginaluser
Filename: "{win}\explorer.exe"; Parameters: """{app}\{#AppExe}"""; Check: IsUpdate; Flags: nowait runasoriginaluser

[UninstallRun]
Filename: "taskkill.exe"; Parameters: "/IM {#AppExe} /F"; Flags: runhidden; RunOnceId: "StopApp"

[Code]
var
  SysPage: TOutputMsgMemoWizardPage;
  DlPage: TDownloadWizardPage;
  Plan: TStringList;
  Resolved: Boolean;
  Got: TStringList;

function IsStore: Boolean;
begin
#ifdef StoreBuild
  Result := True;
#else
  Result := False;
#endif
end;

function IsUpdate: Boolean;
begin
  Result := (ExpandConstant('{param:MONAHUPDATE|0}') = '1') or IsStore;
end;

function NeedVc: Boolean;
var
  Installed: Cardinal;
begin
  Result := not (RegQueryDWordValue(HKLM64, 'SOFTWARE\Microsoft\VisualStudio\14.0\VC\Runtimes\x64', 'Installed', Installed) and (Installed = 1));
end;

function ComfyInstalled: Boolean;
begin
  Result := FileExists(ExpandConstant('{localappdata}\Programs\Comfy Desktop\Comfy Desktop.exe')) or
            FileExists(ExpandConstant('{localappdata}\Programs\@comfyorgcomfyui-electron\ComfyUI.exe'));
end;

function PlanValue(const Key: String): String;
var
  I: Integer;
begin
  Result := '';
  if Plan = nil then Exit;
  for I := 0 to Plan.Count - 1 do
    if Pos(Key + '=', Plan[I]) = 1 then
    begin
      Result := Copy(Plan[I], Length(Key) + 2, MaxInt);
      Exit;
    end;
end;

function Downloaded(const Name: String): Boolean;
begin
  Result := (Got <> nil) and (Got.IndexOf(Name) >= 0) and FileExists(ExpandConstant('{tmp}\' + Name));
end;

function NeedDepsInstall: Boolean;
begin
  Result := Downloaded('llama.zip') or Downloaded('ffmpeg.zip');
end;

function NeedDriver: Boolean;
begin
  Result := PlanValue('need_driver') = '1';
end;

procedure ResolvePlan;
var
  Code: Integer;
  OutFile: String;
begin
  if Resolved then Exit;
  Resolved := True;
  ExtractTemporaryFile('setup-deps.ps1');
  OutFile := ExpandConstant('{tmp}\plan.ini');
  ExecAsOriginalUser('powershell.exe', '-NoProfile -ExecutionPolicy Bypass -File "' + ExpandConstant('{tmp}\setup-deps.ps1') +
    '" -Mode resolve -Out "' + OutFile + '" -Log "' + ExpandConstant('{%TEMP}\monah-setup.log') + '"', '', SW_HIDE, ewWaitUntilTerminated, Code);
  Plan := TStringList.Create;
  if FileExists(OutFile) then Plan.LoadFromFile(OutFile);
end;

procedure ShowPlan;
var
  S: String;
begin
  S := CustomMessage('Gpu') + ' ' + PlanValue('gpu') + #13#10;
  if PlanValue('driver') <> '' then S := S + CustomMessage('Driver') + ' ' + PlanValue('driver') + #13#10;
  S := S + CustomMessage('Build') + ' ' + PlanValue('variant') + #13#10#13#10 + CustomMessage('Will') + #13#10;
  if PlanValue('llama_url') <> '' then S := S + '  • ' + CustomMessage('Llama') + ' ' + PlanValue('llama_tag') + ' (~240 MB)' + #13#10;
  if PlanValue('cudart_url') <> '' then S := S + '  • ' + CustomMessage('Cudart') + ' (~430 MB)' + #13#10;
  if PlanValue('ffmpeg_url') <> '' then S := S + '  • ' + CustomMessage('Ffmpeg') + ' (~100 MB)' + #13#10;
  if PlanValue('vcredist_url') <> '' then S := S + '  • ' + CustomMessage('Vc') + ' (~25 MB)' + #13#10;
  if (PlanValue('llama_url') = '') and (PlanValue('ffmpeg_url') = '') and (PlanValue('vcredist_url') = '') then
    S := S + '  ' + CustomMessage('Nothing') + #13#10;
  if NeedDriver then S := S + #13#10 + CustomMessage('NoDriver') + #13#10;
  S := S + #13#10 + CustomMessage('Credits');
  SysPage.RichEditViewer.Text := S;
end;

function OnDownloadProgress(const Url, FileName: String; const Progress, ProgressMax: Int64): Boolean;
begin
  Result := True;
end;

procedure InitializeWizard;
begin
  Got := TStringList.Create;
  SysPage := CreateOutputMsgMemoPage(wpSelectTasks, CustomMessage('SysTitle'), CustomMessage('SysDesc'), CustomMessage('SysInfo'), CustomMessage('Checking'));
  DlPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), @OnDownloadProgress);
end;

procedure CurPageChanged(CurPageID: Integer);
begin
  if CurPageID = SysPage.ID then
  begin
    WizardForm.NextButton.Enabled := False;
    ResolvePlan;
    ShowPlan;
    WizardForm.NextButton.Enabled := True;
  end;
end;

function NextButtonClick(CurPageID: Integer): Boolean;
var
  Names: array[0..3] of String;
  Keys: array[0..3] of String;
  I: Integer;
begin
  Result := True;
  if CurPageID <> wpReady then Exit;
  if IsUpdate then Exit;
  ResolvePlan;
  Keys[0] := 'llama_url'; Names[0] := 'llama.zip';
  Keys[1] := 'cudart_url'; Names[1] := 'cudart.zip';
  Keys[2] := 'ffmpeg_url'; Names[2] := 'ffmpeg.zip';
  Keys[3] := 'vcredist_url'; Names[3] := 'vc_redist.x64.exe';
  DlPage.Show;
  try
    for I := 0 to 3 do
      if PlanValue(Keys[I]) <> '' then
      begin
        DlPage.Clear;
        DlPage.Add(PlanValue(Keys[I]), Names[I], '');
        try
          DlPage.Download;
          Got.Add(Names[I]);
        except
          if DlPage.AbortedByUser then
          begin
            Result := False;
            Exit;
          end;
          SuppressibleMsgBox(FmtMessage(CustomMessage('DlFailed'), [GetExceptionMessage]), mbError, MB_OK, IDOK);
        end;
      end;
  finally
    DlPage.Hide;
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  Result := MemoDirInfo + NewLine + NewLine + MemoTasksInfo;
  if (Plan <> nil) and (PlanValue('variant') <> '') then
    Result := Result + NewLine + NewLine + CustomMessage('Build') + NewLine + Space + PlanValue('variant');
end;

function ShouldSkipPage(PageID: Integer): Boolean;
begin
  Result := IsUpdate and (PageID = SysPage.ID);
end;
