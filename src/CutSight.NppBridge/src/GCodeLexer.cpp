// CutSight Notepad++ bridge - the "G-code" language: a Lexilla-style lexer that Notepad++
// loads from this plugin (GetLexerCount / GetLexerName / CreateLexer).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include "GCodeLexer.h"

#include <algorithm>
#include <cstdint>  // Sci_Position.h needs intptr_t
#include <cstring>
#include <string>

#include "GCodeStyler.h"
#include "ILexer.h"
#include "Scintilla.h"

namespace {

using Scintilla::IDocument;

class GCodeLexer final : public Scintilla::ILexer5 {
public:
    int SCI_METHOD Version() const override { return Scintilla::lvRelease5; }
    void SCI_METHOD Release() override { delete this; }
    const char* SCI_METHOD PropertyNames() override { return ""; }
    int SCI_METHOD PropertyType(const char*) override { return 0; }
    const char* SCI_METHOD DescribeProperty(const char*) override { return ""; }
    Sci_Position SCI_METHOD PropertySet(const char*, const char*) override { return -1; }
    const char* SCI_METHOD DescribeWordListSets() override { return ""; }
    Sci_Position SCI_METHOD WordListSet(int, const char*) override { return -1; }

    // Every line is independent in G-code: restart at the line start and style to the end.
    void SCI_METHOD Lex(Sci_PositionU startPos, Sci_Position lengthDoc, int, IDocument* doc) override {
        Sci_Position end = static_cast<Sci_Position>(startPos) + lengthDoc;
        Sci_Position start = doc->LineStart(doc->LineFromPosition(static_cast<Sci_Position>(startPos)));
        Sci_Position length = end - start;
        if (length <= 0) return;

        std::string text(static_cast<size_t>(length), '\0');
        doc->GetCharRange(text.data(), start, length);
        std::string styles(text.size(), '\0');
        cutsight::gcode::StyleText(text, styles.data());
        doc->StartStyling(start);
        doc->SetStyles(length, styles.data());
    }

    // One fold per tool: from a tool change (M6, or T… G17 on Heidenhain ISO) to the next one or the
    // program end (M2, M30). The line state remembers whether a line is inside a tool's block.
    void SCI_METHOD Fold(Sci_PositionU startPos, Sci_Position length, int, IDocument* doc) override {
        Sci_Position line = doc->LineFromPosition(static_cast<Sci_Position>(startPos));
        Sci_Position last = doc->LineFromPosition(static_cast<Sci_Position>(startPos) + length);
        Sci_Position lines = doc->LineFromPosition(doc->Length()) + 1;
        int inside = line > 0 ? doc->GetLineState(line - 1) : 0;
        std::string text;
        for (; line < lines; ++line) {
            Sci_Position s = doc->LineStart(line), e = doc->LineEnd(line);
            text.assign(static_cast<size_t>(e - s), '\0');
            if (e > s) doc->GetCharRange(text.data(), s, e - s);
            int level = SC_FOLDLEVELBASE;
            if (cutsight::gcode::IsToolChange(text)) {
                level |= SC_FOLDLEVELHEADERFLAG;
                inside = 1;
            } else {
                if (inside) level += 1;
                if (cutsight::gcode::IsProgramEnd(text)) inside = 0;
            }
            int before = doc->GetLineState(line);
            doc->SetLevel(line, level);
            doc->SetLineState(line, inside);
            // Past the changed range, stop once a line is inside or outside as it was before.
            if (line >= last && before == inside) break;
        }
    }
    void* SCI_METHOD PrivateCall(int, void*) override { return nullptr; }
    int SCI_METHOD LineEndTypesSupported() override { return 0; }
    int SCI_METHOD AllocateSubStyles(int, int) override { return -1; }
    int SCI_METHOD SubStylesStart(int) override { return -1; }
    int SCI_METHOD SubStylesLength(int) override { return 0; }
    int SCI_METHOD StyleFromSubStyle(int subStyle) override { return subStyle; }
    int SCI_METHOD PrimaryStyleFromStyle(int style) override { return style; }
    void SCI_METHOD FreeSubStyles() override {}
    void SCI_METHOD SetIdentifiers(int, const char*) override {}
    int SCI_METHOD DistanceToSecondaryStyles() override { return 0; }
    const char* SCI_METHOD GetSubStyleBases() override { return ""; }
    int SCI_METHOD NamedStyles() override { return cutsight::gcode::StyleCount; }
    const char* SCI_METHOD NameOfStyle(int style) override { return cutsight::gcode::StyleName(style); }
    const char* SCI_METHOD TagsOfStyle(int) override { return ""; }
    const char* SCI_METHOD DescriptionOfStyle(int style) override { return cutsight::gcode::StyleName(style); }
    const char* SCI_METHOD GetName() override { return cutsight::kGCodeLexerName; }
    int SCI_METHOD GetIdentifier() override { return 0; }
    const char* SCI_METHOD PropertyGet(const char*) override { return ""; }
};

}  // namespace

namespace cutsight {

Scintilla::ILexer5* CreateGCodeLexer() { return new GCodeLexer(); }

}  // namespace cutsight

#ifdef _WIN32
#define CUTSIGHT_LEXILLA_EXPORT extern "C" __declspec(dllexport)
#define CUTSIGHT_LEXILLA_CALL __stdcall
#else
#define CUTSIGHT_LEXILLA_EXPORT extern "C"
#define CUTSIGHT_LEXILLA_CALL
#endif

CUTSIGHT_LEXILLA_EXPORT int CUTSIGHT_LEXILLA_CALL GetLexerCount() { return 1; }

CUTSIGHT_LEXILLA_EXPORT void CUTSIGHT_LEXILLA_CALL GetLexerName(unsigned int index, char* name, int length) {
    if (!name || length <= 0) return;
    name[0] = '\0';
    if (index != 0) return;
    size_t copy = std::min(std::strlen(cutsight::kGCodeLexerName), static_cast<size_t>(length) - 1);
    std::memcpy(name, cutsight::kGCodeLexerName, copy);
    name[copy] = '\0';
}

CUTSIGHT_LEXILLA_EXPORT Scintilla::ILexer5* CUTSIGHT_LEXILLA_CALL CreateLexer(const char* name) {
    if (name && std::strcmp(name, cutsight::kGCodeLexerName) != 0) return nullptr;
    return cutsight::CreateGCodeLexer();
}
