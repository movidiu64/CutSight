// CutSight Notepad++ bridge - the G-code lexer through Scintilla's ILexer5 interface.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include <cstdio>
#include <cstdlib>
#include <cstdint>  // Sci_Position.h needs intptr_t
#include <cstring>
#include <string>
#include <vector>

#include "GCodeLexer.h"
#include "Scintilla.h"
#include "GCodeStyler.h"
#include "ILexer.h"

#ifdef _WIN32
#define LEXILLA_CALL __stdcall
#else
#define LEXILLA_CALL
#endif
extern "C" int LEXILLA_CALL GetLexerCount();
extern "C" void LEXILLA_CALL GetLexerName(unsigned int index, char* name, int length);
extern "C" Scintilla::ILexer5* LEXILLA_CALL CreateLexer(const char* name);

namespace {

// The parts of Scintilla's document the lexer uses.
class Document final : public Scintilla::IDocument {
public:
    explicit Document(std::string text) : text_(std::move(text)), styles_(text_.size(), '\x7f') {}
    const std::string& Styles() const { return styles_; }

    int SCI_METHOD Version() const override { return Scintilla::dvRelease4; }
    void SCI_METHOD SetErrorStatus(int) override {}
    Sci_Position SCI_METHOD Length() const override { return static_cast<Sci_Position>(text_.size()); }
    void SCI_METHOD GetCharRange(char* buffer, Sci_Position position, Sci_Position length) const override {
        std::memcpy(buffer, text_.data() + position, static_cast<size_t>(length));
    }
    char SCI_METHOD StyleAt(Sci_Position position) const override { return styles_[static_cast<size_t>(position)]; }
    Sci_Position SCI_METHOD LineFromPosition(Sci_Position position) const override {
        Sci_Position line = 0;
        for (Sci_Position i = 0; i < position; ++i)
            if (text_[static_cast<size_t>(i)] == '\n') ++line;
        return line;
    }
    Sci_Position SCI_METHOD LineStart(Sci_Position line) const override {
        Sci_Position i = 0;
        for (; line > 0 && i < Length(); ++i)
            if (text_[static_cast<size_t>(i)] == '\n') --line;
        return i;
    }
    int SCI_METHOD GetLevel(Sci_Position line) const override { return At(levels_, line); }
    int SCI_METHOD SetLevel(Sci_Position line, int level) override { return Put(levels_, line, level); }
    int SCI_METHOD GetLineState(Sci_Position line) const override { return At(states_, line); }
    int SCI_METHOD SetLineState(Sci_Position line, int state) override { return Put(states_, line, state); }
    void SCI_METHOD StartStyling(Sci_Position position) override { position_ = position; }
    bool SCI_METHOD SetStyleFor(Sci_Position length, char style) override {
        for (Sci_Position i = 0; i < length; ++i) styles_[static_cast<size_t>(position_++)] = style;
        return true;
    }
    bool SCI_METHOD SetStyles(Sci_Position length, const char* styles) override {
        for (Sci_Position i = 0; i < length; ++i) styles_[static_cast<size_t>(position_++)] = styles[i];
        return true;
    }
    void SCI_METHOD DecorationSetCurrentIndicator(int) override {}
    void SCI_METHOD DecorationFillRange(Sci_Position, int, Sci_Position) override {}
    void SCI_METHOD ChangeLexerState(Sci_Position, Sci_Position) override {}
    int SCI_METHOD CodePage() const override { return 65001; }
    bool SCI_METHOD IsDBCSLeadByte(char) const override { return false; }
    const char* SCI_METHOD BufferPointer() override { return text_.c_str(); }
    int SCI_METHOD GetLineIndentation(Sci_Position) override { return 0; }
    Sci_Position SCI_METHOD LineEnd(Sci_Position line) const override {
        Sci_Position i = LineStart(line);
        while (i < Length() && text_[static_cast<size_t>(i)] != '\n' && text_[static_cast<size_t>(i)] != '\r') ++i;
        return i;
    }
    Sci_Position SCI_METHOD GetRelativePosition(Sci_Position start, Sci_Position offset) const override { return start + offset; }
    int SCI_METHOD GetCharacterAndWidth(Sci_Position position, Sci_Position* width) const override {
        if (width) *width = 1;
        return static_cast<unsigned char>(text_[static_cast<size_t>(position)]);
    }

private:
    static int At(const std::vector<int>& v, Sci_Position line) {
        return line >= 0 && static_cast<size_t>(line) < v.size() ? v[static_cast<size_t>(line)] : 0;
    }
    static int Put(std::vector<int>& v, Sci_Position line, int value) {
        if (static_cast<size_t>(line) >= v.size()) v.resize(static_cast<size_t>(line) + 1, 0);
        int old = v[static_cast<size_t>(line)];
        v[static_cast<size_t>(line)] = value;
        return old;
    }
    std::vector<int> levels_, states_;
    std::string text_;
    std::string styles_;
    Sci_Position position_ = 0;
};

int failures = 0;

#define CHECK(cond)                                                                       \
    do {                                                                                  \
        if (!(cond)) {                                                                    \
            std::fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #cond); \
            ++failures;                                                                   \
        }                                                                                 \
    } while (0)

}  // namespace

int main(int argc, char** argv) {
    // Exports as Notepad++ sees them.
    CHECK(GetLexerCount() == 1);
    char name[64] = "";
    GetLexerName(0, name, sizeof name);
    CHECK(std::strcmp(name, "G-code") == 0);
    char tiny[3] = "xx";
    GetLexerName(0, tiny, sizeof tiny);
    CHECK(std::strcmp(tiny, "G-") == 0);
    CHECK(CreateLexer("cpp") == nullptr);

    Scintilla::ILexer5* lexer = CreateLexer("G-code");
    CHECK(lexer != nullptr);
    CHECK(lexer->Version() == Scintilla::lvRelease5);
    CHECK(std::strcmp(lexer->GetName(), "G-code") == 0);
    CHECK(lexer->NamedStyles() == cutsight::gcode::StyleCount);

    // Scintilla asks to restyle from the middle of line 2: the lexer goes back to the line start.
    std::string text = "G0 X1\nG1 Y2 F100\nM30\n";
    Document doc(text);
    size_t from = text.find("Y2");
    lexer->Lex(static_cast<Sci_PositionU>(from), static_cast<Sci_Position>(text.size() - from), 0, &doc);
    const std::string& s = doc.Styles();
    CHECK(s[0] == '\x7f');                                   // line 1 untouched
    CHECK(s[text.find("G1")] == cutsight::gcode::GLinear);  // line 2 restyled from its start
    CHECK(s[text.find("Y2")] == cutsight::gcode::Axis);
    CHECK(s[text.find("F100")] == cutsight::gcode::FeedSpeed);
    CHECK(s[text.find("M30")] == cutsight::gcode::MStop);

    // Folding: one block per tool, from its tool change to the next one or the program end.
    std::string program = "O1\nT1 M6\nG0 X1\nG1 X2\nT2 M06 (NEXT)\nG0 X3\nM30\n%\n";
    Document folded(program);
    lexer->Fold(0, static_cast<Sci_Position>(program.size()), 0, &folded);
    CHECK(folded.GetLevel(0) == SC_FOLDLEVELBASE);                               // O1
    CHECK(folded.GetLevel(1) == (SC_FOLDLEVELBASE | SC_FOLDLEVELHEADERFLAG));    // T1 M6
    CHECK(folded.GetLevel(2) == SC_FOLDLEVELBASE + 1);
    CHECK(folded.GetLevel(4) == (SC_FOLDLEVELBASE | SC_FOLDLEVELHEADERFLAG));    // T2 M06
    CHECK(folded.GetLevel(6) == SC_FOLDLEVELBASE + 1);                           // M30 closes the block
    CHECK(folded.GetLevel(7) == SC_FOLDLEVELBASE);                               // %
    lexer->Release();

    // An old CutSight.xml gets the new styles and extensions, keeping the user's own.
    std::string old =
        "<NotepadPlus><Languages><Language name=\"G-code\" ext=\"nc myext\" commentLine=\";\" /></Languages>\n"
        "<LexerStyles><LexerType name=\"G-code\" desc=\"G-code (CutSight)\" excluded=\"no\">\n"
        "            <WordsStyle name=\"Default\" styleID=\"0\" fgColor=\"123456\" fontStyle=\"0\" />\n"
        "        </LexerType>\n</LexerStyles></NotepadPlus>\n";
    std::string upgraded = cutsight::UpgradeLexerConfig(old);
    CHECK(upgraded.find("fgColor=\"123456\"") != std::string::npos);
    CHECK(upgraded.find("styleID=\"17\"") != std::string::npos);
    CHECK(upgraded.find("ext=\"nc myext ngc") != std::string::npos);
    CHECK(upgraded.find(" pm i prg\"") != std::string::npos);
    CHECK(cutsight::UpgradeLexerConfig(upgraded) == upgraded);

    // The style file: written to a path when given (CI checks it with an XML parser).
    std::string xml = cutsight::LexerConfigXml();
    CHECK(xml.find("<LexerType name=\"G-code\"") != std::string::npos);
    CHECK(xml.find("styleID=\"15\"") != std::string::npos);
    if (argc > 1) {
        if (FILE* f = std::fopen(argv[1], "wb")) {
            std::fwrite(xml.data(), 1, xml.size(), f);
            std::fclose(f);
        }
    }

    if (failures) {
        std::fprintf(stderr, "%d check(s) failed\n", failures);
        return EXIT_FAILURE;
    }
    std::puts("lexer: all checks passed");
    return EXIT_SUCCESS;
}
