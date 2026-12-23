// CutSight Notepad++ bridge - tests for the readable text colours (platform independent).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include <cstdio>

#include "Contrast.h"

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
    constexpr Colour white = 0xFFFFFF, black = 0x000000, dark = 0x1E1E1E, grey = 0x968E86;  // 868E96 as BGR
    CHECK(LowContrast(white, white));
    CHECK(LowContrast(0xF0F0F0, white));
    CHECK(!LowContrast(black, white));
    CHECK(!LowContrast(grey, white));
    CHECK(!LowContrast(grey, dark));
    // The language's colours (RRGGBB written as BGR) read on both themes.
    for (Colour c : {0x0C59E8u, 0xD67E1Cu, 0x449E2Fu, 0x8049E6u, 0x3E3EF0u, 0x99850Cu, 0x0D945Cu, 0xC93EAEu, 0x0B86B8u, 0xEB6342u, 0xF75E84u, 0x5C25C2u})
    {
        CHECK(!LowContrast(c, white));
        CHECK(!LowContrast(c, dark));
    }
    // White on white after a theme change: the theme's text colour, or black if that is white too.
    CHECK(ReadableFore(white, white, black) == black);
    CHECK(ReadableFore(white, white, white) == black);
    CHECK(ReadableFore(dark, dark, white) == white);
    CHECK(ReadableFore(grey, white, black) == grey);
    CHECK(ReadableOn(dark) == white);
    CHECK(ReadableOn(white) == black);
    if (failures) std::fprintf(stderr, "%d failure(s)\n", failures);
    return failures ? 1 : 0;
}
