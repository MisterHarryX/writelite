; ============================================================================
;  WriteLite — online installer
;
;  Not compiled by hand. build\build-release.ps1 compiles it, or reuses the
;  WriteLite-Setup.exe of an earlier release when nothing it is built from has
;  changed:
;
;      ISCC.exe /DOutDir=... WriteLite.iss
;
;  The setup file itself is a few megabytes: wizard, artwork, licence and code.
;  It carries nothing about any particular release. When it starts it fetches
;  payload.ini from the latest GitHub release (build\pack_components.py writes
;  it): the version and, for each component, its URL, SHA-256 and content id.
;  Everything is then downloaded, verified against that SHA-256 and unpacked.
; ----------------------------------------------------------------------------
;  Decisions worth recording:
;
;  1. One setup file for every release. WriteLite-Setup.exe used to have the
;     component list compiled in, so each release was a new, never-seen file
;     and SmartScreen's reputation for it started from zero. Now the same bytes
;     ship with every release until this script, its licence or artwork
;     changes, and reputation accumulates. /VERSION=X.Y.Z installs that
;     release instead of the latest (winget uses it); /PAYLOAD=<url> installs
;     any payload.ini (the installer test uses it).
;
;  2. Online, by components. {app}\components.ini records the content id of each
;     component installed; a component whose id has not changed is not
;     downloaded again. An update that only touches the program is ~70 MB.
;     The in-app updater downloads this same setup and runs it silently.
;
;  3. PrivilegesRequired=lowest — a per-user install into
;     %LocalAppData%\Programs\WriteLite. The application writes its
;     compatibility log next to itself, which a Program Files install would deny.
;
;  4. User data lives in %LocalAppData%\WriteLite — a different tree from the
;     install dir, so uninstalling removes the program and never the user's own
;     words. Removing it is offered at uninstall time, off by default.
;
;  5. Autostart is written to the same HKCU Run value that
;     WriteLiteAutostartService uses, so the installer checkbox and the Settings
;     toggle are one switch.
; ============================================================================

#ifndef OutDir
  #error OutDir must be passed with /DOutDir=...
#endif
#ifndef AssetsDir
  #define AssetsDir AddBackslash(SourcePath) + "assets"
#endif

; The version of the setup program itself, not of WriteLite: raise it when this
; script changes. WriteLite's version comes from payload.ini at run time.
#define SetupVersion   "2.0.0"

; The payload.ini schema this setup understands; build\pack_components.py
; SETUP_SCHEMA must not exceed it.
#define SupportedSchema 1

#define DefaultPayloadUrl "https://github.com/MisterHarryX/writelite/releases/latest/download/payload.ini"
; /VERSION=X.Y.Z installs that release instead of the latest (winget passes it).
#ifndef VersionPayloadUrl
  #define VersionPayloadUrl "https://github.com/MisterHarryX/writelite/releases/download/v%s/payload.ini"
#endif

; A test build (build/test-installer.ps1) installs side by side with the real one: its
; own AppId and mutex, and no registry writes, so it cannot touch an existing install.
#ifdef TestBuild
  #define AppIdValue "{{5E0C7F2A-1B44-4E7B-9D0A-TEST00000001}"
  #define MutexName  "WriteLite.InstallerTest"
#else
  #define AppIdValue "{{7B3C1A64-9E2F-4D58-A0C7-3F5E8B21D9A4}"
  #define MutexName  "Global\WriteLite.Application.SingleInstance"
#endif

#define AppName        "WriteLite"
; The author and rights holder (COPYRIGHT.md).
#define AppPublisher   "Ставицкий Сергей Сергеевич"
#define AppUrl         "https://writelite-web.vercel.app"
#define AppExe         "WriteLite.exe"

; Must match WriteLiteAutostartService.RunValueName / RunKeyPath.
#define RunKey         "Software\Microsoft\Windows\CurrentVersion\Run"
#define RunValueName   "WriteLite"

; Must match WriteLiteSetupHandoff.KeyPath / AutostartValueName.
#define SetupKey       "Software\WriteLite\Setup"
#define AutostartValue "AutostartRequested"

[Setup]
; Never change AppId — it is what lets a new build upgrade an old one in place.
AppId={#AppIdValue}
AppName={#AppName}
AppVersion={code:PayloadVersion}
AppVerName={#AppName} {code:PayloadVersion}
VersionInfoVersion={#SetupVersion}
VersionInfoProductName={#AppName}
VersionInfoCompany={#AppPublisher}
VersionInfoCopyright=© 2026 {#AppPublisher}
VersionInfoDescription={#AppName} — установщик
AppPublisher={#AppPublisher}
AppPublisherURL={#AppUrl}
AppSupportURL={#AppUrl}
AppUpdatesURL={#AppUrl}
AppCopyright=© 2026 {#AppPublisher}. Код — Apache License 2.0.

DefaultDirName={autopf}\{#AppName}
DefaultGroupName={#AppName}
DisableWelcomePage=no
DisableProgramGroupPage=yes
DisableDirPage=auto
AllowNoIcons=yes
LicenseFile={#AddBackslash(SourcePath)}EULA.ru.txt

PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
MinVersion=10.0

OutputDir={#OutDir}
OutputBaseFilename=WriteLite-Setup
SetupIconFile={#AddBackslash(SourcePath)}..\assets\WriteLite.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

; The setup carries no payload of its own: every component is an external,
; downloaded, hash-checked archive listed in payload.ini.
Compression=lzma2/max
SolidCompression=yes
ArchiveExtraction=full

AppMutex={#MutexName}
CloseApplications=yes
CloseApplicationsFilter=*.exe,*.dll
RestartApplications=no

; Dark, borderless-looking wizard in the application's own palette. The
; artwork's ground colour is WizardBackColor (installer/make_wizard_art.py).
WizardStyle=modern dark hidebevels
WizardSizePercent=120
WizardBackColor=#0E0E0E
WizardImageBackColor=#0E0E0E
WizardImageFile={#AssetsDir}\wizard-164x314.bmp,{#AssetsDir}\wizard-192x386.bmp,{#AssetsDir}\wizard-256x459.bmp,{#AssetsDir}\wizard-384x689.bmp,{#AssetsDir}\wizard-497x892.bmp
WizardSmallImageFile={#AssetsDir}\wizard-small-55x58.bmp,{#AssetsDir}\wizard-small-92x97.bmp,{#AssetsDir}\wizard-small-110x116.bmp,{#AssetsDir}\wizard-small-138x140.bmp
WizardImageStretch=yes
ShowLanguageDialog=auto

[Languages]
Name: "russian"; MessagesFile: "compiler:Languages\Russian.isl"
Name: "english"; MessagesFile: "compiler:Default.isl"

[CustomMessages]
russian.DesktopIcon=Создать ярлык на рабочем столе
english.DesktopIcon=Create a desktop shortcut
russian.StartMenuIcon=Добавить WriteLite в меню «Пуск»
english.StartMenuIcon=Add WriteLite to the Start menu
russian.AutostartTask=Запускать WriteLite вместе с Windows
english.AutostartTask=Start WriteLite together with Windows
russian.Optional=Дополнительные возможности (можно установить позже):
english.Optional=Optional features (can be added later):
russian.AiTask=Локальная модель ИИ: «Сократить», «Улучшить», продолжение текста (~%1 МБ)
english.AiTask=Local AI model: shorten, improve, continue text (~%1 MB)
russian.TranslatorTask=Офлайн-переводчик русский ⇄ английский (~%1 МБ)
english.TranslatorTask=Offline Russian ⇄ English translator (~%1 MB)
russian.LaunchApp=Запустить WriteLite
english.LaunchApp=Launch WriteLite

russian.DiskSpaceNeed=Для установки нужно около %1 МБ свободного места на диске %2.
english.DiskSpaceNeed=Setup needs about %1 MB of free space on drive %2.

russian.WelcomeTitle=WriteLite %1
english.WelcomeTitle=WriteLite %1
russian.WelcomeText=Проверка орфографии и пунктуации, переводчик, словарь, читалка с классикой и заметки — всё работает на вашем компьютере, без облака и регистрации.%n%nУстановщик скачает программу из официального выпуска на GitHub (до %1 МБ) и проверит каждый файл по контрольной сумме. Обновления скачивают только изменившиеся части.
english.WelcomeText=Spelling and punctuation, a translator, a dictionary, a reader with classics and notes — all on your own computer, no cloud and no account.%n%nSetup downloads the program from the official GitHub release (up to %1 MB) and checks every file against its checksum. Updates download only what changed.

russian.PayloadUnavailable=Не удалось получить с GitHub список файлов WriteLite.%n%nПроверьте подключение к интернету и запустите установщик ещё раз.%n%n%1
english.PayloadUnavailable=Could not get the list of WriteLite files from GitHub.%n%nCheck your internet connection and run Setup again.%n%n%1
russian.PayloadInvalid=Список файлов WriteLite, полученный с GitHub, повреждён (%1). Запустите установщик ещё раз позже.
english.PayloadInvalid=The list of WriteLite files received from GitHub is damaged (%1). Please run Setup again later.
russian.SetupTooOld=Для WriteLite %1 нужен более новый установщик. Скачайте его на сайте:%n%n{#AppUrl}
english.SetupTooOld=WriteLite %1 needs a newer setup program. Download it from:%n%n{#AppUrl}
russian.DownloadFailed=Не удалось скачать %1.%n%n%2
english.DownloadFailed=Could not download %1.%n%n%2
russian.DownloadAborted=Загрузка отменена.
english.DownloadAborted=The download was cancelled.

russian.RemoveUserDataPrompt=Удалить также ваши данные WriteLite?%n%nСюда входят ваши словари, заметки, книги в библиотеке, добавленные слова и настройки из папки:%n%s%n%nЕсли вы планируете установить WriteLite снова, выберите «Нет».
english.RemoveUserDataPrompt=Also remove your WriteLite data?%n%nThis includes your dictionaries, notes, library, added words and settings from:%n%s%n%nIf you plan to install WriteLite again, choose No.

[Messages]
russian.FinishedHeadingLabel=Готово — WriteLite установлен
english.FinishedHeadingLabel=Done — WriteLite is installed
russian.FinishedLabel=WriteLite будет ждать в области уведомлений рядом с часами. Подсказки появятся прямо там, где вы печатаете.
english.FinishedLabel=WriteLite waits in the notification area next to the clock. Suggestions appear right where you type.
russian.LicenseLabel3=Прочитайте пользовательское соглашение. Чтобы продолжить установку, примите его условия.
russian.SetupAppRunningError=WriteLite сейчас запущен.%n%nЗакрытие окна сворачивает WriteLite в область уведомлений. Нажмите правой кнопкой на значок WriteLite рядом с часами и выберите «Завершить WriteLite».%n%nЗатем нажмите «OK», чтобы продолжить, или «Отмена», чтобы выйти.
russian.UninstallAppRunningError=WriteLite сейчас запущен.%n%nНажмите правой кнопкой на значок WriteLite рядом с часами и выберите «Завершить WriteLite».%n%nЗатем нажмите «OK», чтобы продолжить, или «Отмена», чтобы выйти.
english.SetupAppRunningError=WriteLite is currently running.%n%nClosing its window minimises it to the notification area. Right-click the WriteLite icon next to the clock and choose «Завершить WriteLite».%n%nThen click OK to continue, or Cancel to exit.
english.UninstallAppRunningError=WriteLite is currently running.%n%nRight-click the WriteLite icon next to the clock and choose «Завершить WriteLite».%n%nThen click OK to continue, or Cancel to exit.

[Tasks]
; The sizes come from payload.ini, so the descriptions are code constants.
Name: "aimodel";       Description: "{code:TaskText|ai}";        GroupDescription: "{cm:Optional}"
Name: "translator";    Description: "{code:TaskText|translate}"; GroupDescription: "{cm:Optional}"
Name: "desktopicon";   Description: "{cm:DesktopIcon}";    GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked
Name: "startmenuicon"; Description: "{cm:StartMenuIcon}";  GroupDescription: "{cm:AdditionalIcons}"
Name: "autostart";     Description: "{cm:AutostartTask}";  GroupDescription: "{cm:AdditionalIcons}"; Flags: unchecked

[Icons]
Name: "{group}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\assets\WriteLite.ico"; Tasks: startmenuicon
Name: "{group}\{cm:UninstallProgram,{#AppName}}"; Filename: "{uninstallexe}"; Tasks: startmenuicon
Name: "{autodesktop}\{#AppName}"; Filename: "{app}\{#AppExe}"; IconFilename: "{app}\assets\WriteLite.ico"; Tasks: desktopicon

#ifndef TestBuild
[Registry]
Root: HKCU; Subkey: "{#RunKey}"; ValueType: string; ValueName: "{#RunValueName}"; \
  ValueData: """{app}\{#AppExe}"""; Flags: uninsdeletevalue; Tasks: autostart
Root: HKCU; Subkey: "{#RunKey}"; ValueType: none; ValueName: "{#RunValueName}"; \
  Flags: deletevalue uninsdeletevalue; Tasks: not autostart
Root: HKCU; Subkey: "Software\WriteLite"; Flags: uninsdeletekeyifempty
Root: HKCU; Subkey: "{#SetupKey}"; Flags: uninsdeletekey
Root: HKCU; Subkey: "{#SetupKey}"; ValueType: dword; ValueName: "{#AutostartValue}"; \
  ValueData: "1"; Tasks: autostart
Root: HKCU; Subkey: "{#SetupKey}"; ValueType: dword; ValueName: "{#AutostartValue}"; \
  ValueData: "0"; Tasks: not autostart
#endif

[Run]
Filename: "{app}\{#AppExe}"; Description: "{cm:LaunchApp}"; Flags: nowait postinstall skipifsilent

[UninstallDelete]
; The components are unpacked from archives, so the whole folder goes on
; uninstall. User data is elsewhere (%LocalAppData%\WriteLite).
Type: filesandordirs; Name: "{app}"

[Files]
; Every component is downloaded into {tmp} by PrepareToInstall (the URL and
; SHA-256 come from payload.ini) and unpacked here. Core is last, so WriteLite.exe
; only appears once everything it needs is in place.
Source: "{tmp}\wl-engine.zip";    DestDir: "{app}"; Flags: external extractarchive recursesubdirs createallsubdirs ignoreversion; Check: WillInstall('engine')
Source: "{tmp}\wl-lexicon.zip";   DestDir: "{app}"; Flags: external extractarchive recursesubdirs createallsubdirs ignoreversion; Check: WillInstall('lexicon')
Source: "{tmp}\wl-ai.zip";        DestDir: "{app}"; Flags: external extractarchive recursesubdirs createallsubdirs ignoreversion; Check: WillInstall('ai')
Source: "{tmp}\wl-translate.zip"; DestDir: "{app}"; Flags: external extractarchive recursesubdirs createallsubdirs ignoreversion; Check: WillInstall('translate')
Source: "{tmp}\wl-models.zip";    DestDir: "{app}"; Flags: external extractarchive recursesubdirs createallsubdirs ignoreversion; Check: WillInstall('models')
Source: "{tmp}\wl-library.zip";   DestDir: "{app}"; Flags: external extractarchive recursesubdirs createallsubdirs ignoreversion; Check: WillInstall('library')
Source: "{tmp}\wl-core.zip";      DestDir: "{app}"; Flags: external extractarchive recursesubdirs createallsubdirs ignoreversion; Check: WillInstall('core')

[InstallDelete]
; A component that is replaced is replaced whole, so files a new release dropped
; do not linger. Must match the folders build\pack_components.py COMPONENTS gives
; each dedicated component («models» owns only what the folders above it do not).
Type: filesandordirs; Name: "{app}\ThirdParty\LanguageEngine"; Check: WillInstall('engine')
Type: filesandordirs; Name: "{app}\Runtime\Java";              Check: WillInstall('engine')
Type: filesandordirs; Name: "{app}\resources\lexical";         Check: WillInstall('lexicon')
Type: filesandordirs; Name: "{app}\models\writelight-qwen";    Check: WillInstall('ai')
Type: filesandordirs; Name: "{app}\models\writelite-translate"; Check: WillInstall('translate')
Type: filesandordirs; Name: "{app}\resources\books";           Check: WillInstall('library')
Type: filesandordirs; Name: "{app}\resources\audio";           Check: WillInstall('library')

[Code]

const
  KnownComponents = ',engine,lexicon,ai,translate,models,library,core,';
  ReserveBytes = 200 * 1024 * 1024;

var
  PayloadFile: String;
  { Ids of the components this run downloads and unpacks, decided once in
    PrepareToInstall so every Check below agrees with what was downloaded. }
  Planned: TStringList;
  DownloadPage: TDownloadWizardPage;

{ ------------------------------------------------------------------- payload }

function PayloadValue(Section, Key: String): String;
begin
  Result := Trim(GetIniString(Section, Key, '', PayloadFile));
end;

{ AppVersion / AppVerName: WriteLite's version is the release's, not the setup's. }
function PayloadVersion(Param: String): String;
begin
  Result := PayloadValue('payload', 'version');
end;

function PayloadComponents(): TStringList;
begin
  Result := TStringList.Create;
  Result.CommaText := PayloadValue('payload', 'components');
end;

function ComponentMB(Id: String): String;
begin
  Result := IntToStr(StrToInt64Def(PayloadValue(Id, 'sizeBytes'), 0) div (1024 * 1024));
end;

function IsAllowedUrl(Url: String): Boolean;
begin
  Url := Lowercase(Url);
  Result := Pos('https://', Url) = 1;
#ifdef TestBuild
  Result := Result or (Pos('http://127.0.0.1:', Url) = 1);
#endif
end;

function IsSha256(Value: String): Boolean;
var
  I: Integer;
begin
  Result := Length(Value) = 64;
  if Result then
    for I := 1 to 64 do
      if Pos(Lowercase(Value[I]), '0123456789abcdef') = 0 then
      begin
        Result := False;
        Exit;
      end;
end;

{ Empty when payload.ini is complete and this setup knows how to install it;
  otherwise the message to show. }
function CheckPayload(): String;
var
  Ids: TStringList;
  I: Integer;
  Id: String;
begin
  Result := '';
  if PayloadValue('payload', 'product') <> '{#AppName}' then
  begin
    Result := FmtMessage(CustomMessage('PayloadInvalid'), ['product']);
    Exit;
  end;
  if PayloadVersion('') = '' then
  begin
    Result := FmtMessage(CustomMessage('PayloadInvalid'), ['version']);
    Exit;
  end;
  if StrToIntDef(PayloadValue('payload', 'schema'), 0) > {#SupportedSchema} then
  begin
    Result := FmtMessage(CustomMessage('SetupTooOld'), [PayloadVersion('')]);
    Exit;
  end;

  Ids := PayloadComponents();
  try
    if Ids.Count = 0 then
      Result := FmtMessage(CustomMessage('PayloadInvalid'), ['components']);
    for I := 0 to Ids.Count - 1 do
    begin
      Id := Ids[I];
      if Pos(',' + Id + ',', KnownComponents) = 0 then
        Result := FmtMessage(CustomMessage('SetupTooOld'), [PayloadVersion('')])
      else if not IsAllowedUrl(PayloadValue(Id, 'url')) then
        Result := FmtMessage(CustomMessage('PayloadInvalid'), [Id + ' url'])
      else if not IsSha256(PayloadValue(Id, 'sha256')) then
        Result := FmtMessage(CustomMessage('PayloadInvalid'), [Id + ' sha256'])
      else if PayloadValue(Id, 'contentId') = '' then
        Result := FmtMessage(CustomMessage('PayloadInvalid'), [Id + ' contentId']);
      if Result <> '' then
        Exit;
    end;
  finally
    Ids.Free;
  end;
end;

{ X.Y.Z with digits only, so /VERSION= cannot point the URL anywhere else. }
function IsVersion(Value: String): Boolean;
var
  I, Dots: Integer;
begin
  Dots := 0;
  Result := (Length(Value) >= 5) and (Length(Value) <= 20);
  for I := 1 to Length(Value) do
    if Value[I] = '.' then
      Dots := Dots + 1
    else if Pos(Value[I], '0123456789') = 0 then
      Result := False;
  Result := Result and (Dots = 2) and (Value[1] <> '.') and (Value[Length(Value)] <> '.') and (Pos('..', Value) = 0);
end;

function InitializeSetup(): Boolean;
var
  Url, Version, Problem: String;
begin
  Result := False;
  Planned := TStringList.Create;

  Url := ExpandConstant('{param:PAYLOAD}');
  Version := ExpandConstant('{param:VERSION}');
  if (Url = '') and (Version <> '') then
  begin
    if not IsVersion(Version) then
    begin
      SuppressibleMsgBox(FmtMessage(CustomMessage('PayloadInvalid'), ['/VERSION=' + Version]), mbCriticalError, MB_OK, IDOK);
      Exit;
    end;
    Url := Format('{#VersionPayloadUrl}', [Version]);
  end;
  if Url = '' then
    Url := '{#DefaultPayloadUrl}';
  if not IsAllowedUrl(Url) then
  begin
    SuppressibleMsgBox(FmtMessage(CustomMessage('PayloadInvalid'), [Url]), mbCriticalError, MB_OK, IDOK);
    Exit;
  end;

  Log('Payload: ' + Url);
  try
    DownloadTemporaryFile(Url, 'payload.ini', '', nil);
  except
    SuppressibleMsgBox(FmtMessage(CustomMessage('PayloadUnavailable'), [GetExceptionMessage]), mbCriticalError, MB_OK, IDOK);
    Exit;
  end;
  PayloadFile := ExpandConstant('{tmp}\payload.ini');

  Problem := CheckPayload();
  if Problem <> '' then
  begin
    Log('Payload rejected: ' + Problem);
    SuppressibleMsgBox(Problem, mbCriticalError, MB_OK, IDOK);
    Exit;
  end;

  if (Version <> '') and (PayloadVersion('') <> Version) then
  begin
    Problem := FmtMessage(CustomMessage('PayloadInvalid'), ['version ' + PayloadVersion('') + ' <> ' + Version]);
    Log('Payload rejected: ' + Problem);
    SuppressibleMsgBox(Problem, mbCriticalError, MB_OK, IDOK);
    Exit;
  end;

  Log('Installing WriteLite ' + PayloadVersion('') + ' with setup {#SetupVersion}');
  Result := True;
end;

procedure DeinitializeSetup();
begin
  if Planned <> nil then
    Planned.Free;
end;

{ ---------------------------------------------------------------- components }

{ True when a component must be downloaded: never installed, or installed with
  different content. Read from the components.ini the last setup wrote. }
function NeedsComponent(Id: String): Boolean;
var
  Installed: String;
begin
  Installed := GetIniString('components', Id, '', ExpandConstant('{app}\components.ini'));
  Result := (Installed <> PayloadValue(Id, 'contentId')) or not FileExists(ExpandConstant('{app}\{#AppExe}'));
end;

{ An optional component (task= in payload.ini) only when its task is ticked. }
function TaskWanted(Id: String): Boolean;
var
  Task: String;
begin
  Task := PayloadValue(Id, 'task');
  Result := (Task = '') or WizardIsTaskSelected(Task);
end;

function WillInstall(Id: String): Boolean;
begin
  Result := Planned.IndexOf(Id) >= 0;
end;

{ ---------------------------------------------------------------- install side }

procedure InitializeWizard();
var
  Caption: String;
begin
  DownloadPage := CreateDownloadPage(SetupMessage(msgWizardPreparing), SetupMessage(msgPreparingDesc), nil);
  DownloadPage.ShowBaseNameInsteadOfUrl := True;

  WizardForm.WelcomeLabel1.Caption := FmtMessage(CustomMessage('WelcomeTitle'), [PayloadVersion('')]);
  WizardForm.WelcomeLabel2.Caption := FmtMessage(CustomMessage('WelcomeText'), [IntToStr(
    StrToInt64Def(PayloadValue('payload', 'downloadBytes'), 0) div (1024 * 1024))]);

  { The folder page's «at least N MB» is computed from compiled-in files, of which
    there are none; the real figure is the release's installed size. }
  Caption := SetupMessage(msgDiskSpaceMBLabel);
  StringChangeEx(Caption, '[mb]', IntToStr(StrToInt64Def(PayloadValue('payload', 'installedBytes'), 0) div (1024 * 1024)), True);
  WizardForm.DiskSpaceLabel.Caption := Caption;
end;

{ [Tasks] descriptions of the optional components, with their download size. }
function TaskText(Id: String): String;
begin
  if Id = 'ai' then
    Result := FmtMessage(CustomMessage('AiTask'), [ComponentMB(Id)])
  else
    Result := FmtMessage(CustomMessage('TranslatorTask'), [ComponentMB(Id)]);
end;

{ Free space for what this run downloads (into the temp folder) and unpacks
  (into the install folder). }
function CheckDiskSpace(DownloadBytes, InstalledBytes: Int64): String;
var
  AppDrive, TmpDrive: String;
  Free, Total: Int64;
begin
  Result := '';
  AppDrive := ExtractFileDrive(ExpandConstant('{app}'));
  TmpDrive := ExtractFileDrive(ExpandConstant('{tmp}'));
  if CompareText(AppDrive, TmpDrive) = 0 then
    InstalledBytes := InstalledBytes + DownloadBytes
  else if GetSpaceOnDisk64(TmpDrive, Free, Total) and (Free < DownloadBytes + ReserveBytes) then
  begin
    Result := FmtMessage(CustomMessage('DiskSpaceNeed'), [IntToStr((DownloadBytes + ReserveBytes) div (1024 * 1024)), TmpDrive]);
    Exit;
  end;
  if GetSpaceOnDisk64(AppDrive, Free, Total) and (Free < InstalledBytes + ReserveBytes) then
    Result := FmtMessage(CustomMessage('DiskSpaceNeed'), [IntToStr((InstalledBytes + ReserveBytes) div (1024 * 1024)), AppDrive]);
end;

{ Decides what this run installs, checks the disk and downloads it all into the
  temp folder before anything in the install folder is touched. Runs in silent
  mode too. }
function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Ids: TStringList;
  I: Integer;
  Id: String;
  DownloadBytes, InstalledBytes: Int64;
begin
  Result := '';
  Planned.Clear;
  DownloadBytes := 0;
  InstalledBytes := 0;

  Ids := PayloadComponents();
  try
    for I := 0 to Ids.Count - 1 do
    begin
      Id := Ids[I];
      if TaskWanted(Id) and NeedsComponent(Id) then
      begin
        Planned.Add(Id);
        DownloadBytes := DownloadBytes + StrToInt64Def(PayloadValue(Id, 'sizeBytes'), 0);
        InstalledBytes := InstalledBytes + StrToInt64Def(PayloadValue(Id, 'installedBytes'), 0);
      end;
    end;
  finally
    Ids.Free;
  end;
  Log('Components to install: ' + Planned.CommaText);

  if Planned.Count = 0 then
    Exit;

  Result := CheckDiskSpace(DownloadBytes, InstalledBytes);
  if Result <> '' then
    Exit;

  DownloadPage.Clear;
  for I := 0 to Planned.Count - 1 do
    DownloadPage.Add(PayloadValue(Planned[I], 'url'), 'wl-' + Planned[I] + '.zip',
      Lowercase(PayloadValue(Planned[I], 'sha256')));
  DownloadPage.Show;
  try
    try
      DownloadPage.Download;
    except
      if DownloadPage.AbortedByUser then
        Result := CustomMessage('DownloadAborted')
      else
        Result := FmtMessage(CustomMessage('DownloadFailed'), [DownloadPage.LastBaseNameOrUrl, GetExceptionMessage]);
    end;
  finally
    DownloadPage.Hide;
  end;
end;

{ Records the content id of every component now in place, so the next run
  downloads only what changed. }
procedure CurStepChanged(CurStep: TSetupStep);
var
  Ids: TStringList;
  I: Integer;
begin
  if CurStep = ssPostInstall then
  begin
    Ids := PayloadComponents();
    try
      for I := 0 to Ids.Count - 1 do
        if TaskWanted(Ids[I]) then
          SetIniString('components', Ids[I], PayloadValue(Ids[I], 'contentId'),
            ExpandConstant('{app}\components.ini'));
    finally
      Ids.Free;
    end;
  end;
end;

{ -------------------------------------------------------------- uninstall side }

function UserDataDir(): String;
begin
  Result := ExpandConstant('{localappdata}\WriteLite');
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  Dir: String;
begin
  if CurUninstallStep = usUninstall then
  begin
    Dir := UserDataDir();
    if DirExists(Dir) then
    begin
      if not UninstallSilent() then
      begin
        if MsgBox(Format(ExpandConstant('{cm:RemoveUserDataPrompt}'), [Dir]),
                  mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
        begin
          DelTree(Dir, True, True, True);
        end;
      end;
    end;
  end;
end;
