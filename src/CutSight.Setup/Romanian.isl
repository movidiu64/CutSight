; Romanian messages of Inno Setup, changed for CutSight: plainer words, those of the viewer, and the messages that
; newer versions of Inno Setup have. Original: Files/Languages/Unofficial/Romanian.isl of
; https://github.com/jrsoftware/issrc (Inno Setup License, https://jrsoftware.org/files/is/license.txt).
;
; *** Inno Setup version 6.1.0+ Romanian messages ***
; Translator : Alexandru Bogdan Munteanu (muntealb@gmail.com)
;
; To download user-contributed translations of this file, go to:
;   https://jrsoftware.org/files/istrans/
;
; Note: When translating this text, do not add periods (.) to the end of
; messages that didn't have them already, because on those messages Inno
; Setup adds the periods automatically (appending a period would result in
; two periods being displayed).

[LangOptions]
; The following three entries are very important. Be sure to read and
; understand the '[LangOptions] section' topic in the help file.
LanguageName=Rom<00E2>n<0103>
LanguageID=$0418
LanguageCodePage=0
; If the language you are translating to requires special font faces or
; sizes, uncomment any of the following entries and change them accordingly.
;DialogFontName=
;DialogFontSize=8
;WelcomeFontName=Verdana
;WelcomeFontSize=12
;TitleFontName=Arial
;TitleFontSize=29
;CopyrightFontName=Arial
;CopyrightFontSize=8

[Messages]

; *** Application titles
SetupAppTitle=Instalare
SetupWindowTitle=Instalare - %1
UninstallAppTitle=Dezinstalare
UninstallAppFullTitle=Dezinstalare %1

; *** Misc. common
InformationTitle=Informații
ConfirmTitle=Confirmare
ErrorTitle=Eroare

; *** SetupLdr messages
SetupLdrStartupMessage=Va fi instalat programul %1. Vrei să continui?
LdrCannotCreateTemp=Nu pot crea un fișier temporar. Instalarea s-a oprit
LdrCannotExecTemp=Nu pot porni un fișier din dosarul temporar. Instalarea s-a oprit
HelpTextNote=

; *** Startup error messages
LastErrorMessage=%1.%n%nEroarea %2: %3
SetupFileMissing=Fișierul %1 lipsește din dosarul de instalare. Descarcă din nou programul de instalare.
SetupFileCorrupt=Fișierele de instalare sunt stricate. Descarcă din nou programul de instalare.
SetupFileCorruptOrWrongVer=Fișierele de instalare sunt stricate sau nu se potrivesc cu această versiune. Descarcă din nou programul de instalare.
InvalidParameter=Un parametru invalid a fost trecut către linia de comandă:%n%n%1
SetupAlreadyRunning=Instalarea rulează deja.
WindowsVersionNotSupported=Acest program nu suportă versiunea de Windows care rulează pe calculatorul tău.
WindowsServicePackRequired=Acest program necesită %1 Service Pack %2 sau mai nou.
NotOnThisPlatform=Acest program nu va rula pe %1.
OnlyOnThisPlatform=Acest program trebuie să ruleze pe %1.
OnlyOnTheseArchitectures=Acest program poate fi instalat doar pe Windows pentru următoarele procesoare:%n%n%1
WinVersionTooLowError=Acest program necesită %1 versiunea %2 sau mai nouă.
WinVersionTooHighError=Acest program nu poate fi instalat pe %1 versiunea %2 sau mai nouă.
AdminPrivilegesRequired=Pentru instalarea acestui program trebuie drepturi de administrator.
PowerUserPrivilegesRequired=Trebuie să fii logat ca Administrator sau ca Membru al Grupului de Utilizatori Pricepuți ("Power Users") pentru a instala acest program.
SetupAppRunningError=Instalatorul a detectat că %1 rulează în acest moment.%n%nÎnchide toate instanțele programului respectiv, apoi clichează OK pentru a continua sau Anulează pentru a abandona instalarea.
UninstallAppRunningError=Dezinstalatorul a detectat că %1 rulează în acest moment.%n%nÎnchide toate instanțele programului respectiv, apoi clichează OK pentru a continua sau Anulează pentru a abandona dezinstalarea.

; *** Startup questions
PrivilegesRequiredOverrideTitle=Select Modul de Instalare al Instalatorului
PrivilegesRequiredOverrideInstruction=Selectează modul de instalare
PrivilegesRequiredOverrideText1=%1 poate fi instalat pentru toți utilizatorii (necesită calitatea de administrator), sau doar pentru tine.
PrivilegesRequiredOverrideText2=%1 poate fi instalat doar pentru tine, sau pentru toți utilizatorii (necesită calitatea de administrator).
PrivilegesRequiredOverrideAllUsers=Instalează pentru toți utiliz&atorii
PrivilegesRequiredOverrideAllUsersRecommended=Instalează pentru toți utiliz&atorii (recomandat)
PrivilegesRequiredOverrideCurrentUser=Instalează doar pentru &mine
PrivilegesRequiredOverrideCurrentUserRecommended=Instalează doar pentru &mine (recomandat)

; *** Misc. errors
ErrorCreatingDir=Instalatorul nu a putut crea dosarul "%1"
ErrorTooManyFilesInDir=Nu pot crea un fișier în dosarul "%1", pentru că are deja prea multe fișiere

; *** Setup common messages
ExitSetupTitle=Oprești instalarea?
ExitSetupMessage=Instalarea nu este terminată. Dacă o oprești acum, programul nu va fi instalat.%n%nO poți porni din nou altă dată.%n%nOprești instalarea?
AboutSetupMenuItem=&Despre Instalator...
AboutSetupTitle=Despre Instalator
AboutSetupMessage=%1 versiunea %2%n%3%n%n%1 sit:%n%4
AboutSetupNote=
TranslatorNote=

; *** Buttons
ButtonBack=< Îna&poi
ButtonNext=&Continuă >
ButtonInstall=&Instalează
ButtonOK=OK
ButtonCancel=Anulează
ButtonYes=&Da
ButtonYesToAll=Da la &Tot
ButtonNo=&Nu
ButtonNoToAll=N&u la Tot
ButtonFinish=&Gata
ButtonBrowse=&Caută...
ButtonWizardBrowse=&Caută...
ButtonNewFolder=Dosar &nou

; *** "Select Language" dialog messages
SelectLanguageTitle=Limba instalării
SelectLanguageLabel=Alege limba folosită la instalare:

; *** Common wizard text
ClickNext=Apasă Continuă ca să mergi mai departe sau Anulează ca să oprești instalarea.
BeveledLabel=
BrowseDialogTitle=Alege dosarul
BrowseDialogLabel=Alege un dosar din lista de mai jos, apoi apasă OK.
NewFolderName=Dosar Nou

; *** "Welcome" wizard page
WelcomeLabel1=Instalarea [name]
WelcomeLabel2=Programul [name/ver] va fi instalat pe calculator.%n%nEste recomandat să închizi toate celelalte aplicații înainte de a continua.

; *** "Password" wizard page
WizardPassword=Parolă
PasswordLabel1=Această instalare este protejată prin parolă.
PasswordLabel3=Completează parola, apoi apasă Continuă pentru a merge mai departe. Tipul literelor din parolă (Majuscule/minuscule) este luat în considerare.
PasswordEditLabel=&Parolă:
IncorrectPassword=Parola pe care ai introdus-o nu este corectă. Reîncearcă.

; *** "License Agreement" wizard page
WizardLicense=Acord de Licențiere
LicenseLabel=Citește informațiile următoare înainte de a continua, sunt importante.
LicenseLabel3=Citește următorul Acord de Licențiere. Trebuie să accepți termenii acestui acord înainte de a continua instalarea.
LicenseAccepted=&Accept licența
LicenseNotAccepted=&Nu accept licența

; *** "Information" wizard pages
WizardInfoBefore=Informații
InfoBeforeLabel=Citește informațiile următoare înainte de a continua, sunt importante.
InfoBeforeClickLabel=Când ești gata de a trece la Instalare, apasă Continuă.
WizardInfoAfter=Informații
InfoAfterLabel=Citește informațiile următoare înainte de a continua, sunt importante.
InfoAfterClickLabel=Când ești gata de a trece la Instalare, apasă Continuă.

; *** "User Information" wizard page
WizardUserInfo=Informații despre Utilizator
UserInfoDesc=Completează informațiile cerute.
UserInfoName=&Utilizator:
UserInfoOrg=&Organizație:
UserInfoSerial=Număr de &Serie:
UserInfoNameRequired=Trebuie să introduci un nume.

; *** "Select Destination Location" wizard page
WizardSelectDir=Selectarea Locului de Destinație
SelectDirDesc=Unde vrei să instalezi [name]?
SelectDirLabel3=Instalatorul va pune [name] în dosarul specificat mai jos.
SelectDirBrowseLabel=Pentru a avansa cu instalarea, apasă Continuă. Dacă vrei să selectezi un alt dosar, apasă Explorează.
DiskSpaceGBLabel=Este necesar un spațiu liber de stocare de cel puțin [gb] GB.
DiskSpaceMBLabel=Este necesar un spațiu liber de stocare de cel puțin [mb] MB.
CannotInstallToNetworkDrive=Instalatorul nu poate realiza instalarea pe un dispozitiv de rețea.
CannotInstallToUNCPath=Instalatorul nu poate realiza instalarea pe o cale în format UNC.
InvalidPath=Trebuie să introduci o cale completă, inclusiv litera dispozitivului; de exemplu:%n%nC:\APP%n%nsau o cale UNC de forma:%n%n\\server\share
InvalidDrive=Dispozitivul sau partajul UNC pe care l-ai selectat nu există sau nu este accesibil. Selectează altul.
DiskSpaceWarningTitle=Spațiu de Stocare Insuficient
DiskSpaceWarning=Instalarea necesită cel puțin %1 KB de spațiu de stocare liber, dar dispozitivul selectat are doar %2 KB liberi.%n%nVrei să continui oricum?
DirNameTooLong=Numele dosarului sau al căii este prea lung.
InvalidDirName=Numele dosarului nu este valid.
BadDirName32=Numele dosarelor nu pot include unul din următoarele caractere:%n%n%1
DirExistsTitle=Dosarul Există
DirExists=Dosarul:%n%n%1%n%nexistă deja. Vrei totuși să instalezi în acel dosar?
DirDoesntExistTitle=Dosarul Nu Există
DirDoesntExist=Dosarul:%n%n%1%n%nnu există. Vrei ca el să fie creat?

; *** "Select Components" wizard page
WizardSelectComponents=Selectarea Componentelor
SelectComponentsDesc=Care dintre componente trebuie instalate?
SelectComponentsLabel2=Selectează componentele de instalat; deselectează componentele care nu trebuie instalate. Apasă Continuă pentru a merge mai departe.
FullInstallation=Instalare Completă
; if possible don't translate 'Compact' as 'Minimal' (I mean 'Minimal' in your language)
CompactInstallation=Instalare Compactă
CustomInstallation=Instalare Personalizată
NoUninstallWarningTitle=Componentele Există
NoUninstallWarning=Instalatorul a detectat că următoarele componente sunt deja instalate pe calculator:%n%n%1%n%nDeselectarea lor nu le va dezinstala.%n%nVrei să continui oricum?
ComponentSize1=%1 KB
ComponentSize2=%1 MB
ComponentsDiskSpaceGBLabel=Selecția curentă necesită cel puțin [gb] GB spațiu de stocare.
ComponentsDiskSpaceMBLabel=Selecția curentă necesită cel puțin [mb] MB spațiu de stocare.

; *** "Select Additional Tasks" wizard page
WizardSelectTasks=Alte opțiuni
SelectTasksDesc=Ce să mai facă instalarea?
SelectTasksLabel2=Bifează ce vrei, apoi apasă Continuă.

; *** "Select Start Menu Folder" wizard page
WizardSelectProgramGroup=Selectarea Dosarului din Meniul de Start
SelectStartMenuFolderDesc=Unde trebuie să fie plasate scurtăturile programului?
SelectStartMenuFolderLabel3=Scurtăturile vor fi plasate în dosarul specificat mai jos al Meniului de Start.
SelectStartMenuFolderBrowseLabel=Pentru a avansa cu instalarea, apasă Continuă. Dacă vrei să selectezi un alt dosar, apasă Explorează.
MustEnterGroupName=Trebuie să introduci numele dosarului.
GroupNameTooLong=Numele dosarului sau al căii este prea lung.
InvalidGroupName=Numele dosarului nu este valid.
BadGroupName=Numele dosarului nu poate include unul dintre caracterele următoarele:%n%n%1
NoProgramGroupCheck2=Nu crea un &dosar în Meniul de Start

; *** "Ready to Install" wizard page
WizardReady=Gata de instalare
ReadyLabel1=[name] poate fi instalat acum pe calculator.
ReadyLabel2a=Apasă Instalează ca să începi, sau Înapoi dacă vrei să schimbi ceva.
ReadyLabel2b=Apasă Instalează ca să începi.
ReadyMemoUserInfo=Info Utilizator:
ReadyMemoDir=Dosarul:
ReadyMemoType=Tip de Instalare:
ReadyMemoComponents=Componente Selectate:
ReadyMemoGroup=Dosarul Meniului de Start:
ReadyMemoTasks=Alte opțiuni:

; *** TDownloadWizardPage wizard page and DownloadTemporaryFile
ButtonStopDownload=O&prește descărcarea
StopDownload=Sigur vrei să oprești descărcarea?
ErrorDownloadAborted=Descărcare abandonată
ErrorDownloadFailed=Descărcare eșuată: %1 %2
ErrorDownloadSizeFailed=Obținerea mărimii a eșuat: %1 %2
ErrorProgress=Progres nevalid: %1 of %2
ErrorFileSize=Mărimea fișierului nu este corectă: așteptată %1, găsită %2

; *** "Preparing to Install" wizard page
WizardPreparing=Pregătirea instalării
PreparingDesc=Se pregătește instalarea [name] pe calculator.
PreviousInstallNotCompleted=O instalare sau o dezinstalare dinainte nu a fost terminată. Trebuie să repornești calculatorul ca să se termine.%n%nDupă aceea, pornește din nou instalarea [name].
CannotContinue=Instalarea nu poate continua. Apasă Anulează ca să o închizi.
ApplicationsFound=Aplicațiile următoare folosesc fișiere care trebuie actualizate de către Instalator. Este recomandat să permiți Instalatorului să închidă automat aplicațiile respective.
ApplicationsFound2=Aplicațiile următoare folosesc fișiere care trebuie actualizate de către Instalator. Este recomandat să permiți Instalatorului să închidă automat aplicațiile respective. După ce instalarea e terminată, Instalatorul va încerca să repornească aplicațiile.
CloseApplications=Închide &automat aplicațiile
DontCloseApplications=Nu închi&de aplicațiile
ErrorCloseApplications=Instalatorul nu a putut închide automat toate aplicațiile. Înainte de a continua, e recomandat să închizi manual toate aplicațiile care folosesc fișiere ce trebuie actualizate de Instalator.
PrepareToInstallNeedsRestart=Instalatorul trebuie să repornească calculatorul. După repornire, rulează Instalatorul din nou pentru a termina instalarea [name].%n%nVrei să repornești acum?

; *** "Installing" wizard page
WizardInstalling=Se instalează
InstallingLabel=Așteaptă până când [name] este instalat pe calculator.

; *** "Setup Completed" wizard page
FinishedHeadingLabel=[name] este instalat
FinishedLabelNoIcons=[name] a fost instalat pe calculator.
FinishedLabel=[name] a fost instalat pe calculator. Îl găsești în meniul Start.
ClickFinish=Apasă Gata ca să închizi instalarea.
FinishedRestartLabel=Pentru a termina instalarea [name], trebuie repornit calculatorul. Vrei să fie repornit acum?
FinishedRestartMessage=Pentru a termina instalarea [name], trebuie repornit calculatorul.%n%nVrei să fie repornit acum?
ShowReadmeCheck=Da, vreau să văd fișierul README
YesRadio=&Da, repornește calculatorul acum
NoRadio=&Nu, voi reporni eu calculatorul mai târziu
; used for example as 'Run MyProg.exe'
RunEntryExec=Rulează %1
; used for example as 'View Readme.txt'
RunEntryShellExec=Vezi %1

; *** "Setup Needs the Next Disk" stuff
ChangeDiskTitle=Instalatorul Necesită Discul Următor
SelectDiskLabel2=Introdu discul %1 și apasă OK.%n%nDacă fișierele de pe acest disc sunt în alt dosar decât cel de mai jos, scrie calea corectă sau apasă Caută.
PathLabel=&Cale:
FileNotInDir2=Fișierul "%1" nu este în "%2". Introdu discul corect sau alege alt dosar.
SelectDirectoryLabel=Specifică locul discului următor.

; *** Installation phase messages
SetupAborted=Instalarea nu a fost terminată.%n%nRezolvă problema și pornește din nou instalarea.
AbortRetryIgnoreSelectAction=Selectează acțiunea
AbortRetryIgnoreRetry=Încearcă din &nou
AbortRetryIgnoreIgnore=&Treci peste eroare și continuă
AbortRetryIgnoreCancel=Oprește instalarea

; *** Installation status messages
StatusClosingApplications=Închid aplicațiile...
StatusCreateDirs=Creez dosarele...
StatusExtractFiles=Se copiază fișierele...
StatusCreateIcons=Creez scurtăturile...
StatusCreateIniEntries=Creez intrările INI...
StatusCreateRegistryEntries=Creez intrările în registru...
StatusRegisterFiles=Se înregistrează fișierele...
StatusSavingUninstall=Salvez informațiile de dezinstalare...
StatusRunProgram=Finalizez instalarea...
StatusRestartingApplications=Repornesc aplicațiile...
StatusRollback=Se anulează modificările făcute...

; *** Misc. errors
ErrorInternal2=Eroare Internă: %1
ErrorFunctionFailedNoCode=%1 a eșuat
ErrorFunctionFailed=%1 a eșuat; cod %2
ErrorFunctionFailedWithMessage=%1 a eșuat; cod %2.%n%3
ErrorExecutingProgram=Nu pot porni fișierul:%n%1

; *** Registry errors
ErrorRegOpenKey=Eroare la deschiderea cheii de registru:%n%1\%2
ErrorRegCreateKey=Eroare la crearea cheii de registru:%n%1\%2
ErrorRegWriteKey=Eroare la scrierea în cheia de registru:%n%1\%2

; *** INI errors
ErrorIniEntry=Eroare la crearea intrării INI în fișierul "%1".

; *** File copying errors
FileAbortRetryIgnoreSkipNotRecommended=&Sari peste acest fișier (nerecomandat)
FileAbortRetryIgnoreIgnoreNotRecommended=&Treci peste eroare și continuă (nerecomandat)
SourceIsCorrupted=Fișierul sursă este stricat
SourceDoesntExist=Fișierul sursă "%1" nu există
ExistingFileReadOnly2=Fișierul care există deja nu poate fi înlocuit, pentru că poate fi doar citit.
ExistingFileReadOnlyRetry=&Scoate atributul doar-citire și încearcă din nou
ExistingFileReadOnlyKeepExisting=&Păstrează fișierul care există
ErrorReadingExistingDest=A apărut o eroare la citirea fișierului care există deja:
FileExistsSelectAction=Alege ce urmează
FileExists2=Fișierul există deja.
FileExistsOverwriteExisting=&Înlocuiește fișierul care există
FileExistsKeepExisting=&Păstrează fișierul care există
FileExistsOverwriteOrKeepAll=&Fă la fel pentru conflictele următoare
ExistingFileNewerSelectAction=Selectează acțiunea
ExistingFileNewer2=Fișierul care există este mai nou decât cel care se instalează.
ExistingFileNewerOverwriteExisting=&Înlocuiește fișierul care există
ExistingFileNewerKeepExisting=&Păstrează fișierul care există (recomandat)
ExistingFileNewerOverwriteOrKeepAll=&Fă la fel pentru conflictele următoare
ErrorChangingAttr=A apărut o eroare la schimbarea atributelor fișierului care există deja:
ErrorCreatingTemp=A apărut o eroare la crearea fișierului în dosarul de destinație:
ErrorReadingSource=A apărut o eroare la citirea fișierului sursă:
ErrorCopying=A apărut o eroare la copierea fișierului:
ErrorReplacingExistingFile=A apărut o eroare la înlocuirea fișierului care există deja:
ErrorRestartReplace=Repornirea/Înlocuirea a eșuat:
ErrorRenamingTemp=A apărut o eroare la redenumirea unui fișier din dosarul de destinație:
ErrorRegisterServer=Nu pot înregistra DLL/OCX: %1
ErrorRegSvr32Failed=RegSvr32 a eșuat, având codul de ieșire %1
ErrorRegisterTypeLib=Nu pot înregistra biblioteca de tipuri: %1

; *** Uninstall display name markings
; used for example as 'My Program (32-bit)'
UninstallDisplayNameMark=%1 (%2)
; used for example as 'My Program (32-bit, All users)'
UninstallDisplayNameMarks=%1 (%2, %3)
UninstallDisplayNameMark32Bit=32-biți
UninstallDisplayNameMark64Bit=64-biți
UninstallDisplayNameMarkAllUsers=Toți utilizatorii
UninstallDisplayNameMarkCurrentUser=Utilizatorul curent

; *** Post-installation errors
ErrorOpeningReadme=A apărut o eroare la deschiderea fișierului README.
ErrorRestartingComputer=Instalatorul nu a putut reporni calculatorul. Va trebui să-l repornești manual.

; *** Uninstaller messages
UninstallNotFound=Fișierul "%1" nu există. Dezinstalarea nu poate fi făcută.
UninstallOpenError=Fișierul "%1" nu poate fi deschis. Dezinstalarea nu poate fi făcută
UninstallUnsupportedVer=Jurnalul de dezinstalare "%1" are un format pe care această versiune nu îl cunoaște. Dezinstalarea nu poate fi făcută
UninstallUnknownEntry=A fost întîlnită o intrare necunoscută (%1) în jurnalul de dezinstalare
ConfirmUninstall=Sigur vrei să dezinstalezi %1?
UninstallOnlyOnWin64=Această instalare poate fi dezinstalată doar pe un sistem Windows 64-biți.
OnlyAdminCanUninstall=Pentru dezinstalare trebuie drepturi de administrator.
UninstallStatusLabel=Așteaptă până când %1 este scos de pe calculator.
UninstalledAll=%1 a fost dezinstalat.
UninstalledMost=%1 a fost dezinstalat.%n%nUnele fișiere nu au putut fi șterse. Le poți șterge tu.
UninstalledAndNeedsRestart=Pentru a termina dezinstalarea %1, calculatorul trebuie repornit.%n%nVrei să fie repornit acum?
UninstallDataCorrupted=Fișierul "%1" este stricat. Dezinstalarea nu poate fi făcută

; *** Uninstallation phase messages
ConfirmDeleteSharedFileTitle=Ștergi fișierul comun?
ConfirmDeleteSharedFile2=Windows spune că fișierul comun de mai jos nu mai este folosit de alt program. Îl ștergi?%n%nDacă nu ești sigur, alege Nu: rămas pe calculator, nu strică nimic.
SharedFileNameLabel=Numele fișierului:
SharedFileLocationLabel=Loc:
WizardUninstalling=Dezinstalare
StatusUninstalling=Dezinstalez %1...

; *** Shutdown block reasons
ShutdownBlockReasonInstallingApp=Instalez %1.
ShutdownBlockReasonUninstallingApp=Dezinstalez %1.

; The custom messages below aren't used by Setup itself, but if you make
; use of them in your scripts, you'll want to translate them.

; *** Messages newer than the translation above
DownloadingLabel2=Descarc fișierele...
ExtractingLabel=Dezarhivez fișierele...
ButtonStopExtraction=O&prește dezarhivarea
StopExtraction=Sigur vrei să oprești dezarhivarea?
ErrorExtractionAborted=Dezarhivare oprită
ErrorExtractionFailed=Dezarhivarea nu a reușit: %1
ArchiveIncorrectPassword=Parola nu este corectă
ArchiveIsCorrupted=Arhiva este stricată
ArchiveUnsupportedFormat=Formatul arhivei nu este cunoscut
RetryCancelSelectAction=Alege ce urmează
RetryCancelRetry=&Încearcă din nou
RetryCancelCancel=Anulează
StatusDownloadFiles=Descarc fișierele...
SourceVerificationFailed=Verificarea fișierului sursă nu a reușit: %1
VerificationSignatureDoesntExist=Fișierul de semnătură "%1" nu există
VerificationSignatureInvalid=Fișierul de semnătură "%1" nu este valid
VerificationKeyNotFound=Fișierul de semnătură "%1" folosește o cheie necunoscută
VerificationFileNameIncorrect=Numele fișierului nu este corect
VerificationFileTagIncorrect=Eticheta fișierului nu este corectă
VerificationFileSizeIncorrect=Mărimea fișierului nu este corectă
VerificationFileHashIncorrect=Suma de control a fișierului nu este corectă
ErrorDownloading=A apărut o eroare la descărcarea unui fișier:
ErrorExtracting=A apărut o eroare la dezarhivare:

[CustomMessages]

NameAndVersion=%1 versiunea %2
AdditionalIcons=Scurtături suplimentare:
CreateDesktopIcon=Creează o scurtătură pe &Birou ("Desktop")
CreateQuickLaunchIcon=Creează o scurtătură în Bara de &Lansare Rapidă ("Quick Launch")
ProgramOnTheWeb=%1 pe internet
UninstallProgram=Dezinstalează %1
LaunchProgram=Lansează %1
AssocFileExtension=&Deschide fișierele %2 cu %1
AssocingFileExtension=Se leagă %1 de fișierele %2...
AutoStartProgramGroupDescription=Pornire:
AutoStartProgram=Pornește automat %1
AddonHostProgramNotFound=%1 nu poate fi găsit în dosarul selectat.%n%nVrei să continui oricum?
