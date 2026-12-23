// CutSight Notepad++ bridge - G-code syntax colouring (platform independent).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include "GCodeStyler.h"

#include <cstring>

namespace cutsight::gcode {

namespace {

bool IsLetter(char c) { return (c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z'); }
bool IsDigit(char c) { return c >= '0' && c <= '9'; }
char Upper(char c) { return (c >= 'a' && c <= 'z') ? static_cast<char>(c - 'a' + 'A') : c; }

Style GStyle(int number) {
    switch (number) {
        case 0: return GRapid;
        case 1: return GLinear;
        case 2:
        case 3: return GArc;
        case 40:
        case 41:
        case 42:
        case 43:
        case 44:
        case 49: return GCompensation;
        case 28:
        case 30:
        case 53:
        case 91: return GMachine;
        default: return GOther;
    }
}

Style LetterStyle(char letter) {
    switch (letter) {
        case 'M': return MCode;
        case 'X': case 'Y': case 'Z': case 'A': case 'B': case 'C': case 'U': case 'V': case 'W': return Axis;
        case 'I': case 'J': case 'K': case 'R': return ArcCenter;
        case 'F': case 'S': return FeedSpeed;
        case 'T': case 'D': case 'H': return Tool;
        case 'N': return LineNumber;
        case 'O': return Program;
        default: return Parameter;
    }
}

// Q1 = (Q2 + 3) * 2, QC10 = (QC1 | QC2): a Heidenhain formula, where parentheses are not a comment.
bool IsFormula(std::string_view line) {
    const size_t n = line.size();
    size_t i = 0;
    const auto spaces = [&] { while (i < n && (line[i] == ' ' || line[i] == '\t')) ++i; };
    const auto digits = [&] {
        const size_t from = i;
        while (i < n && IsDigit(line[i])) ++i;
        return i > from;
    };
    spaces();
    if (i < n && Upper(line[i]) == 'N') ++i;
    digits();
    spaces();
    if (i >= n || Upper(line[i]) != 'Q') return false;
    ++i;
    if (i < n && Upper(line[i]) == 'C') ++i;
    spaces();
    if (!digits()) return false;
    spaces();
    return i < n && line[i] == '=';
}

}  // namespace

void StyleLine(std::string_view line, char* styles) {
    const size_t n = line.size();
    std::memset(styles, Default, n);

    size_t i = 0;
    while (i < n && (line[i] == ' ' || line[i] == '\t')) ++i;
    if (i < n && line[i] == '%') {
        std::memset(styles + i, Program, n - i);
        return;
    }
    if (i < n && line[i] == '#') {
        // Variable assignment (#100 = #1 * 2): the whole statement, up to a comment.
        size_t end = line.find_first_of("(;", i);
        if (end == std::string_view::npos) end = n;
        size_t last = end;
        while (last > i && (line[last - 1] == ' ' || line[last - 1] == '\t')) --last;
        std::memset(styles + i, Macro, last - i);
        i = end;
    }
    if (i < n && line[i] == '/') {
        styles[i++] = LineNumber;
        while (i < n && IsDigit(line[i])) styles[i++] = LineNumber;  // /1 … /9 skip levels
    }

    const bool formula = IsFormula(line);
    while (i < n) {
        const char c = line[i];

        if (formula && (c == '(' || c == ')')) {
            styles[i++] = Macro;
            continue;
        }
        if (c == '(') {
            size_t end = line.find(')', i + 1);
            end = end == std::string_view::npos ? n : end + 1;
            std::memset(styles + i, Comment, end - i);
            i = end;
            continue;
        }
        if (c == ';') {
            std::memset(styles + i, Comment, n - i);
            return;
        }
        if (c == '#') {
            styles[i++] = Macro;
            while (i < n && IsDigit(line[i])) styles[i++] = Macro;
            continue;
        }
        if (c == '[') {
            int depth = 0;
            while (i < n) {
                if (line[i] == '[') ++depth;
                if (line[i] == ']') --depth;
                styles[i++] = Macro;
                if (depth == 0) break;
            }
            continue;
        }
        if (c == '=') {
            styles[i++] = Macro;
            continue;
        }
        if (IsLetter(c)) {
            // Two or more letters together are a macro keyword (IF, GOTO, WHILE, EQ, SIN...).
            if (i + 1 < n && IsLetter(line[i + 1])) {
                while (i < n && IsLetter(line[i])) styles[i++] = Macro;
                continue;
            }

            const char letter = Upper(c);
            size_t j = i + 1;
            while (j < n && (line[j] == ' ' || line[j] == '\t')) ++j;
            size_t numberStart = j;
            if (j < n && (line[j] == '+' || line[j] == '-')) ++j;
            int integer = 0;
            bool digits = false;
            while (j < n && IsDigit(line[j])) {
                digits = true;
                if (integer < 100000) integer = integer * 10 + (line[j] - '0');
                ++j;
            }
            if (j < n && line[j] == '.') {
                ++j;
                while (j < n && IsDigit(line[j])) {
                    digits = true;
                    ++j;
                }
            }

            bool whole = line.substr(numberStart, j - numberStart).find('.') == std::string_view::npos;  // M30, not M30.1
            Style style = letter == 'G' ? (digits ? GStyle(integer) : GOther)
                : letter == 'M' && digits && whole && (integer <= 2 || integer == 30 || integer == 99) ? MStop
                : LetterStyle(letter);
            if (!digits) j = (numberStart > i + 1) ? i + 1 : numberStart;  // letter alone (X#1, X[..])
            std::memset(styles + i, style, j - i);
            i = j;
            continue;
        }
        ++i;
    }
}

void StyleText(std::string_view text, char* styles) {
    size_t start = 0;
    while (start <= text.size()) {
        size_t end = text.find_first_of("\r\n", start);
        if (end == std::string_view::npos) end = text.size();
        StyleLine(text.substr(start, end - start), styles + start);
        size_t next = end;
        while (next < text.size() && (text[next] == '\r' || text[next] == '\n')) {
            styles[next] = Default;
            if (text[next] == '\n') {
                ++next;
                break;
            }
            ++next;
        }
        if (next == end) break;  // end of text
        start = next;
    }
}

const char* StyleName(int style) {
    static const char* const names[StyleCount] = {
        "Default", "Comment", "G rapid", "G linear", "G arc", "G compensation", "G other", "M code",
        "Axis", "Arc centre", "Feed and speed", "Tool", "Line number", "Program", "Parameter", "Macro",
        "G home and machine", "M stop and end",
    };
    return style >= 0 && style < StyleCount ? names[style] : "";
}

namespace {

// The words of a line outside comments: letter and whole number (G1 → 'G', 1; M06 → 'M', 6).
template <typename F>
void Words(std::string_view line, F&& each) {
    size_t i = 0;
    const size_t n = line.size();
    while (i < n) {
        char c = line[i];
        if (c == ';') return;
        if (c == '(') {
            size_t end = line.find(')', i + 1);
            if (end == std::string_view::npos) return;
            i = end + 1;
            continue;
        }
        if (IsLetter(c) && !(i + 1 < n && IsLetter(line[i + 1])) && !(i > 0 && IsLetter(line[i - 1]))) {
            size_t j = i + 1;
            while (j < n && (line[j] == ' ' || line[j] == '\t')) ++j;
            int value = 0;
            bool digits = false;
            while (j < n && IsDigit(line[j])) {
                digits = true;
                if (value < 100000) value = value * 10 + (line[j] - '0');
                ++j;
            }
            bool fraction = j < n && line[j] == '.' && j + 1 < n && IsDigit(line[j + 1]);
            if (digits && !fraction) each(Upper(c), value);
            i = j > i ? j : i + 1;
            continue;
        }
        ++i;
    }
}

}  // namespace

bool IsToolChange(std::string_view line) {
    bool m6 = false, tool = false, plane = false;
    Words(line, [&](char letter, int value) {
        if (letter == 'M' && value == 6) m6 = true;
        if (letter == 'T') tool = true;
        if (letter == 'G' && value >= 17 && value <= 19) plane = true;
    });
    return m6 || (tool && plane);
}

bool IsProgramEnd(std::string_view line) {
    bool end = false;
    Words(line, [&](char letter, int value) {
        if (letter == 'M' && (value == 2 || value == 30)) end = true;
    });
    return end;
}

}  // namespace cutsight::gcode
