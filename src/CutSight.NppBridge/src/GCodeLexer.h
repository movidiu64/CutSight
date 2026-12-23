// CutSight Notepad++ bridge - the "G-code" language.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#pragma once

#include <string>

namespace Scintilla {
class ILexer5;
}

namespace cutsight {

// Name of the language in Notepad++ (Language menu, Style Configurator, CutSight.xml).
inline constexpr char kGCodeLexerName[] = "G-code";
inline constexpr wchar_t kGCodeLexerNameW[] = L"G-code";

Scintilla::ILexer5* CreateGCodeLexer();

// Content of plugins\Config\CutSight.xml: the language (file extensions, comments) and its
// default colours. Notepad++ refuses to load a lexer plugin whose XML is missing.
std::string LexerConfigXml();

// An existing plugins\Config\CutSight.xml brought up to date: styles and file extensions added since
// it was written are put in; the user's colours and extensions are kept. Unchanged if nothing is missing.
std::string UpgradeLexerConfig(const std::string& xml);

}  // namespace cutsight
