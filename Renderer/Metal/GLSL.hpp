#pragma once
#include "Prelude.hpp"
#include <algorithm>
#include <cctype>
#include <cstdlib>
#include <map>
#include <optional>
#include <set>
#include <string>
#include <string_view>
#include <vector>

/// The shaders of GLES.hpp and its modes as text for Metal. Global names of OpenGL's language stay visible in every function, and Metal's has
/// no such names, so the whole shader becomes a structure: its uniforms, inputs and outputs are members, its functions are methods, and an entry
/// point fills one, calls `main` and returns the outputs. The words of the language that Metal does not have come from Prelude.hpp.
namespace milk::metal {
struct Kind {
    int size, align;  // in the buffer of the uniforms
    bool isSampler = false, isVolume = false;
};
inline const Kind* kind(const std::string& type) {
    static const std::map<std::string, Kind> kinds{
        {"float", {4, 4}}, {"int", {4, 4}}, {"uint", {4, 4}}, {"bool", {4, 4}}, {"vec2", {8, 8}}, {"ivec2", {8, 8}}, {"uvec2", {8, 8}},
        {"vec3", {16, 16}}, {"ivec3", {16, 16}}, {"vec4", {16, 16}}, {"ivec4", {16, 16}}, {"uvec4", {16, 16}}, {"mat2", {16, 8}},
        {"mat3", {48, 16}}, {"mat4", {64, 16}}, {"mat3x4", {48, 16}}, {"mat4x3", {64, 16}},
        {"sampler2D", {0, 1, true}}, {"isampler2D", {0, 1, true}}, {"usampler2D", {0, 1, true}}, {"sampler3D", {0, 1, true, true}}};
    const auto it = kinds.find(type);
    return it == kinds.end() ? nullptr : &it->second;
}

struct Variable {
    std::string type, name;
    int count = 0;       // of an array, else 0
    int location = -1;
    bool isFlat = false, isRead = false;  // `inout`: the shader reads the target
};
struct Block { std::string name, type, member; };

/// The name in the text for Metal: some words mean something there, but can be names in OpenGL's language.
inline std::string allowed(const std::string& word) {
    static const std::set<std::string> taken{"kernel", "vertex", "fragment", "constant", "device", "thread", "threadgroup", "ray_data", "object_data", "sampler", "new",
        "delete", "operator", "private", "protected", "friend", "virtual", "explicit", "export", "mutable", "register", "signed", "typeid", "typename",
        "auto", "char", "wchar_t", "bitand", "bitor", "and", "or", "xor", "compl", "and_eq", "or_eq", "xor_eq", "not_eq", "try", "catch", "throw",
        "constexpr", "decltype", "nullptr", "alignas", "alignof", "static_assert", "thread_local", "noexcept", "ushort", "uchar", "ulong", "size_t",
        "ptrdiff_t", "bfloat", "asm", "import", "module", "requires", "concept", "assert", "NAN", "INFINITY", "metal"};
    if (word == "main") return "md_entry";
    if (word == "not") return "md_not";
    return taken.count(word) ? word + "_md" : word;
}

/// A shader between its text and that of Metal: the declarations, and the rest with their members.
struct Shader {
    std::vector<Variable> uniforms, inputs, outputs;
    std::vector<Block> blocks;
    std::string body, error;
    bool isVertex = false;
};

/// `#if` and its relatives, with the numbers of `#define`. The other lines stay.
class Conditions {
    std::map<std::string, std::string> names{{"__VERSION__", "320"}, {"GL_ES", "1"}};
    std::string_view text;
    size_t at = 0;

    void skip() { while (at < text.size() && std::isspace(static_cast<unsigned char>(text[at]))) ++at; }
    bool take(std::string_view word) {
        skip();
        if (text.substr(at, word.size()) != word) return false;
        at += word.size();
        return true;
    }
    std::string word() {
        skip();
        const size_t from = at;
        while (at < text.size() && (std::isalnum(static_cast<unsigned char>(text[at])) || text[at] == '_')) ++at;
        return std::string(text.substr(from, at - from));
    }
    long primary() {
        if (take("!")) return !primary();
        if (take("-")) return -primary();
        if (take("(")) { const long value = expression(0); take(")"); return value; }
        std::string name = word();
        if (name == "defined") {
            const bool open = take("(");
            name = word();
            if (open) take(")");
            return names.count(name);
        }
        for (int i = 0; i < 8 && names.count(name); ++i) name = names[name];
        return std::strtol(name.c_str(), nullptr, 0);
    }
    long expression(int least) {
        static constexpr struct { const char* text; int rank; } signs[]{{"||", 1}, {"&&", 2}, {"==", 4}, {"!=", 4}, {"<=", 5}, {">=", 5}, {"<", 5}, {">", 5}, {"&", 3}, {"+", 6}, {"-", 6}};
        long left = primary();
        while (true) {
            skip();
            int found = -1;
            for (int i = 0; i < int(std::size(signs)) && found < 0; ++i) if (text.substr(at, std::char_traits<char>::length(signs[i].text)) == signs[i].text) found = i;
            if (found < 0 || signs[found].rank <= least) return left;
            take(signs[found].text);
            const long right = expression(signs[found].rank);
            switch (found) {
                case 0: left = left || right; break;
                case 1: left = left && right; break;
                case 2: left = left == right; break;
                case 3: left = left != right; break;
                case 4: left = left <= right; break;
                case 5: left = left >= right; break;
                case 6: left = left < right; break;
                case 7: left = left > right; break;
                case 8: left = left & right; break;
                case 9: left = left + right; break;
                default: left = left - right;
            }
        }
    }
    bool holds(std::string_view line) {
        text = line;
        at = 0;
        return expression(0) != 0;
    }

public:
    std::string run(const std::string& source) {
        std::string out;
        struct Level { bool outer, taken, on; };
        std::vector<Level> levels;
        bool on = true;
        for (size_t from = 0; from < source.size();) {
            size_t end = source.find('\n', from);
            if (end == std::string::npos) end = source.size();
            const std::string line = source.substr(from, end - from);
            from = end + 1;
            size_t hash = line.find_first_not_of(" \t");
            if (hash == std::string::npos || line[hash] != '#') {
                if (on) out += line;
                out += '\n';
                continue;
            }
            text = std::string_view(line).substr(hash + 1);
            at = 0;
            const std::string what = word();
            const std::string rest(text.substr(at));
            if (what == "ifdef" || what == "ifndef" || what == "if") {
                bool value = false;
                if (on) {
                    if (what == "if") value = holds(rest);
                    else { value = names.count(word()) != 0; if (what == "ifndef") value = !value; }
                }
                levels.push_back({on, value, value});
                on = on && value;
            } else if ((what == "else" || what == "elif") && !levels.empty()) {
                auto& level = levels.back();
                const bool value = level.outer && !level.taken && (what == "else" || holds(rest));
                level.taken = level.taken || value;
                on = value;
            } else if (what == "endif" && !levels.empty()) {
                on = levels.back().outer;
                levels.pop_back();
            } else if (on && what == "define") {
                const std::string name = word();
                const bool isFunction = at < text.size() && text[at] == '(';
                std::string value(text.substr(at));
                value.erase(0, value.find_first_not_of(" \t"));
                if (const auto comment = value.find("//"); comment != std::string::npos) value.erase(comment);
                while (!value.empty() && std::isspace(static_cast<unsigned char>(value.back()))) value.pop_back();
                names[name] = isFunction ? "" : value;
                out += line;
            } else if (on && what == "undef") {
                names.erase(word());
                out += line;
            } // else #version, #extension, #pragma and #line, which mean nothing here
            out += '\n';
        }
        return out;
    }
};

class Reader {
    struct Token { std::string text; bool isWord; size_t from, end; };
    std::string source;
    std::vector<Token> tokens;
    std::set<std::string> structures;
    Shader& result;

    static bool letter(char c) { return std::isalnum(static_cast<unsigned char>(c)) || c == '_'; }

    /// Takes the comments away and joins the lines of a macro.
    static std::string plain(const std::string& text) {
        std::string out;
        for (size_t i = 0; i < text.size();) {
            if (text.compare(i, 2, "//") == 0) while (i < text.size() && text[i] != '\n') ++i;
            else if (text.compare(i, 2, "/*") == 0) {
                const size_t end = text.find("*/", i + 2);
                out += ' ';
                for (; i < std::min(end, text.size()); ++i) if (text[i] == '\n') out += '\n';
                i = end == std::string::npos ? text.size() : end + 2;
            } else if (text.compare(i, 2, "\\\n") == 0) { out += ' '; i += 2; }
            else out += text[i++];
        }
        return out;
    }

    void split(const std::string& text) {
        bool start = true;
        for (size_t i = 0; i < text.size();) {
            const char c = text[i];
            if (c == '\n') { start = true; ++i; continue; }
            if (std::isspace(static_cast<unsigned char>(c))) { ++i; continue; }
            size_t end = i + 1;
            if (c == '#' && start) {
                end = std::min(text.find('\n', i), text.size());
                tokens.push_back({text.substr(i, end - i), false, i, end});
            } else if (std::isdigit(static_cast<unsigned char>(c)) || (c == '.' && end < text.size() && std::isdigit(static_cast<unsigned char>(text[end])))) {
                while (end < text.size() && (letter(text[end]) || text[end] == '.' || ((text[end] == '+' || text[end] == '-') && (text[end - 1] == 'e' || text[end - 1] == 'E') && text.compare(i, 2, "0x")))) ++end;
                tokens.push_back({text.substr(i, end - i), false, i, end});
            } else if (letter(c)) {
                while (end < text.size() && letter(text[end])) ++end;
                tokens.push_back({text.substr(i, end - i), true, i, end});
            } else tokens.push_back({std::string(1, c), false, i, end});
            start = false;
            i = end;
        }
    }

    static bool ignored(const std::string& word) {
        return word == "highp" || word == "mediump" || word == "lowp" || word == "precise" || word == "invariant" || word == "smooth";
    }
    static std::string renamed(const std::string& text) {
        std::string out;
        for (size_t i = 0; i < text.size();) {
            if (!letter(text[i])) { out += text[i++]; continue; }
            size_t end = i;
            while (end < text.size() && letter(text[end])) ++end;
            const std::string word = text.substr(i, end - i);
            if (std::isdigit(static_cast<unsigned char>(word[0]))) out += word;
            else if (!ignored(word)) out += allowed(word);
            i = end;
        }
        return out;
    }

    size_t skipTo(size_t i, const char* open, const char* close) const {
        int depth = 0;
        for (; i < tokens.size(); ++i) {
            if (tokens[i].text == open) ++depth;
            else if (tokens[i].text == close && --depth == 0) return i;
        }
        return tokens.size();
    }

    /// The changes of a declaration of variables whose type is at `i`: text in place of a token, and text before one. In OpenGL's language a name
    /// starts to mean the variable after its first value, and a variable without a value is 0 in browsers and with most drivers.
    void declared(size_t i, size_t end, std::map<size_t, std::string>& instead, std::map<size_t, std::string>& before) const {
        for (size_t at = i + 1; at + 1 < end && tokens[at].isWord;) {
            const size_t name = at++;
            if (tokens[at].text == "(") return;  // a function
            const bool isArray = tokens[at].text == "[";
            if (isArray) at = skipTo(at, "[", "]") + 1;
            if (at >= end) return;
            if (tokens[at].text != "=") {
                if (tokens[at].text != "," && tokens[at].text != ";") return;
                before[at] = " = {}";
            } else {
                if (at + 1 < end && tokens[at + 1].text == "{") { result.error = "A list in braces cannot be the value of " + tokens[name].text; return; }
                bool isOwn = false;
                int depth = 0;
                for (++at; at < end; ++at) {
                    const auto& t = tokens[at].text;
                    if (t == "(" || t == "[") ++depth;
                    else if (t == ")" || t == "]") --depth;
                    else if (!depth && (t == "," || t == ";")) break;
                    else isOwn = isOwn || (t == tokens[name].text && tokens[at - 1].text != ".");
                }
                if (isOwn && !isArray && at < end) {
                    const std::string first = "md_own" + std::to_string(name);
                    instead[name] = first;
                    before[at] = ", " + allowed(tokens[name].text) + " = " + first;
                }
            }
            if (at >= end || tokens[at].text != ",") return;
            ++at;
        }
    }

    /// Tokens `from` to `end` as Metal has them. The spaces and lines stay, so that a message of the compiler finds its place.
    std::string code(size_t from, size_t end) const {
        std::string out;
        if (from >= end) return out;
        int depth = 0;
        std::set<size_t> braces;
        std::map<size_t, std::string> instead, before;
        const bool isStructure = tokens[from].text == "struct";
        for (size_t i = from; i < end; ++i) {
            const auto& token = tokens[i];
            if (i > from) out += source.substr(tokens[i - 1].end, token.from - tokens[i - 1].end);
            if (token.text[0] == '#') { out += renamed(token.text); continue; }
            if (const auto text = before.find(i); text != before.end()) out += text->second;
            if (const auto text = instead.find(i); text != instead.end()) { out += text->second; continue; }
            if (token.text == "(") ++depth;
            if (token.text == ")") --depth;
            if (const auto brace = braces.find(i); brace != braces.end()) { out += token.text == "(" ? "{" : "}"; continue; }
            if (!token.isWord) { out += token.text; continue; }
            const std::string next = i + 1 < end ? tokens[i + 1].text : "";
            if (ignored(token.text)) continue;
            // int[6](a, ...)
            if (next == "[" && (kind(token.text) || token.text.compare(0, 5, "float") == 0)) {
                const size_t close = skipTo(i + 1, "[", "]");
                if (close + 1 < end && tokens[close + 1].text == "(") {
                    braces.insert(close + 1);
                    braces.insert(skipTo(close + 1, "(", ")"));
                    i = close;
                    continue;
                }
            }
            if (next == "(" && structures.count(token.text)) {
                braces.insert(i + 1);
                braces.insert(skipTo(i + 1, "(", ")"));
            }
            const bool isType = i + 1 < end && tokens[i + 1].isWord;
            if (isType && !depth && !isStructure && (kind(token.text) || structures.count(token.text) || token.text.compare(0, 5, "float") == 0)) declared(i, end, instead, before);
            if (depth > 0 && isType && (token.text == "in" || token.text == "const")) continue;
            if (depth > 0 && isType && (token.text == "out" || token.text == "inout")) {
                size_t type = i + 1;
                while (type < end && ignored(tokens[type].text)) ++type;
                out += "thread " + tokens[type].text + "& ";
                i = type;
                continue;
            }
            if (token.text == "discard") { out += "discard_fragment()"; continue; }
            if (i > from && tokens[i - 1].text == ".") {
                // OpenGL also names the parts of a vector s, t, p and q.
                const std::string owner = i > from + 1 ? tokens[i - 2].text : "";
                const bool isMember = owner == "_c" || owner == "md_in" || owner == "md_u";
                if (!isMember && token.text.size() <= 4 && token.text.find_first_not_of("stpq") == std::string::npos) {
                    for (const char c : token.text) out += c == 's' ? 'x' : c == 't' ? 'y' : c == 'p' ? 'z' : 'w';
                    continue;
                }
            }
            out += allowed(token.text);
        }
        return out;
    }

    /// `uniform`, `in` and `out` at `i`, whose declaration ends before `end`.
    void declare(size_t i, size_t end, int location, bool isFlat) {
        const std::string what = tokens[i++].text;
        while (i < end && ignored(tokens[i].text)) ++i;
        if (i + 1 >= end) { result.error = "A declaration without a name"; return; }
        Variable v;
        v.type = tokens[i++].text;
        v.location = location;
        v.isFlat = isFlat;
        v.isRead = what == "inout";
        if (!kind(v.type)) { result.error = "The type of a declaration is not known: " + v.type; return; }
        while (i < end) {
            v.name = tokens[i++].text;
            v.count = 0;
            if (i < end && tokens[i].text == "[") {
                v.count = std::atoi(tokens[i + 1].text.c_str());
                i = skipTo(i, "[", "]") + 1;
            }
            auto& list = what == "uniform" ? result.uniforms : what == "in" ? result.inputs : result.outputs;
            // A name that nothing reads takes no place.
            if (what != "uniform" || uses(v.name) > 1) {
                list.push_back(v);
                const std::string size = v.count ? "[" + std::to_string(v.count) + "]" : "";
                result.body += v.count && what == "uniform" ? "constant " + v.type + "* " + allowed(v.name) + "; " : v.type + " " + allowed(v.name) + size + (what == "uniform" ? "; " : " = {}; ");
            }
            if (i < end && tokens[i].text == ",") ++i;
        }
    }
    int uses(const std::string& name) const {
        int count = 0;
        for (const auto& token : tokens) {
            if (token.isWord) count += token.text == name;
            else if (token.text[0] == '#') {
                for (size_t at = 0; (at = token.text.find(name, at)) != std::string::npos; at += name.size())
                    count += !letter(token.text[at - 1]) && (at + name.size() == token.text.size() || !letter(token.text[at + name.size()]));
            }
        }
        return count;
    }

    void read() {
        size_t last = 0;  // the end of what is in the body, for the lines between
        const auto lines = [&](size_t until) {
            result.body += std::string(size_t(std::count(source.begin() + long(last), source.begin() + long(until), '\n')), '\n');
            last = until;
        };
        for (size_t i = 0; i < tokens.size() && result.error.empty();) {
            lines(tokens[i].from);
            if (tokens[i].text[0] == '#') {
                result.body += renamed(tokens[i].text);
                last = tokens[i++].end;
                continue;
            }
            // A macro that makes functions.
            if (tokens[i].isWord && tokens[i].text != "layout" && i + 1 < tokens.size() && tokens[i + 1].text == "(") {
                const size_t close = std::min(skipTo(i, "(", ")"), tokens.size() - 1);
                result.body += code(i, close + 1);
                lines(tokens[close].end);
                i = close + 1;
                continue;
            }
            // The declaration goes to a `;` or to the `}` of a body.
            size_t start = i, end = i, body = 0;
            for (; end < tokens.size(); ++end) {
                if (tokens[end].text == ";") break;
                if (tokens[end].text == "(") end = skipTo(end, "(", ")");
                else if (tokens[end].text == "{") {
                    body = end;
                    end = skipTo(end, "{", "}");
                    const bool isFunction = tokens[body - 1].text == ")";
                    if (isFunction || end + 1 >= tokens.size()) break;
                    if (tokens[start].text != "struct" && tokens[start].text != "layout" && tokens[start].text != "uniform") continue;
                }
            }
            if (end >= tokens.size()) { result.error = "The shader ends inside a declaration"; return; }
            int location = -1;
            bool isFlat = false;
            if (tokens[i].text == "layout") {
                const size_t close = skipTo(i, "(", ")");
                for (size_t k = i; k < close; ++k) if (tokens[k].text == "location" && k + 2 < close) location = std::atoi(tokens[k + 2].text.c_str());
                i = close + 1;
            }
            while (tokens[i].text == "flat" || ignored(tokens[i].text)) isFlat = isFlat || tokens[i++].text == "flat";
            const std::string& first = tokens[i].text;
            if (first == "precision") {}
            else if (first == "uniform" && body) {
                // uniform Frame { ShaderUniforms md_u; };
                result.blocks.push_back({tokens[i + 1].text, tokens[body + 1].text, tokens[body + 2].text});
                result.body += "constant " + tokens[body + 1].text + "& " + tokens[body + 2].text + "; ";
            } else if (first == "uniform" || first == "in" || first == "out" || first == "inout") declare(i, end, location, isFlat);
            else if (!body && tokens[end - 1].text == ")" && tokens[i + 1].isWord && tokens[i + 2].text == "(") {}  // only names a function
            else {
                if (first == "struct") structures.insert(tokens[i + 1].text);
                result.body += code(i, end + 1);
            }
            lines(tokens[end].end);
            i = end + 1;
        }
    }

public:
    Reader(const std::string& text, Shader& out) : source(plain(Conditions().run(plain(text)))), result(out) {
        split(source);
        read();
    }
};

inline Shader read(const std::string& text, bool isVertex) {
    Shader result;
    result.isVertex = isVertex;
    Reader(text, result);
    return result;
}

/// The uniforms of a shader in its buffer. The first number there turns the picture.
struct Uniforms {
    struct Item { std::string type, name; int count, offset, slot; };  // `slot`: of a texture, else -1
    std::vector<Item> items;
    int size = 32, slots = 0;
    explicit Uniforms(const Shader& shader) {
        for (const auto& u : shader.uniforms) {
            const Kind k = *kind(u.type);
            if (k.isSampler) { items.push_back({u.type, u.name, 0, 0, slots++}); continue; }
            size = (size + k.align - 1) / k.align * k.align;
            items.push_back({u.type, u.name, u.count, size, -1});
            size += k.size * std::max(u.count, 1);
        }
        size = (size + 15) / 16 * 16;
    }
    std::string text() const {
        std::string out = "struct MDUniforms { float4 md_view; float4 md_scale;";
        for (const auto& i : items) if (i.slot < 0)
            out += " " + (i.type == "bool" ? "int" : i.type) + " md_u_" + i.name + (i.count ? "[" + std::to_string(i.count) + "]" : "") + ";";
        return out + " };\n";
    }
};

constexpr int uniformBuffer = 30, blockBuffer = 29;

/// The whole text of a stage. The samplers get their places in the order of its declarations.
inline std::string write(const Shader& shader, const Uniforms& uniforms) {
    std::string out = shader.isVertex ? "#define MD_VERTEX 1\n" : "";
    out += prelude;
    out += uniforms.text();
    out += "struct MDProgram {\nfloat4 gl_Position; float gl_PointSize = 1.0; float4 gl_FragCoord; int gl_VertexID; int gl_InstanceID;\n#line 1\n";
    out += shader.body;
    std::string parameters = "constant MDUniforms& md_uniforms [[buffer(" + std::to_string(uniformBuffer) + ")]]", arguments = "md_uniforms", own = "constant MDUniforms& md_uniforms",
        initials, assignments;
    const auto initial = [&](const std::string& text) { initials += (initials.empty() ? " : " : ", ") + text; };
    int buffer = blockBuffer, slot = 0;
    for (const auto& b : shader.blocks) {
        parameters += ", constant MDProgram::" + b.type + "& md_b_" + b.member + " [[buffer(" + std::to_string(buffer--) + ")]]";
        arguments += ", md_b_" + b.member;
        own += ", constant " + b.type + "& md_b_" + b.member;
        initial(b.member + "(md_b_" + b.member + ")");
    }
    for (const auto& u : shader.uniforms) {
        const Kind k = *kind(u.type);
        if (k.isSampler) {
            const std::string at = std::to_string(slot++), part = u.type[0] == 'i' ? "int" : u.type[0] == 'u' ? "uint" : "float";
            parameters += ", texture" + std::string(k.isVolume ? "3" : "2") + "d<" + part + "> md_t_" + at + " [[texture(" + at + ")]], sampler md_s_" + at + " [[sampler(" + at + ")]]";
            assignments += "    p." + allowed(u.name) + ".t = md_t_" + at + "; p." + allowed(u.name) + ".s = md_s_" + at + ";\n";
        } else if (u.count) initial(allowed(u.name) + "(md_uniforms.md_u_" + u.name + ")");
        else assignments += "    p." + allowed(u.name) + " = md_uniforms.md_u_" + u.name + (u.type == "bool" ? " != 0" : "") + ";\n";
    }
    out += "\nMDProgram(" + own + ")" + initials + " {}\n};\n";
    const auto varying = [](const Variable& v) {
        return " " + v.type + " md_v_" + v.name + " [[user(" + v.name + ")" + (v.isFlat ? ", flat" : "") + "]];";
    };
    if (shader.isVertex) {
        if (!shader.inputs.empty()) {
            out += "struct MDIn {";
            for (const auto& v : shader.inputs) out += " " + v.type + " md_v_" + v.name + " [[attribute(" + std::to_string(v.location) + ")]];";
            out += " };\n";
        }
        out += "struct MDOut { float4 md_position [[position]]; float md_size [[point_size]];";
        for (const auto& v : shader.outputs) out += varying(v);
        out += " };\n";
        // A point can cover one row too many at the left and the upper edge of the picture (an M4 does this for one of 256 places).
        // `md_point` is an instance with the four corners of the point. One pixel at its center needs no such thing.
        const bool hasQuads = shader.body.find("gl_PointSize") != std::string::npos && shader.body.find("gl_PointSize = 1.;") == std::string::npos;
        for (const bool isQuad : {false, true}) {
            if (isQuad && !hasQuads) break;
            out += isQuad ? "vertex MDOut md_point(uint md_corner [[vertex_id]], " : "vertex MDOut md_vertex(";
            if (!shader.inputs.empty()) out += "MDIn md_in [[stage_in]], ";
            out += (isQuad ? "uint md_id [[instance_id]], " : "uint md_id [[vertex_id]], ") + parameters + ") {\n    MDProgram p(" + arguments + ");\n    p.gl_VertexID = int(md_id);\n" + assignments;
            for (const auto& v : shader.inputs) out += "    p." + allowed(v.name) + " = md_in.md_v_" + v.name + ";\n";
            out += "    p.md_entry();\n    MDOut r;\n    float4 md_at = p.gl_Position;\n";
            if (isQuad) out += "    md_at.xy += (float2(md_corner & 1, md_corner >> 1) * 2.0 - 1.0) * p.gl_PointSize / md_uniforms.md_view.xy * md_at.w;\n";
            out += "    r.md_position = float4(md_at.xy * md_uniforms.md_scale.xy, (md_at.z + md_at.w) * 0.5, md_at.w);\n    r.md_size = p.gl_PointSize;\n";
            for (const auto& v : shader.outputs) out += "    r.md_v_" + v.name + " = p." + allowed(v.name) + ";\n";
            out += "    return r;\n}\n";
        }
        return out;
    }
    out += "struct MDIn { float4 md_position [[position]];";
    for (const auto& v : shader.inputs) out += varying(v);
    out += " };\nstruct MDOut {";
    // An array has one color for each part.
    const auto parts = [&](auto each) {
        for (const auto& v : shader.outputs) for (int i = 0; i < std::max(v.count, 1); ++i) {
            const std::string number = std::to_string(i);
            each(v, "md_v_" + v.name + (v.count ? number : ""), allowed(v.name) + (v.count ? "[" + number + "]" : ""), std::to_string(std::max(v.location, 0) + i));
        }
    };
    parts([&](const Variable& v, const std::string& name, const std::string&, const std::string& at) { out += " " + v.type + " " + name + " [[color(" + at + ")]];"; });
    // The mask keeps the pixels of each triangle apart. The GPU otherwise takes the derivatives at the common side of two triangles from both.
    out += " uint md_mask [[sample_mask]]; };\nfragment MDOut md_fragment_entry(MDIn md_in [[stage_in]], " + parameters;
    for (const auto& v : shader.outputs) if (v.isRead) out += ", " + v.type + " md_last_" + v.name + " [[color(" + std::to_string(std::max(v.location, 0)) + ")]]";
    out += ") {\n    MDProgram p(" + arguments + ");\n    p.gl_FragCoord = md_in.md_position;\n" + assignments;
    for (const auto& v : shader.inputs) out += "    p." + allowed(v.name) + " = md_in.md_v_" + v.name + ";\n";
    for (const auto& v : shader.outputs) if (v.isRead) out += "    p." + allowed(v.name) + " = md_last_" + v.name + ";\n";
    out += "    p.md_entry();\n    MDOut r;\n";
    parts([&](const Variable&, const std::string& name, const std::string& from, const std::string&) { out += "    r." + name + " = p." + from + ";\n"; });
    return out + "    r.md_mask = 0xffffffff;\n    return r;\n}\n";
}
}
