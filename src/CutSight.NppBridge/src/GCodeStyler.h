// CutSight Notepad++ bridge - G-code syntax colouring (platform independent).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#pragma once

#include <string_view>

namespace cutsight::gcode {

// Style numbers used by the lexer; the names and default colours are in LexerConfig.cpp.
enum Style : char {
    Default = 0,
    Comment = 1,        // ( ... ) and ; ...
    GRapid = 2,         // G0
    GLinear = 3,        // G1
    GArc = 4,           // G2, G3
    GCompensation = 5,  // G40, G41, G42, G43, G44, G49
    GOther = 6,         // every other G-code
    MCode = 7,          // M...
    Axis = 8,           // X Y Z A B C U V W
    ArcCenter = 9,      // I J K R
    FeedSpeed = 10,     // F S
    Tool = 11,          // T D H
    LineNumber = 12,    // N..., block skip "/"
    Program = 13,       // O..., %
    Parameter = 14,     // P Q L E and other addresses
    Macro = 15,         // #100, [ ], =, IF/GOTO/WHILE...
    GMachine = 16,      // G28 G30 G53 G91: home, machine coordinates, incremental (worth a second look)
    MStop = 17,         // M0 M1 M2 M30 M99: stops and ends
    StyleCount = 18,
};

// Writes one style per character of `line` (no line ending) into `styles`.
void StyleLine(std::string_view line, char* styles);

// Styles a block of text that starts at a line start; line endings get Default.
void StyleText(std::string_view text, char* styles);

const char* StyleName(int style);

// A tool change (M6, or a Heidenhain ISO tool call T… G17): where the code folds, one block per tool.
bool IsToolChange(std::string_view line);

// The end of the program (M2, M30): the last tool's block closes there.
bool IsProgramEnd(std::string_view line);

}  // namespace cutsight::gcode
