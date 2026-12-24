; Instalador do ThermoBook (Inno Setup 6). Instala só para o usuário atual, sem UAC.
; Antes:
;   dotnet publish src/ThermoBook -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
;   dotnet publish src/ThermoBook.Cli -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -o publish
; Depois: ISCC installer\ThermoBook.iss /DMyAppVersion=0.1.0

#ifndef MyAppVersion
  #define MyAppVersion "0.1.0"
#endif
#define PublishDir "..\publish"

[Setup]
AppId={{6F3A2C1E-8B4D-4E7A-9C2F-1D5B7E9A3C40}
AppName=ThermoBook
AppVersion={#MyAppVersion}
AppPublisher=playertwo1
AppPublisherURL=https://github.com/playertwo1/thermobook
DefaultDirName={userpf}\ThermoBook
DisableProgramGroupPage=yes
DisableDirPage=yes
PrivilegesRequired=lowest
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
ChangesEnvironment=yes
OutputDir=Output
OutputBaseFilename=ThermoBook-Setup-{#MyAppVersion}
SetupIconFile=..\assets\thermobook.ico
UninstallDisplayIcon={app}\ThermoBook.exe
UninstallDisplayName=ThermoBook
WizardStyle=modern
Compression=lzma2
SolidCompression=yes

[Languages]
Name: "brazilianportuguese"; MessagesFile: "compiler:Languages\BrazilianPortuguese.isl"

[Tasks]
Name: "addtopath"; Description: "Adicionar thermobook-cli ao PATH do usuário atual"; Flags: unchecked

[Files]
Source: "{#PublishDir}\ThermoBook.exe"; DestDir: "{app}"; Flags: ignoreversion
Source: "{#PublishDir}\thermobook-cli.exe"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\ThermoBook"; Filename: "{app}\ThermoBook.exe"

[Run]
Filename: "{app}\ThermoBook.exe"; Description: "Abrir o ThermoBook"; Flags: nowait postinstall skipifsilent
; Atualização automática (fase 17): o instalador roda em modo silencioso e o app, que saiu para ser atualizado, volta só na bandeja.
Filename: "{app}\ThermoBook.exe"; Parameters: "--bandeja"; Flags: nowait; Check: WizardSilent

[UninstallRun]
; Na ordem: fecha o app (o atalho global morre com ele, o RegisterHotKey não fica salvo); --restaurar desliga o segundo plano
; (devolve tampa/suspensão), desfaz os ajustes da otimização (os de máquina pedem UAC) e volta ao modo Eficiência.
Filename: "{sys}\taskkill.exe"; Parameters: "/f /im ThermoBook.exe"; Flags: runhidden waituntilterminated; RunOnceId: "Fechar"
Filename: "{app}\ThermoBook.exe"; Parameters: "--restaurar"; Flags: runhidden waituntilterminated; RunOnceId: "Restaurar"

[Registry]
; Não cria nada: só apaga o "Iniciar com o Windows" na desinstalação.
Root: HKCU; Subkey: "Software\Microsoft\Windows\CurrentVersion\Run"; ValueType: none; ValueName: "ThermoBook"; Flags: uninsdeletevalue dontcreatekey

; A remoção de {userappdata}\ThermoBook é decidida em CurUninstallStepChanged para permitir manter configurações na desinstalação interativa.

[Code]
const
  UserEnvSubkey = 'Environment';

function PathContainsDir(const Paths, Dir: string): Boolean;
begin
  Result := Pos(';' + Uppercase(Dir) + ';', ';' + Uppercase(Paths) + ';') > 0;
end;

procedure AddDirToUserPath(const Dir: string);
var
  Paths: string;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, UserEnvSubkey, 'Path', Paths) then
    Paths := '';
  if PathContainsDir(Paths, Dir) then
    Exit;
  if (Paths <> '') and (Paths[Length(Paths)] <> ';') then
    Paths := Paths + ';';
  Paths := Paths + Dir;
  RegWriteExpandStringValue(HKEY_CURRENT_USER, UserEnvSubkey, 'Path', Paths);
end;

procedure RemoveDirFromUserPath(const Dir: string);
var
  Paths, UpperPaths, UpperDir, Updated: string;
  P: Integer;
begin
  if not RegQueryStringValue(HKEY_CURRENT_USER, UserEnvSubkey, 'Path', Paths) then
    Exit;
  UpperPaths := ';' + Uppercase(Paths) + ';';
  UpperDir := ';' + Uppercase(Dir) + ';';
  P := Pos(UpperDir, UpperPaths);
  if P = 0 then
    Exit;
  Updated := Copy(Paths, 1, P - 1) + Copy(Paths, P + Length(Dir) + 1, MaxInt);
  while (Length(Updated) > 0) and (Updated[1] = ';') do
    Delete(Updated, 1, 1);
  while (Length(Updated) > 0) and (Updated[Length(Updated)] = ';') do
    Delete(Updated, Length(Updated), 1);
  StringChangeEx(Updated, ';;', ';', True);
  RegWriteExpandStringValue(HKEY_CURRENT_USER, UserEnvSubkey, 'Path', Updated);
end;

procedure CurStepChanged(CurStep: TSetupStep);
begin
  if (CurStep = ssPostInstall) and WizardIsTaskSelected('addtopath') then
    AddDirToUserPath(ExpandConstant('{app}'));
end;

procedure CurUninstallStepChanged(CurUninstallStep: TUninstallStep);
var
  SettingsDir: string;
begin
  if CurUninstallStep = usPostUninstall then
  begin
    RemoveDirFromUserPath(ExpandConstant('{app}'));
    SettingsDir := ExpandConstant('{userappdata}\ThermoBook');
    if DirExists(SettingsDir) then
    begin
      if not UninstallSilent then
      begin
        if MsgBox(
          'Deseja remover também as configurações salvas e o histórico do ThermoBook?' #13#10#13#10 +
          'Escolha "Não" para manter seus perfis, regras e atalhos caso planeje reinstalar o ThermoBook.',
          mbConfirmation, MB_YESNO or MB_DEFBUTTON2) = IDYES then
          DelTree(SettingsDir, True, True, True);
      end
      else if ExpandConstant('{param:REMOVESETTINGS|0}') = '1' then
      begin
        DelTree(SettingsDir, True, True, True);
      end;
    end;
  end;
end;
