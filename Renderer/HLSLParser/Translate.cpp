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

std::string translate(const std::string& text, const std::string& declarations, std::string& source, std::string& message) {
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
}
