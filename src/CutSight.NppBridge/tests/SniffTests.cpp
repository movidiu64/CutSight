// CutSight Notepad++ bridge - tests for telling a CNC program from another language's file.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include <chrono>
#include <cstdio>

#include "GCodeSniff.h"

using namespace cutsight;

static int failures = 0;
#define CHECK(condition)                                                     \
    do {                                                                     \
        if (!(condition)) {                                                  \
            std::fprintf(stderr, "line %d: %s\n", __LINE__, #condition);     \
            ++failures;                                                      \
        }                                                                    \
    } while (0)

int main() {
    CHECK(SharedExtension(L"i"));
    CHECK(SharedExtension(L".I"));
    CHECK(SharedExtension(L".pm"));
    CHECK(SharedExtension(L".SPF"));
    CHECK(SharedExtension(L".H"));
    CHECK(!SharedExtension(L".nc"));
    CHECK(!SharedExtension(L".pro"));
    CHECK(!SharedExtension(L""));

    // Heidenhain ISO, MAHO / Philips and plain ISO programs.
    CHECK(LooksLikeGCode("%01 G71\r\n; NAME\r\nN10 G30 G17 X-120 Y-80 Z-30\r\n"));
    CHECK(LooksLikeGCode("%PM\nN9000\nN1 G17 T1 M6\n"));
    CHECK(LooksLikeGCode("(PART)\nG90 G54\nG0 X10. Y5.\n"));
    CHECK(LooksLikeGCode("N10 G0 G90\nN13 M6 T1\n"));
    CHECK(LooksLikeGCode("; comment\nN0G92X0Y0\nN0G42\n"));
    CHECK(LooksLikeGCode("/M12\nM2\n"));

    CHECK(LooksLikeGCode("0 BEGIN PGM PART MM\r\n1 L X+10 R0 FMAX\r\n"));
    CHECK(LooksLikeGCode("BEGIN PGM PART INCH\n"));

    // Visual Prolog, Perl, crontab, a C header.
    CHECK(!LooksLikeGCode("#pragma once\n#include <string>\n// BEGIN PGM\nint G1(int x);\nstruct M3 { int T1; };\n"));
    CHECK(!LooksLikeGCode("% Copyright\ninterface myInterface\n  open core\npredicates\n  run : ().\nend interface myInterface\n"));
    CHECK(!LooksLikeGCode("package Foo::Bar;\nuse strict;\nuse warnings;\nsub new { my $class = shift; }\n1;\n"));
    CHECK(!LooksLikeGCode("# m h dom mon dow command\n0 5 * * 1 tar -zcf /var/backups/home.tgz /home/\n"));
    CHECK(!LooksLikeGCode(""));
    CHECK(!LooksLikeGCode("Generic text\nwith a G1 inside a line\n"));

    // A long line of blanks does not hold up the editor.
    auto begin = std::chrono::steady_clock::now();
    CHECK(!LooksLikeGCode(std::string(20000, ' ') + "x\nplain text\n"));
    CHECK(!MayBeGCode(std::string(20000, ' ') + "x\nplain text\n"));
    CHECK(std::chrono::steady_clock::now() - begin < std::chrono::seconds(1));

    // One line is enough where no other language claims the document.
    for (const char* program : {"G0 X0", "g90", "N10", "O1001", "%", "%01 G71", "X10. Y-5", "(NAME)\nT1 M6", "(PART 2) G54 G90\n", "/M8",
                                "#100 = 5", "IF [#1 EQ 2] GOTO 10", "C001 = 001 002 003;", "H001 = +000000.200000;", "TP 20.0;", "G54;", "G01X-1.5F6",
                                "o<pocket> sub", "12 L X+10 Y+5 R0 F200", "L IX+3", "3 CYCL DEF 200 DRILLING", "Q1 = +5", "0 BEGIN PGM A MM",
                                "LBL 1", "TOOL CALL 3 Z S2000", "; note\n\n\nM30", "(CUTSIGHT STOCK D60 L40)"})
        if (!MayBeGCode(program)) {
            std::fprintf(stderr, "passed over: %s\n", program);
            ++failures;
        }
    for (const char* other : {"", "\n\n", "dsaas\ndsadsa\n\ngds", "{\n  \"line\": 12,\n  \"x\": 3\n}", "[1, 2, 3]", "<a href=\"x\">G1</a>", "Buy milk and G1 oil",
                              "Hello, this is a note.\nCall me at 5", "- first\n- second", "https://example.com/G1", "name: value\nother: 3",
                              "1. first\n2. second", "12 34 56", "% Copyright 2026", "select * from t1", "#include <x>", "Let L be a line", "G-code is a language"})
        if (MayBeGCode(other)) {
            std::fprintf(stderr, "taken for a program: %s\n", other);
            ++failures;
        }

    if (failures) std::fprintf(stderr, "%d failure(s)\n", failures);
    return failures ? 1 : 0;
}
