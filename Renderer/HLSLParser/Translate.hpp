#pragma once
#include <string>

namespace milk::hlsl {
/// The GLSL ES 3.00 fragment shader of a preset's shader, as projectM 4.1.8 makes it. `text` is HLSL with the function `PS`, and
/// `declarations` are those of its samplers and their sizes. An empty result has the reason in `message`. `source` gets the HLSL that the
/// parser read, without macros, for a compiler of that language.
std::string translate(const std::string& text, const std::string& declarations, std::string& source, std::string& message);
}
