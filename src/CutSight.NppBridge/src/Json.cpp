// CutSight Notepad++ bridge - the few JSON helpers the protocol needs.
// Copyright (C) 2026 Ovidiu (movidiu64). GPL-3.0-only.
#include "Json.h"

#include <charconv>
#include <cstdio>

namespace cutsight::json {

void AppendString(std::string& out, std::string_view utf8) {
    out.push_back('"');
    for (char ch : utf8) {
        unsigned char c = static_cast<unsigned char>(ch);
        switch (c) {
            case '"': out += "\\\""; break;
            case '\\': out += "\\\\"; break;
            case '\n': out += "\\n"; break;
            case '\r': out += "\\r"; break;
            case '\t': out += "\\t"; break;
            case '\b': out += "\\b"; break;
            case '\f': out += "\\f"; break;
            default:
                if (c < 0x20) {
                    char buf[8];
                    std::snprintf(buf, sizeof buf, "\\u%04x", c);
                    out += buf;
                } else {
                    out.push_back(ch);
                }
        }
    }
    out.push_back('"');
}

std::string Hello(int protocolVersion) {
    return "{\"type\":\"hello\",\"client\":\"notepad++\",\"version\":" + std::to_string(protocolVersion) + "}";
}

std::string Document(std::string_view pathUtf8, std::string_view textUtf8, long long revision) {
    std::string out;
    out.reserve(textUtf8.size() + pathUtf8.size() + 64);
    out += "{\"type\":\"document\",\"path\":";
    AppendString(out, pathUtf8);
    out += ",\"text\":";
    AppendString(out, textUtf8);
    if (revision) out += ",\"revision\":" + std::to_string(revision);
    out += "}";
    return out;
}

std::string OversizedDocument(std::string_view pathUtf8) {
    std::string out = "{\"type\":\"document\",\"path\":";
    AppendString(out, pathUtf8);
    out += ",\"text\":\"\",\"tooLarge\":true}";
    return out;
}

std::string Caret(long long line) { return "{\"type\":\"caret\",\"line\":" + std::to_string(line) + "}"; }

std::string Selection(long long first, long long last) {
    return "{\"type\":\"selection\",\"first\":" + std::to_string(first) + ",\"last\":" + std::to_string(last) + "}";
}

std::string Edited(long long revision, std::string_view problem) {
    std::string out = "{\"type\":\"edited\",\"revision\":" + std::to_string(revision) + ",\"problem\":";
    AppendString(out, problem);
    return out + "}";
}

namespace {

void SkipSpaces(std::string_view s, size_t& i) {
    while (i < s.size() && (s[i] == ' ' || s[i] == '\t' || s[i] == '\r' || s[i] == '\n')) ++i;
}

// Four hex digits at json[at…at+3] into value; false if they are not there.
bool Hex4(std::string_view json, size_t at, unsigned& value) {
    if (at + 4 > json.size()) return false;
    value = 0;
    for (size_t k = at; k < at + 4; ++k) {
        char c = json[k];
        unsigned digit = c >= '0' && c <= '9' ? unsigned(c - '0')
                       : c >= 'a' && c <= 'f' ? unsigned(c - 'a' + 10)
                       : c >= 'A' && c <= 'F' ? unsigned(c - 'A' + 10)
                       : 16u;
        if (digit > 15) return false;
        value = value * 16 + digit;
    }
    return true;
}

void AppendUtf8(std::string& out, unsigned cp) {
    if (cp < 0x80) {
        out.push_back(static_cast<char>(cp));
    } else if (cp < 0x800) {
        out.push_back(static_cast<char>(0xC0 | (cp >> 6)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else if (cp < 0x10000) {
        out.push_back(static_cast<char>(0xE0 | (cp >> 12)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    } else {
        out.push_back(static_cast<char>(0xF0 | (cp >> 18)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 12) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | ((cp >> 6) & 0x3F)));
        out.push_back(static_cast<char>(0x80 | (cp & 0x3F)));
    }
}

// Position just after `"key"` followed by optional spaces and ':' at the top level, or npos.
size_t FindValue(std::string_view json, std::string_view key) {
    int depth = 0;
    bool inString = false;
    for (size_t i = 0; i < json.size(); ++i) {
        char c = json[i];
        if (inString) {
            if (c == '\\') ++i;
            else if (c == '"') inString = false;
            continue;
        }
        if (c == '{' || c == '[') { ++depth; continue; }
        if (c == '}' || c == ']') { --depth; continue; }
        if (c != '"') continue;

        // A string at depth 1 that is followed by ':' is a key.
        size_t end = i + 1;
        while (end < json.size() && json[end] != '"') end += (json[end] == '\\') ? 2 : 1;
        if (end >= json.size()) return std::string_view::npos;
        std::string_view name = json.substr(i + 1, end - i - 1);
        size_t after = end + 1;
        SkipSpaces(json, after);
        if (depth == 1 && after < json.size() && json[after] == ':' && name == key) {
            ++after;
            SkipSpaces(json, after);
            return after;
        }
        i = end;  // skip the string (key or value)
    }
    return std::string_view::npos;
}

}  // namespace

namespace {

// The JSON string starting at json[i] ('"'), unescaped; i ends just after its closing quote.
std::optional<std::string> ReadStringAt(std::string_view json, size_t& i) {
    if (i >= json.size() || json[i] != '"') return std::nullopt;
    std::string value;
    for (++i; i < json.size(); ++i) {
        char c = json[i];
        if (c == '"') {
            ++i;
            return value;
        }
        if (c == '\\' && i + 1 < json.size()) {
            char e = json[++i];
            switch (e) {
                case 'n': value.push_back('\n'); break;
                case 'r': value.push_back('\r'); break;
                case 't': value.push_back('\t'); break;
                case 'b': value.push_back('\b'); break;
                case 'f': value.push_back('\f'); break;
                case 'u': {
                    // \uXXXX (System.Text.Json writes non-ASCII and some ASCII, like '+', this way),
                    // with surrogate pairs, as UTF-8.
                    unsigned cp = 0;
                    if (!Hex4(json, i + 1, cp)) { value.push_back('?'); break; }
                    i += 4;
                    unsigned low = 0;
                    if (cp >= 0xD800 && cp <= 0xDBFF && i + 2 < json.size() && json[i + 1] == '\\' && json[i + 2] == 'u'
                        && Hex4(json, i + 3, low) && low >= 0xDC00 && low <= 0xDFFF) {
                        cp = 0x10000 + ((cp - 0xD800) << 10) + (low - 0xDC00);
                        i += 6;
                    }
                    AppendUtf8(value, cp);
                    break;
                }
                default: value.push_back(e); break;
            }
        } else {
            value.push_back(c);
        }
    }
    return std::nullopt;
}

}  // namespace

std::optional<std::string> GetString(std::string_view json, std::string_view key) {
    size_t i = FindValue(json, key);
    if (i == std::string_view::npos) return std::nullopt;
    return ReadStringAt(json, i);
}

std::optional<long long> GetInteger(std::string_view json, std::string_view key) {
    size_t i = FindValue(json, key);
    if (i == std::string_view::npos) return std::nullopt;
    long long value = 0;
    auto parsed = std::from_chars(json.data() + i, json.data() + json.size(), value);
    if (parsed.ec != std::errc{}) return std::nullopt;
    i = static_cast<size_t>(parsed.ptr - json.data());
    SkipSpaces(json, i);
    if (i < json.size() && json[i] != ',' && json[i] != '}') return std::nullopt;
    return value;
}

bool GetTrue(std::string_view json, std::string_view key) {
    size_t i = FindValue(json, key);
    return i != std::string_view::npos && json.substr(i, 4) == "true";
}

// "codes": {"G98": "text", ...}: what the codes of the program do on its control. Optional; a
// malformed object is left out as a whole.
static void ReadCodes(std::string_view json, std::map<std::string, std::string>& codes) {
    size_t i = FindValue(json, "codes");
    if (i == std::string_view::npos || i >= json.size() || json[i++] != '{') return;
    std::map<std::string, std::string> read;
    SkipSpaces(json, i);
    while (i < json.size() && json[i] == '"') {
        auto key = ReadStringAt(json, i);
        SkipSpaces(json, i);
        if (!key || i >= json.size() || json[i++] != ':') return;
        SkipSpaces(json, i);
        auto value = ReadStringAt(json, i);
        if (!value) return;
        read[*key] = *value;
        SkipSpaces(json, i);
        if (i < json.size() && json[i] == ',') {
            ++i;
            SkipSpaces(json, i);
        }
    }
    if (i < json.size() && json[i] == '}') codes = std::move(read);
}

// Read one item at a time. Quoted braces, escapes and unknown nested fields
// must not split an item or turn message text into another marker.
std::optional<Diagnostics> ReadDiagnostics(std::string_view json) {
    auto path = GetString(json, "path");
    size_t i = FindValue(json, "items");
    if (!path || i >= json.size() || json[i++] != '[') return std::nullopt;
    Diagnostics result{*path, GetInteger(json, "revision").value_or(0), {}};
    SkipSpaces(json, i);
    if (i < json.size() && json[i] == ']') {
        ReadCodes(json, result.codes);
        return result;
    }
    while (i < json.size() && json[i] == '{') {
        size_t start = i++;
        int depth = 1;
        bool quoted = false;
        while (i < json.size() && depth > 0) {
            char ch = json[i++];
            if (quoted && ch == '\\' && i < json.size()) { ++i; continue; }
            if (ch == '"') quoted = !quoted;
            if (!quoted && ch == '{') ++depth;
            if (!quoted && ch == '}') --depth;
        }
        if (depth != 0) return std::nullopt;
        auto item = json.substr(start, i - start);
        auto line = GetInteger(item, "line");
        auto severity = GetString(item, "severity");
        auto message = GetString(item, "message");
        if (!line || *line < 0 || !severity || !message) return std::nullopt;
        if (*severity == "error" || *severity == "warning" || *severity == "info")
            result.items.push_back({*line, *severity, *message});
        SkipSpaces(json, i);
        if (i >= json.size()) return std::nullopt;
        if (json[i] == ']') {
            ReadCodes(json, result.codes);
            return result;
        }
        if (json[i++] != ',') return std::nullopt;
        SkipSpaces(json, i);
    }
    return std::nullopt;
}

std::optional<Edit> ReadEdit(std::string_view json) {
    auto path = GetString(json, "path");
    auto text = GetString(json, "text");
    auto revision = GetInteger(json, "revision");
    if (!path || !text || !revision) return std::nullopt;
    Edit result{*path, *revision, {}, GetTrue(json, "answer")};
    for (size_t at = 0; at < text->size();) {
        size_t end = text->find('\n', at);
        size_t tab = text->find('\t', at);
        if (end == std::string::npos) return std::nullopt;
        const bool removed = tab == std::string::npos || tab > end;
        if (removed) tab = end;
        long long line = -1;
        auto parsed = std::from_chars(text->data() + at, text->data() + tab, line);
        // Every line once and in order: nothing is written twice.
        if (parsed.ec != std::errc{} || parsed.ptr != text->data() + tab || line < 0 ||
            (!result.lines.empty() && line <= result.lines.back().first)) return std::nullopt;
        if (removed) result.lines.emplace_back(line, std::nullopt);
        else result.lines.emplace_back(line, text->substr(tab + 1, end - tab - 1));
        at = end + 1;
    }
    return result;
}

std::optional<Operation> ReadOperation(std::string_view json) {
    auto path = GetString(json, "path");
    auto revision = GetInteger(json, "revision");
    auto first = GetInteger(json, "first");
    auto last = GetInteger(json, "last");
    if (!path || !revision || !first || !last || (*first >= 0 && *last < *first)) return std::nullopt;
    return Operation{*path, *revision, *first, *last, GetInteger(json, "colour").value_or(0),
                     GetString(json, "text").value_or("")};
}

}  // namespace cutsight::json
