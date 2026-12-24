// CutSight Notepad++ bridge - tests for the texts of the plugin in Romanian.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include <cstdio>
#include <fstream>
#include <iterator>
#include <string>

#include "CodeTip.h"
#include "Texts.h"

using namespace cutsight;

static int failures = 0;
#define CHECK(condition)                                                     \
    do {                                                                     \
        if (!(condition)) {                                                  \
            std::fprintf(stderr, "line %d: %s\n", __LINE__, #condition);     \
            ++failures;                                                      \
        }                                                                    \
    } while (0)

static void Translated(const std::string& english) {
    if (Romanian(english)) return;
    std::fprintf(stderr, "no Romanian text for: %s\n", english.c_str());
    ++failures;
}

// The texts between `call` and its closing quote in a source file; literals that follow each other are one text.
static int TextsOf(const std::string& source, const std::string& call) {
    int found = 0;
    for (size_t at = source.find(call + "\""); at != std::string::npos; at = source.find(call + "\"", at)) {
        at += call.size();
        std::string text;
        while (at < source.size() && source[at] == '"') {
            for (++at; at < source.size() && source[at] != '"'; ++at) {
                if (source[at] != '\\') text += source[at];
                else text += source[++at] == 'n' ? '\n' : source[at];
            }
            at = source.find_first_not_of(" \r\n", at + 1);
        }
        Translated(text);
        ++found;
    }
    return found;
}

int main(int argc, char** argv) {
    // The choice of the viewer first, then Windows.
    CHECK(SpeaksRomanian(R"({ "Language": "ro", "Speed": 10 })", false));
    CHECK(!SpeaksRomanian(R"({ "Language": "en" })", true));
    CHECK(SpeaksRomanian(R"({ "Language": null })", true));
    CHECK(!SpeaksRomanian(R"({ "Language": null })", false));
    CHECK(SpeaksRomanian("", true));
    CHECK(!SpeaksRomanian("{ not a file of the viewer", false));

    CHECK(std::string(Romanian("G17 - XY plane")) == "G17 - Planul XY");
    CHECK(Romanian("not a text of the plugin") == nullptr);

    // Every text that the plugin can show has a Romanian one.
    std::ifstream file(argc > 1 ? argv[1] : "", std::ios::binary);
    const std::string plugin{std::istreambuf_iterator<char>(file), {}};
    CHECK(TextsOf(plugin, "Text(") >= 10);
    int codes = 0;
    for (char letter : {'G', 'M'})
        for (int number = 0; number < 100; ++number)
            if (auto tip = CodeTip(letter + std::to_string(number))) {
                Translated(tip);
                ++codes;
            }
    CHECK(codes == 30);
    for (const char* comment : {"(CUTSIGHT)", "(CUTSIGHT STOCK)", "(CUTSIGHT FIXTURE NONE)", "(CUTSIGHT VISE)", "(CUTSIGHT CLAMP)", "(CUTSIGHT WIRE)", "(CUTSIGHT GUIDES)", "(CUTSIGHT RATE)", "(CUTSIGHT MACHINE)", "(CUTSIGHT CONTROL)", "(CUTSIGHT TEMPLATE)",
                                "(CUTSIGHT G55)", "(CUTSIGHT T1)"}) {
        auto tip = SettingTip(comment, 3);
        CHECK(tip != nullptr);
        if (tip) Translated(tip);
    }

    std::wstring letters = L"\u0218\u0219\u021A\u021B\u0103x";
    LettersForAnsi(letters);
    CHECK(letters == L"\u015E\u015F\u0162\u0163\u0103x");

    if (failures) std::fprintf(stderr, "%d failure(s)\n", failures);
    return failures ? 1 : 0;
}
