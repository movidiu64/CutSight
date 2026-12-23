// CutSight Notepad++ bridge - text colours that stay readable on the theme's background.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#pragma once
#include <cmath>
#include <cstdint>
#include <utility>

namespace cutsight {

// Colours as Windows COLORREF: 0x00BBGGRR.
using Colour = std::uint32_t;

inline double Luminance(Colour c) {
    auto channel = [](unsigned v) {
        double s = v / 255.0;
        return s <= 0.03928 ? s / 12.92 : std::pow((s + 0.055) / 1.055, 2.4);
    };
    return 0.2126 * channel(c & 0xFF) + 0.7152 * channel((c >> 8) & 0xFF) + 0.0722 * channel((c >> 16) & 0xFF);
}

// WCAG contrast ratio, 1 (same colour) to 21 (black on white).
inline double ContrastRatio(Colour a, Colour b) {
    double la = Luminance(a), lb = Luminance(b);
    if (la < lb) std::swap(la, lb);
    return (la + 0.05) / (lb + 0.05);
}

// Too close to the background to read: white on white after a theme change, say. The style
// colours of the G-code language are mid-luminance and stay well above this on either theme.
inline bool LowContrast(Colour fore, Colour back) { return ContrastRatio(fore, back) < 1.8; }

// Black or white, whichever reads better on the background.
inline Colour ReadableOn(Colour back) {
    return ContrastRatio(0x000000, back) >= ContrastRatio(0xFFFFFF, back) ? 0x000000 : 0xFFFFFF;
}

// The colour to draw a style's text in: its own if readable, else the theme's text colour,
// else black or white.
inline Colour ReadableFore(Colour fore, Colour back, Colour themeFore) {
    if (!LowContrast(fore, back)) return fore;
    return LowContrast(themeFore, back) ? ReadableOn(back) : themeFore;
}

}  // namespace cutsight
