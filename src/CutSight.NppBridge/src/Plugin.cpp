// CutSight Notepad++ bridge - plugin entry points.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
//
// Sends the active document and the caret line to the CutSight viewer, and moves the caret
// when the viewer asks (a click on a move in the 3D view). See docs/bridge-protocol.md.
//
// By default the viewer runs docked: the plugin registers a Notepad++ panel (right side) and
// starts CutSight.exe with --dock <panel HWND>; the viewer creates its window as a child of
// the panel, and the panel keeps the child sized to its client area. A window of its own is
// started with --notepad: only a viewer started from here is linked to Notepad++.

#include <windows.h>
#include <shellapi.h>

#include <filesystem>
#include <fstream>
#include <iterator>
#include <map>
#include <mutex>
#include "CodeTip.h"
#include "Contrast.h"
#include "GCodeSniff.h"
#include <algorithm>
#include <memory>
#include <set>
#include <string>
#include <vector>

#include "BridgeClient.h"
#include "Docking.h"
#include "GCodeLexer.h"
#include "GCodeStyler.h"
#include "Json.h"
#include "PluginInterface.h"
#include "Texts.h"
#include "dockingResource.h"
#include "resource.h"

#ifndef CUTSIGHT_VERSION
#define CUTSIGHT_VERSION "0.0.0"
#endif
#define CUTSIGHT_WIDE_(x) L##x
#define CUTSIGHT_WIDE(x) CUTSIGHT_WIDE_(x)

namespace {

constexpr wchar_t kPluginName[] = L"CutSight";
constexpr int kProtocolVersion = 1;
constexpr size_t kMaxDocumentBytes = 64u * 1024u * 1024u;
constexpr UINT kSendDelayMs = 300;

constexpr UINT WM_CUTSIGHT_GOTO = WM_APP + 1;
constexpr UINT WM_CUTSIGHT_OPEN = WM_APP + 7;  // lParam: new std::wstring (the path), deleted by the handler
constexpr UINT WM_CUTSIGHT_STATE = WM_APP + 2;
constexpr UINT_PTR kTimerSendDocument = 1;
constexpr ULONGLONG kLaunchGraceMs = 8000;  // a viewer just started needs a moment to connect
constexpr COLORREF kPanelBackground = RGB(0x20, 0x20, 0x20);

enum Command { CmdShowViewer, CmdSendNow, CmdLiveSync, CmdDocked, CmdSeparator, CmdAbout, CmdCount };

HINSTANCE g_module = nullptr;
NppData g_npp{};
FuncItem g_funcs[CmdCount];
HWND g_window = nullptr;  // message-only window: timers and messages from the pipe thread
cutsight::BridgeClient g_bridge;
bool g_liveSync = true;
bool g_docked = true;
bool g_ready = false;
intptr_t g_lastCaretLine = -1;
intptr_t g_firstSelected = -1, g_lastSelected = -1;
HWND g_panel = nullptr;         // client window of the docking panel; the viewer is its child
bool g_panelRegistered = false;
ULONGLONG g_lastLaunch = 0;
HBRUSH g_panelBrush = nullptr;
DockedWidgetData g_dockData{};  // must outlive the registration
toolbarIconsWithDarkMode g_toolbarIcons{};
HMENU g_menuBarPopup = nullptr;  // the "CutSight" menu in Notepad++'s menu bar
int g_gcodeLangType = -1;       // LangType of the "G-code" language, found by name

// ------------------------------------------------------------------ helpers

HWND CurrentScintilla() {
    int which = -1;
    SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTSCINTILLA, 0, reinterpret_cast<LPARAM>(&which));
    if (which == 0) return g_npp._scintillaMainHandle;
    if (which == 1) return g_npp._scintillaSecondHandle;
    return nullptr;
}

std::wstring g_sentPath;    // the file of the document the viewer shows
UINT_PTR g_sentBuffer = 0;  // and its buffer, 0 once it is closed
std::wstring g_openedPath;  // the file opened last from the viewer: sent whatever it looks like

std::string ToUtf8(const std::wstring& text) {
    if (text.empty()) return {};
    int size = WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0, nullptr, nullptr);
    std::string out(static_cast<size_t>(size), '\0');
    WideCharToMultiByte(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), out.data(), size, nullptr, nullptr);
    return out;
}

std::string AnsiToUtf8(const std::string& text) {
    if (text.empty()) return {};
    int size = MultiByteToWideChar(CP_ACP, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring wide(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_ACP, 0, text.data(), static_cast<int>(text.size()), wide.data(), size);
    return ToUtf8(wide);
}

std::wstring CurrentPath() {
    std::vector<wchar_t> buffer(32768, L'\0');
    SendMessageW(g_npp._nppHandle, NPPM_GETFULLCURRENTPATH, buffer.size(), reinterpret_cast<LPARAM>(buffer.data()));
    return buffer.data();
}

std::wstring PipePath() {
    DWORD session = 0;
    ProcessIdToSessionId(GetCurrentProcessId(), &session);
    return L"\\\\.\\pipe\\CutSight.Bridge.v1." + std::to_wstring(session);
}

std::wstring ModuleDirectory() {
    std::vector<wchar_t> buffer(32768, L'\0');
    DWORD length = GetModuleFileNameW(g_module, buffer.data(), static_cast<DWORD>(buffer.size()));
    std::wstring path(buffer.data(), length);
    size_t slash = path.find_last_of(L"\\/");
    return slash == std::wstring::npos ? L"." : path.substr(0, slash);
}

std::wstring ConfigFilePath() {
    std::vector<wchar_t> buffer(32768, L'\0');
    SendMessageW(g_npp._nppHandle, NPPM_GETPLUGINSCONFIGDIR, buffer.size(), reinterpret_cast<LPARAM>(buffer.data()));
    return std::wstring(buffer.data()) + L"\\CutSight.ini";
}

// The language is read each time a text is shown, so a change in the settings of the viewer shows at once
// (in the menu, at the next start of Notepad++).
bool ViewerSpeaksRomanian() {
    std::string settings;
    wchar_t folder[MAX_PATH * 4] = L"";
    DWORD length = GetEnvironmentVariableW(L"APPDATA", folder, static_cast<DWORD>(std::size(folder)));
    if (length > 0 && length < std::size(folder)) {
        std::ifstream file(std::filesystem::path(folder) / L"CutSight" / L"viewer.json", std::ios::binary);
        settings.assign(std::istreambuf_iterator<char>(file), {});
    }
    return cutsight::SpeaksRomanian(settings, PRIMARYLANGID(GetUserDefaultUILanguage()) == LANG_ROMANIAN);
}

// A text of the plugin in the language of the viewer, as UTF-8.
std::string Translated(const char* english) {
    const char* romanian = ViewerSpeaksRomanian() ? cutsight::Romanian(english) : nullptr;
    return romanian ? romanian : english;
}

// The same for windows and menus.
std::wstring Text(const char* english) {
    const std::string text = Translated(english);
    int size = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring wide(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), wide.data(), size);
    return wide;
}

bool FileExists(const std::wstring& path) {
    DWORD attributes = GetFileAttributesW(path.c_str());
    return attributes != INVALID_FILE_ATTRIBUTES && !(attributes & FILE_ATTRIBUTE_DIRECTORY);
}

// Where CutSight.exe may be: CutSight.ini [Viewer] Path=, next to the plugin, or a per-user install.
std::vector<std::wstring> ViewerCandidates() {
    std::vector<std::wstring> candidates;
    wchar_t configured[MAX_PATH * 4] = L"";
    GetPrivateProfileStringW(L"Viewer", L"Path", L"", configured, static_cast<DWORD>(std::size(configured)),
                             ConfigFilePath().c_str());
    if (configured[0]) candidates.emplace_back(configured);
    candidates.push_back(ModuleDirectory() + L"\\viewer\\CutSight.exe");
    wchar_t local[MAX_PATH] = L"";
    if (GetEnvironmentVariableW(L"LOCALAPPDATA", local, MAX_PATH))
        candidates.push_back(std::wstring(local) + L"\\Programs\\CutSight\\CutSight.exe");
    return candidates;
}

// ------------------------------------------------------------------ G-code language

std::wstring PluginConfigDir() {
    std::vector<wchar_t> buffer(32768, L'\0');
    SendMessageW(g_npp._nppHandle, NPPM_GETPLUGINSCONFIGDIR, buffer.size(), reinterpret_cast<LPARAM>(buffer.data()));
    return buffer.data();
}

// Notepad++ reads plugins\Config\CutSight.xml right after setInfo and refuses the whole
// plugin if it is missing, so write the defaults on first start. An existing file is never
// overwritten: Notepad++ saves the user's Style Configurator changes into it.
void EnsureLexerConfig() {
    namespace fs = std::filesystem;
    std::error_code ec;
    fs::path dir = PluginConfigDir();
    if (dir.empty()) return;
    fs::path file = dir / L"CutSight.xml";
    if (fs::exists(file, ec)) {
        // Kept, with the user's colours; only what newer versions add (styles, extensions) is put in.
        std::ifstream in(file, std::ios::binary);
        std::string old((std::istreambuf_iterator<char>(in)), std::istreambuf_iterator<char>());
        in.close();
        std::string upgraded = cutsight::UpgradeLexerConfig(old);
        if (upgraded != old) {
            std::ofstream out(file, std::ios::binary | std::ios::trunc);
            out << upgraded;
        }
        return;
    }
    fs::create_directories(dir, ec);
    std::ofstream out(file, std::ios::binary);
    out << cutsight::LexerConfigXml();
}

int GCodeLangType() {
    if (g_gcodeLangType >= 0) return g_gcodeLangType;
    for (int i = 0; i < 30; ++i) {
        int type = L_EXTERNAL + i;
        auto length = SendMessageW(g_npp._nppHandle, NPPM_GETLANGUAGENAME, type, 0);
        if (length <= 0 || length > 63) continue;
        wchar_t name[64] = L"";
        SendMessageW(g_npp._nppHandle, NPPM_GETLANGUAGENAME, type, reinterpret_cast<LPARAM>(name));
        if (wcscmp(name, cutsight::kGCodeLexerNameW) == 0) return g_gcodeLangType = type;
    }
    return -1;
}

// Buffers with an extension another language claims too, already looked at once.
std::set<UINT_PTR> g_sharedChecked;
// Buffers of "Normal text" that were coloured as G-code once.
std::set<UINT_PTR> g_textColoured;

// The start of the active document, enough to tell a program from something else.
std::string_view StartOfText(size_t bytes) {
    HWND sci = CurrentScintilla();
    if (!sci) return {};
    auto length = std::min(static_cast<size_t>(SendMessageW(sci, SCI_GETLENGTH, 0, 0)), bytes);
    auto data = reinterpret_cast<const char*>(SendMessageW(sci, SCI_GETCHARACTERPOINTER, 0, 0));
    return data ? std::string_view(data, length) : std::string_view();
}

std::wstring CurrentExtension() {
    wchar_t ext[MAX_PATH] = L"";
    SendMessageW(g_npp._nppHandle, NPPM_GETEXTPART, MAX_PATH, reinterpret_cast<LPARAM>(ext));
    return ext;
}

// Colours the active document as G-code when it is still "Normal text" and has a line of a program (one without a
// known extension, O1001 say, or a new one as soon as a block is written), or when Notepad++ opened it in the other language of a shared
// extension (Visual Prolog .i, Perl .pm, nncrontab .spf, C++ .h) and it reads as G-code. That is decided
// once per document, so a language the user picks afterwards is left alone.
void ApplyGCodeLanguage() {
    int current = -1;
    SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTLANGTYPE, 0, reinterpret_cast<LPARAM>(&current));
    int gcode = GCodeLangType();
    if (gcode < 0 || current == gcode) return;
    if (current == L_TEXT) {
        auto text = static_cast<UINT_PTR>(SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTBUFFERID, 0, 0));
        if (!g_textColoured.count(text) && cutsight::MayBeGCode(StartOfText(65536))) {
            g_textColoured.insert(text);
            SendMessageW(g_npp._nppHandle, NPPM_SETCURRENTLANGTYPE, 0, gcode);
        }
        return;
    }
    auto buffer = static_cast<UINT_PTR>(SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTBUFFERID, 0, 0));
    if (!g_sharedChecked.insert(buffer).second) return;
    if (cutsight::SharedExtension(CurrentExtension()) && cutsight::LooksLikeGCode(StartOfText(8192)))
        SendMessageW(g_npp._nppHandle, NPPM_SETCURRENTLANGTYPE, 0, gcode);
}

// Whether the active document is one to show in the viewer. Another file (JSON, a list, notes) opened between the
// programs leaves the simulation as it is. When in doubt it is a program: "Send current document" is there for the rest.
bool IsForViewer() {
    auto buffer = static_cast<UINT_PTR>(SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTBUFFERID, 0, 0));
    if (buffer == g_sentBuffer) return true;  // also while it is emptied and written again
    if (!g_openedPath.empty() && _wcsicmp(CurrentPath().c_str(), g_openedPath.c_str()) == 0) return true;
    int language = -1;
    SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTLANGTYPE, 0, reinterpret_cast<LPARAM>(&language));
    const bool gcode = language >= 0 && language == GCodeLangType();
    const std::wstring ext = CurrentExtension();
    if (gcode && !ext.empty()) return true;
    if (gcode || language == L_TEXT || cutsight::SharedExtension(ext)) return cutsight::MayBeGCode(StartOfText(65536));
    return cutsight::LooksLikeGCode(StartOfText(8192));
}

// Only the Notepad++ UI thread touches Scintilla. Use an extra view to erase
// markers in an inactive document without switching tabs or moving a caret.
constexpr UINT WM_CUTSIGHT_DIAGNOSTICS = WM_APP + 8;
int g_markerBase = -1;
HWND g_cleanupView = nullptr;
HWND g_tipView = nullptr;
long long g_revision = 0;
long long g_sentRevision = 0;
struct MarkedDocument {
    LPARAM document = 0;
    std::map<intptr_t, std::string> messages;
};
std::map<UINT_PTR, MarkedDocument> g_marked;
std::map<UINT_PTR, std::map<std::string, std::string>> g_codes;  // per document: code -> what it does there
std::map<HWND, LRESULT> g_oldDwell;

UINT_PTR CurrentBuffer() {
    return static_cast<UINT_PTR>(SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTBUFFERID, 0, 0));
}

void CancelTip() {
    if (g_tipView) SendMessageW(g_tipView, SCI_CALLTIPCANCEL, 0, 0);
    g_tipView = nullptr;
}

void ClearDocument(UINT_PTR id) {
    auto it = g_marked.find(id);
    if (it == g_marked.end()) return;
    auto doc = it->second.document;
    g_marked.erase(it);
    if (!doc) return;
    SendMessageW(g_cleanupView, SCI_SETDOCPOINTER, 0, doc);
    SendMessageW(g_cleanupView, SCI_MARKERDELETEALL, g_markerBase, 0);
    SendMessageW(g_cleanupView, SCI_MARKERDELETEALL, g_markerBase + 1, 0);
    SendMessageW(g_cleanupView, SCI_SETDOCPOINTER, 0, 0);
    SendMessageW(g_cleanupView, SCI_RELEASEDOCUMENT, 0, doc);
}

// The operation the tool or the caret is in: a bar in the operation's colour in the margin of its lines.
// Only the lines in view are marked, as they come into view: an operation can have a million.
constexpr UINT WM_CUTSIGHT_OPERATION = WM_APP + 10;
struct ShownOperation {
    UINT_PTR buffer = 0;
    LPARAM document = 0;
    cutsight::json::Operation operation;
};
std::optional<ShownOperation> g_operation;

void ClearOperation() {
    if (!g_operation) return;
    auto doc = g_operation->document;
    g_operation.reset();
    SendMessageW(g_cleanupView, SCI_SETDOCPOINTER, 0, doc);
    SendMessageW(g_cleanupView, SCI_MARKERDELETEALL, g_markerBase + 2, 0);
    SendMessageW(g_cleanupView, SCI_SETDOCPOINTER, 0, 0);
    SendMessageW(g_cleanupView, SCI_RELEASEDOCUMENT, 0, doc);
}

void MarkOperationInView() {
    HWND sci = CurrentScintilla();
    // Not while the text is newer than what the viewer has seen: its line numbers may be off.
    if (!g_operation || !sci || !g_sentRevision || g_operation->buffer != CurrentBuffer()) return;
    auto top = SendMessageW(sci, SCI_GETFIRSTVISIBLELINE, 0, 0);
    auto from = SendMessageW(sci, SCI_DOCLINEFROMVISIBLE, top, 0);
    auto to = SendMessageW(sci, SCI_DOCLINEFROMVISIBLE, top + SendMessageW(sci, SCI_LINESONSCREEN, 0, 0) + 1, 0);
    auto first = std::max(from, static_cast<LRESULT>(g_operation->operation.first));
    auto last = std::min({to, static_cast<LRESULT>(g_operation->operation.last), SendMessageW(sci, SCI_GETLINECOUNT, 0, 0) - 1});
    for (auto line = first; line <= last; ++line)
        if (!(SendMessageW(sci, SCI_MARKERGET, line, 0) & (LRESULT{1} << (g_markerBase + 2))))
            SendMessageW(sci, SCI_MARKERADD, line, g_markerBase + 2);
}

void SetOperation(const cutsight::json::Operation& operation) {
    HWND sci = CurrentScintilla();
    if (!sci || g_markerBase < 0 || !g_cleanupView || !g_bridge.IsConnected() || !g_sentRevision ||
        operation.revision != g_sentRevision || operation.path != ToUtf8(CurrentPath())) return;
    ClearOperation();
    if (operation.first < 0) return;
    ShownOperation shown{CurrentBuffer(), static_cast<LPARAM>(SendMessageW(sci, SCI_GETDOCPOINTER, 0, 0)), operation};
    SendMessageW(sci, SCI_ADDREFDOCUMENT, 0, shown.document);
    auto colour = RGB((operation.colour >> 16) & 255, (operation.colour >> 8) & 255, operation.colour & 255);
    for (HWND view : {g_npp._scintillaMainHandle, g_npp._scintillaSecondHandle}) {
        if (!view) continue;
        SendMessageW(view, SCI_MARKERSETFORE, g_markerBase + 2, colour);
        SendMessageW(view, SCI_MARKERSETBACK, g_markerBase + 2, colour);
    }
    g_operation = std::move(shown);
    MarkOperationInView();
}

void StopMarkers() {
    CancelTip();
    ClearOperation();
    g_sentRevision = 0;
    while (!g_marked.empty()) ClearDocument(g_marked.begin()->first);
    for (auto [view, dwell] : g_oldDwell)
        if (SendMessageW(view, SCI_GETMOUSEDWELLTIME, 0, 0) == 450)
            SendMessageW(view, SCI_SETMOUSEDWELLTIME, dwell, 0);
    g_oldDwell.clear();
}

void StartMarkers() {
    if (!g_cleanupView)
        g_cleanupView = reinterpret_cast<HWND>(SendMessageW(g_npp._nppHandle, NPPM_CREATESCINTILLAHANDLE, 0, 0));
    // Never guess marker numbers. If allocation fails, still provide hover text.
    if (g_markerBase < 0 && g_cleanupView) {
        int base = -1;
        if (SendMessageW(g_npp._nppHandle, NPPM_ALLOCATEMARKER, 3, reinterpret_cast<LPARAM>(&base)))
            g_markerBase = base;
    }
    for (HWND sci : {g_npp._scintillaMainHandle, g_npp._scintillaSecondHandle}) {
        if (!sci) continue;
        g_oldDwell.emplace(sci, SendMessageW(sci, SCI_GETMOUSEDWELLTIME, 0, 0));
        SendMessageW(sci, SCI_SETMOUSEDWELLTIME, 450, 0);
        if (g_markerBase < 0) continue;
        SendMessageW(sci, SCI_MARKERDEFINE, g_markerBase, SC_MARK_CIRCLE);
        SendMessageW(sci, SCI_MARKERSETBACK, g_markerBase, RGB(240, 76, 80));
        SendMessageW(sci, SCI_MARKERDEFINE, g_markerBase + 1, SC_MARK_SHORTARROW);
        SendMessageW(sci, SCI_MARKERSETBACK, g_markerBase + 1, RGB(255, 184, 42));
        SendMessageW(sci, SCI_MARKERDEFINE, g_markerBase + 2, SC_MARK_LEFTRECT);
        auto mask = SendMessageW(sci, SCI_GETMARGINMASKN, 1, 0);
        SendMessageW(sci, SCI_SETMARGINMASKN, 1, mask | (7u << g_markerBase));
    }
}

bool IsProgram() {
    int language = -1;
    SendMessageW(g_npp._nppHandle, NPPM_GETCURRENTLANGTYPE, 0, reinterpret_cast<LPARAM>(&language));
    return language >= 0 && language == GCodeLangType();
}

// A G-code style the theme left unreadable (white on white after switching to a light theme,
// a style without a colour of its own) is drawn in the theme's text colour instead. Only the
// view changes; the colours in the Style Configurator stay as they are.
void FixStyleContrast() {
    if (!g_ready || !IsProgram()) return;
    if (HWND sci = CurrentScintilla()) {
        auto themeFore = static_cast<cutsight::Colour>(SendMessageW(sci, SCI_STYLEGETFORE, STYLE_DEFAULT, 0));
        for (int style = 0; style <= cutsight::gcode::MStop; ++style) {
            auto fore = static_cast<cutsight::Colour>(SendMessageW(sci, SCI_STYLEGETFORE, style, 0));
            auto back = static_cast<cutsight::Colour>(SendMessageW(sci, SCI_STYLEGETBACK, style, 0));
            auto readable = cutsight::ReadableFore(fore, back, themeFore);
            if (readable != fore) SendMessageW(sci, SCI_STYLESETFORE, style, readable);
        }
    }
}

void SetDiagnostics(const cutsight::json::Diagnostics& report) {
    HWND sci = CurrentScintilla();
    if (!sci || !g_bridge.IsConnected() || !IsProgram() || !g_sentRevision ||
        (report.revision && report.revision != g_sentRevision) || report.path != ToUtf8(CurrentPath())) return;
    auto id = CurrentBuffer();
    CancelTip();
    ClearDocument(id);
    if (!report.codes.empty()) g_codes[id] = report.codes;
    if (report.items.empty()) return;
    auto& marked = g_marked[id];
    if (g_markerBase >= 0) {
        marked.document = SendMessageW(sci, SCI_GETDOCPOINTER, 0, 0);
        SendMessageW(sci, SCI_ADDREFDOCUMENT, 0, marked.document);
    }
    auto count = SendMessageW(sci, SCI_GETLINECOUNT, 0, 0);
    std::map<intptr_t, int> symbols;
    for (auto& item : report.items) {
        if (item.line < 0 || item.line >= count) continue;
        auto line = static_cast<intptr_t>(item.line);
        auto& text = marked.messages[line];
        if (!text.empty()) text += "\n";
        text += item.severity + ": " + item.message;
        if (item.severity == "error") symbols[line] = g_markerBase;
        else if (item.severity == "warning") symbols.emplace(line, g_markerBase + 1);
    }
    if (marked.document)
        for (auto [line, symbol] : symbols) SendMessageW(sci, SCI_MARKERADD, line, symbol);
}

void ShowTip(HWND sci, intptr_t pos, int x, int y) {
    if (!g_bridge.IsConnected() || sci != CurrentScintilla() || !IsProgram() ||
        SendMessageW(sci, SCI_CALLTIPACTIVE, 0, 0)) return;
    // Over the margins there is no position: there the tip is about the line.
    bool margin = pos < 0;
    if (margin) {
        LRESULT margins = 0;
        for (WPARAM k = 0; k < 5; ++k) margins += SendMessageW(sci, SCI_GETMARGINWIDTHN, k, 0);
        if (x < 0 || x >= margins || y < 0) return;
        pos = SendMessageW(sci, SCI_POSITIONFROMPOINT, static_cast<WPARAM>(margins), y);
        pos = SendMessageW(sci, SCI_POSITIONFROMLINE, SendMessageW(sci, SCI_LINEFROMPOSITION, pos, 0), 0);
    }
    auto line = SendMessageW(sci, SCI_LINEFROMPOSITION, pos, 0);
    auto start = SendMessageW(sci, SCI_POSITIONFROMLINE, line, 0);
    auto length = SendMessageW(sci, SCI_LINELENGTH, line, 0);
    std::string tip;
    auto doc = g_marked.find(CurrentBuffer());
    if (doc != g_marked.end()) {
        auto row = doc->second.messages.find(line);
        if (row != doc->second.messages.end()) tip = row->second;
    }
    if (margin && g_operation && g_sentRevision && g_operation->buffer == CurrentBuffer() &&
        line >= g_operation->operation.first && line <= g_operation->operation.last) {
        if (!tip.empty()) tip += "\n";
        tip += g_operation->operation.text;
    }
    if (!margin && length > 0 && length <= 65536 && pos >= start) {
        std::string text(static_cast<size_t>(length) + 1, '\0');
        SendMessageW(sci, SCI_GETLINE, line, reinterpret_cast<LPARAM>(text.data()));
        // What the code does on the program's control (sent by the viewer), else the short Fanuc list.
        std::string code = cutsight::CodeAt(text, static_cast<size_t>(pos - start));
        std::string info;
        if (auto setting = cutsight::SettingTip(text, static_cast<size_t>(pos - start))) {
            info = Translated(setting);
        } else if (!code.empty()) {
            auto known = g_codes.find(CurrentBuffer());
            if (known != g_codes.end()) {
                // The viewer knows this program's control: a code it has no entry for gets no tip, rather
                // than the Fanuc meaning (G98 is a label on Heidenhain).
                auto entry = known->second.find(code);
                if (entry != known->second.end()) info = code + " - " + entry->second;
            } else if (auto fallback = cutsight::CodeTip(code)) {
                info = Translated(fallback);
            }
        }
        if (!info.empty()) {
            if (!tip.empty()) tip += "\n";
            tip += info;
        }
    }
    if (tip.empty()) return;
    if (SendMessageW(sci, SCI_GETCODEPAGE, 0, 0) != SC_CP_UTF8) {
        int n = MultiByteToWideChar(CP_UTF8, 0, tip.c_str(), -1, nullptr, 0);
        std::wstring wide(static_cast<size_t>(n), L'\0');
        MultiByteToWideChar(CP_UTF8, 0, tip.c_str(), -1, wide.data(), n);
        cutsight::LettersForAnsi(wide);
        n = WideCharToMultiByte(CP_ACP, 0, wide.c_str(), -1, nullptr, 0, nullptr, nullptr);
        tip.resize(static_cast<size_t>(n));
        WideCharToMultiByte(CP_ACP, 0, wide.c_str(), -1, tip.data(), n, nullptr, nullptr);
    }
    SendMessageW(sci, SCI_CALLTIPSHOW, pos, reinterpret_cast<LPARAM>(tip.c_str()));
    g_tipView = sci;
}

std::mutex g_reportLock;
std::optional<cutsight::json::Diagnostics> g_report;
std::optional<cutsight::json::Operation> g_newOperation;  // under g_reportLock too: only the last one counts

constexpr UINT WM_CUTSIGHT_EDIT = WM_APP + 9;  // lParam: new cutsight::json::Edit, deleted by the handler
bool g_editing = false;  // our own edit: its many changes count as one

// ------------------------------------------------------------------ sending

void SendCaret(bool force) {
    if (!force && (!g_liveSync || CurrentBuffer() != g_sentBuffer)) return;  // the lines of another document mean nothing there
    HWND sci = CurrentScintilla();
    if (!sci || !g_bridge.IsConnected()) return;
    auto start = SendMessageW(sci, SCI_GETSELECTIONSTART, 0, 0);
    auto end = SendMessageW(sci, SCI_GETSELECTIONEND, 0, 0);
    if (end > start) {
        auto first = SendMessageW(sci, SCI_LINEFROMPOSITION, start, 0);
        auto last = SendMessageW(sci, SCI_LINEFROMPOSITION, end - 1, 0);
        if (last > first) {
            if (!force && first == g_firstSelected && last == g_lastSelected) return;
            g_firstSelected = first;
            g_lastSelected = last;
            g_lastCaretLine = -1;
            g_bridge.Send(cutsight::json::Selection(first, last));
            return;
        }
    }
    g_firstSelected = g_lastSelected = -1;
    auto pos = SendMessageW(sci, SCI_GETCURRENTPOS, 0, 0);
    intptr_t line = static_cast<intptr_t>(SendMessageW(sci, SCI_LINEFROMPOSITION, pos, 0));
    if (line == g_lastCaretLine && !force) return;
    g_lastCaretLine = line;
    g_bridge.Send(cutsight::json::Caret(line));
}

// force: asked for by the user, whatever the document is.
void SendDocument(bool force = false) {
    HWND sci = CurrentScintilla();
    if (!sci || !g_bridge.IsConnected()) return;
    ApplyGCodeLanguage();
    if (!force && !IsForViewer()) return;

    std::string path = ToUtf8(CurrentPath());
    auto tooLarge = [&] {
        g_sentRevision = 0;
        g_sentPath = CurrentPath();
        g_sentBuffer = CurrentBuffer();
        ClearDocument(CurrentBuffer());
        g_bridge.Send(cutsight::json::OversizedDocument(path));
    };
    auto length = static_cast<size_t>(SendMessageW(sci, SCI_GETLENGTH, 0, 0));
    if (length > kMaxDocumentBytes) {
        tooLarge();
        return;
    }

    std::string message;
    try {
        // Direct pointer to Scintilla's buffer: no copy semantics to get wrong, valid until the next edit.
        auto data = reinterpret_cast<const char*>(SendMessageW(sci, SCI_GETCHARACTERPOINTER, 0, 0));
        std::string text = data ? std::string(data, length) : std::string();
        if (SendMessageW(sci, SCI_GETCODEPAGE, 0, 0) != SC_CP_UTF8) text = AnsiToUtf8(text);
        // An ANSI file can grow in UTF-8: the limit holds for what is actually sent.
        if (text.size() > kMaxDocumentBytes) {
            tooLarge();
            return;
        }
        message = cutsight::json::Document(path, text, g_revision + 1);
    } catch (const std::bad_alloc&) {
        tooLarge();  // out of memory for the copies: tell the viewer instead of taking Notepad++ down
        return;
    }

    g_sentRevision = ++g_revision;
    g_sentPath = CurrentPath();
    g_sentBuffer = CurrentBuffer();
    g_bridge.Send(message);
    SendCaret(true);
}

void ScheduleDocument(UINT delayMs) {
    if (g_window && g_bridge.IsConnected()) SetTimer(g_window, kTimerSendDocument, delayMs, nullptr);
}

// follow: the caret goes along with the simulation. That does not take the user back from another document.
void GoToLine(intptr_t line, bool follow) {
    // The viewer shows the document sent last: go there in that file, not in whatever tab is in front.
    if (!g_sentPath.empty() && _wcsicmp(CurrentPath().c_str(), g_sentPath.c_str()) != 0 &&
        (follow || !SendMessageW(g_npp._nppHandle, NPPM_SWITCHTOFILE, 0, reinterpret_cast<LPARAM>(g_sentPath.c_str()))))
        return;  // or that file is closed now
    HWND sci = CurrentScintilla();
    if (!sci || line < 0 || line >= SendMessageW(sci, SCI_GETLINECOUNT, 0, 0)) return;
    const auto target = static_cast<WPARAM>(line);
    // Expand a folded target without forcing a scroll policy on every playback step.
    if (!SendMessageW(sci, SCI_GETLINEVISIBLE, target, 0))
        SendMessageW(sci, SCI_ENSUREVISIBLE, target, 0);
    const auto first = SendMessageW(sci, SCI_GETFIRSTVISIBLELINE, 0, 0);
    const auto row = SendMessageW(sci, SCI_VISIBLEFROMDOCLINE, target, 0);
    const auto page = SendMessageW(sci, SCI_LINESONSCREEN, 0, 0);
    g_firstSelected = g_lastSelected = -1;
    g_lastCaretLine = line;  // do not echo the move back to the viewer
    SendMessageW(sci, SCI_GOTOLINE, target, 0);
    if (row >= first && row < first + page && SendMessageW(sci, SCI_GETFIRSTVISIBLELINE, 0, 0) != first)
        SendMessageW(sci, SCI_SETFIRSTVISIBLELINE, static_cast<WPARAM>(first), 0);
}

// Every character of a text has a place in the code page of an ANSI document.
bool FitsAnsi(const std::string& text) {
    if (text.empty()) return true;
    int size = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring wide(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), wide.data(), size);
    if (GetACP() == CP_UTF8) return true;
    BOOL lost = FALSE;
    return WideCharToMultiByte(CP_ACP, WC_NO_BEST_FIT_CHARS, wide.data(), size, nullptr, 0, nullptr, &lost) > 0 && !lost;
}

std::string Utf8ToAnsi(const std::string& text) {
    if (text.empty()) return {};
    int size = MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), nullptr, 0);
    std::wstring wide(static_cast<size_t>(size), L'\0');
    MultiByteToWideChar(CP_UTF8, 0, text.data(), static_cast<int>(text.size()), wide.data(), size);
    size = WideCharToMultiByte(CP_ACP, 0, wide.data(), static_cast<int>(wide.size()), nullptr, 0, nullptr, nullptr);
    std::string out(static_cast<size_t>(size), '\0');
    WideCharToMultiByte(CP_ACP, 0, wide.data(), static_cast<int>(wide.size()), out.data(), size, nullptr, nullptr);
    return out;
}

// Puts the lines the viewer's editing tools changed into the document, as one step to undo. Only into the
// document they were made for, as it was then.
void ApplyEdit(const cutsight::json::Edit& edit) {
    HWND sci = CurrentScintilla();
    if (edit.answer) {
        const char* why = "";
        if (!sci || edit.path != ToUtf8(CurrentPath())) why = "front";
        else if (!g_sentRevision || edit.revision != g_sentRevision ||
                 (!edit.lines.empty() && edit.lines.back().first >= SendMessageW(sci, SCI_GETLINECOUNT, 0, 0))) why = "changed";
        else if (SendMessageW(sci, SCI_GETREADONLY, 0, 0)) why = "readonly";
        else if (SendMessageW(sci, SCI_GETCODEPAGE, 0, 0) != SC_CP_UTF8 &&
                 !std::all_of(edit.lines.begin(), edit.lines.end(), [](const auto& l) { return !l.second || FitsAnsi(*l.second); })) why = "characters";
        if (*why) {
            g_bridge.Send(cutsight::json::Edited(edit.revision, why));
            return;
        }
    }
    std::wstring problem;
    if (!sci || edit.path != ToUtf8(CurrentPath()) || !g_sentRevision || edit.revision != g_sentRevision ||
        (!edit.lines.empty() && edit.lines.back().first >= SendMessageW(sci, SCI_GETLINECOUNT, 0, 0)))
        problem = Text("The program has changed since the preview was made, or another one is in front. Nothing was edited.");
    else if (SendMessageW(sci, SCI_GETREADONLY, 0, 0))
        problem = Text("This file is read-only in Notepad++. Nothing was edited.");
    if (!problem.empty()) {
        MessageBoxW(g_npp._nppHandle, problem.c_str(), kPluginName, MB_OK | MB_ICONINFORMATION);
        return;
    }
    const bool utf8 = SendMessageW(sci, SCI_GETCODEPAGE, 0, 0) == SC_CP_UTF8;
    g_editing = true;
    SendMessageW(sci, SCI_BEGINUNDOACTION, 0, 0);
    const auto eolMode = SendMessageW(sci, SCI_GETEOLMODE, 0, 0);
    const std::string eol = eolMode == SC_EOL_LF ? "\n" : eolMode == SC_EOL_CR ? "\r" : "\r\n";
    // From the last one up: a line that is added or taken away moves those under it.
    for (auto change = edit.lines.rbegin(); change != edit.lines.rend(); ++change) {
        const auto& [line, text] = *change;
        std::string bytes;
        if (text) {
            for (const char c : utf8 ? *text : Utf8ToAnsi(*text)) {
                if (c == '\r') bytes += eol;
                else bytes += c;
            }
        }
        const auto start = SendMessageW(sci, SCI_POSITIONFROMLINE, static_cast<WPARAM>(line), 0);
        const auto end = !text && line + 1 < SendMessageW(sci, SCI_GETLINECOUNT, 0, 0)
            ? SendMessageW(sci, SCI_POSITIONFROMLINE, static_cast<WPARAM>(line + 1), 0)
            : SendMessageW(sci, SCI_GETLINEENDPOSITION, static_cast<WPARAM>(line), 0);
        SendMessageW(sci, SCI_SETTARGETSTART, static_cast<WPARAM>(start), 0);
        SendMessageW(sci, SCI_SETTARGETEND, static_cast<WPARAM>(end), 0);
        SendMessageW(sci, SCI_REPLACETARGET, bytes.size(), reinterpret_cast<LPARAM>(bytes.data()));
    }
    SendMessageW(sci, SCI_ENDUNDOACTION, 0, 0);
    g_editing = false;
    CancelTip();
    ClearDocument(CurrentBuffer());
    SendDocument(true);  // also with live sync off: the viewer asked for it
    if (edit.answer) g_bridge.Send(cutsight::json::Edited(edit.revision, ""));
}

// ------------------------------------------------------------------ message window

LRESULT CALLBACK PanelProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam);
bool RecentlyLaunched();

LRESULT CALLBACK WindowProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam) {
    switch (message) {
        case WM_TIMER:
            if (wParam == kTimerSendDocument) {
                KillTimer(hwnd, kTimerSendDocument);
                SendDocument();
            }
            return 0;
        case WM_CUTSIGHT_GOTO:
            GoToLine(static_cast<intptr_t>(wParam), lParam != 0);
            return 0;
        case WM_CUTSIGHT_OPEN: {
            std::unique_ptr<std::wstring> path(reinterpret_cast<std::wstring*>(lParam));
            g_openedPath = *path;
            SendMessageW(g_npp._nppHandle, NPPM_DOOPEN, 0, reinterpret_cast<LPARAM>(path->c_str()));
            if (g_liveSync) ScheduleDocument(50);  // it may have been in front already, not sent
            return 0;
        }
        case WM_CUTSIGHT_EDIT: {
            std::unique_ptr<cutsight::json::Edit> edit(reinterpret_cast<cutsight::json::Edit*>(lParam));
            ApplyEdit(*edit);
            return 0;
        }
        case WM_CUTSIGHT_DIAGNOSTICS: {
            std::optional<cutsight::json::Diagnostics> report;
            {
                std::lock_guard<std::mutex> lock(g_reportLock);
                report.swap(g_report);
            }
            if (report) SetDiagnostics(*report);
            return 0;
        }
        case WM_CUTSIGHT_OPERATION: {
            std::optional<cutsight::json::Operation> operation;
            {
                std::lock_guard<std::mutex> lock(g_reportLock);
                operation.swap(g_newOperation);
            }
            if (operation) SetOperation(*operation);
            return 0;
        }
        case WM_CUTSIGHT_STATE:
            if (wParam) {
                StartMarkers();
                ApplyGCodeLanguage();
                g_bridge.Send(cutsight::json::Hello(kProtocolVersion));
                g_lastCaretLine = -1;
                SendDocument();
            }
            else StopMarkers();
            return 0;
        default:
            return DefWindowProcW(hwnd, message, wParam, lParam);
    }
}

void CreateMessageWindow() {
    WNDCLASSEXW wc{};
    wc.cbSize = sizeof wc;
    wc.lpfnWndProc = WindowProc;
    wc.hInstance = g_module;
    wc.lpszClassName = L"CutSightBridgeWindow";
    RegisterClassExW(&wc);
    g_window = CreateWindowExW(0, wc.lpszClassName, L"", 0, 0, 0, 0, 0, HWND_MESSAGE, nullptr, g_module, nullptr);

    g_panelBrush = CreateSolidBrush(kPanelBackground);
    WNDCLASSEXW panel{};
    panel.cbSize = sizeof panel;
    panel.lpfnWndProc = PanelProc;
    panel.hInstance = g_module;
    panel.hCursor = LoadCursorW(nullptr, IDC_ARROW);
    panel.hbrBackground = g_panelBrush;
    panel.lpszClassName = L"CutSightPanel";
    RegisterClassExW(&panel);
}

void StartBridge() {
    g_bridge.Start(
        PipePath(),
        [](const std::string& line) {
            auto type = cutsight::json::GetString(line, "type");
            if (type == std::string("goto")) {
                if (auto target = cutsight::json::GetInteger(line, "line"); target && *target >= 0)
                    PostMessageW(g_window, WM_CUTSIGHT_GOTO, static_cast<WPARAM>(*target), cutsight::json::GetTrue(line, "follow"));
            } else if (type == std::string("diagnostics")) {
                if (auto report = cutsight::json::ReadDiagnostics(line)) {
                    std::lock_guard<std::mutex> lock(g_reportLock);
                    g_report = std::move(report);
                    PostMessageW(g_window, WM_CUTSIGHT_DIAGNOSTICS, 0, 0);
                }
            } else if (type == std::string("operation")) {
                if (auto operation = cutsight::json::ReadOperation(line)) {
                    std::lock_guard<std::mutex> lock(g_reportLock);
                    g_newOperation = std::move(operation);
                    PostMessageW(g_window, WM_CUTSIGHT_OPERATION, 0, 0);
                }
            } else if (type == std::string("edit")) {
                if (auto edit = cutsight::json::ReadEdit(line)) {
                    auto* message = new cutsight::json::Edit(std::move(*edit));
                    if (!PostMessageW(g_window, WM_CUTSIGHT_EDIT, 0, reinterpret_cast<LPARAM>(message))) delete message;
                }
            } else if (type == std::string("open")) {
                // A file opened in the viewer (Open, or dropped on it): open it here too, to see the code.
                if (auto path = cutsight::json::GetString(line, "path"); path && !path->empty()) {
                    int size = MultiByteToWideChar(CP_UTF8, 0, path->data(), static_cast<int>(path->size()), nullptr, 0);
                    auto* wide = new std::wstring(static_cast<size_t>(size), L'\0');
                    MultiByteToWideChar(CP_UTF8, 0, path->data(), static_cast<int>(path->size()), wide->data(), size);
                    if (!PostMessageW(g_window, WM_CUTSIGHT_OPEN, 0, reinterpret_cast<LPARAM>(wide))) delete wide;
                }
            }
        },
        [](bool connected) { PostMessageW(g_window, WM_CUTSIGHT_STATE, connected ? 1 : 0, 0); });
}

// ------------------------------------------------------------------ docking panel

HWND ViewerChild() { return g_panel ? GetWindow(g_panel, GW_CHILD) : nullptr; }

// The viewer lives in another process: resize it asynchronously so a busy viewer never blocks Notepad++.
void FitViewerToPanel() {
    HWND child = ViewerChild();
    if (!child) return;
    RECT rc{};
    GetClientRect(g_panel, &rc);
    SetWindowPos(child, nullptr, 0, 0, rc.right - rc.left, rc.bottom - rc.top,
                 SWP_NOZORDER | SWP_NOACTIVATE | SWP_ASYNCWINDOWPOS);
}

// Notepad++'s docking container paints its own area without leaving out child windows, and
// a window of another process is not told to repaint afterwards. Ask the viewer to repaint
// (asynchronously: a busy viewer must never block Notepad++).
void RepaintViewer() {
    if (HWND child = ViewerChild()) RedrawWindow(child, nullptr, nullptr, RDW_INVALIDATE | RDW_ALLCHILDREN);
}

// A check mark on a command, in the Plugins menu and in the CutSight menu of the menu bar. Notepad++
// only finds the first item with the command ID (the Plugins one), so the copy is set here too.
void SetCheck(int cmd, bool checked) {
    SendMessageW(g_npp._nppHandle, NPPM_SETMENUITEMCHECK, g_funcs[cmd]._cmdID, checked);
    g_funcs[cmd]._init2Check = checked;
    if (g_menuBarPopup)
        CheckMenuItem(g_menuBarPopup, static_cast<UINT>(g_funcs[cmd]._cmdID), MF_BYCOMMAND | (checked ? MF_CHECKED : MF_UNCHECKED));
}

void SetShowChecked(bool checked) { SetCheck(CmdShowViewer, checked); }

LRESULT CALLBACK PanelProc(HWND hwnd, UINT message, WPARAM wParam, LPARAM lParam) {
    switch (message) {
        case WM_SIZE:
            FitViewerToPanel();
            RepaintViewer();
            return 0;
        case WM_SHOWWINDOW:
            if (wParam) RepaintViewer();
            return DefWindowProcW(hwnd, message, wParam, lParam);
        case WM_PARENTNOTIFY:
            if (LOWORD(wParam) == WM_CREATE) FitViewerToPanel();
            if (LOWORD(wParam) == WM_DESTROY) InvalidateRect(hwnd, nullptr, TRUE);  // the viewer is gone: say so
            return 0;
        case WM_ERASEBKGND: {
            RECT rc{};
            GetClientRect(hwnd, &rc);
            FillRect(reinterpret_cast<HDC>(wParam), &rc, g_panelBrush);
            return 1;
        }
        case WM_PAINT: {
            PAINTSTRUCT ps{};
            HDC dc = BeginPaint(hwnd, &ps);
            if (!ViewerChild()) {
                RECT rc{};
                GetClientRect(hwnd, &rc);
                SetBkMode(dc, TRANSPARENT);
                SetTextColor(dc, RGB(0xA0, 0xA0, 0xA0));
                const std::wstring text = RecentlyLaunched() ? Text("Starting the CutSight viewer…")
                                                             : Text("The CutSight viewer is not running: click CutSight to start it.");
                DrawTextW(dc, text.c_str(), -1, &rc, DT_CENTER | DT_VCENTER | DT_SINGLELINE);
            }
            EndPaint(hwnd, &ps);
            RepaintViewer();
            return 0;
        }
        case WM_NOTIFY: {
            auto header = reinterpret_cast<NMHDR*>(lParam);
            if (header && LOWORD(header->code) == DMN_CLOSE) SetShowChecked(false);
            if (header && (LOWORD(header->code) == DMN_SWITCHIN || LOWORD(header->code) == DMN_DOCK ||
                           LOWORD(header->code) == DMN_FLOAT))
                RepaintViewer();
            return 0;
        }
        default:
            return DefWindowProcW(hwnd, message, wParam, lParam);
    }
}

// Creates and registers the docking panel the first time; true when it was registered just now
// (Notepad++ shows a panel as soon as it is registered).
bool EnsurePanel() {
    if (!g_panel) {
        g_panel = CreateWindowExW(0, L"CutSightPanel", kPluginName, WS_CHILD | WS_CLIPCHILDREN, 0, 0, 0, 0,
                                  g_npp._nppHandle, nullptr, g_module, nullptr);
    }
    if (g_panel && !g_panelRegistered) {
        g_dockData.hClient = g_panel;
        g_dockData.pszName = kPluginName;
        g_dockData.dlgID = CmdShowViewer;
        g_dockData.uMask = DWS_DF_CONT_RIGHT;
        g_dockData.pszModuleName = L"CutSight.dll";
        SendMessageW(g_npp._nppHandle, NPPM_DMMREGASDCKDLG, 0, reinterpret_cast<LPARAM>(&g_dockData));
        g_panelRegistered = true;
        return true;
    }
    return false;
}

// Notepad++ gives a panel on the right 200 pixels, in which nothing of the viewer can be read. The first time it gets almost
// half of the window, by the message that Notepad++'s own splitter sends when it is pulled; after that the width is the user's,
// and Notepad++ keeps it.
void WidenPanelOnce() {
    if (GetPrivateProfileIntW(L"Viewer", L"Widened", 0, ConfigFilePath().c_str())) return;
    HWND npp = g_npp._nppHandle, container = g_panel;
    while (container && GetAncestor(container, GA_PARENT) != npp) container = GetAncestor(container, GA_PARENT);
    HWND manager = FindWindowExW(npp, nullptr, L"dockingManager", nullptr);
    RECT panel{}, window{};
    if (!container || !manager || !IsWindowVisible(container) || !GetWindowRect(container, &panel) || !GetClientRect(npp, &window))
        return;  // floating, or a Notepad++ that does this in another way

    UINT dpi = GetDpiForWindow(npp);
    int width = panel.right - panel.left, wanted = window.right * 45 / 100;
    if (width < MulDiv(360, dpi ? static_cast<int>(dpi) : 96, 96) && width < wanted) {
        HWND splitter = nullptr;
        while ((splitter = FindWindowExW(npp, splitter, L"wedockspliter", nullptr)) != nullptr) {
            RECT edge{};
            if (IsWindowVisible(splitter) && GetWindowRect(splitter, &edge) && abs(edge.right - panel.left) <= 2) break;
        }
        if (!splitter) return;
        SendMessageW(manager, DMM_MOVE_SPLITTER, static_cast<WPARAM>(wanted - width), reinterpret_cast<LPARAM>(splitter));
    }
    WritePrivateProfileStringW(L"Viewer", L"Widened", L"1", ConfigFilePath().c_str());
}

// Starts CutSight.exe with the given arguments; returns false (after telling the user) if it is not found.
bool LaunchViewer(const std::wstring& arguments) {
    for (const auto& candidate : ViewerCandidates()) {
        if (!FileExists(candidate)) continue;
        size_t slash = candidate.find_last_of(L"\\/");
        std::wstring dir = slash == std::wstring::npos ? L"." : candidate.substr(0, slash);
        auto result = reinterpret_cast<INT_PTR>(ShellExecuteW(g_npp._nppHandle, L"open", candidate.c_str(),
                                                              arguments.empty() ? nullptr : arguments.c_str(),
                                                              dir.c_str(), SW_SHOWNORMAL));
        if (result > 32) {
            g_lastLaunch = GetTickCount64();
            return true;  // the bridge connects by itself within a second
        }
    }

    std::wstring text = Text("CutSight.exe was not found. Looked in:") + L"\n\n";
    for (const auto& candidate : ViewerCandidates()) text += L"  " + candidate + L"\n";
    text += L"\n" + Text("Copy the viewer folder next to the plugin, or set its path in") + L"\n" + ConfigFilePath() +
            L"\n\n[Viewer]\nPath=C:\\...\\CutSight.exe";
    MessageBoxW(g_npp._nppHandle, text.c_str(), kPluginName, MB_OK | MB_ICONINFORMATION);
    return false;
}

bool RecentlyLaunched() { return g_lastLaunch != 0 && GetTickCount64() - g_lastLaunch < kLaunchGraceMs; }

// ------------------------------------------------------------------ menu commands

void ShowViewer() {
    ApplyGCodeLanguage();
    // A viewer already running in its own window keeps it: a second, docked one could not connect.
    if (g_docked && g_bridge.IsConnected() && !ViewerChild()) {
        SendDocument();
        return;
    }
    if (g_docked) {
        bool justRegistered = EnsurePanel();
        if (!g_panel) return;
        // The menu item and the toolbar button toggle the panel. On the first click the panel is
        // visible only because registering it showed it: that click opens, it does not close.
        // A shown panel whose viewer is gone (closed or crashed) is not closed by the click: the viewer starts again.
        bool viewerThere = ViewerChild() || RecentlyLaunched();
        if (!justRegistered && IsWindowVisible(g_panel) && viewerThere) {
            SendMessageW(g_npp._nppHandle, NPPM_DMMHIDE, 0, reinterpret_cast<LPARAM>(g_panel));
            SetShowChecked(false);
            return;
        }
        SendMessageW(g_npp._nppHandle, NPPM_DMMSHOW, 0, reinterpret_cast<LPARAM>(g_panel));
        SetShowChecked(true);
        WidenPanelOnce();
        if (ViewerChild() || RecentlyLaunched()) {
            FitViewerToPanel();
            if (g_bridge.IsConnected()) SendDocument();
            return;
        }
        if (!LaunchViewer(L"--dock " + std::to_wstring(reinterpret_cast<UINT_PTR>(g_panel)))) {
            // No viewer to start: no empty panel left saying it is starting.
            SendMessageW(g_npp._nppHandle, NPPM_DMMHIDE, 0, reinterpret_cast<LPARAM>(g_panel));
            SetShowChecked(false);
        }
        InvalidateRect(g_panel, nullptr, TRUE);
        return;
    }

    if (g_bridge.IsConnected()) {
        SendDocument();
        return;
    }
    if (!RecentlyLaunched()) LaunchViewer(L"--notepad");
}

void ToggleDocked() {
    g_docked = !g_docked;
    SetCheck(CmdDocked, g_docked);
    WritePrivateProfileStringW(L"Viewer", L"Docked", g_docked ? L"1" : L"0", ConfigFilePath().c_str());

    // Switching to a separate window: close the docked viewer and its panel; the next "Show" opens a window.
    if (!g_docked && g_panel) {
        if (HWND child = ViewerChild()) PostMessageW(child, WM_CLOSE, 0, 0);
        SendMessageW(g_npp._nppHandle, NPPM_DMMHIDE, 0, reinterpret_cast<LPARAM>(g_panel));
        SetShowChecked(false);
    } else if (g_docked && g_bridge.IsConnected() && !ViewerChild()) {
        MessageBoxW(g_npp._nppHandle,
                    Text("Close the CutSight window; the CutSight button will then open it docked next to the text.").c_str(),
                    kPluginName, MB_OK | MB_ICONINFORMATION);
    }
}

void SendNow() {
    if (!g_bridge.IsConnected()) {
        MessageBoxW(g_npp._nppHandle, Text("The CutSight viewer is not running. Open it with the CutSight button first.").c_str(),
                    kPluginName, MB_OK | MB_ICONINFORMATION);
        return;
    }
    SendDocument(true);
}

void ToggleLiveSync() {
    g_liveSync = !g_liveSync;
    SetCheck(CmdLiveSync, g_liveSync);
    WritePrivateProfileStringW(L"Bridge", L"LiveSync", g_liveSync ? L"1" : L"0", ConfigFilePath().c_str());
    if (g_liveSync) SendDocument();
}

void About() {
    std::wstring text = L"CutSight " CUTSIGHT_WIDE(CUTSIGHT_VERSION) L"\n\n" +
                        Text("G-code simulator for 3-axis milling and 2/4-axis wire EDM.\n"
                             "This plugin links Notepad++ to the CutSight viewer.\n\n"
                             "Free software under the GNU GPL v3.") +
                        L"\nhttps://github.com/movidiu64/CutSight";
    MessageBoxW(g_npp._nppHandle, text.c_str(), kPluginName, MB_OK | MB_ICONINFORMATION);
}

// ------------------------------------------------------------------ toolbar and menu bar

HBITMAP BitmapFromIcon(HICON icon, int size) {
    // The classic toolbar takes a bitmap whose RGB(192,192,192) pixels are transparent.
    HDC screen = GetDC(nullptr);
    HDC dc = CreateCompatibleDC(screen);
    HBITMAP bitmap = CreateCompatibleBitmap(screen, size, size);
    HGDIOBJ old = SelectObject(dc, bitmap);
    RECT rc{0, 0, size, size};
    HBRUSH mask = CreateSolidBrush(RGB(192, 192, 192));
    FillRect(dc, &rc, mask);
    DeleteObject(mask);
    DrawIconEx(dc, 0, 0, icon, size, size, 0, nullptr, DI_NORMAL);
    SelectObject(dc, old);
    DeleteDC(dc);
    ReleaseDC(nullptr, screen);
    return bitmap;
}

void AddToolbarButton() {
    UINT dpi = GetDpiForWindow(g_npp._nppHandle);
    int size = MulDiv(32, dpi ? static_cast<int>(dpi) : 96, 96);  // Notepad++ scales down for small icons
    auto load = [size](int id) {
        return static_cast<HICON>(LoadImageW(g_module, MAKEINTRESOURCEW(id), IMAGE_ICON, size, size, 0));
    };
    g_toolbarIcons.hToolbarIcon = load(IDI_TOOLBAR_LIGHT);
    g_toolbarIcons.hToolbarIconDarkMode = load(IDI_TOOLBAR_DARK);
    auto small = static_cast<HICON>(LoadImageW(g_module, MAKEINTRESOURCEW(IDI_TOOLBAR_LIGHT), IMAGE_ICON, 16, 16, 0));
    g_toolbarIcons.hToolbarBmp = BitmapFromIcon(small, 16);
    DestroyIcon(small);
    SendMessageW(g_npp._nppHandle, NPPM_ADDTOOLBARICON_FORDARKMODE, g_funcs[CmdShowViewer]._cmdID,
                 reinterpret_cast<LPARAM>(&g_toolbarIcons));
}

// A "CutSight" menu next to "Plugins", with the same commands (same command IDs, so Notepad++
// runs them and keeps the check marks in step). [Menu] MenuBar=0 in CutSight.ini turns it off.
void AddMenuBarMenu() {
    if (!GetPrivateProfileIntW(L"Menu", L"MenuBar", 1, ConfigFilePath().c_str())) return;
    auto mainMenu = reinterpret_cast<HMENU>(SendMessageW(g_npp._nppHandle, NPPM_GETMENUHANDLE, NPPMAINMENU, 0));
    auto pluginsMenu = reinterpret_cast<HMENU>(SendMessageW(g_npp._nppHandle, NPPM_GETMENUHANDLE, NPPPLUGINMENU, 0));
    if (!mainMenu) return;

    g_menuBarPopup = CreatePopupMenu();
    for (int i = 0; i < CmdCount; ++i) {
        if (!g_funcs[i]._pFunc) {
            AppendMenuW(g_menuBarPopup, MF_SEPARATOR, 0, nullptr);
            continue;
        }
        UINT flags = MF_STRING | (g_funcs[i]._init2Check ? MF_CHECKED : MF_UNCHECKED);
        AppendMenuW(g_menuBarPopup, flags, static_cast<UINT_PTR>(g_funcs[i]._cmdID), g_funcs[i]._itemName);
    }

    int count = GetMenuItemCount(mainMenu);
    int position = count;  // default: at the end
    for (int i = 0; i < count; ++i) {
        if (pluginsMenu && GetSubMenu(mainMenu, i) == pluginsMenu) {
            position = i + 1;
            break;
        }
    }
    InsertMenuW(mainMenu, static_cast<UINT>(position), MF_BYPOSITION | MF_POPUP | MF_STRING,
                reinterpret_cast<UINT_PTR>(g_menuBarPopup), L"&CutSight");
    DrawMenuBar(g_npp._nppHandle);
}

void SetItem(Command cmd, const std::wstring& name, PFUNCPLUGINCMD func, bool checked = false) {
    wcsncpy_s(g_funcs[cmd]._itemName, name.c_str(), _TRUNCATE);
    g_funcs[cmd]._pFunc = func;
    g_funcs[cmd]._init2Check = checked;
    g_funcs[cmd]._pShKey = nullptr;
}

}  // namespace

// ------------------------------------------------------------------ exports

BOOL APIENTRY DllMain(HINSTANCE module, DWORD reason, LPVOID) {
    if (reason == DLL_PROCESS_ATTACH) {
        g_module = module;
        DisableThreadLibraryCalls(module);
    }
    return TRUE;
}

extern "C" __declspec(dllexport) void setInfo(NppData data) {
    g_npp = data;
    EnsureLexerConfig();
    g_liveSync = GetPrivateProfileIntW(L"Bridge", L"LiveSync", 1, ConfigFilePath().c_str()) != 0;
    g_docked = GetPrivateProfileIntW(L"Viewer", L"Docked", 1, ConfigFilePath().c_str()) != 0;
    SetItem(CmdShowViewer, Text("CutSight viewer"), ShowViewer);
    SetItem(CmdSendNow, Text("Send current document"), SendNow);
    SetItem(CmdLiveSync, Text("Live sync"), ToggleLiveSync, g_liveSync);
    SetItem(CmdDocked, Text("Dock viewer next to the text"), ToggleDocked, g_docked);
    SetItem(CmdSeparator, L"", nullptr);
    SetItem(CmdAbout, Text("About CutSight"), About);
    CreateMessageWindow();
}

extern "C" __declspec(dllexport) const wchar_t* getName() { return kPluginName; }

extern "C" __declspec(dllexport) FuncItem* getFuncsArray(int* count) {
    *count = CmdCount;
    return g_funcs;
}

extern "C" __declspec(dllexport) void beNotified(SCNotification* notification) {
    switch (notification->nmhdr.code) {
        case NPPN_TBMODIFICATION:
            AddToolbarButton();
            break;
        case NPPN_READY:
            g_ready = true;
            AddMenuBarMenu();
            if (g_panel) SetShowChecked(IsWindowVisible(g_panel) != FALSE);
            StartBridge();
            FixStyleContrast();
            break;
        case NPPN_SHUTDOWN:
            if (HWND child = ViewerChild()) PostMessageW(child, WM_CLOSE, 0, 0);
            g_bridge.Stop();
            StopMarkers();
            if (g_window) DestroyWindow(g_window);
            g_window = nullptr;
            break;
        case NPPN_FILEBEFORECLOSE:
            ClearDocument(notification->nmhdr.idFrom);
            if (g_operation && g_operation->buffer == notification->nmhdr.idFrom) ClearOperation();
            g_codes.erase(notification->nmhdr.idFrom);
            break;
        case NPPN_FILECLOSED:
            // Notepad++ gives the id to a later document again.
            g_sharedChecked.erase(notification->nmhdr.idFrom);
            g_textColoured.erase(notification->nmhdr.idFrom);
            if (g_sentBuffer == notification->nmhdr.idFrom) g_sentBuffer = 0;
            break;
        case SCN_DWELLSTART:
            if (g_ready) ShowTip(reinterpret_cast<HWND>(notification->nmhdr.hwndFrom), notification->position,
                                 notification->x, notification->y);
            break;
        case SCN_DWELLEND:
            if (notification->nmhdr.hwndFrom == g_tipView) CancelTip();
            break;
        case NPPN_LANGCHANGED:
        case NPPN_WORDSTYLESUPDATED:
        case NPPN_DARKMODECHANGED:
            FixStyleContrast();
            break;
        case NPPN_BUFFERACTIVATED:
            CancelTip();
            ClearOperation();
            g_sentRevision = 0;
            if (g_ready && g_bridge.IsConnected()) ApplyGCodeLanguage();
            FixStyleContrast();
            if (g_ready && g_liveSync) ScheduleDocument(50);
            break;
        case SCN_MODIFIED:
            if (g_editing) break;
            if (g_ready && (notification->modificationType & (SC_MOD_INSERTTEXT | SC_MOD_DELETETEXT)) &&
                notification->nmhdr.hwndFrom == CurrentScintilla()) {
                g_sentRevision = 0;
                CancelTip();
                ClearDocument(CurrentBuffer());
            }
            if (g_ready && g_liveSync && (notification->modificationType & (SC_MOD_INSERTTEXT | SC_MOD_DELETETEXT)) &&
                notification->nmhdr.hwndFrom == CurrentScintilla())
                ScheduleDocument(kSendDelayMs);
            break;
        case SCN_UPDATEUI:
            if (g_ready && (notification->updated & SC_UPDATE_SELECTION) &&
                notification->nmhdr.hwndFrom == CurrentScintilla())
                SendCaret(false);
            if (g_operation && (notification->updated & (SC_UPDATE_V_SCROLL | SC_UPDATE_CONTENT))) MarkOperationInView();
            break;
        default:
            break;
    }
}

extern "C" __declspec(dllexport) LRESULT messageProc(UINT, WPARAM, LPARAM) { return TRUE; }

extern "C" __declspec(dllexport) BOOL isUnicode() { return TRUE; }
