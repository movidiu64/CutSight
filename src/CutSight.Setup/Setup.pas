// The code of CutSight.iss: where Notepad++ is, files in use, what a double click opens, and the end of an installation.

const
  Aside = '.cutsight-old'; // the name the viewer's own update uses too (UpdateInstaller), so either one cleans up
  UninstallKey = 'Software\Microsoft\Windows\CurrentVersion\Uninstall\CutSight_is1';
  ProgramType = 'CutSight.Program';
  Before = 'CutSight.before'; // what a double click opened until now
  ExitPluginChanged = 100; // to the viewer that updates itself: Notepad++ has to be started again
  DelayUntilReboot = 4;

function MoveFileEx(From: String; Into: Cardinal; Flags: Cardinal): Boolean;
  external 'MoveFileExW@kernel32.dll stdcall';

var
  PlacePage: TWizardPage;
  InNotepad, OnlyViewer: TNewRadioButton;
  NotepadEdit: TNewEdit;
  BrowseButton: TNewButton;
  PlaceNote: TNewStaticText;
  Installed: TStringList; // the files of this version
  SteppedAside: TStringList; // the older files: real name|name meanwhile
  PluginBefore: String;
  Finished, DeleteSettings: Boolean;

// ---- processes

// The programs that are open and keep CutSight in use, one on a line. Not the helper that AI programs start: it has no window.
function OpenPrograms(Notepad, Viewer: String): String;
var
  Service, List, Item: Variant;
  I: Integer;
  Path, Command: String;
begin
  Result := '';
  try
    Service := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Service.ConnectServer('.', 'root\CIMV2');
    List := Service.ExecQuery('SELECT ExecutablePath, CommandLine FROM Win32_Process WHERE Name = ''notepad++.exe'' OR Name = ''CutSight.exe''');
    for I := 0 to List.Count - 1 do
    begin
      Item := List.ItemIndex(I);
      Path := '';
      Command := '';
      if not VarIsNull(Item.ExecutablePath) then
        Path := Item.ExecutablePath;
      if not VarIsNull(Item.CommandLine) then
        Command := Item.CommandLine;
      if (Notepad <> '') and (CompareText(Path, Notepad) = 0) then
      begin
        if Pos('Notepad++', Result) = 0 then
          Result := Result + 'Notepad++' + #13#10;
      end
      else if (CompareText(Path, Viewer) = 0) and (Pos('--mcp', Command) = 0) and (Pos('--dock', Command) = 0) and (Pos('CutSight', Result) = 0) then
        Result := Result + 'CutSight' + #13#10;
    end;
  except
    Log('The list of processes could not be read: ' + GetExceptionMessage);
    if (Notepad <> '') and (FindWindowByClassName('Notepad++') <> 0) then
      Result := 'Notepad++' + #13#10;
  end;
end;

// Where a Notepad++ runs from: a portable one is known by nothing else.
function RunningNotepad: String;
var
  Service, List: Variant;
begin
  Result := '';
  try
    Service := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Service.ConnectServer('.', 'root\CIMV2');
    List := Service.ExecQuery('SELECT ExecutablePath FROM Win32_Process WHERE Name = ''notepad++.exe''');
    if List.Count > 0 then
      if not VarIsNull(List.ItemIndex(0).ExecutablePath) then
        Result := ExtractFileDir(List.ItemIndex(0).ExecutablePath);
  except
    Log('The list of processes could not be read: ' + GetExceptionMessage);
  end;
end;

// Asks until they are closed; False when the user gives up.
function AskToClose(Notepad, Viewer: String): Boolean;
var
  Open: String;
begin
  Result := True;
  Open := OpenPrograms(Notepad, Viewer);
  while Result and (Open <> '') do
  begin
    Result := TaskDialogMsgBox(CustomMessage('CloseFirst'), Open, mbInformation, MB_RETRYCANCEL, [CustomMessage('Closed')], 0) = IDRETRY;
    if Result then
      Open := OpenPrograms(Notepad, Viewer);
  end;
end;

// Ends the viewers of a folder, also the helpers of AI programs.
procedure EndViewers(Viewer: String);
var
  Service, List, Item: Variant;
  I: Integer;
begin
  try
    Service := CreateOleObject('WbemScripting.SWbemLocator');
    Service := Service.ConnectServer('.', 'root\CIMV2');
    List := Service.ExecQuery('SELECT * FROM Win32_Process WHERE Name = ''CutSight.exe''');
    for I := 0 to List.Count - 1 do
    begin
      Item := List.ItemIndex(I);
      if not VarIsNull(Item.ExecutablePath) then
        if CompareText(Item.ExecutablePath, Viewer) = 0 then
          Item.Terminate();
    end;
    if List.Count > 0 then
      Sleep(500);
  except
    Log('The viewers could not be ended: ' + GetExceptionMessage);
  end;
end;

// ---- Notepad++

// Whether a program is for x64: the plugin is, and neither a 32-bit nor an ARM64 Notepad++ loads it.
function IsX64(Exe: String): Boolean;
var
  Stream: TFileStream;
  Head: AnsiString;
  At: Integer;
begin
  Result := False;
  try
    Stream := TFileStream.Create(Exe, fmOpenRead or fmShareDenyNone);
    try
      SetLength(Head, 4096);
      At := Stream.Read(Head, 4096);
    finally
      Stream.Free;
    end;
    if At = 4096 then
    begin
      At := Ord(Head[$3D]) + 256 * Ord(Head[$3E]); // where the header of the program begins
      if At < 4000 then
        Result := (Ord(Head[At + 5]) = $64) and (Ord(Head[At + 6]) = $86);
    end;
  except
    Log(Exe + ' could not be read: ' + GetExceptionMessage);
  end;
end;

function IsNotepad(Folder: String): Boolean;
begin
  Result := (Folder <> '') and FileExists(AddBackslash(Folder) + 'notepad++.exe');
end;

function PluginFolder(Notepad: String): String;
begin
  Result := AddBackslash(Notepad) + 'plugins\CutSight';
end;

// The Notepad++ whose plugin the last installation was, or ''.
function NotepadOf(Folder: String): String;
begin
  Result := '';
  if CompareText(ExtractFileName(ExtractFileDir(Folder)), 'plugins') = 0 then
    Result := ExtractFileDir(ExtractFileDir(Folder));
end;

function InstalledFolder: String;
begin
  if not RegQueryStringValue(HKLM, UninstallKey, 'Inno Setup: App Path', Result) then
    Result := '';
  Result := RemoveBackslashUnlessRoot(Result);
end;

// The Notepad++ to propose: that of the last installation, then one that has CutSight already, then the first one found.
function FindNotepad: String;
var
  Places: TStringList;
  Folder: String;
  I: Integer;
begin
  Result := '';
  Places := TStringList.Create;
  try
    Places.Add(NotepadOf(InstalledFolder));
    if RegQueryStringValue(HKLM64, 'Software\Notepad++', '', Folder) then
      Places.Add(Folder);
    if RegQueryStringValue(HKLM64, 'Software\Microsoft\Windows\CurrentVersion\App Paths\notepad++.exe', '', Folder) then
      Places.Add(ExtractFileDir(RemoveQuotes(Folder)));
    Places.Add(ExpandConstant('{commonpf64}\Notepad++'));
    Places.Add(RunningNotepad);
    for I := 0 to Places.Count - 1 do
    begin
      Folder := RemoveBackslashUnlessRoot(Places[I]);
      if IsNotepad(Folder) then
        if IsX64(Folder + '\notepad++.exe') then
        begin
          if (I = 0) or FileExists(PluginFolder(Folder) + '\CutSight.dll') then
          begin
            Result := Folder;
            Break;
          end;
          if Result = '' then
            Result := Folder;
        end;
    end;
  finally
    Places.Free;
  end;
end;

function ForNotepad: Boolean;
begin
  Result := InNotepad.Checked;
end;

function NotepadExe(Param: String): String;
begin
  Result := AddBackslash(NotepadEdit.Text) + 'notepad++.exe';
end;

// ---- the page

procedure PlaceChanged(Sender: TObject);
begin
  NotepadEdit.Enabled := InNotepad.Checked;
  BrowseButton.Enabled := InNotepad.Checked;
  if not IsNotepad(NotepadEdit.Text) then
    PlaceNote.Caption := CustomMessage('NotFound')
  else if FileExists(PluginFolder(NotepadEdit.Text) + '\CutSight.dll') then
    PlaceNote.Caption := CustomMessage('HandCopy')
  else
    PlaceNote.Caption := CustomMessage('Found');
  PlaceNote.Visible := InNotepad.Checked or not IsNotepad(NotepadEdit.Text);
end;

procedure BrowseClick(Sender: TObject);
var
  Folder: String;
begin
  Folder := NotepadEdit.Text;
  if BrowseForFolder(CustomMessage('BrowseNotepad'), Folder, False) then
    NotepadEdit.Text := Folder;
end;

function Add(Control: TControl; Top, Indent, Height: Integer): Integer;
begin
  Control.Parent := PlacePage.Surface;
  Control.Left := ScaleX(Indent);
  Control.Top := Top;
  Control.Width := PlacePage.SurfaceWidth - Control.Left;
  Control.Height := ScaleY(Height);
  Result := Top + Control.Height;
end;

procedure InitializeWizard;
var
  Top: Integer;
  NotepadLabel, ViewerNote: TNewStaticText;
  Asked: String;
begin
  Installed := TStringList.Create;
  Installed.Sorted := True;
  SteppedAside := TStringList.Create;

  PlacePage := CreateCustomPage(wpWelcome, CustomMessage('PlaceTitle'), CustomMessage('PlaceText'));
  InNotepad := TNewRadioButton.Create(PlacePage);
  InNotepad.Caption := CustomMessage('InNotepad');
  Top := Add(InNotepad, 0, 0, 18);
  NotepadLabel := TNewStaticText.Create(PlacePage);
  NotepadLabel.AutoSize := False;
  NotepadLabel.Caption := CustomMessage('NotepadFolder');
  Top := Add(NotepadLabel, Top + ScaleY(8), 18, 16);
  NotepadEdit := TNewEdit.Create(PlacePage);
  BrowseButton := TNewButton.Create(PlacePage);
  BrowseButton.Caption := SetupMessage(msgButtonWizardBrowse);
  Add(BrowseButton, Top + ScaleY(1), 18, 23);
  BrowseButton.Width := WizardForm.CalculateButtonWidth([BrowseButton.Caption]);
  BrowseButton.Left := PlacePage.SurfaceWidth - BrowseButton.Width;
  BrowseButton.Anchors := [akTop, akRight];
  Top := Add(NotepadEdit, Top + ScaleY(2), 18, 21);
  NotepadEdit.Anchors := [akLeft, akTop, akRight];
  NotepadEdit.Width := BrowseButton.Left - ScaleX(8) - NotepadEdit.Left;
  PlaceNote := TNewStaticText.Create(PlacePage);
  PlaceNote.AutoSize := False;
  PlaceNote.WordWrap := True;
  Top := Add(PlaceNote, Top + ScaleY(8), 18, 48);
  OnlyViewer := TNewRadioButton.Create(PlacePage);
  OnlyViewer.Caption := CustomMessage('OnlyViewer');
  Top := Add(OnlyViewer, Top + ScaleY(12), 0, 18);
  ViewerNote := TNewStaticText.Create(PlacePage);
  ViewerNote.AutoSize := False;
  ViewerNote.WordWrap := True;
  ViewerNote.Caption := CustomMessage('OnlyViewerNote');
  Add(ViewerNote, Top + ScaleY(6), 18, 48);

  PlaceNote.Anchors := [akLeft, akTop, akRight];
  ViewerNote.Anchors := [akLeft, akTop, akRight];

  // /NOTEPAD=folder, or /NOTEPAD=none for CutSight with its own editor. Else the Notepad++ that is found, also when it was without the plugin until
  // now: who starts the installer again may want the plugin. An update from the viewer changes nothing.
  Asked := ExpandConstant('{param:NOTEPAD}');
  if Asked = '' then
    NotepadEdit.Text := FindNotepad
  else if CompareText(Asked, 'none') <> 0 then
    NotepadEdit.Text := RemoveBackslashUnlessRoot(Asked);
  if (NotepadEdit.Text = '') or ((Asked = '') and WizardSilent and (InstalledFolder <> '') and (NotepadOf(InstalledFolder) = '')) then
    OnlyViewer.Checked := True
  else
    InNotepad.Checked := True;
  InNotepad.OnClick := @PlaceChanged;
  OnlyViewer.OnClick := @PlaceChanged;
  NotepadEdit.OnChange := @PlaceChanged;
  PlaceChanged(nil);
end;

// Sets the folder of the installation from the page. What is wrong, or ''.
function TakePlace: String;
begin
  Result := '';
  if not ForNotepad then
    WizardForm.DirEdit.Text := ExpandConstant('{autopf}\CutSight')
  else
  begin
    NotepadEdit.Text := RemoveBackslashUnlessRoot(Trim(NotepadEdit.Text));
    if not IsNotepad(NotepadEdit.Text) then
      Result := FmtMessage(CustomMessage('NoNotepad'), [NotepadEdit.Text])
    else if not IsX64(NotepadExe('')) then
      Result := FmtMessage(CustomMessage('Not64'), [NotepadEdit.Text])
    else
      WizardForm.DirEdit.Text := PluginFolder(NotepadEdit.Text);
  end;
end;

function NextButtonClick(Page: Integer): Boolean;
var
  Wrong, Notepad: String;
begin
  Result := True;
  if Page = PlacePage.ID then
  begin
    Wrong := TakePlace;
    Result := Wrong = '';
    if not Result then
      SuppressibleMsgBox(Wrong, mbError, MB_OK, IDOK);
  end
  else if (Page = wpReady) and not WizardSilent then
  begin
    if ForNotepad then
      Notepad := NotepadExe('');
    Result := AskToClose(Notepad, ExpandConstant('{app}\viewer\CutSight.exe'));
  end;
end;

function UpdateReadyMemo(Space, NewLine, MemoUserInfoInfo, MemoDirInfo, MemoTypeInfo, MemoComponentsInfo, MemoGroupInfo, MemoTasksInfo: String): String;
begin
  if ForNotepad then
    Result := CustomMessage('ReadyNotepad')
  else
    Result := CustomMessage('ReadyViewer');
  Result := Result + NewLine + Space + ExpandConstant('{app}');
  if MemoTasksInfo <> '' then
    Result := Result + NewLine + NewLine + MemoTasksInfo;
end;

// ---- the older files

// Windows lets a file in use be renamed, not written or deleted. So the older files step aside, and what uses them goes on
// until it is started again: Notepad++ during an update, the helper of an AI program. If the installation fails, they come back.
procedure StepAside(Path: String);
var
  Other: String;
  I: Integer;
begin
  Other := Path + Aside;
  I := 0;
  while FileExists(Other) and not DeleteFile(Other) do
  begin
    I := I + 1;
    Other := Path + Aside + IntToStr(I);
  end;
  if RenameFile(Path, Other) then
    SteppedAside.Add(Path + '|' + Other)
  else
    Log('Could not be moved aside: ' + Path);
end;

// The files of the viewer, with their paths.
procedure ListFiles(Folder: String; List: TStringList);
var
  Found: TFindRec;
begin
  if FindFirst(Folder + '\*', Found) then
  try
    repeat
      if Found.Attributes and FILE_ATTRIBUTE_DIRECTORY = 0 then
        List.Add(Folder + '\' + Found.Name)
      else if (Found.Name <> '.') and (Found.Name <> '..') then
        ListFiles(Folder + '\' + Found.Name, List);
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

// Deletes a file now, or at the next start of Windows if it is in use.
procedure DeleteSoon(Path: String);
begin
  if not DeleteFile(Path) then
    MoveFileEx(Path, 0, DelayUntilReboot);
end;

procedure RemoveEmpty(Folder: String);
var
  Found: TFindRec;
begin
  if FindFirst(Folder + '\*', Found) then
  try
    repeat
      if (Found.Attributes and FILE_ATTRIBUTE_DIRECTORY <> 0) and (Found.Name <> '.') and (Found.Name <> '..') then
      begin
        RemoveEmpty(Folder + '\' + Found.Name);
        RemoveDir(Folder + '\' + Found.Name); // only when nothing is in it
      end;
    until not FindNext(Found);
  finally
    FindClose(Found);
  end;
end;

// A file that a version of CutSight can have brought, not one that somebody put there.
function IsPartOfViewer(Path: String): Boolean;
var
  Name: String;
begin
  Name := Lowercase(ExtractFileName(Path));
  Result := (Pos(Aside, Name) > 0) or (Pos('.cutsight-new', Name) > 0) or (Pos('.deps.json', Name) > 0) or (Pos('.runtimeconfig.json', Name) > 0);
  Name := ExtractFileExt(Name);
  Result := Result or (Name = '.dll') or (Name = '.exe') or (Name = '.pdb');
end;

procedure StepAllAside(App: String);
var
  Files: TStringList;
  I: Integer;
begin
  Files := TStringList.Create;
  try
    ListFiles(App + '\viewer', Files);
    for I := 0 to Files.Count - 1 do
      if IsPartOfViewer(Files[I]) and (Pos(Aside, Files[I]) = 0) then
        StepAside(Files[I]);
    if FileExists(App + '\CutSight.dll') then
      StepAside(App + '\CutSight.dll');
  finally
    Files.Free;
  end;
end;

procedure Remember;
begin
  Installed.Add(Lowercase(ExpandConstant(CurrentFileName)));
end;

// Files that this version has no more: of the version before, or of a package copied by hand.
procedure RemoveLeftovers(App: String);
var
  Files: TStringList;
  I: Integer;
begin
  Files := TStringList.Create;
  try
    ListFiles(App + '\viewer', Files);
    for I := 0 to Files.Count - 1 do
      if (Installed.IndexOf(Lowercase(Files[I])) < 0) and IsPartOfViewer(Files[I]) then
      begin
        Log('Left from before: ' + Files[I]);
        DeleteSoon(Files[I]);
      end;
    for I := 0 to SteppedAside.Count - 1 do
      DeleteSoon(Copy(SteppedAside[I], Pos('|', SteppedAside[I]) + 1, MAXINT));
    RemoveEmpty(App + '\viewer');
  finally
    Files.Free;
  end;
end;

// ---- what a double click opens

// Windows keeps the choice of the user above this one, and asks by itself when there is a new program for a file.
procedure OpenWith(Extension: String; CutSight: Boolean);
var
  Key, Now, Old: String;
begin
  Key := 'Software\Classes\' + Extension;
  if not RegQueryStringValue(HKLM, Key, '', Now) then
    Now := '';
  if CutSight and (Now <> ProgramType) then
  begin
    if Now <> '' then
      RegWriteStringValue(HKLM, Key, Before, Now);
    RegWriteStringValue(HKLM, Key, '', ProgramType);
  end
  else if not CutSight then
  begin
    if Now = ProgramType then
    begin
      if RegQueryStringValue(HKLM, Key, Before, Old) then
        RegWriteStringValue(HKLM, Key, '', Old)
      else
        RegDeleteValue(HKLM, Key, '');
    end;
    RegDeleteValue(HKLM, Key, Before);
    RegDeleteKeyIfEmpty(HKLM, Key);
  end;
end;

// ---- the installation

function PrepareToInstall(var NeedsRestart: Boolean): String;
var
  Old: String;
  Code: Integer;
begin
  Result := '';
  if WizardSilent then
    Result := TakePlace; // the page was not shown
  if Result <> '' then
    Exit;
  // Installed in another place before: Notepad++ was moved, or it was without the plugin.
  Old := InstalledFolder;
  if (Old <> '') and (CompareText(Old, ExpandConstant('{app}')) <> 0) and FileExists(Old + '\unins000.exe') then
    if not Exec(Old + '\unins000.exe', '/VERYSILENT /SUPPRESSMSGBOXES /NORESTART', '', SW_HIDE, ewWaitUntilTerminated, Code) or (Code <> 0) then
    begin
      Result := FmtMessage(CustomMessage('OldNotRemoved'), [Old]);
      Exit;
    end;
  if FileExists(ExpandConstant('{app}\CutSight.dll')) then
    PluginBefore := GetSHA256OfFile(ExpandConstant('{app}\CutSight.dll'));
  StepAllAside(ExpandConstant('{app}'));
end;

procedure CurStepChanged(Step: TSetupStep);
begin
  if Step <> ssPostInstall then
    Exit;
  Finished := True;
  RemoveLeftovers(ExpandConstant('{app}'));
  OpenWith('.nc', WizardIsTaskSelected('programs'));
  OpenWith('.tap', WizardIsTaskSelected('programs'));
  OpenWith('.h', WizardIsTaskSelected('heidenhain'));
end;

// /UPDATE comes from the viewer that updates itself.
function GetCustomSetupExitCode: Integer;
begin
  Result := 0;
  if (ExpandConstant('{param:UPDATE|0}') = '1') and ForNotepad then
    if GetSHA256OfFile(ExpandConstant('{app}\CutSight.dll')) <> PluginBefore then
      Result := ExitPluginChanged;
end;

// Not installed after all: the files that stepped aside come back.
procedure DeinitializeSetup;
var
  I, At: Integer;
  Path: String;
begin
  if Finished or (SteppedAside = nil) then
    Exit;
  for I := 0 to SteppedAside.Count - 1 do
  begin
    At := Pos('|', SteppedAside[I]);
    Path := Copy(SteppedAside[I], 1, At - 1);
    if not FileExists(Path) then
      RenameFile(Copy(SteppedAside[I], At + 1, MAXINT), Path);
  end;
end;

// ---- the end of it

function InitializeUninstall: Boolean;
var
  Notepad: String;
begin
  SteppedAside := TStringList.Create;
  Result := True;
  if UninstallSilent then
    Exit;
  Notepad := NotepadOf(ExpandConstant('{app}'));
  if Notepad <> '' then
    Notepad := Notepad + '\notepad++.exe';
  Result := AskToClose(Notepad, ExpandConstant('{app}\viewer\CutSight.exe'));
end;

// The settings of the plugin: in the folder of the user, or in Notepad++ itself for a portable one.
procedure DeletePluginSettings(Config: String);
begin
  DeleteFile(Config + '\CutSight.ini');
  DeleteFile(Config + '\CutSight.xml');
end;

// Whether nothing is left in a folder but what belongs to CutSight.
function IsBeingEmptied(App: String): Boolean;
var
  Files: TStringList;
  I: Integer;
begin
  Result := True;
  Files := TStringList.Create;
  try
    ListFiles(App, Files);
    for I := 0 to Files.Count - 1 do
      if not IsPartOfViewer(Files[I]) and (ExtractFileName(Files[I]) <> 'LICENSE') and (Pos('unins', ExtractFileName(Files[I])) <> 1) then
        Result := False;
  finally
    Files.Free;
  end;
end;

procedure CurUninstallStepChanged(Step: TUninstallStep);
var
  App, Settings, Notepad: String;
  Files: TStringList;
  I: Integer;
begin
  App := ExpandConstant('{app}');
  Settings := ExpandConstant('{userappdata}\CutSight');
  if Step = usUninstall then
  begin
    // /SETTINGS=delete answers the question without asking; a silent one keeps them.
    DeleteSettings := CompareText(ExpandConstant('{param:SETTINGS}'), 'delete') = 0;
    if not DeleteSettings and not UninstallSilent and DirExists(Settings) then
      DeleteSettings := TaskDialogMsgBox(CustomMessage('SettingsTitle'), CustomMessage('SettingsText'), mbConfirmation,
        MB_YESNO, [CustomMessage('SettingsKeep'), CustomMessage('SettingsDelete')], 0) = IDNO;
    EndViewers(App + '\viewer\CutSight.exe');
    if FileExists(App + '\CutSight.dll') then
      StepAside(App + '\CutSight.dll'); // Notepad++ may still be open
    OpenWith('.nc', False);
    OpenWith('.tap', False);
    OpenWith('.h', False);
  end
  else if Step = usPostUninstall then
  begin
    Files := TStringList.Create;
    try
      ListFiles(App, Files);
      for I := 0 to Files.Count - 1 do
        if (Pos(Aside, Files[I]) > 0) or ((Pos(App + '\viewer\', Files[I]) = 1) and IsPartOfViewer(Files[I])) then
        begin
          Log('Still there: ' + Files[I]);
          DeleteSoon(Files[I]);
        end;
    finally
      Files.Free;
    end;
    // A file that a virus scanner still looks at goes a moment after it was deleted, and its folder only then.
    for I := 1 to 20 do
    begin
      RemoveEmpty(App);
      if RemoveDir(App) or not DirExists(App) then
        Break;
      if (I = 1) and not IsBeingEmptied(App) then
        Break; // a file of somebody else is in it
      Sleep(150);
    end;
    if DirExists(App) then
      MoveFileEx(App, 0, DelayUntilReboot); // only if it is empty by then
    DelTree(ExpandConstant('{localappdata}\CutSight\step'), True, True, True); // models read before, made again when needed
    DelTree(ExpandConstant('{localappdata}\CutSight\log'), True, True, True);
    RemoveDir(ExpandConstant('{localappdata}\CutSight'));
    if DeleteSettings then
    begin
      DelTree(Settings, True, True, True);
      DeletePluginSettings(ExpandConstant('{userappdata}\Notepad++\plugins\config'));
      Notepad := NotepadOf(App);
      if Notepad <> '' then
        DeletePluginSettings(Notepad + '\plugins\config');
    end;
  end;
end;
