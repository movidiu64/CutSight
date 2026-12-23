// CutSight Notepad++ bridge - default colours of the "G-code" language.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include <string>

#include "GCodeLexer.h"
#include "GCodeStyler.h"

namespace cutsight {

namespace {

struct StyleDefault {
    int id;
    const char* fg;  // RRGGBB, empty = the theme's text colour
    int fontStyle;   // 0 normal, 1 bold, 2 italic
};

// Mid-luminance colours readable on both light and dark themes. No background colour is
// set, so the theme's background is kept. G0/G1/G2-G3 match the 3D view (rapid, feed, arc).
constexpr StyleDefault kDefaults[] = {
    {gcode::Default, "", 0},
    {gcode::Comment, "6A9955", 2},
    {gcode::GRapid, "E8590C", 1},
    {gcode::GLinear, "1C7ED6", 1},
    {gcode::GArc, "2F9E44", 1},
    {gcode::GCompensation, "E64980", 1},
    {gcode::GOther, "", 1},
    {gcode::MCode, "F03E3E", 1},
    {gcode::Axis, "0C8599", 0},
    {gcode::ArcCenter, "5C940D", 0},
    {gcode::FeedSpeed, "AE3EC9", 0},
    {gcode::Tool, "B8860B", 1},
    {gcode::LineNumber, "868E96", 0},
    {gcode::Program, "4263EB", 1},
    {gcode::Parameter, "", 0},
    {gcode::Macro, "845EF7", 0},
    {gcode::GMachine, "C2255C", 3},
    {gcode::MStop, "F03E3E", 5},
};

// File extensions of G-code programs (Heidenhain ISO .i, MAHO / Philips .pm included).
constexpr const char* kExtensions = "nc ngc tap cnc gcode mpf spf eia iso ptp min pm i prg";

}  // namespace

std::string LexerConfigXml() {
    std::string xml =
        "<?xml version=\"1.0\" encoding=\"UTF-8\" ?>\n"
        "<!-- G-code language of the CutSight plugin. Change the colours in Settings > Style Configurator > "
        "G-code; delete this file to get the defaults back. -->\n"
        "<NotepadPlus>\n"
        "    <Languages>\n"
        "        <Language name=\"G-code\" ext=\"" + std::string(kExtensions) + "\" "
        "commentLine=\";\" commentStart=\"(\" commentEnd=\")\" />\n"
        "    </Languages>\n"
        "    <LexerStyles>\n"
        "        <LexerType name=\"G-code\" desc=\"G-code (CutSight)\" excluded=\"no\">\n";
    for (const auto& s : kDefaults) {
        xml += "            <WordsStyle name=\"";
        xml += gcode::StyleName(s.id);
        xml += "\" styleID=\"" + std::to_string(s.id) + "\"";
        if (*s.fg) xml += std::string(" fgColor=\"") + s.fg + "\"";
        xml += " fontStyle=\"" + std::to_string(s.fontStyle) + "\" />\n";
    }
    xml +=
        "        </LexerType>\n"
        "    </LexerStyles>\n"
        "</NotepadPlus>\n";
    return xml;
}

std::string UpgradeLexerConfig(const std::string& existing) {
    std::string xml = existing;
    // Styles the file does not have yet, before the end of the G-code lexer.
    std::string missing;
    for (const auto& s : kDefaults) {
        if (xml.find("styleID=\"" + std::to_string(s.id) + "\"") != std::string::npos)
            continue;
        missing += "            <WordsStyle name=\"";
        missing += gcode::StyleName(s.id);
        missing += "\" styleID=\"" + std::to_string(s.id) + "\"";
        if (*s.fg) missing += std::string(" fgColor=\"") + s.fg + "\"";
        missing += " fontStyle=\"" + std::to_string(s.fontStyle) + "\" />\n";
    }
    size_t type = xml.find("<LexerType name=\"G-code\"");
    size_t close = type == std::string::npos ? std::string::npos : xml.find("</LexerType>", type);
    if (!missing.empty() && close != std::string::npos) {
        size_t lineStart = xml.rfind('\n', close);
        xml.insert(lineStart == std::string::npos ? close : lineStart + 1, missing);
    }

    // File extensions the language does not list yet.
    size_t language = xml.find("<Language name=\"G-code\"");
    size_t ext = language == std::string::npos ? std::string::npos : xml.find("ext=\"", language);
    size_t end = ext == std::string::npos ? std::string::npos : xml.find('"', ext + 5);
    if (end != std::string::npos) {
        std::string list = " " + xml.substr(ext + 5, end - ext - 5) + " ";
        std::string added;
        std::string all = kExtensions;
        size_t from = 0;
        while (from < all.size()) {
            size_t space = all.find(' ', from);
            if (space == std::string::npos) space = all.size();
            std::string one = all.substr(from, space - from);
            if (!one.empty() && list.find(" " + one + " ") == std::string::npos)
                added += " " + one;
            from = space + 1;
        }
        if (!added.empty())
            xml.insert(end, added);
    }
    return xml;
}

}  // namespace cutsight
