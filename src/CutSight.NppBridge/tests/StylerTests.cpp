// CutSight Notepad++ bridge - tests for the G-code styler (platform independent).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include <cstdio>
#include <cstdlib>
#include <string>

#include "GCodeStyler.h"

using namespace cutsight::gcode;

static int failures = 0;

// One character per style, so expectations read like the line: see Code().
static char Code(char style) { return "-cRLAgoMxifTnpPmHE"[static_cast<int>(style)]; }

static std::string Styled(const std::string& line) {
    std::string styles(line.size(), '\0');
    StyleText(line, styles.data());
    std::string out;
    for (char s : styles) out.push_back(Code(s));
    return out;
}

static void Expect(const std::string& line, const std::string& expected, int sourceLine) {
    std::string actual = Styled(line);
    if (actual != expected) {
        std::fprintf(stderr, "line %d:\n  text     %s\n  expected %s\n  actual   %s\n", sourceLine, line.c_str(),
                     expected.c_str(), actual.c_str());
        ++failures;
    }
}

#define EXPECT(line, expected) Expect(line, expected, __LINE__)

int main() {
    // Legend: - default  c comment  R G0  L G1  A G2/G3  g G40-G49  o other G  M M-code
    //         x axis  i IJKR  f F/S  T T/D/H  n N and /  p O and %  P other address  m macro
    //         H G28/G30/G53/G91  E M0/M1/M2/M30/M99
    EXPECT("N10 G00 X10. Y-2.5", "nnn-RRR-xxxx-xxxxx");
    EXPECT("g01x5f300", "LLLxxffff");
    EXPECT("G2 X0 Y10 I-10 J0", "AA-xx-xxx-iiii-ii");
    EXPECT("G3 X1 R-5.", "AA-xx-iiii");
    EXPECT("G40 G41 D1 G42 G43 H1 G49", "ggg-ggg-TT-ggg-ggg-TT-ggg");
    EXPECT("G90 G54 G17 G90.1", "ooo-ooo-ooo-ooooo");
    EXPECT("M3 S8000 M08 T1 M6", "MM-fffff-MMM-TT-MM");
    EXPECT("G1 X5 (FINISH PASS) Y2", "LL-xx-ccccccccccccc-xx");
    EXPECT("G0 X1 ; rapid", "RR-xx-ccccccc");
    EXPECT("(OPEN COMMENT", "ccccccccccccc");
    EXPECT("%", "p");
    EXPECT("O1001 (MAIN)", "ppppp-cccccc");
    // Heidenhain formulas: parentheses belong to them.
    EXPECT("11 Q1 = (Q2 + 3)", "---PP-m-mPP----m");
    EXPECT("QC10 = ( QC1 | QC2 ) ; a", "mm---m-m-mm----mm--m-ccc");
    EXPECT("/N20 G1 X1", "nnnn-LL-xx");
    EXPECT("G4 P500", "oo-PPPP");
    EXPECT("#100=5", "mmmmmm");
    EXPECT("#1 = #2 * 2 (HALF)", "mmmmmmmmmmm-cccccc");
    EXPECT("G1 X#100 Y[#1+2]", "LL-xmmmm-xmmmmmm");
    EXPECT("IF [#1 GT 5] GOTO 10", "mm-mmmmmmmmm-mmmm---");
    EXPECT("G 1 X 5", "LLL-xxx");
    EXPECT("G10 L2 P1 X0", "ooo-PP-PP-xx");
    EXPECT("U1.5 V-2 A90 C45", "xxxx-xxx-xxx-xxx");
    EXPECT("G91 G28 Z0 G53 G30", "HHH-HHH-xx-HHH-HHH");
    EXPECT("M30 M00 M1 M99 M98 M30.1", "EEE-EEE-EE-EEE-MMM-MMMMM");

    // Folding: tool changes and program ends.
    if (!IsToolChange("N20 T1 M6 (D10)") || !IsToolChange("m06 t2") || !IsToolChange("N20 T1 G17 S1000")
        || IsToolChange("(T1 M6)") || IsToolChange("M61") || IsToolChange("G17 X1") || IsToolChange("M6.1")) {
        std::fprintf(stderr, "IsToolChange\n");
        ++failures;
    }
    if (!IsProgramEnd("N100 M30") || !IsProgramEnd("M02") || IsProgramEnd("M300") || IsProgramEnd("; M30")) {
        std::fprintf(stderr, "IsProgramEnd\n");
        ++failures;
    }

    // Line endings stay default and every line is styled on its own.
    EXPECT("G0 X1\r\nG1 Y2\n(C)", "RR-xx--LL-xx-ccc");
    EXPECT("\n\nG2", "--AA");

    if (failures) {
        std::fprintf(stderr, "%d check(s) failed\n", failures);
        return EXIT_FAILURE;
    }
    std::puts("styler: all checks passed");
    return EXIT_SUCCESS;
}
