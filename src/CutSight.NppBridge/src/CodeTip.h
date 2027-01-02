#pragma once
#include <algorithm>
#include <string>
#include <string_view>

namespace cutsight {

// The G or M code under `position` in a line, as "G98", "M6" or "G54.1" (no leading zeroes), or "".
// Comments are skipped; the code must be whole (the cursor on G90.1 gives G90.1, not G90).
inline std::string CodeAt(std::string_view line, size_t position) {
    bool comment = false;
    for (size_t i = 0; i < line.size() && i <= position; ++i) {
        char c = line[i];
        if (c == '(') comment = true;
        if (c == ')') { comment = false; continue; }
        if (comment) continue;
        if (c == ';') break;
        if (c == 'g') c = 'G';
        if (c == 'm') c = 'M';
        if (c != 'G' && c != 'M') continue;
        if (i > 0 && ((line[i - 1] >= 'A' && line[i - 1] <= 'Z') || (line[i - 1] >= 'a' && line[i - 1] <= 'z')))
            continue;  // part of a word (GOTO, IF ... )
        size_t end = i + 1;
        while (end < line.size() && (line[end] == ' ' || line[end] == '\t')) ++end;
        int value = 0;
        size_t digits = end;
        while (end < line.size() && line[end] >= '0' && line[end] <= '9') {
            if (value < 100000) value = value * 10 + line[end] - '0';
            ++end;
        }
        if (end == digits) continue;
        std::string code(1, c);
        code += std::to_string(value);
        if (end + 1 < line.size() && line[end] == '.' && line[end + 1] >= '0' && line[end + 1] <= '9') {
            code += '.';
            for (++end; end < line.size() && line[end] >= '0' && line[end] <= '9'; ++end) code += line[end];
        }
        if (position < end) return code;
    }
    return {};
}

// What a CUTSIGHT comment of the viewer takes, when `position` is in one; null elsewhere.
inline const char* SettingTip(std::string_view line, size_t position) {
    std::string upper(line);
    for (char& c : upper)
        if (c >= 'a' && c <= 'z') c = static_cast<char>(c - 'a' + 'A');
    std::string_view text(upper);
    auto open = text.find_first_of("(;");
    while (open != std::string_view::npos) {
        // A semicolon comment runs to the end of the line, one in brackets to the closing one.
        auto close = text[open] == ';' ? text.size() : std::min(text.find(')', open), text.size());
        if (position >= open && position <= close) {
            auto at = text.find_first_not_of(" \t:", open + 1);
            if (at == std::string_view::npos || text.substr(at, 8) != "CUTSIGHT") return nullptr;
            at = text.find_first_not_of(" \t:", at + 8);
            if (at == std::string_view::npos || at >= close)
                return "CUTSIGHT - A setting for the viewer: STOCK, FIXTURE, VISE, CLAMP, CHUCK, CHUCK2, TAILSTOCK, SPINDLE, POLAR, CENTRES, ROTARY, AXES, T1, G54, WIRE, GUIDES, RATE, MACHINE, CONTROL or TEMPLATE";
            auto rest = text.substr(at, close - at);
            auto starts = [&](std::string_view word) { return rest.substr(0, word.size()) == word; };
            if (starts("STOCK FROM")) return "STOCK FROM - What the program before leaves: its file, UP the side that is up now (TOP, BOTTOM, FRONT, BACK, LEFT, RIGHT), TURN 90 when it is turned on the table, ZERO the corner or middle where the zero is, X Y Z from there: STOCK FROM OP1 UP BACK ZERO LEFT FRONT";
            if (starts("STOCK")) return "STOCK - Two corners: X0 Y0 Z-20 X100 Y80 Z0. A round bar: D60 L40 (top at Z0) or D60 Z-40 Z0, lying along X: D50 X-120 X0. On a lathe B is a hole: D50 B20 Z-80 Z1";
            if (starts("FIXTURE")) return "FIXTURE - FIXTURE NONE: nothing holds the part, also when the CAM folder or the viewer has fixtures";
            if (starts("VISE")) return "VISE - A vise that holds the stock: the axis it presses along, X or Y, Z top of the jaws, W width and T thickness of a jaw, C the position of their middle (not a distance): VISE Y Z-12 W150 T40";
            if (starts("CLAMP")) return "CLAMP - Two corners: X-20 Y10 Z-20 X15 Y40 Z12. A round one: D20 X-10 Y25 Z0 Z30";
            if (starts("CHUCK2")) return "CHUCK2 - The chuck of the second spindle of a lathe: D diameter, Z how far its jaws reach over the part, from the zero of the first side, L how far they stand out of it, J diameter over the jaws, W thickness of its body: CHUCK2 D160 Z-25 L30 J90";
            if (starts("SPINDLE")) return "SPINDLE - A lathe with two spindles: from SPINDLE 2 on the program works on the part in the second one, from SPINDLE 1 on at the main one again. Only needed where no code of the machine tells it";
            if (starts("CHUCK")) return "CHUCK - The chuck of a lathe: D diameter, Z end of the jaws, L how far they stand out of it, J diameter over the jaws, W thickness of its body: CHUCK D160 Z-70 L30 J110. Of a rotary table: X in the place of Z, RIGHT when it is at the right";
            if (starts("TAILSTOCK")) return "TAILSTOCK - The centre at the free end of a turned part: Z face it stands in, D diameter of its body, L from the face to that body: TAILSTOCK D60 Z0 L35";
            if (starts("POLAR")) return "POLAR - How a lathe has X between G12.1 and G13.1: POLAR RADIUS or POLAR DIAMETER";
            if (starts("CENTRES") || starts("CENTERS")) return "CENTRES - What I, J and K of arcs are: CENTRES ABSOLUTE, places in the program, or CENTRES INCREMENTAL, distances from the start of the arc, as Fanuc, Haas and LinuxCNC have them";
            if (starts("ROTARY")) return "ROTARY - The rotary table A of a mill: where its axis along X is, Y and Z from G54, and REVERSED when it turns the other way: ROTARY Y0 Z-25";
            if (starts("AXES")) return "AXES - A mill with five axes: A or B, which tilts, and C, each a TABLE under the part or a HEAD that holds the tool, with a point of the table's axis from G54, FROM and TO its travel, REVERSED, and D the diameter of the table: AXES A TABLE Y0 Z-50 C TABLE X0 Y0";
            if (starts("WIRE")) return "WIRE - D wire diameter, G gap on each side, H part height, F average speed with all the passes: WIRE D0.25 G0.02 H40 F2";
            if (starts("GUIDES")) return "GUIDES - U table to upper guide, L table to lower guide, T travel of U / V to each side, A largest angle: GUIDES U120 L27 T35 A30";
            if (starts("RATE")) return "RATE - Cutting speed of a condition: RATE C001 F2.5, or of a contour with 3 passes: RATE P3 F2";
            if (starts("MACHINE")) return "MACHINE - The machine the program is for, as it is saved in CutSight or as a template: MACHINE Haas VF-2";
            if (starts("CONTROL")) return "CONTROL - The control the program is for: CONTROL haas";
            if (starts("TEMPLATE")) return "TEMPLATE - A saved template, by its name: the program takes from it all that it does not say itself: TEMPLATE Vise 150";
            if (starts("G5")) return "G54 ... G59, G54.1 P - A work offset: G55 X100 Y0 Z0";
            if (starts("T"))
                return "T - A tool: D diameter, R corner radius, FL flute length, SO stick-out, BALL / DRILL / SPOT / CHAMFER\n"
                       "SH the shank when it is not as thick as D. HOLDER BT40-ER32-70 - its holder: taper, ER / WELDON / HYDRO / SHRINK / ARBOR with the size, length from the spindle\n"
                       "HOLDER D32 L50 D50/63 L30 - a holder by its steps, from the tool up: diameter and length, two diameters for a cone\n"
                       "FORM D25 L8 D12 L20 D16 L40 FL8 SO60 - a tool of any shape by its steps, from the tip up; FL what cuts, above SO is the holder\n"
                       "On a lathe the insert: T1 CNMG120408, GROOVE W3 R0.2, THREAD 60DEG, R0.8 TIP3, ID for one that works inside\n"
                       "With its holder: T1 CNMG120408 PCLNR2525M12, or KR the angle of the edge, SH shank or bar, SO stick-out\n"
                       "A driven tool: T7 D8 RADIAL, across the spindle (X), or T3 D12 AXIAL, along it (Z)";
            return nullptr;
        }
        open = close < text.size() ? text.find_first_of("(;", close) : std::string_view::npos;
    }
    return nullptr;
}

// A short Fanuc / Haas reference, used when the viewer has not sent the codes of the program's control.
inline const char* CodeTip(std::string_view code) {
    struct Entry { const char* code; const char* description; };
    static constexpr Entry codes[] = {
        {"G0", "G00 - Rapid positioning"}, {"G1", "G01 - Linear interpolation"},
        {"G2", "G02 - Clockwise arc"}, {"G3", "G03 - Counter-clockwise arc"},
        {"G4", "G04 - Dwell"}, {"G17", "G17 - XY plane"}, {"G18", "G18 - XZ plane"},
        {"G19", "G19 - YZ plane"}, {"G20", "G20 - Inches"}, {"G21", "G21 - Millimetres"},
        {"G40", "G40 - Cancel cutter compensation"}, {"G41", "G41 - Cutter compensation left"},
        {"G42", "G42 - Cutter compensation right"}, {"G43", "G43 - Tool length compensation"},
        {"G54", "G54 - First work coordinate system"}, {"G80", "G80 - Cancel canned cycle"},
        {"G81", "G81 - Drilling cycle"}, {"G83", "G83 - Peck drilling"},
        {"G90", "G90 - Absolute positions"}, {"G91", "G91 - Incremental positions"},
        {"M0", "M00 - Program stop"}, {"M1", "M01 - Optional stop"}, {"M2", "M02 - Program end"},
        {"M3", "M03 - Spindle clockwise"}, {"M4", "M04 - Spindle counter-clockwise"},
        {"M5", "M05 - Stop spindle"}, {"M6", "M06 - Tool change"}, {"M8", "M08 - Coolant on"},
        {"M9", "M09 - Coolant off"}, {"M30", "M30 - End and reset program"}
    };
    for (auto& entry : codes)
        if (code == entry.code) return entry.description;
    return nullptr;
}

}  // namespace cutsight
