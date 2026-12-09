; ============================================================================
;  WriteLite — online installer
;
;  Not compiled by hand. build\build-release.ps1 publishes and stages the
;  application, build\pack_components.py splits the staged tree into download
;  components (payload\components.iss), and then:
;
;      ISCC.exe /DAppVersion=... /DSourceDir=... /DOutDir=... /DAssetsDir=...
;               /DPayloadDir=... WriteLite.iss
;
;  The setup file itself is a few megabytes: wizard, artwork and the list of
;  components with their SHA-256. Everything else is downloaded during the
;  installation from the GitHub release and verified before it is unpacked.
; ----------------------------------------------------------------------------
;  Decisions worth recording:
;
;  1. Online, by components. {app}\components.ini records the content id of each
;     component installed; a component whose id has not changed is not
;     downloaded again. An update that only touches the program is ~70 MB.
;     The in-app updater downloads this same setup and runs it silently.
;
;  2. PrivilegesRequired=lowest — a per-user install into
;     %LocalAppData%\Programs\WriteLite. The application writes its
;     compatibility log next to itself, which a Program Files install would deny.
;
;  3. User data lives in %LocalAppData%\WriteLite — a different tree from the
;     install dir, so uninstalling removes the program and never the user's own
;     words. Removing it is offered at uninstall time, off by default.
;
;  4. Autostart is written to the same HKCU Run value that
;     WriteLiteAutostartService uses, so the installer checkbox and the Settings
;     toggle are one switch.
; ============================================================================

#ifndef AppVersion
  #error AppVersion must be passed with /DAppVersion=...
#endif
#ifndef SourceDir
  #error SourceDir must be passed with /DSourceDir=...
#endif
#ifndef OutDir
  #error OutDir must be passed with /DOutDir=...
#endif
#ifndef PayloadDir
  #error PayloadDir must be passed with /DPayloadDir=...
#endif
#ifndef AssetsDir
  #define AssetsDir AddBackslash(SourcePath) + "assets"
#endif

#include AddBackslash(PayloadDir) + "components.iss"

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
AppVersion={#AppVersion}
AppVerName={#AppName} {#AppVersion}
VersionInfoVersion={#AppVersion}
VersionInfoProductName={#AppName}
VersionInfoCompany={#AppPublisher}
VersionInfoCopyright=© 2026 {#AppPublisher}
VersionInfoDescription={#AppName} {#AppVersion} — установщик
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
OutputBaseFilename=WriteLite-Setup-{#AppVersion}
SetupIconFile={#SourceDir}\assets\WriteLite.ico
UninstallDisplayIcon={app}\{#AppExe}
UninstallDisplayName={#AppName}

; The setup carries no payload of its own: every component is an external,
; downloaded, hash-checked archive (see components.iss).
Compression=lzma2/max
SolidCompression=yes
ArchiveExtraction=full
ExtraDiskSpaceRequired={#PayloadInstalledBytes}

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
russian.AiTask=Локальная модель ИИ: «Сократить», «Улучшить», продолжение текста (~{#aimodelMB} МБ)
english.AiTask=Local AI model: shorten, improve, continue text (~{#aimodelMB} MB)
russian.TranslatorTask=Офлайн-переводчик русский ⇄ английский (~{#translatorMB} МБ)
english.TranslatorTask=Offline Russian ⇄ English translator (~{#translatorMB} MB)
russian.LaunchApp=Запустить WriteLite
english.LaunchApp=Launch WriteLite

russian.DiskSpaceWarn=Для установки WriteLite нужно около 1,5 ГБ свободного места.
english.DiskSpaceWarn=WriteLite needs about 1.5 GB of free space.

russian.RemoveUserDataPrompt=Удалить также ваши данные WriteLite?%n%nСюда входят ваши словари, заметки, книги в библиотеке, добавленные слова и настройки из папки:%n%s%n%nЕсли вы планируете установить WriteLite снова, выберите «Нет».
english.RemoveUserDataPrompt=Also remove your WriteLite data?%n%nThis includes your dictionaries, notes, library, added words and settings from:%n%s%n%nIf you plan to install WriteLite again, choose No.

[Messages]
russian.WelcomeLabel1=WriteLite {#AppVersion}
english.WelcomeLabel1=WriteLite {#AppVersion}
russian.WelcomeLabel2=Проверка орфографии и пунктуации, переводчик, словарь, читалка с классикой и заметки — всё работает на вашем компьютере, без облака и регистрации.%n%nУстановщик скачает программу из официального выпуска на GitHub (до {#PayloadDownloadMB} МБ) и проверит каждый файл по контрольной сумме. Обновления скачивают только изменившиеся части.%n%nСборка не подписана сертификатом, поэтому Windows SmartScreen может об этом предупредить.
english.WelcomeLabel2=Spelling and punctuation, a translator, a dictionary, a reader with classics and notes — all on your own computer, no cloud and no account.%n%nSetup downloads the program from the official GitHub release (up to {#PayloadDownloadMB} MB) and checks every file against its checksum. Updates download only what changed.%n%nThis build is not code-signed, so Windows SmartScreen may warn about it.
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
Name: "aimodel";       Description: "{cm:AiTask}";         GroupDescription: "{cm:Optional}"
Name: "translator";    Description: "{cm:TranslatorTask}"; GroupDescription: "{cm:Optional}"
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

[Code]

{ ---------------------------------------------------------------- components }

{ True when a component must be downloaded: never installed, or installed with
  different content. Read from the components.ini the last setup wrote. }
function NeedsComponent(Id, ContentId: String): Boolean;
var
  Installed: String;
begin
  Installed := GetIniString('components', Id, '', ExpandConstant('{app}\components.ini'));
  Result := (Installed <> ContentId) or not FileExists(ExpandConstant('{app}\{#AppExe}'));
end;

{ ---------------------------------------------------------------- install side }

function NextButtonClick(CurPageID: Integer): Boolean;
var
  FreeMB, TotalMB: Cardinal;
begin
  Result := True;
  if CurPageID = wpSelectDir then
  begin
    if GetSpaceOnDisk(ExtractFileDrive(WizardDirValue), True, FreeMB, TotalMB) then
    begin
      if FreeMB < 1600 then
      begin
        MsgBox(ExpandConstant('{cm:DiskSpaceWarn}'), mbError, MB_OK);
        Result := False;
      end;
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
