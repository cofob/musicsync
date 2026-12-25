#pragma once
#include <cstdint>
#include <string>
#include <unordered_map>

namespace milk::hlsl {
/// The GLSL ES 3.00 fragment shader of a preset's shader, as projectM 4.1.8 makes it. `text` is HLSL with the function `PS`, and
/// `declarations` are those of its samplers and their sizes. An empty result has the reason in `message`. `source` gets the HLSL that the
/// parser read, without macros, for a compiler of that language.
std::string translate(const std::string& text, const std::string& declarations, std::string& source, std::string& message);

/// The same for a shader that butterchurn's converter prepared (BCShader.swift).
std::string convert(const std::string& text, const char* entry, std::string& message);

/// Results of both functions by a digest of what they got. A preset of the preset cache brings them, since the parser takes long on a weak
/// processor. An unknown digest only means that the parser runs.
using Results = std::unordered_map<uint64_t, std::string>;
/// `known`: what the functions return on this thread without the parser. `made`: gets what the parser makes on this thread, for `convert`
/// both the text of browsers and that of the others. nullptr: none.
void use(const Results* known, Results* made = nullptr);
}
