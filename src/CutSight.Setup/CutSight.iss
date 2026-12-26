; The installer of CutSight, made with Inno Setup 6.7 (https://jrsoftware.org/isinfo.php). See README.md in this folder.
;
;   ISCC CutSight.iss /DVersion=0.8.0 /DViewer=<published viewer> /DPlugin=<CutSight.dll> /O<folder>
;
; The files lie as in the ZIPs: CutSight.dll and the folder viewer, in plugins\CutSight of Notepad++; or without
; the plugin in Program Files\CutSight. A folder copied there by hand becomes the installed one.
;
; /DNewWindow: the viewer is the new window (src/CutSight.Desktop), which has its own editor. Not in a release yet; when it is, the texts for it stay
; and those of "only the viewer" go.

#ifndef Version
  #error Version is not given
#endif

[Setup]
AppId=CutSight
AppName=CutSight
AppVersion={#Version}
AppVerName=CutSight {#Version}
AppPublisher=Ovidiu (movidiu64)
AppPublisherURL=https://github.com/movidiu64/CutSight
AppSupportURL=https://github.com/movidiu64/CutSight/issues
AppUpdatesURL=https://github.com/movidiu64/CutSight/releases
AppCopyright=© 2026 Ovidiu (movidiu64)
VersionInfoVersion={#Version}
#ifdef NewWindow
OutputBaseFilename=CutSight-new-window-trial-setup
#else
OutputBaseFilename=CutSight-{#Version}-setup-win-x64
#endif
SetupIconFile=..\CutSight.App\Assets\CutSight.ico
UninstallDisplayIcon={app}\viewer\CutSight.exe
WizardStyle=modern dynamic
; The same pictures when Windows is dark.
WizardSmallImageFile=logo.png
WizardSmallImageFileDynamicDark=logo.png
WizardImageFile=side.png
WizardImageFileDynamicDark=side.png
#ifdef Fast
; To try a change: larger, made in seconds.
Compression=zip/1
#else
Compression=lzma2/max
SolidCompression=yes
#endif
LZMAUseSeparateProcess=yes
; .NET 10 needs Windows 10 1607. The plugin and the viewer are for x64; Windows on ARM runs them too.
MinVersion=10.0.14393
ArchitecturesAllowed=x64compatible
ArchitecturesInstallIn64BitMode=x64compatible
PrivilegesRequired=admin
DefaultDirName={autopf}\CutSight
; The place follows from the page about Notepad++.
DisableDirPage=yes
DisableProgramGroupPage=yes
ShowLanguageDialog=auto
ChangesAssociations=yes
; The older files step aside instead, see StepAside.
CloseApplications=no
RestartApplications=no

[Languages]
Name: "en"; MessagesFile: "compiler:Default.isl"
Name: "ro"; MessagesFile: "Romanian.isl"

[CustomMessages]
#ifdef NewWindow
en.PlaceTitle=CutSight and its editor
en.PlaceText=Where do you want to write the programs?
en.InNotepad=In &Notepad++, with the CutSight plugin
en.OnlyViewer=In CutSight, with its own &editor
en.OnlyViewerNote=The code and the 3D view side by side in one window, without Notepad++: colours for each control, codes explained, find and replace, several programs open. The plugin can be added later: start this installer again.
en.NotFound=Notepad++ (64-bit) was not found on this computer. CutSight does not need it: it has its own editor. If you have a portable Notepad++, show its folder.
en.Not64=This Notepad++ is not the 64-bit (x64) one, and CutSight cannot work in it:%n%n%1%n%nInstall Notepad++ x64, or choose CutSight with its own editor.
en.ReadyViewer=CutSight with its own editor:
ro.PlaceTitle=CutSight și editorul lui
ro.PlaceText=Unde vrei să scrii programele?
ro.InNotepad=În &Notepad++, cu pluginul CutSight
ro.OnlyViewer=În CutSight, cu &editorul lui
ro.OnlyViewerNote=Codul și vederea 3D una lângă alta într-o singură fereastră, fără Notepad++: culori pentru fiecare comandă, coduri explicate, căutare și înlocuire, mai multe programe deschise. Pluginul se poate adăuga mai târziu, pornind din nou instalarea.
ro.NotFound=Notepad++ (64 de biți) nu a fost găsit pe calculator. CutSight nu are nevoie de el: are editorul lui. Dacă ai un Notepad++ portabil, arată dosarul lui.
ro.Not64=Acest Notepad++ nu este cel pe 64 de biți (x64), iar CutSight nu poate lucra în el:%n%n%1%n%nInstalează Notepad++ x64 sau alege CutSight cu editorul lui.
ro.ReadyViewer=CutSight cu editorul lui:
#else
en.PlaceTitle=Notepad++
en.PlaceText=Where do you want to use CutSight?
en.InNotepad=In &Notepad++ (recommended): the code and the 3D view side by side
en.OnlyViewer=Only the &viewer, without Notepad++
en.OnlyViewerNote=Only to look at a program in 3D: the code is not shown and cannot be changed there. For that, Notepad++ is needed. It can be added later: start this installer again.
en.NotFound=Notepad++ (64-bit) was not found on this computer. You can get it from notepad-plus-plus.org and start this installer again, or show its folder if you have a portable one.
en.Not64=This Notepad++ is not the 64-bit (x64) one, and CutSight cannot work in it:%n%n%1%n%nInstall Notepad++ x64, or choose only the viewer.
en.ReadyViewer=Only the viewer:
ro.PlaceTitle=Notepad++
ro.PlaceText=Unde vrei să folosești CutSight?
ro.InNotepad=În &Notepad++ (recomandat): codul și vederea 3D una lângă alta
ro.OnlyViewer=Doar &vizualizatorul, fără Notepad++
ro.OnlyViewerNote=Doar ca să te uiți la un program în 3D: codul nu se vede și nu se poate schimba acolo. Pentru asta trebuie Notepad++. Îl poți adăuga mai târziu, pornind din nou instalarea.
ro.NotFound=Notepad++ (64 de biți) nu a fost găsit pe calculator. Îl poți lua de pe notepad-plus-plus.org și pornești din nou această instalare, sau arăți dosarul lui dacă ai unul portabil.
ro.Not64=Acest Notepad++ nu este cel pe 64 de biți (x64), iar CutSight nu poate lucra în el:%n%n%1%n%nInstalează Notepad++ x64 sau alege doar vizualizatorul.
ro.ReadyViewer=Doar vizualizatorul:
#endif
en.NotepadFolder=The folder of Notepad++:
en.Found=Notepad++ was found here.
en.HandCopy=CutSight is there already. It is replaced by this version; your settings, machines and tools stay.
en.BrowseNotepad=Choose the folder with notepad++.exe
en.NoNotepad=There is no notepad++.exe in this folder:%n%n%1
en.CloseFirst=Save your work, then close:
en.Closed=&Closed, go on
en.Open=Files
en.OpenPrograms=Open .nc and .tap files with CutSight by a double click
en.OpenHeidenhain=Open .h files with CutSight too (Heidenhain; C and C++ use .h as well)
en.ProgramType=NC program
en.StartNotepad=Start Notepad++ (then the CutSight button on its toolbar)
en.StartViewer=Start CutSight
en.ReadyNotepad=Notepad++ with the CutSight plugin:
en.OldNotRemoved=The CutSight installed before could not be removed from:%n%n%1
en.SettingsTitle=Keep your settings?
en.SettingsText=Your machines, tools, templates and options of CutSight. If you keep them, they are there again when you install CutSight later.
en.SettingsKeep=&Keep them
en.SettingsDelete=&Delete them
ro.NotepadFolder=Dosarul Notepad++:
ro.Found=Notepad++ a fost găsit aici.
ro.HandCopy=CutSight este deja acolo. Va fi înlocuit cu această versiune; setările, mașinile și sculele tale rămân.
ro.BrowseNotepad=Alege dosarul în care este notepad++.exe
ro.NoNotepad=În acest dosar nu este notepad++.exe:%n%n%1
ro.CloseFirst=Salvează ce ai de salvat, apoi închide:
ro.Closed=&Am închis, continuă
ro.Open=Fișiere
ro.OpenPrograms=Deschide fișierele .nc și .tap cu CutSight la dublu clic
ro.OpenHeidenhain=Deschide și fișierele .h cu CutSight (Heidenhain; .h folosesc și C / C++)
ro.ProgramType=Program NC
ro.StartNotepad=Pornește Notepad++ (apoi butonul CutSight din bara lui)
ro.StartViewer=Pornește CutSight
ro.ReadyNotepad=Notepad++ cu pluginul CutSight:
ro.OldNotRemoved=CutSight instalat înainte nu a putut fi scos din:%n%n%1
ro.SettingsTitle=Păstrezi setările tale?
ro.SettingsText=Mașinile, sculele, șabloanele și opțiunile CutSight. Dacă le păstrezi, le găsești la loc când instalezi CutSight din nou.
ro.SettingsKeep=&Păstrează-le
ro.SettingsDelete=Ș&terge-le

[Tasks]
Name: "programs"; Description: "{cm:OpenPrograms}"; GroupDescription: "{cm:Open}"; Flags: unchecked
Name: "heidenhain"; Description: "{cm:OpenHeidenhain}"; GroupDescription: "{cm:Open}"; Flags: unchecked

[Dirs]
; Removed when empty, also when they were there before (copied by hand).
Name: "{app}"; Flags: uninsalwaysuninstall
Name: "{app}\viewer"; Flags: uninsalwaysuninstall

[Files]
Source: "{#Viewer}\*"; DestDir: "{app}\viewer"; Flags: ignoreversion recursesubdirs; AfterInstall: Remember
Source: "{#Plugin}"; DestDir: "{app}"; DestName: "CutSight.dll"; Flags: ignoreversion; Check: ForNotepad
Source: "..\..\LICENSE"; DestDir: "{app}"; Flags: ignoreversion

[Icons]
Name: "{autoprograms}\CutSight"; Filename: "{app}\viewer\CutSight.exe"

[Registry]
; CutSight is in "Open with" and in the default apps of Windows. What a double click does: see OpenWith.
Root: HKLM; Subkey: "Software\Classes\CutSight.Program"; ValueType: string; ValueData: "{cm:ProgramType}"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\Classes\CutSight.Program\DefaultIcon"; ValueType: string; ValueData: "{app}\viewer\CutSight.exe,0"
Root: HKLM; Subkey: "Software\Classes\CutSight.Program\shell\open\command"; ValueType: string; ValueData: """{app}\viewer\CutSight.exe"" ""%1"""
Root: HKLM; Subkey: "Software\Classes\.nc\OpenWithProgids"; ValueType: string; ValueName: "CutSight.Program"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKLM; Subkey: "Software\Classes\.tap\OpenWithProgids"; ValueType: string; ValueName: "CutSight.Program"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKLM; Subkey: "Software\Classes\.h\OpenWithProgids"; ValueType: string; ValueName: "CutSight.Program"; Flags: uninsdeletevalue uninsdeletekeyifempty
Root: HKLM; Subkey: "Software\CutSight"; Flags: uninsdeletekey
Root: HKLM; Subkey: "Software\CutSight\Capabilities"; ValueType: string; ValueName: "ApplicationName"; ValueData: "CutSight"
Root: HKLM; Subkey: "Software\CutSight\Capabilities"; ValueType: string; ValueName: "ApplicationDescription"; ValueData: "G-code simulator"
Root: HKLM; Subkey: "Software\CutSight\Capabilities\FileAssociations"; ValueType: string; ValueName: ".nc"; ValueData: "CutSight.Program"
Root: HKLM; Subkey: "Software\CutSight\Capabilities\FileAssociations"; ValueType: string; ValueName: ".tap"; ValueData: "CutSight.Program"
Root: HKLM; Subkey: "Software\CutSight\Capabilities\FileAssociations"; ValueType: string; ValueName: ".h"; ValueData: "CutSight.Program"
Root: HKLM; Subkey: "Software\RegisteredApplications"; ValueType: string; ValueName: "CutSight"; ValueData: "Software\CutSight\Capabilities"; Flags: uninsdeletevalue

[Run]
Filename: "{code:NotepadExe}"; Description: "{cm:StartNotepad}"; Flags: nowait postinstall skipifsilent; Check: ForNotepad
Filename: "{app}\viewer\CutSight.exe"; Description: "{cm:StartViewer}"; Flags: nowait postinstall skipifsilent; Check: not ForNotepad

[Code]
#include "Setup.pas"
