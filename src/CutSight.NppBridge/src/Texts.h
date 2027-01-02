// CutSight Notepad++ bridge - the texts of the plugin in the language of the viewer (platform independent).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#pragma once

#include <string>
#include <string_view>

#include "Json.h"

namespace cutsight {

// The language chosen in the viewer (its settings file, as JSON), or that of Windows when none is.
inline bool SpeaksRomanian(std::string_view viewerSettings, bool windowsIsRomanian) {
    const auto language = json::GetString(viewerSettings, "Language").value_or("");
    return language == "ro" || (language != "en" && windowsIsRomanian);
}

// The Romanian text for an English one of the plugin, as UTF-8, or null. The texts of the viewer, with those of
// the codes of each control, come from ro.po in CutSight.Core; these are only the plugin's own.
inline const char* Romanian(std::string_view english) {
    struct Entry { const char* english; const char* romanian; };
    static constexpr Entry texts[] = {
        // Menu
        {"CutSight viewer", "Fereastra CutSight"},
        {"Send current document", "Trimite documentul curent"},
        {"Live sync", "Trimite la fiecare modificare"},
        {"Dock viewer next to the text", "Fereastra lângă text"},
        {"About CutSight", "Despre CutSight"},

        // Messages
        {"The program has changed since the preview was made, or another one is in front. Nothing was edited.",
         "Programul s-a schimbat de când s-a făcut previzualizarea sau în față este altul. Nu s-a modificat nimic."},
        {"This file is read-only in Notepad++. Nothing was edited.",
         "Fișierul este numai pentru citire în Notepad++. Nu s-a modificat nimic."},
        {"Starting the CutSight viewer…", "Pornește fereastra CutSight…"},
        {"The CutSight viewer is not running: click CutSight to start it.",
         "Fereastra CutSight nu este pornită: apasă pe CutSight ca să pornească."},
        {"CutSight.exe was not found. Looked in:", "CutSight.exe nu a fost găsit. S-a căutat în:"},
        {"Copy the viewer folder next to the plugin, or set its path in",
         "Copiază folderul viewer lângă plugin sau scrie calea lui în"},
        {"Close the CutSight window; the CutSight button will then open it docked next to the text.",
         "Închide fereastra CutSight; butonul CutSight o deschide apoi lângă text."},
        {"The CutSight viewer is not running. Open it with the CutSight button first.",
         "Fereastra CutSight nu este pornită. Deschide-o întâi cu butonul CutSight."},
        {"G-code simulator for 3-axis milling and 2/4-axis wire EDM.\n"
         "This plugin links Notepad++ to the CutSight viewer.\n\n"
         "Free software under the GNU GPL v3.",
         "Simulator de cod G pentru frezare în 3 axe și electroeroziune cu fir în 2/4 axe.\n"
         "Acest plugin leagă Notepad++ de fereastra CutSight.\n\n"
         "Program liber, sub licența GNU GPL v3."},

        // Tips of the CUTSIGHT comments (CodeTip.h)
        {"CUTSIGHT - A setting for the viewer: STOCK, FIXTURE, VISE, CLAMP, CHUCK, CHUCK2, TAILSTOCK, SPINDLE, POLAR, CENTRES, ROTARY, AXES, T1, G54, WIRE, GUIDES, RATE, MACHINE, CONTROL or TEMPLATE",
         "CUTSIGHT - O setare pentru CutSight: STOCK, FIXTURE, VISE, CLAMP, CHUCK, CHUCK2, TAILSTOCK, SPINDLE, POLAR, CENTRES, ROTARY, AXES, T1, G54, WIRE, GUIDES, RATE, MACHINE, CONTROL sau TEMPLATE"},
        {"MACHINE - The machine the program is for, as it is saved in CutSight or as a template: MACHINE Haas VF-2",
         "MACHINE - Mașina pentru care este programul, cum e salvată în CutSight sau ca șablon: MACHINE Haas VF-2"},
        {"STOCK FROM - What the program before leaves: its file, UP the side that is up now (TOP, BOTTOM, FRONT, BACK, LEFT, RIGHT), TURN 90 when it is turned on the table, ZERO the corner or middle where the zero is, X Y Z from there: STOCK FROM OP1 UP BACK ZERO LEFT FRONT",
         "STOCK FROM - Ce lasă programul dinainte: fișierul lui, UP fața care e acum sus (TOP sus, BOTTOM jos, FRONT față, BACK spate, LEFT stânga, RIGHT dreapta), TURN 90 dacă e rotită pe masă, ZERO colțul sau mijlocul unde e originea, X Y Z de acolo: STOCK FROM OP1 UP BACK ZERO LEFT FRONT"},
        {"STOCK - Two corners: X0 Y0 Z-20 X100 Y80 Z0. A round bar: D60 L40 (top at Z0) or D60 Z-40 Z0, lying along X: D50 X-120 X0. On a lathe B is a hole: D50 B20 Z-80 Z1",
         "STOCK - Semifabricatul, două colțuri: X0 Y0 Z-20 X100 Y80 Z0. O bară rotundă: D60 L40 (fața de sus la Z0) "
         "sau D60 Z-40 Z0, culcată pe X: D50 X-120 X0. La strung, B este o gaură: D50 B20 Z-80 Z1"},
        {"CHUCK - The chuck of a lathe: D diameter, Z end of the jaws, L how far they stand out of it, J diameter over the jaws, W thickness of its body: CHUCK D160 Z-70 L30 J110. Of a rotary table: X in the place of Z, RIGHT when it is at the right",
         "CHUCK - Universalul strungului: D diametrul, Z capătul bacurilor, L cât ies ele din universal, J diametrul peste bacuri, W grosimea corpului: CHUCK D160 Z-70 L30 J110. Al unei mese rotative: X în loc de Z, RIGHT când este la dreapta"},
        {"CHUCK2 - The chuck of the second spindle of a lathe: D diameter, Z how far its jaws reach over the part, from the zero of the first side, L how far they stand out of it, J diameter over the jaws, W thickness of its body: CHUCK2 D160 Z-25 L30 J90",
         "CHUCK2 - Universalul celui de-al doilea arbore al strungului: D diametrul, Z până unde ajung bacurile lui peste piesă, față de zeroul primei părți, L cât ies ele din universal, J diametrul peste bacuri, W grosimea corpului: CHUCK2 D160 Z-25 L30 J90"},
        {"SPINDLE - A lathe with two spindles: from SPINDLE 2 on the program works on the part in the second one, from SPINDLE 1 on at the main one again. Only needed where no code of the machine tells it",
         "SPINDLE - Strung cu doi arbori: de la SPINDLE 2 programul lucrează pe piesa din al doilea, de la SPINDLE 1 din nou la cel principal. Este nevoie de el numai unde niciun cod al mașinii nu o spune"},
        {"TAILSTOCK - The centre at the free end of a turned part: Z face it stands in, D diameter of its body, L from the face to that body: TAILSTOCK D60 Z0 L35",
         "TAILSTOCK - Vârful de la capătul liber al piesei strunjite: Z fața în care intră, D diametrul corpului, L de la față până la corp: TAILSTOCK D60 Z0 L35"},
        {"POLAR - How a lathe has X between G12.1 and G13.1: POLAR RADIUS or POLAR DIAMETER",
         "POLAR - Cum este scris X la strung între G12.1 și G13.1: POLAR RADIUS (rază) sau POLAR DIAMETER (diametru)"},
        {"CENTRES - What I, J and K of arcs are: CENTRES ABSOLUTE, places in the program, or CENTRES INCREMENTAL, distances from the start of the arc, as Fanuc, Haas and LinuxCNC have them",
         "CENTRES - Ce sunt I, J și K ale arcelor: CENTRES ABSOLUTE, poziții în program, sau CENTRES INCREMENTAL, distanțe de la începutul arcului, cum le au Fanuc, Haas și LinuxCNC"},
        {"ROTARY - The rotary table A of a mill: where its axis along X is, Y and Z from G54, and REVERSED when it turns the other way: ROTARY Y0 Z-25",
         "ROTARY - Masa rotativă A a frezei: unde este axa ei, de-a lungul lui X, cu Y și Z față de G54, și REVERSED când se rotește invers: ROTARY Y0 Z-25"},
        {"AXES - A mill with five axes: A or B, which tilts, and C, each a TABLE under the part or a HEAD that holds the tool, with a point of the table's axis from G54, FROM and TO its travel, REVERSED, and D the diameter of the table: AXES A TABLE Y0 Z-50 C TABLE X0 Y0",
         "AXES - O freză în 5 axe: A sau B, care înclină, și C, fiecare masă sub piesă (TABLE) sau cap care ține scula (HEAD), cu un punct al axei mesei față de G54, FROM și TO cursa, REVERSED când se rotește invers, D diametrul mesei: AXES A TABLE Y0 Z-50 C TABLE X0 Y0"},
        {"FIXTURE - FIXTURE NONE: nothing holds the part, also when the CAM folder or the viewer has fixtures",
         "FIXTURE - FIXTURE NONE: nu ține nimic piesa, chiar dacă folderul CAM sau CutSight are dispozitive"},
        {"VISE - A vise that holds the stock: the axis it presses along, X or Y, Z top of the jaws, W width and T thickness of a jaw, C the position of their middle (not a distance): VISE Y Z-12 W150 T40",
         "VISE - O menghină care ține semifabricatul: axa pe care strânge, X sau Y, Z fața de sus a bacurilor, W lățimea și "
         "T grosimea unui bac, C poziția mijlocului lor (nu o distanță): VISE Y Z-12 W150 T40"},
        {"CLAMP - Two corners: X-20 Y10 Z-20 X15 Y40 Z12. A round one: D20 X-10 Y25 Z0 Z30",
         "CLAMP - O bridă, două colțuri: X-20 Y10 Z-20 X15 Y40 Z12. Una rotundă: D20 X-10 Y25 Z0 Z30"},
        {"WIRE - D wire diameter, G gap on each side, H part height, F average speed with all the passes: WIRE D0.25 G0.02 H40 F2",
         "WIRE - D diametrul firului, G jocul pe fiecare parte, H înălțimea piesei, F viteza medie cu toate trecerile: WIRE D0.25 G0.02 H40 F2"},
        {"GUIDES - U table to upper guide, L table to lower guide, T travel of U / V to each side, A largest angle: GUIDES U120 L27 T35 A30",
         "GUIDES - Ghidajele firului: U de la masă la cel de sus, L de la masă la cel de jos, T cursa U / V pe fiecare parte, A unghiul cel mai mare: GUIDES U120 L27 T35 A30"},
        {"RATE - Cutting speed of a condition: RATE C001 F2.5, or of a contour with 3 passes: RATE P3 F2",
         "RATE - Viteza de tăiere a unei condiții: RATE C001 F2.5, sau a unui contur cu 3 treceri: RATE P3 F2"},
        {"CONTROL - The control the program is for: CONTROL haas",
         "CONTROL - Comanda pentru care este programul: CONTROL haas"},
        {"TEMPLATE - A saved template, by its name: the program takes from it all that it does not say itself: TEMPLATE Vise 150",
         "TEMPLATE - Un template salvat, după nume: programul ia din el tot ce nu spune singur: TEMPLATE Menghina 150"},
        {"G54 ... G59, G54.1 P - A work offset: G55 X100 Y0 Z0",
         "G54 ... G59, G54.1 P - O origine a piesei: G55 X100 Y0 Z0"},
        {"T - A tool: D diameter, R corner radius, FL flute length, SO stick-out, BALL / DRILL / SPOT / CHAMFER\n"
         "SH the shank when it is not as thick as D. HOLDER BT40-ER32-70 - its holder: taper, ER / WELDON / HYDRO / SHRINK / ARBOR with the size, length from the spindle\n"
         "HOLDER D32 L50 D50/63 L30 - a holder by its steps, from the tool up: diameter and length, two diameters for a cone\n"
         "FORM D25 L8 D12 L20 D16 L40 FL8 SO60 - a tool of any shape by its steps, from the tip up; FL what cuts, above SO is the holder\n"
         "On a lathe the insert: T1 CNMG120408, GROOVE W3 R0.2, THREAD 60DEG, R0.8 TIP3, ID for one that works inside\n"
         "With its holder: T1 CNMG120408 PCLNR2525M12, or KR the angle of the edge, SH shank or bar, SO stick-out\n"
         "A driven tool: T7 D8 RADIAL, across the spindle (X), or T3 D12 AXIAL, along it (Z)",
         "T - O sculă: D diametrul, R raza la colț, FL lungimea tăișului, SO ieșirea din suport, "
         "BALL / DRILL / SPOT / CHAMFER\n"
         "SH coada, când nu este cât D. HOLDER BT40-ER32-70 - portscula ei: conul, ER / WELDON / HYDRO / SHRINK / ARBOR cu mărimea, lungimea de la axul mașinii\n"
         "HOLDER D32 L50 D50/63 L30 - o portsculă din trepte, de la sculă în sus: diametrul și lungimea, două diametre pentru un con\n"
         "FORM D25 L8 D12 L20 D16 L40 FL8 SO60 - o sculă de orice formă, din trepte, de la vârf în sus; FL ce taie, peste SO este portscula\n"
         "La strung plăcuța: T1 CNMG120408, GROOVE W3 R0.2, THREAD 60DEG, R0.8 TIP3, ID pentru una care lucrează la interior\n"
         "Cu suportul ei: T1 CNMG120408 PCLNR2525M12, sau KR unghiul muchiei, SH coada sau bara, SO cât iese\n"
         "O sculă antrenată: T7 D8 RADIAL, de-a curmezișul axului (X), sau T3 D12 AXIAL, în lungul lui (Z)"},

        // The short list of codes (CodeTip.h)
        {"G00 - Rapid positioning", "G00 - Mișcare rapidă"},
        {"G01 - Linear interpolation", "G01 - Linie dreaptă în avans"},
        {"G02 - Clockwise arc", "G02 - Arc în sens orar"},
        {"G03 - Counter-clockwise arc", "G03 - Arc în sens antiorar"},
        {"G04 - Dwell", "G04 - Pauză"},
        {"G17 - XY plane", "G17 - Planul XY"},
        {"G18 - XZ plane", "G18 - Planul XZ"},
        {"G19 - YZ plane", "G19 - Planul YZ"},
        {"G20 - Inches", "G20 - Inch"},
        {"G21 - Millimetres", "G21 - Milimetri"},
        {"G40 - Cancel cutter compensation", "G40 - Compensarea razei oprită"},
        {"G41 - Cutter compensation left", "G41 - Compensarea razei la stânga"},
        {"G42 - Cutter compensation right", "G42 - Compensarea razei la dreapta"},
        {"G43 - Tool length compensation", "G43 - Compensarea lungimii sculei"},
        {"G54 - First work coordinate system", "G54 - Prima origine a piesei"},
        {"G80 - Cancel canned cycle", "G80 - Ciclu fix oprit"},
        {"G81 - Drilling cycle", "G81 - Ciclu de găurire"},
        {"G83 - Peck drilling", "G83 - Găurire cu retrageri"},
        {"G90 - Absolute positions", "G90 - Poziții absolute"},
        {"G91 - Incremental positions", "G91 - Poziții incrementale"},
        {"M00 - Program stop", "M00 - Oprirea programului"},
        {"M01 - Optional stop", "M01 - Oprire opțională"},
        {"M02 - Program end", "M02 - Sfârșitul programului"},
        {"M03 - Spindle clockwise", "M03 - Arbore în sens orar"},
        {"M04 - Spindle counter-clockwise", "M04 - Arbore în sens antiorar"},
        {"M05 - Stop spindle", "M05 - Oprirea arborelui"},
        {"M06 - Tool change", "M06 - Schimb de sculă"},
        {"M08 - Coolant on", "M08 - Răcire pornită"},
        {"M09 - Coolant off", "M09 - Răcire oprită"},
        {"M30 - End and reset program", "M30 - Sfârșitul programului, cu întoarcere la început"},
    };
    for (auto& text : texts)
        if (english == text.english) return text.romanian;
    return nullptr;
}

// The Romanian s and t with a comma below are in no ANSI code page. With a cedilla they are in the one of
// Romanian Windows, and Windows writes them as plain s and t in the others.
inline void LettersForAnsi(std::wstring& text) {
    for (wchar_t& c : text) {
        if (c == 0x0218) c = 0x015E;
        else if (c == 0x0219) c = 0x015F;
        else if (c == 0x021A) c = 0x0162;
        else if (c == 0x021B) c = 0x0163;
    }
}

}  // namespace cutsight
