// CutSight Notepad++ bridge - tests for the JSON helpers (platform independent).
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include "CodeTip.h"
#include <cstdio>
#include <cstdlib>
#include <string>

#include "Json.h"

using namespace cutsight::json;

static int failures = 0;

#define CHECK(cond)                                                       \
    do {                                                                  \
        if (!(cond)) {                                                    \
            std::fprintf(stderr, "%s:%d: CHECK(%s) failed\n", __FILE__, __LINE__, #cond); \
            ++failures;                                                   \
        }                                                                 \
    } while (0)

int main() {
    // Escaping: quotes, backslash, control characters; UTF-8 passes through.
    std::string s;
    AppendString(s, "a\"b\\c\nd\re\tf\x01g \xC8\x9B");
    CHECK(s == "\"a\\\"b\\\\c\\nd\\re\\tf\\u0001g \xC8\x9B\"");

    CHECK(Hello(1) == "{\"type\":\"hello\",\"client\":\"notepad++\",\"version\":1}");
    CHECK(Caret(42) == "{\"type\":\"caret\",\"line\":42}");
    CHECK(Selection(0, 9) == "{\"type\":\"selection\",\"first\":0,\"last\":9}");
    CHECK(Document("C:\\p\\a.nc", "G1 X1\r\n") ==
          "{\"type\":\"document\",\"path\":\"C:\\\\p\\\\a.nc\",\"text\":\"G1 X1\\r\\n\"}");

    CHECK(OversizedDocument("C:\\p\\a.nc") ==
          "{\"type\":\"document\",\"path\":\"C:\\\\p\\\\a.nc\",\"text\":\"\",\"tooLarge\":true}");

    CHECK(GetInteger(Document("a", "G1", 42), "revision") == 42);
    auto report = ReadDiagnostics(R"({"type":"diagnostics","path":"a.nc","revision":42,"items":[{"line":0,"severity":"warning","message":"} \"quoted\" \u021b"},{"line":2,"severity":"error","message":"missing"}]})");
    CHECK(report && report->revision == 42 && report->path == "a.nc" && report->items.size() == 2);
    CHECK(report && report->items.size() == 2 && report->items[0].message == "} \"quoted\" \xC8\x9B");
    auto clear = ReadDiagnostics(R"({"path":"a.nc","items":[]})");
    CHECK(clear && clear->items.empty());
    CHECK(!ReadDiagnostics(R"({"path":"a.nc","items":[{"line":-1}]})"));
    CHECK(!ReadDiagnostics(R"({"path":"a.nc","items":[{"message":"unterminated})"));
    CHECK(cutsight::CodeAt("N1g01X2", 4) == "G1");
    CHECK(cutsight::CodeTip(cutsight::CodeAt("N1g01X2", 4)) != nullptr);
    CHECK(cutsight::CodeAt("(G01) M03", 2).empty());
    CHECK(cutsight::CodeAt("(G01) M03", 7) == "M3");
    CHECK(cutsight::CodeAt("G90.1", 1) == "G90.1");
    CHECK(cutsight::CodeTip("G90.1") == nullptr);
    CHECK(cutsight::CodeAt("G1 ; M30", 5).empty());
    CHECK(cutsight::CodeAt("GOTO 10", 1).empty());
    CHECK(cutsight::CodeAt("N10 G98 L1", 5) == "G98");

    // The codes of the program's control come with the diagnostics.
    auto withCodes = ReadDiagnostics(
        R"({"path":"a.i","items":[],"codes":{"G98":"Label \"L\" \u021b","M6":"Tool change"}})");
    CHECK(withCodes && withCodes->codes.size() == 2 && withCodes->codes["M6"] == "Tool change");
    CHECK(withCodes && withCodes->codes["G98"] == "Label \"L\" \xC8\x9B");
    auto broken = ReadDiagnostics(R"({"path":"a.i","items":[],"codes":{"G98":1}})");
    CHECK(broken && broken->codes.empty());

    // Reading what System.Text.Json writes.
    std::string gotoLine = "{\"type\":\"goto\",\"line\":17}";
    CHECK(GetString(gotoLine, "type") == std::string("goto"));
    CHECK(GetInteger(gotoLine, "line") == 17LL);
    CHECK(!GetInteger(gotoLine, "missing").has_value());
    CHECK(!GetTrue(gotoLine, "follow"));
    CHECK(GetTrue("{\"type\":\"goto\",\"line\":17,\"follow\":true}", "follow"));
    CHECK(!GetTrue("{\"follow\":false,\"line\":17}", "follow"));

    // Spaces, field order, negative numbers, keys inside nested objects and strings are not top-level.
    std::string tricky = "{ \"note\" : \"\\\"line\\\": 5\", \"nested\": {\"line\": 9}, \"line\" : -3, \"type\":\"goto\" }";
    CHECK(GetInteger(tricky, "line") == -3LL);
    CHECK(GetString(tricky, "type") == std::string("goto"));
    CHECK(GetString(tricky, "note") == std::string("\"line\": 5"));

    // \u escapes as System.Text.Json writes them: '+' and non-ASCII (ț, and a surrogate pair).
    std::string open = "{\"type\":\"open\",\"path\":\"C:\\\\Notepad\\u002B\\u002B\\\\\\u021B \\uD83D\\uDE00.nc\"}";
    CHECK(GetString(open, "path") == std::string("C:\\Notepad++\\\xC8\x9B \xF0\x9F\x98\x80.nc"));
    CHECK(GetString("{\"p\":\"\\u00\"}", "p") == std::string("?00"));

    auto edit = ReadEdit(R"({"type":"edit","path":"a.nc","revision":7,"text":"0\tN10 G0 X\u002B5 (\u021B\tx)\n12\t\n"})");
    CHECK(edit && edit->path == "a.nc" && edit->revision == 7 && edit->lines.size() == 2);
    CHECK(edit && edit->lines.size() == 2 && edit->lines[0].first == 0 && edit->lines[0].second == "N10 G0 X+5 (\xC8\x9B\tx)");
    CHECK(edit && edit->lines.size() == 2 && edit->lines[1].first == 12 && edit->lines[1].second == "");
    edit = ReadEdit(R"({"type":"edit","path":"a.nc","revision":7,"text":"1\tO1\r(A)\n4\n9\tX\n"})");
    CHECK(edit && edit->lines.size() == 3 && edit->lines[0].second == "O1\r(A)" && !edit->lines[1].second && edit->lines[2].first == 9);
    CHECK(edit && !edit->answer);
    edit = ReadEdit(R"({"type":"edit","path":"a.nc","revision":7,"text":"4\n","answer":true})");
    CHECK(edit && edit->answer);
    CHECK(Edited(7, "readonly") == R"({"type":"edited","revision":7,"problem":"readonly"})");
    CHECK(!ReadEdit(R"({"type":"edit","path":"a.nc","revision":7,"text":"3a\n"})"));
    CHECK(!ReadEdit(R"({"type":"edit","path":"a.nc","revision":7,"text":"3\ta\n3\tb\n"})"));
    CHECK(!ReadEdit(R"({"type":"edit","path":"a.nc","revision":7,"text":"3\ta"})"));
    CHECK(!ReadEdit(R"({"type":"edit","path":"a.nc","text":"3\ta\n"})"));

    auto operation = ReadOperation(R"({"type":"operation","path":"a.nc","revision":7,"first":3,"last":80,"colour":16711680,"text":"Operation 1"})");
    CHECK(operation && operation->first == 3 && operation->last == 80 && operation->colour == 0xFF0000 && operation->text == "Operation 1");
    CHECK(ReadOperation(R"({"path":"a.nc","revision":7,"first":-1,"last":-1})").has_value());
    CHECK(!ReadOperation(R"({"path":"a.nc","revision":7,"first":9,"last":3})"));
    CHECK(!ReadOperation(R"({"path":"a.nc","first":1,"last":3})"));

    auto tip = [](const char* line, size_t at) { auto text = cutsight::SettingTip(line, at); return std::string(text ? text : ""); };
    CHECK(tip("(CUTSIGHT T1 D10)", 12).find("HOLDER") != std::string::npos);
    CHECK(tip("; cutsight stock D60 L40", 4).find("STOCK") == 0);
    CHECK(tip("(CUTSIGHT)", 3).find("CUTSIGHT") == 0);
    CHECK(tip("G1 X5 (CUTSIGHT WIRE D0.25)", 1).empty());
    CHECK(tip("(A) (CUTSIGHT WIRE D0.25)", 8).find("WIRE") == 0);
    CHECK(tip("(CUTSIGHT CLAMP X0)", 4).find("CLAMP") == 0);
    CHECK(tip("; CUTSIGHT GUIDES U120", 4).find("GUIDES") == 0);
    CHECK(tip("(CUTSIGHT MACHINE Haas VF-2)", 4).find("MACHINE") == 0);
    CHECK(tip("(T1 D10)", 2).empty());
    CHECK(tip("(CUTSIGHT T1", 5).find("T - ") == 0);

    // Malformed input does not crash.
    CHECK(!GetString("{\"type\":", "type").has_value());
    CHECK(!GetInteger("{\"line\":\"x\"}", "line").has_value());
    CHECK(!GetString("", "type").has_value());

    if (failures) {
        std::fprintf(stderr, "%d check(s) failed\n", failures);
        return EXIT_FAILURE;
    }
    std::puts("json: all checks passed");
    return EXIT_SUCCESS;
}
