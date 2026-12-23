// CutSight Notepad++ bridge - the few JSON helpers the protocol needs.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#pragma once

#include <map>
#include <optional>
#include <string>
#include <string_view>
#include <utility>
#include <vector>

namespace cutsight::json {

// Appends a JSON string literal (with quotes). Input must be UTF-8; non-ASCII bytes pass through.
void AppendString(std::string& out, std::string_view utf8);

// {"type":"hello","client":"notepad++","version":1}
std::string Hello(int protocolVersion);
// {"type":"document","path":...,"text":...}
std::string Document(std::string_view pathUtf8, std::string_view textUtf8, long long revision = 0);
// A document with no text and an explicit size warning clears the previous path.
std::string OversizedDocument(std::string_view pathUtf8);
// {"type":"caret","line":N}
std::string Caret(long long line);
std::string Selection(long long first, long long last);

// Reads a top-level string field of a flat JSON object; nullopt if missing.
std::optional<std::string> GetString(std::string_view json, std::string_view key);
// Reads a top-level integer field of a flat JSON object; nullopt if missing.
std::optional<long long> GetInteger(std::string_view json, std::string_view key);
// Whether a top-level field of a flat JSON object is true; false if missing.
bool GetTrue(std::string_view json, std::string_view key);

struct DiagnosticItem {
    long long line;
    std::string severity;
    std::string message;
};
struct Diagnostics {
    std::string path;
    long long revision;
    std::vector<DiagnosticItem> items;
    std::map<std::string, std::string> codes;  // "G98" -> what it does on the program's control
};
std::optional<Diagnostics> ReadDiagnostics(std::string_view json);

// {"type":"edit","path":...,"revision":N,"text":"0\tN10 G0 X0\n4\t...\n7\n"}: new text for some lines of a document, with \r
// where it goes on a further line; a number without a tab takes the line away.
struct Edit {
    std::string path;
    long long revision;
    // Number (from 0), new text without its line end; none: the line is taken away.
    std::vector<std::pair<long long, std::optional<std::string>>> lines;
    bool answer = false;  // "answer":true: the viewer waits for Edited, and shows by itself what went wrong
};
std::optional<Edit> ReadEdit(std::string_view json);

// The answer to such an edit. problem: why nothing was done, "changed", "front", "readonly" or "characters"; empty when it was done.
std::string Edited(long long revision, std::string_view problem);

// {"type":"operation","path":...,"revision":N,"first":3,"last":80,"colour":16711680,"text":"Operation 1 of 4: ..."}
struct Operation {
    std::string path;
    long long revision = 0;
    long long first = -1, last = -1;  // lines from 0, both included; -1 for none
    long long colour = 0;             // 0xRRGGBB
    std::string text;
};
std::optional<Operation> ReadOperation(std::string_view json);

}  // namespace cutsight::json
