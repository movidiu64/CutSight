// CutSight Notepad++ bridge - telling a CNC program from another language's file (platform independent).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#pragma once

#include <algorithm>
#include <cctype>
#include <cwctype>
#include <regex>
#include <string>
#include <string_view>

namespace cutsight {

// Extensions of G-code programs that a Notepad++ language claims too: Visual Prolog (.i, the
// Heidenhain ISO programs), Perl (.pm, MAHO / Philips), nncrontab (.spf, Siemens subprograms) and
// C / C++ headers (.h, Heidenhain Klartext).
// Notepad++ opens these in its own language, so they are coloured as G-code only when they read as G-code.
inline bool SharedExtension(std::wstring_view ext) {
    if (!ext.empty() && ext.front() == L'.') ext.remove_prefix(1);
    std::wstring lower;
    for (wchar_t c : ext) lower += static_cast<wchar_t>(std::towlower(c));
    return lower == L"i" || lower == L"pm" || lower == L"spf" || lower == L"h";
}

// Whether the start of a text reads as a CNC program: a Heidenhain ("%name G71") or Philips ("%PM")
// start, a Klartext program ("0 BEGIN PGM"), or at least two of its first lines starting with a G, M or T code (after an N number).
inline bool LooksLikeGCode(std::string_view text) {
    static const std::regex heidenhain(R"(^\s*%\s*\S+\s+G7[01]\b)", std::regex::icase);
    static const std::regex klartext(R"(^\s*(\d+\s+)?BEGIN\s+PGM\b)", std::regex::icase);
    static const std::regex philips(R"(^\s*%\s*PM\b)", std::regex::icase);
    static const std::regex block(R"(^\s*/?\s*(N\d+\s*)?([GM]\d{1,3}(\.\d)?|T\d+)(?![\d.])(\s|$|[A-Z(;]))", std::regex::icase);
    int lines = 0, blocks = 0;
    size_t start = 0;
    while (start < text.size() && lines < 60) {
        size_t end = text.find('\n', start);
        if (end == std::string_view::npos) end = text.size();
        std::string line(text.substr(start, std::min<size_t>(end - start, 200))); // a search through a long line of blanks takes seconds
        if (!line.empty() && line.back() == '\r') line.pop_back();
        start = end + 1;
        if (line.find_first_not_of(" \t") == std::string::npos) continue;
        ++lines;
        if (lines == 1 && (std::regex_search(line, heidenhain) || std::regex_search(line, philips) || std::regex_search(line, klartext))) return true;
        if (std::regex_search(line, block) && ++blocks >= 2) return true;
    }
    return false;
}

// Whether a text may be a CNC program: one line that a program could have is enough, also one that is just being
// written. For documents that no other language claims (plain text, a new document, an extension nobody knows), where a
// program must not be passed over. Text and JSON have none.
inline bool MayBeGCode(std::string_view text) {
    // One comment in front of the block, then: a program start or number, a code or an axis with its value, a macro.
    static const std::regex iso(
        R"(^\s*(\([^)]*\)\s*)?(%\s*(\d.*|PM\b.*|\S+\s+G7[01]\b.*)?$|[O:]\d{1,8}\b|/?\d?\s*N\d+|)"
        R"(/?\d?\s*([A-Z]\s*[-+]?\s*(\d+\.?\d*|\.\d+|#\d+|\[)|T[PN]\s*[-+]?\d+\.?\d*|#\d+\s*=)(?=$|[\s(;*=+\-/#\[]|[A-Z]\s*[-+.#\[]?\s*[\d#\[])|)"
        R"((IF|WHILE)\s*\[|GOTO\s*\d|O<\w+>|QAIC\s*\())", std::regex::icase);
    static const std::regex klartext(
        R"(^\s*(\d+\s+)?(BEGIN\s+PGM|END\s+PGM|BLK\s+FORM|TOOL\s+(CALL|DEF)|CYCL\s+(DEF|CALL)|CALL\s+(LBL|PGM)|LBL\s+["\d]|FN\s*\d+\s*:|)"
        R"((L|C|CC|CR|CT|LN|FL|FC|FLT|FCT)\s+I?[XYZABCR][-+]?[Q\d]|(LP|CP|CTP)\s+I?P[RA]|APPR\s|DEP\s|RND\s+R|CHF\s+\d|PLANE\s|PATTERN\s+DEF|SEL\s+\w|Q[LRS]?\d+\s*=))",
        std::regex::icase);
    static const std::regex setting(R"(^\s*[(;]\s*CUTSIGHT\b)", std::regex::icase);
    int lines = 0;
    size_t start = 0;
    while (start < text.size() && lines < 400) {
        size_t end = text.find('\n', start);
        if (end == std::string_view::npos) end = text.size();
        std::string line(text.substr(start, std::min<size_t>(end - start, 200)));
        if (!line.empty() && line.back() == '\r') line.pop_back();
        start = end + 1;
        if (line.find_first_not_of(" \t") == std::string::npos) continue;
        ++lines;
        if (std::regex_search(line, iso) || std::regex_search(line, klartext) || std::regex_search(line, setting)) return true;
    }
    return false;
}

}  // namespace cutsight
