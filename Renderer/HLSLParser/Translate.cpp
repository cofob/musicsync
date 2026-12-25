// All of the translator in one file, for builds that name each source.
#include "Translate.hpp"
#include "Engine.cpp"
#include "CodeWriter.cpp"
#include "HLSLTokenizer.cpp"
#include "HLSLTree.cpp"
#include "HLSLParser.cpp"
// Two of the files have a function of this name.
#define GetTypeName GetGLSLTypeName
#include "GLSLGenerator.cpp"
#undef GetTypeName

namespace milk::hlsl {
static bool isSpace(char c) { return c == ' ' || (c >= '\t' && c <= '\r'); }

/// Removes from `word`, space and what follows to the end of the line. `sampler` can also have its kind, or a bracket.
static void remove(std::string& text, const std::string& word, const std::string& next) {
    const bool sampler = next.empty();
    size_t at = 0;
    while ((at = text.find(word, at)) != std::string::npos) {
        size_t end = at + word.size();
        if (sampler && (!text.compare(end, 2, "2D") || !text.compare(end, 2, "3D"))) end += 2;
        const size_t space = end;
        while (end < text.size() && isSpace(text[end])) ++end;
        if (end == space && !(sampler && end < text.size() && text[end] == '(')) { ++at; continue; }
        if (!sampler && text.compare(end, next.size(), next)) { ++at; continue; }
        while (end < text.size() && text[end] != '\n' && text[end] != '\r') ++end;
        text.erase(at, end - at);
        // What is left can form the word again.
        at -= std::min(at, word.size() + 2);
    }
}

static thread_local const Results* known = nullptr;
static thread_local Results* made = nullptr;
void use(const Results* results, Results* record) { known = results; made = record; }

/// FNV-1a. `kind` separates the functions.
static uint64_t digest(char kind, const std::string& text, const std::string& rest) {
    uint64_t sum = 14695981039346656037u;
    const auto add = [&](unsigned char c) { sum = (sum ^ c) * 1099511628211u; };
    add(static_cast<unsigned char>(kind));
    for (const char c : text) add(static_cast<unsigned char>(c));
    add(0);
    for (const char c : rest) add(static_cast<unsigned char>(c));
    return sum;
}
static const std::string* find(uint64_t id) {
    if (!known) return nullptr;
    const auto at = known->find(id);
    return at == known->end() ? nullptr : &at->second;
}

static std::string parsed(const std::string& text, const std::string& declarations, std::string& source, std::string& message) {
    M4::Log_Text.clear();
    const auto refuse = [&](const char* step) {
        message = std::string(step) + M4::Log_Text;
        return std::string();
    };
    M4::Allocator allocator;
    M4::HLSLTree tree(&allocator);
    M4::HLSLParser parser(&allocator, &tree);
    source.clear();
    if (!parser.ApplyPreprocessor("", text.c_str(), text.size(), source)) return refuse("Preprocessor: ");
    remove(source, "sampler", "");
    remove(source, "float4", "texsize_");
    source.insert(0, declarations);
    if (!parser.Parse("", source.c_str(), source.size())) return refuse("Parser: ");
    M4::GLSLGenerator generator;
    if (!generator.Generate(&tree, M4::GLSLGenerator::Target_FragmentShader, M4::GLSLGenerator::Version_300_ES, "PS",
                            M4::GLSLGenerator::Options(M4::GLSLGenerator::Flag_AlternateNanPropagation))) return refuse("Generator: ");
    return generator.GetResult();
}

std::string translate(const std::string& text, const std::string& declarations, std::string& source, std::string& message) {
    source.clear();
    const uint64_t id = known || made ? digest('t', text, declarations) : 0;
    if (const auto* ready = find(id)) return *ready;
    auto result = parsed(text, declarations, source, message);
    if (made && !result.empty()) (*made)[id] = result;
    return result;
}

static std::string converted(const std::string& text, const char* entry, bool zeroes, std::string& message) {
    M4::Log_Text.clear();
    const auto refuse = [&](const char* step) {
        message = std::string(step) + M4::Log_Text;
        return std::string();
    };
    M4::Allocator allocator;
    M4::HLSLTree tree(&allocator);
    M4::HLSLParser parser(&allocator, &tree);
    std::string source;
    if (!parser.ApplyPreprocessor("", text.c_str(), text.size(), source)) return refuse("Preprocessor: ");
    if (!parser.Parse("", source.c_str(), source.size())) return refuse("Parser: ");
    const unsigned zeroed = zeroes ? M4::GLSLGenerator::Flag_ZeroedVariables : 0;
    for (const char* name : {"round", "log10", "ldexp"}) // The converter doesn't know them.
        if (tree.NeedsFunction(name)) { M4::Log_Text = name; return refuse("Unknown function: "); }
    M4::GLSLGenerator generator;
    if (!generator.Generate(&tree, M4::GLSLGenerator::Target_FragmentShader, M4::GLSLGenerator::Version_300_ES, entry,
                            M4::GLSLGenerator::Options(M4::GLSLGenerator::Flag_ConverterText | zeroed))) return refuse("Generator: ");
    return generator.GetResult();
}

std::string convert(const std::string& text, const char* entry, std::string& message) {
#ifdef __wasm__
    constexpr bool zeroes = false; // WebGL does it, and the text stays that of butterchurn.
#else
    constexpr bool zeroes = true;
#endif
    const auto id = [&](bool zeroed) { return digest(zeroed ? 'z' : 'c', text, entry); };
    if (known) if (const auto* ready = find(id(zeroes))) return *ready;
    auto result = converted(text, entry, zeroes, message);
    if (made && !result.empty()) {
        (*made)[id(zeroes)] = result;
        (*made)[id(!zeroes)] = converted(text, entry, !zeroes, message);
    }
    return result;
}
}
