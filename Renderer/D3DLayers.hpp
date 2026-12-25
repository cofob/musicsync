#pragma once
#include "D3DCache.hpp"
#include "D3DDevice.hpp"
#include <cstring>
#include <d3d11shader.h>
#include <map>
#include <set>

/// What the modes of the other engines share on Direct3D 11 (D3DProjectM.hpp, D3DButterchurn.hpp). The first row of each picture is the
/// bottom one, as in OpenGL, so the vertex shaders turn y and all texture coordinates stay the same.
namespace milk::d3d {
inline constexpr char layerPasses[] = R"(
cbuffer Numbers : register(b0) { float4 n[5]; };
Texture2D image : register(t0);
SamplerState how : register(s0);
struct Flat { float2 uv : TEXCOORD0; float4 p : SV_Position; };
struct Tinted { float4 c : COLOR; float2 uv : TEXCOORD0; float4 p : SV_Position; };

Flat quadVS(uint i : SV_VertexID) {
    float2 at = float2(i & 1, i >> 1);
    Flat o = {at, float4(at.x * 2 - 1, 1 - at.y * 2, 0, 1)};
    // Turns the picture.
    if (n[0].x > 0) o.uv.y = 1.0 - o.uv.y;
    return o;
}
// n: half the size of a point.
Tinted layerVS(float2 place : TEXCOORD0, float4 tint : TEXCOORD1, float2 at : TEXCOORD2, uint i : SV_VertexID) {
    float2 corner = float2(i & 1, (i >> 1) & 1) * 2 - 1;
    Tinted o = {tint, at, float4(place.x + corner.x * n[0].x, corner.y * n[0].y - place.y, 0, 1)};
    return o;
}
float4 plainPS(Tinted v) : SV_Target { return v.c; }
float4 picturePS(Tinted v) : SV_Target { return v.c * image.Sample(how, v.uv); }

float3 tap(float2 at) { return image.Sample(how, at).xyz; }
// The finished picture for a target whose first row is the top one.
float4 showPS(Flat v) : SV_Target {
    int width, height;
    image.GetDimensions(width, height);
    return float4(image.Load(int3(v.p.x, height - 1 - int(v.p.y), 0)).rgb, 1);
}
)";

/// Calculates the parts of a GLSL text that are only numbers, as ANGLE does: with 32 bits. The compiler of HLSL takes 64.
class Constants {
    std::string& text;
    struct Value {
        std::vector<float> all;
        bool whole = false;
    };
    static bool isName(char c) { return std::isalnum((unsigned char)c) || c == '_'; }
    static bool isDigit(char c) { return std::isdigit((unsigned char)c); }
    void space(size_t& i) const { while (i < text.size() && text[i] == ' ') ++i; }
    bool take(size_t& i, char c) const {
        space(i);
        if (i >= text.size() || text[i] != c) return false;
        ++i;
        return true;
    }
    /// `2`, `0.5`, `-0.5`, `(0.5)` or `vec3(1, 0.5, 0)`, and the place after it.
    bool read(size_t& i, Value& value) const {
        space(i);
        if (take(i, '-')) {
            if (!read(i, value)) return false;
            // There is no whole -0.
            for (float& x : value.all) x = value.whole ? 0 - x : -x;
            return true;
        }
        if (take(i, '(')) return read(i, value) && take(i, ')');
        if (!text.compare(i, 3, "vec") && i + 4 < text.size() && text[i + 4] == '(') {
            std::vector<float> all;
            const size_t size = text[i + 3] - '0';
            i += 5;
            do {
                if (!read(i, value)) return false;
                all.insert(all.end(), value.all.begin(), value.all.end());
            } while (take(i, ','));
            value = {std::move(all)};
            return value.all.size() == size && take(i, ')');
        }
        if (i >= text.size() || !isDigit(text[i])) return false;
        const size_t start = i;
        while (i < text.size() && (isName(text[i]) || text[i] == '.' || ((text[i] == '-' || text[i] == '+') && text[i - 1] == 'e'))) ++i;
        const auto number = text.substr(start, i - start);
        if (number.find_first_not_of("0123456789.e-+") != std::string::npos) return false;
        value = {{std::strtof(number.c_str(), nullptr)}, number.find_first_of(".e") == std::string::npos};
        return true;
    }
    static std::string print(float x) {
        char all[32];
        std::snprintf(all, sizeof all, "%.9g", std::fabs(x));
        std::string result = all;
        if (result.find_first_of(".e") == std::string::npos) result += ".0";
        return std::signbit(x) ? "(-" + result + ")" : result;
    }
    static std::string print(const std::vector<float>& all) {
        std::string result;
        for (const float x : all) result += (result.empty() ? "" : ", ") + print(x);
        return all.size() > 1 ? "vec" + std::to_string(all.size()) + "(" + result + ")" : result;
    }
    static bool isFinite(const std::vector<float>& all) { return std::all_of(all.begin(), all.end(), [](float x) { return std::isfinite(x); }); }
    /// Calls `each` with the numbers at the same place. One number stands for all places.
    template <class Each>
    static std::vector<float> join(const std::vector<float>& a, const std::vector<float>& b, Each each) {
        const size_t size = std::max(a.size(), b.size());
        if ((a.size() != size && a.size() != 1) || (b.size() != size && b.size() != 1)) return {};
        std::vector<float> result(size);
        for (size_t k = 0; k < size; ++k) result[k] = each(a[a.size() == 1 ? 0 : k], b[b.size() == 1 ? 0 : k]);
        return result;
    }
    /// The result of a function of numbers, or nothing.
    static std::vector<float> call(const std::string& name, std::vector<Value>& given) {
        if (given.empty()) return {};
        auto& first = given[0].all;
        const size_t size = name == "float" ? 1 : name.size() == 4 && !name.compare(0, 3, "vec") ? size_t(name[3] - '0') : 0;
        if (size) {
            std::vector<float> all;
            for (const auto& value : given) all.insert(all.end(), value.all.begin(), value.all.end());
            if (all.size() == 1) all.resize(size, all[0]);
            return all.size() < size ? std::vector<float>() : std::vector<float>(all.begin(), all.begin() + std::ptrdiff_t(size));
        }
        for (const auto& value : given) if (value.whole) return {};
        if (given.size() == 2) {
            if (name == "pow") return join(first, given[1].all, [](float x, float y) { return std::pow(x, y); });
            if (name == "min") return join(first, given[1].all, [](float x, float y) { return std::min(x, y); });
            if (name == "max") return join(first, given[1].all, [](float x, float y) { return std::max(x, y); });
        }
        if (given.size() != 1) return {};
        if (name == "normalize") {
            float sum = 0;
            for (const float x : first) sum += x * x;
            const float length = std::sqrt(sum);
            for (float& x : first) x /= length;
            return first;
        }
        using Function = float (*)(float);
        static const std::map<std::string, Function> functions{{"sin", std::sin}, {"cos", std::cos}, {"tan", std::tan}, {"sqrt", std::sqrt}, {"exp", std::exp},
            {"log", std::log}, {"abs", std::fabs}, {"floor", std::floor}, {"ceil", std::ceil}};
        const auto found = functions.find(name);
        if (found == functions.end()) return {};
        for (float& x : first) x = found->second(x);
        return first;
    }
    /// Calculates a function, or a sum, difference, product or quotient, in the brackets that open at `open`.
    void calculate(size_t open) {
        size_t start = open;
        while (start > 0 && text[start - 1] == ' ') --start;
        const size_t end = start;
        while (start > 0 && isName(text[start - 1])) --start;
        std::vector<Value> all(1);
        size_t i = open + 1;
        if (!read(i, all[0])) return;
        space(i);
        if (i < text.size() && (text[i] == ',' || text[i] == ')') && start < end) {
            while (take(i, ',')) {
                all.emplace_back();
                if (!read(i, all.back())) return;
            }
            if (!take(i, ')')) return;
            const auto result = call(text.substr(start, end - start), all);
            if (!result.empty() && isFinite(result)) text.replace(start, i - start, print(result));
            return;
        }
        const char sign = i < text.size() ? text[i++] : 0;
        Value b;
        if (!sign || !std::strchr("+-*/", sign) || !read(i, b) || all[0].whole || b.whole || !take(i, ')')) return;
        const auto result = join(all[0].all, b.all, [&](float x, float y) { return sign == '+' ? x + y : sign == '-' ? x - y : sign == '*' ? x * y : x / y; });
        if (!result.empty() && isFinite(result)) text.replace(open + 1, i - open - 2, print(result));
    }
public:
    explicit Constants(std::string& glsl) : text(glsl) {
        std::string result;
        for (size_t i = 0; i < text.size();) {
            size_t end = i;
            while (end < text.size() && isDigit(text[end])) ++end;
            const bool number = end > i && (!i || !(isName(text[i - 1]) || text[i - 1] == '.')) && end + 1 < text.size() && text[end] == '.' && isDigit(text[end + 1]);
            Value value;
            size_t next = i;
            if (number && read(next, value) && std::isfinite(value.all[0])) {
                result += print(value.all[0]);
                i = next;
            } else {
                result.append(text, i, std::max(end, i + 1) - i);
                i = std::max(end, i + 1);
            }
        }
        text = std::move(result);
        // The inner brackets come before the outer ones.
        for (size_t i = text.size(); i-- > 0;) if (i < text.size() && text[i] == '(') calculate(i);
    }
};

/// Turns the GLSL that the translator of projectM and butterchurn makes into HLSL, so a shader calculates the same as in OpenGL: the
/// translator changes some functions, conversions and products. A matrix keeps its order in memory, so the columns of GLSL are rows here and products change sides.
class Adapter {
    std::string text;
    struct Word { size_t at, size; };
    std::vector<Word> list;
    /// For each opening bracket its closing one, and the reverse.
    std::vector<size_t> pairs;
    /// Text to put before the word with this number, and new words.
    std::map<size_t, std::string> before, words;
    /// The types of variables and functions, in HLSL. A name that has two of them is of the last one read so far.
    std::map<std::string, std::string> types;
    int registers = 0;
    static bool isName(char c) { return std::isalnum((unsigned char)c) || c == '_'; }
    /// Names, and other signs one by one, without comments.
    void read() {
        std::vector<size_t> open;
        for (size_t i = 0; i < text.size();) {
            if (std::isspace((unsigned char)text[i])) { ++i; continue; }
            if (text[i] == '#' || !text.compare(i, 2, "//")) { i = std::min(text.find('\n', i), text.size()); continue; }
            const size_t start = i++;
            if (isName(text[start])) while (i < text.size() && isName(text[i])) ++i;
            list.push_back({start, i - start});
            pairs.push_back(0);
            const char c = text[start];
            if (c == '(' || c == '[' || c == '{') open.push_back(list.size() - 1);
            else if ((c == ')' || c == ']' || c == '}') && !open.empty()) {
                pairs[open.back()] = list.size() - 1;
                pairs.back() = open.back();
                open.pop_back();
            }
        }
    }
    bool is(size_t i, const char* name) const { return i < list.size() && !text.compare(list[i].at, list[i].size, name); }
    std::string word(size_t i) const { return i < list.size() ? text.substr(list[i].at, list[i].size) : std::string(); }
    static std::string type(const std::string& name) {
        static const std::map<std::string, std::string> types = [] {
            std::map<std::string, std::string> all{{"float", "float"}, {"int", "int"}, {"uint", "uint"}, {"bool", "bool"}};
            for (const char size : {'2', '3', '4'}) {
                for (const auto& [from, to] : {std::pair{"vec", "float"}, {"ivec", "int"}, {"uvec", "uint"}, {"bvec", "bool"}}) all[from + std::string(1, size)] = to + std::string(1, size);
                all[std::string("mat") + size] = std::string("float") + size + 'x' + size;
                for (const char rows : {'2', '3', '4'}) all[std::string("mat") + size + 'x' + rows] = std::string("float") + size + 'x' + rows;
            }
            return all;
        }();
        const auto found = types.find(name);
        return found == types.end() ? std::string() : found->second;
    }
    /// The number of values between a bracket and its end.
    int count(size_t open) const {
        int result = open + 1 < pairs[open] ? 1 : 0;
        for (size_t i = open + 1; i < pairs[open]; ++i) {
            if (is(i, "(") || is(i, "[") || is(i, "{")) i = pairs[i];
            else if (is(i, ",")) ++result;
        }
        return result;
    }
    void change(size_t i, const std::string& to) { words[i] = to; }
    /// `vec3(x)` with one value is a conversion.
    void construct(size_t i, const std::string& to) {
        if (is(i + 1, "[")) {
            const size_t open = pairs[i + 1] + 1;
            for (size_t k = i; k < open; ++k) change(k, "");
            change(open, "{");
            change(pairs[open], "}");
        } else if (count(i + 1) != 1) {
            change(i, to);
            if (std::isdigit((unsigned char)to.back())) checkValues(i + 1, to);
        }
        else if (to.find('x') != std::string::npos) change(i, kind(i + 2, pairs[i + 1]) == to ? "" : "md_" + to);
        else {
            change(i, "((" + to + ")");
            before[pairs[i + 1] + 1].insert(0, ")");
        }
    }
    /// The type of the value at the words from `i` to `end`, or nothing if it is not clear. Only the first part of a sum counts.
    std::string kind(size_t i, size_t end) const {
        while (i < end && (is(i, "-") || is(i, "+") || is(i, "!"))) ++i;
        if (i >= end) return {};
        std::string result;
        size_t next = i + 1;
        if (is(i, "(")) {
            result = kind(i + 1, pairs[i]);
            next = pairs[i] + 1;
        } else {
            result = type(word(i));
            if (std::isdigit((unsigned char)text[list[i].at])) {
                // `0.5` is three words here.
                const bool whole = word(i).find_first_not_of("0123456789") == std::string::npos && !is(next, ".");
                if (!whole) next += is(next, ".") ? 1 + (next + 1 < end && std::isdigit((unsigned char)text[list[next + 1].at])) : 0;
                result = whole ? "int" : "float";
            } else if (result.empty())
                if (const auto found = types.find(word(i)); found != types.end()) result = found->second;
            if (is(next, "(")) {
                // The type of these is that of their first value.
                static const std::set<std::string> same{"mult0", "abs", "fract", "mix", "clamp", "pow", "mod", "sin", "cos", "floor", "sqrt", "min", "max", "normalize",
                    "cross", "exp", "log", "sign", "tan", "atan", "round", "inversesqrt", "smoothstep"};
                if (result.empty() && same.count(word(i))) result = kind(next + 1, pairs[next]);
                if (is(i, "mult0") && result == "int") result = "float";
                if (is(i, "dot") || is(i, "length") || is(i, "distance")) result = "float";
                next = pairs[next] + 1;
            }
        }
        for (; next < end; next += 2) {
            if (is(next, "[")) {
                const auto by = result.find('x');
                result = by == std::string::npos ? "float" : "float" + result.substr(by + 1);
                next = pairs[next] - 1;
            } else if (is(next, ".") && next + 1 < end) result = list[next + 1].size == 1 ? "float" : "float" + std::to_string(list[next + 1].size);
            else break;
        }
        if (next + 1 < end && is(i, "(") && is(next, "*") && is(next + 1, "(")) return multiplied(result, kind(next + 1, end));
        return result;
    }
    /// The type of a product of matrices in GLSL, "" if one of the types is not clear and "-" if there is no such product.
    static std::string multiplied(const std::string& a, const std::string& b) {
        const auto shape = [](const std::string& name) {
            const auto x = name.find('x');
            if (x != std::string::npos) return std::pair{name[x - 1], name[x + 1]};
            return std::pair{char(0), std::isdigit((unsigned char)name.back()) ? name.back() : '1'};
        };
        if (a.empty() || b.empty() || a == "-" || b == "-") return {};
        const auto [columns, rows] = shape(a);
        const auto [width, height] = shape(b);
        const auto vector = [](char size) { return size == '1' ? std::string("float") : std::string("float") + size; };
        if (!columns && !width) return a == b || height == '1' ? a : rows == '1' ? b : "-";
        if (!columns) return rows == '1' ? b : rows == height ? vector(width) : "-";
        if (!width) return height == '1' ? a : columns == height ? vector(rows) : "-";
        return columns == height ? std::string("float") + width + 'x' + rows : "-";
    }
    /// The generator takes the product of two whole numbers for a whole number, but its function returns another type, and GLSL does not mix them.
    void checkWhole(size_t i) const {
        const size_t close = pairs[i + 1];
        size_t second = i + 2;
        while (second < close && !is(second, ",")) second = is(second, "(") || is(second, "[") ? pairs[second] + 1 : second + 1;
        if (kind(i + 2, second) != "int" || kind(second + 1, close) != "int") return;
        size_t open = i - 1;
        while (open > 0 && !is(open, "(") && !is(open, "{") && !is(open, ";")) open = is(open, ")") || is(open, "]") ? pairs[open] - 1 : open - 1;
        const auto sign = [&](size_t k) { return k < list.size() && std::strchr("+-/%=<>", text[list[k].at]); };
        const bool left = sign(i - 1) && open + 1 < i - 1 && kind(open + 1, i - 1) == "int";
        const bool right = sign(close + 1) && kind(close + (sign(close + 2) ? 3 : 2), pairs[open]) == "int";
        if (left || right) fail("A product of whole numbers that GLSL does not convert");
    }
    /// GLSL ignores numbers at the end that a vector has no place for, and refuses a matrix together with other values.
    void checkValues(size_t open, const std::string& to) {
        const bool matrix = to.find('x') != std::string::npos;
        int left = matrix ? 16 : to.back() - '0';
        for (size_t i = open + 1, k; i < pairs[open]; i = k + 1) {
            for (k = i; k < pairs[open] && !is(k, ","); ++k) if (is(k, "(") || is(k, "[")) k = pairs[k];
            const auto of = kind(i, k);
            if (of.find('x') != std::string::npos) fail("A matrix and other values in one constructor");
            const int size = of.empty() || !std::isdigit((unsigned char)of.back()) ? 1 : of.back() - '0';
            if (size > left && left > 0) {
                before[i] += "(";
                before[k].insert(0, std::string(").") + std::string("xyzw").substr(0, left));
            }
            left -= size;
        }
    }
    void call(size_t i) {
        static const std::map<std::string, std::string> names{{"fract", "frac"}, {"mix", "md_mix"}, {"mod", "md_mod"}, {"inversesqrt", "rsqrt"}, {"dFdx", "ddx"},
            {"dFdy", "ddy"}, {"texture", "md_texture"}, {"textureLod", "md_textureLod"}, {"textureGrad", "md_textureGrad"}, {"not", "!"}, {"sign", "md_sign"}, {"main", "md_main"}};
        const auto name = word(i);
        if (name == "atan" && count(i + 1) == 2) return change(i, "md_atan");
        // ANGLE writes whole powers up to 9 as products, and the compiler does it only up to 8.
        const size_t end = pairs[i + 1];
        if (name == "pow" && is(end - 1, "0") && is(end - 2, ".") && is(end - 3, "9") && is(end - 4, ",")) return change(i, "md_pow9");
        const auto found = names.find(name);
        if (found != names.end()) change(i, found->second);
    }
    /// The variables of a declaration. In `float x = f(x);` the second name is the older one, and a variable without a value is zero.
    void declare(size_t i, const std::string& type, bool local) {
        for (size_t k = i + 1; k + 1 < list.size() && isName(text[list[k].at]);) {
            const size_t start = k;
            const auto name = word(k);
            // Not for arrays, which have no other use than their items.
            types[name] = is(k + 1, "[") ? std::string() : type;
            bool own = false;
            const bool given = is(++k, "=");
            const bool plain = is(k, ",") || is(k, ";");
            for (; k < list.size() && !is(k, ",") && !is(k, ";"); ++k) {
                if (is(k, "(") || is(k, "[") || is(k, "{")) {
                    for (size_t n = k; n < pairs[k]; ++n) own = own || (given && is(n, name.c_str()) && !is(n - 1, "."));
                    k = pairs[k];
                } else own = own || (given && is(k, name.c_str()));
            }
            if (own) {
                change(start, "md_" + name);
                before[k] += ", " + name + " = md_" + name;
            } else if (local && plain) before[k] += " = (" + type + ")0";
            if (!is(k, ",")) break;
            ++k;
        }
    }
    /// GLSL multiplies matrices as such, and HLSL number by number. `i`: the sign.
    void multiply(size_t i) {
        size_t open = i;
        while (open > 0 && !(pairs[open] > i && is(open, "("))) open = open && pairs[open - 1] && pairs[open - 1] < open - 1 ? pairs[open - 1] : open - 1;
        const auto matrix = [](const std::string& type) { return type.find('x') != std::string::npos; };
        // The translator writes a product of HLSL as `((a)*(b))`, also when its types are not clear here.
        const bool given = is(i - 1, ")") && is(i + 1, "(") && list[i].at == list[i - 1].at + 1 && list[i + 1].at == list[i].at + 1;
        const auto a = kind(open + 1, i), b = kind(i + 1, pairs[open]);
        const auto of = multiplied(a, b);
        if (of == "-") {
            if (given) fail("A product of matrices with other sizes");
            return;
        }
        if (of.empty() ? !given : !matrix(a) && !matrix(b)) return;
        // One number and a matrix.
        if (!of.empty() && (!std::isdigit((unsigned char)a.back()) || !std::isdigit((unsigned char)b.back()))) return;
        before[open] += of.empty() ? "md_mul" : !matrix(a) ? "md_mulVM" : !matrix(b) ? "md_mulMV" : "md_mulMM";
        change(i, ",");
    }
    /// Gives each number that comes from outside its own register, as ANGLE does. With two in one, the compiler joins calculations.
    void place(size_t i) {
        const auto of = type(word(i));
        if (of.empty()) return;
        for (++i; i < list.size() && !is(i, ";"); ++i) {
            if (is(i, ",")) continue;
            if (!is(i + 1, ",") && !is(i + 1, ";")) return;
            before[i + 1] += " : register(c" + std::to_string(registers) + ")";
            const auto by = of.find('x');
            registers += by == std::string::npos ? 1 : of[by - 1] - '0';
        }
    }
    void convert() {
        std::set<std::string> own;
        for (int i = 1; i <= 64; ++i) types["q" + std::to_string(i)] = "float";
        for (size_t i = 0; i + 2 < list.size(); ++i)
            if ((!type(word(i)).empty() || is(i, "void")) && is(i + 2, "(") && !is(i + 1, "main") && own.insert(word(i + 1)).second && !is(i + 1, "mult0"))
                types[word(i + 1)] = type(word(i));
        size_t end = 0;
        int depth = 0;
        bool start = true;
        for (size_t i = 0; i < list.size(); ++i) {
            const auto name = word(i);
            const auto to = type(name);
            const bool global = i >= end;
            if (global && start) {
                if (name == "precision") {
                    while (!is(i, ";")) change(i++, "");
                    change(i, "");
                    continue;
                }
                if (name == "in" || name == "out") change(i, "static");
                else if (name == "uniform") place(i + 1);
                else if ((!to.empty() && !is(i + 2, "(")) || name == "const") before[i] += "static ";
            }
            if (global && name == "{") end = pairs[i];
            // Inside the brackets of a function's parameters.
            if (global) depth += name == "(" ? 1 : name == ")" ? -1 : 0;
            start = name == ";" || name == "}";
            // HLSL refuses a function that does not write all of its results.
            if (name == "out" && (is(i - 1, ",") || is(i - 1, "("))) change(i, "inout");
            if (!to.empty()) {
                if (is(i + 1, "(") || is(i + 1, "[")) construct(i, to);
                else {
                    change(i, to);
                    if (depth) types[word(i + 1)] = to;
                    else if (!global || !is(i + 2, "(")) declare(i, to, !global);
                }
            } else if (is(i + 1, "(") && isName(name[0]) && !own.count(name)) call(i);
            // A matrix of 2 rows and a vector of 4 numbers are the same to HLSL when it selects a function.
            if (name == "mult0" && !global) checkWhole(i);
            if (name == "mult0" && !global && kind(i + 2, pairs[i + 1]) == "float2x2") change(i, "md_product");
            // A number of a vector that does not exist is 0 in HLSL and the last one with the drivers of OpenGL.
            if (name == "[" && !global && (is(i - 1, ")") || (isName(text[list[i - 1].at]) && !is(i - 2, "."))) && !(pairs[i] == i + 2 && std::isdigit((unsigned char)text[list[i + 1].at]))) {
                size_t vector = pairs[i - 1] ? pairs[i - 1] : i - 1;
                if (vector < i - 1 && isName(text[list[vector - 1].at])) --vector;
                const auto of = kind(vector, i);
                if (!of.empty() && std::isdigit((unsigned char)of.back())) {
                    before[i + 1].insert(0, "clamp(");
                    before[pairs[i]] += std::string(", 0, ") + char((of.find('x') == std::string::npos ? of.back() : of[of.find('x') - 1]) - 1) + ")";
                }
            }
            if (name == "*" && !global) multiply(i);
        }
    }
public:
    static constexpr char start[] = R"(
#pragma pack_matrix(row_major)
#define md_mul(a, b) mul(b, a)
#define greaterThan(a, b) ((a) > (b))
#define greaterThanEqual(a, b) ((a) >= (b))
#define lessThan(a, b) ((a) < (b))
#define lessThanEqual(a, b) ((a) <= (b))
#define equal(a, b) ((a) == (b))
#define notEqual(a, b) ((a) != (b))
// The angle of (0, 0) is not a number in HLSL.
float md_atan(float y, float x) {
    if (x == 0 && y == 0) x = 1;
    return atan2(y, x);
}
float2 md_atan(float2 y, float2 x) { return float2(md_atan(y.x, x.x), md_atan(y.y, x.y)); }
float3 md_atan(float3 y, float3 x) { return float3(md_atan(y.xy, x.xy), md_atan(y.z, x.z)); }
float4 md_atan(float4 y, float4 x) { return float4(md_atan(y.xy, x.xy), md_atan(y.zw, x.zw)); }
#define EACH(T) \
    T md_mod(T x, T y) { return x - y * floor(x / y); } \
    T md_sign(T x) { return (T)sign(x); }
EACH(float) EACH(float2) EACH(float3) EACH(float4)
#undef EACH
#define EACH(T) \
    T md_mod(T x, float y) { return x - y * floor(x / y); }
EACH(float2) EACH(float3) EACH(float4)
#undef EACH
#define EACH(T, N) \
    T md_##T(float x) { T m = (T)0; [unroll] for (int i = 0; i < N; ++i) m[i][i] = x; return m; } \
    T md_##T(int x) { return md_##T((float)x); } \
    T md_##T(T x) { return x; }
EACH(float2x2, 2) EACH(float3x3, 3) EACH(float4x4, 4)
#undef EACH
float md_pow9(float x, float power) { return x * x * x * x * x * x * x * x * x; }
float3x3 md_float3x3(float4x4 x) { return (float3x3)x; }
float2x2 md_float2x2(float3x3 x) { return (float2x2)x; }
)";
    std::string result;
    /// `functions`: how the mode reads textures, mixes, and multiplies matrices with vectors. `end`: `md_PS`, which gives the inputs to `md_main` and takes its result.
    Adapter(std::string glsl, const char* functions, const char* end) : text(std::move(glsl)) {
        // The products of two matrices in the functions that the translator adds.
        for (size_t at = 0; (at = text.find("{ return x * y; }", at)) != std::string::npos; ++at) text.replace(at, 17, "{ return md_mulMM(x, y); }");
        // Whole numbers become the others where they are used, and more functions of the same name confuse HLSL.
        for (const char* function : {"(int i_x, int i_y)", "(int i_x, float y)", "(float x, int i_y)"})
            if (const auto at = text.find(function); at != std::string::npos) text.erase(text.rfind('\n', at), text.find('\n', at) - text.rfind('\n', at));
        if (const auto at = text.find("mat2 mult0(mat2"); at != std::string::npos) text.replace(at + 5, 5, "md_product");
        Constants{text};
        read();
        convert();
        result = std::string(start) + functions;
        size_t last = 0;
        for (size_t i = 0; i < list.size(); ++i) {
            result += text.substr(last, list[i].at - last);
            if (const auto found = before.find(i); found != before.end()) result += found->second;
            const auto found = words.find(i);
            result += found == words.end() ? word(i) : found->second;
            last = list[i].at + list[i].size;
        }
        if (const auto line = result.find("#version"); line != std::string::npos) result.erase(line, result.find('\n', line) - line);
        result += end;
    }
};

/// The code of a preset's shader and the places of its names.
struct Code {
    PixelShader shader;
    std::map<std::string, std::pair<UINT, UINT>> numbers;
    std::map<std::string, UINT> textures, samplers;
    UINT size = 0;
    std::string library;  // see `Programs::Pass`
    Code() = default;
    Code(ID3D11Device* device, const std::string& glsl, const char* functions, const char* end, UINT flags) {
        const auto source = Adapter(glsl, functions, end).result;
        const cache::Entry entry(("// PS " + std::to_string(flags) + "\n" + source).c_str());
        library = entry.file.filename().string();
        ComPtr<ID3DBlob> code;
        if (!entry.read(device, shader.ReleaseAndGetAddressOf(), code.ReleaseAndGetAddressOf())) {
            code = compileShader(source.c_str(), "md_PS", "ps_5_0", D3DCOMPILE_ENABLE_BACKWARDS_COMPATIBILITY | flags);
            check(device->CreatePixelShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader));
            entry.store(code.Get());
        }
        reflect(code.Get());
    }
private:
    void reflect(ID3DBlob* code) {
        ComPtr<ID3D11ShaderReflection> all;
        check(D3DReflect(code->GetBufferPointer(), code->GetBufferSize(), IID_PPV_ARGS(&all)));
        D3D11_SHADER_DESC shape;
        check(all->GetDesc(&shape));
        for (UINT i = 0; i < shape.BoundResources; ++i) {
            D3D11_SHADER_INPUT_BIND_DESC bound;
            check(all->GetResourceBindingDesc(i, &bound));
            if (bound.Type == D3D_SIT_TEXTURE) textures[bound.Name] = bound.BindPoint;
            if (bound.Type == D3D_SIT_SAMPLER) samplers[bound.Name] = bound.BindPoint;
        }
        if (!shape.ConstantBuffers) return;
        auto* buffer = all->GetConstantBufferByIndex(0);
        D3D11_SHADER_BUFFER_DESC desc;
        check(buffer->GetDesc(&desc));
        size = (desc.Size + 15) / 16 * 16;
        for (UINT i = 0; i < desc.Variables; ++i) {
            D3D11_SHADER_VARIABLE_DESC variable;
            check(buffer->GetVariableByIndex(i)->GetDesc(&variable));
            if (variable.uFlags & D3D_SVF_USED) numbers[variable.Name] = {variable.StartOffset, variable.Size};
        }
    }
};

/// Draws the geometry of a frame and has the states for the passes of a mode.
class LayerPainter {
protected:
    Device& d;
    ID3D11DeviceContext* ctx;
    std::string source;
private:
    ComPtr<ID3D11InputLayout> layerLayout, pointLayout;
    ComPtr<ID3D11BlendState> blends[8];
    Buffer numbers, fans;
    static constexpr float black[4]{};
protected:
    VertexShader quadVertex, layerVertex;
    PixelShader plainPixel, picturePixel, showPixel;
    ComPtr<ID3D11RasterizerState> raster;
    ComPtr<ID3D11SamplerState> exact;
    Buffer vertices;
    static constexpr UINT most = D3D11_COMMONSHADER_INPUT_RESOURCE_SLOT_COUNT;

    struct Attribute { int count, offset; };
    void vertex(const char* entry, VertexShader& shader, std::initializer_list<Attribute> attributes = {}, ComPtr<ID3D11InputLayout>* layout = nullptr,
                ComPtr<ID3D11InputLayout>* instanced = nullptr) {
        const auto code = compileShader(source.c_str(), entry, "vs_5_0");
        check(d.device->CreateVertexShader(code->GetBufferPointer(), code->GetBufferSize(), nullptr, &shader));
        for (auto* made : {layout, instanced}) {
            if (!made) continue;
            std::vector<D3D11_INPUT_ELEMENT_DESC> list;
            for (const auto& a : attributes)
                list.push_back({"TEXCOORD", UINT(list.size()), a.count == 4 ? DXGI_FORMAT_R32G32B32A32_FLOAT : a.count == 3 ? DXGI_FORMAT_R32G32B32_FLOAT : DXGI_FORMAT_R32G32_FLOAT, 0, UINT(a.offset),
                                made == instanced ? D3D11_INPUT_PER_INSTANCE_DATA : D3D11_INPUT_PER_VERTEX_DATA, made == instanced ? 1u : 0u});
            check(d.device->CreateInputLayout(list.data(), UINT(list.size()), code->GetBufferPointer(), code->GetBufferSize(), made->GetAddressOf()));
        }
    }
    void fragment(const char* entry, PixelShader& shader) { shader = pixel(d.device.Get(), source.c_str(), entry); }
    void unbind() {
        static constexpr View none[most]{};
        ctx->PSSetShaderResources(0, most, none);
        ctx->VSSetShaderResources(0, 1, none);
    }
    void drawTo(const Image& image, const Image* second = nullptr) {
        unbind();
        ID3D11RenderTargetView* views[]{image.draw.Get(), second ? second->draw.Get() : nullptr};
        ctx->OMSetRenderTargets(second ? 2 : 1, views, nullptr);
        const D3D11_VIEWPORT viewport{0, 0, float(image.width), float(image.height), 0, 1};
        ctx->RSSetViewports(1, &viewport);
    }
    void set(std::initializer_list<float> values) {
        float all[20]{};
        std::copy(values.begin(), values.end(), all);
        numbers.write(d, all, sizeof(all), D3D11_BIND_CONSTANT_BUFFER);
        ctx->VSSetConstantBuffers(0, 1, numbers.data.GetAddressOf());
        ctx->PSSetConstantBuffers(0, 1, numbers.data.GetAddressOf());
    }
    /// -1: no blending.
    void blending(int kind) { ctx->OMSetBlendState(kind < 0 ? nullptr : blends[kind].Get(), nullptr, UINT_MAX); }
    void bind(const Image& image, const ComPtr<ID3D11SamplerState>& sampler, UINT place = 0) {
        ctx->PSSetShaderResources(place, 1, image.read.GetAddressOf());
        ctx->PSSetSamplers(place, 1, sampler.GetAddressOf());
    }
    void quad(const PixelShader& pixels) {
        ctx->IASetInputLayout(nullptr);
        ctx->IASetPrimitiveTopology(D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP);
        ctx->VSSetShader(quadVertex.Get(), nullptr, 0);
        ctx->PSSetShader(pixels.Get(), nullptr, 0);
        ctx->Draw(4, 0);
    }
    void corners(const void* data, size_t count, UINT stride, const ComPtr<ID3D11InputLayout>& layout, D3D11_PRIMITIVE_TOPOLOGY topology) {
        vertices.write(d, data, UINT(count) * stride, D3D11_BIND_VERTEX_BUFFER);
        const UINT offset = 0;
        ctx->IASetVertexBuffers(0, 1, vertices.data.GetAddressOf(), &stride, &offset);
        ctx->IASetInputLayout(layout.Get());
        ctx->IASetPrimitiveTopology(topology);
    }
    /// Direct3D 11 has no fans and no loops, so they get indices.
    std::vector<std::pair<int, int>> runs;
    void setLayers(const MDLayers& frame) {
        std::vector<uint32_t> list;
        runs.clear();
        for (int i = 0; i < frame.drawCount + frame.compositeCount; ++i) {
            const auto& draw = frame.draws[i];
            const int start = int(list.size());
            if (draw.primitive == MD_TRIANGLES_FAN)
                for (uint32_t k = 1; k + 1 < uint32_t(draw.count); ++k) list.insert(list.end(), {uint32_t(draw.first), draw.first + k, draw.first + k + 1});
            if (draw.primitive == MD_LINE_LOOP && draw.count > 1)
                for (int k = 0; k <= draw.count; ++k) list.push_back(uint32_t(draw.first + k % draw.count));
            runs.emplace_back(start, int(list.size()) - start);
        }
        if (!list.empty()) fans.write(d, list.data(), UINT(list.size() * 4), D3D11_BIND_INDEX_BUFFER);
        corners(frame.vertices, std::max(1, frame.vertexCount), 32, layerLayout, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST);
    }
    void startLayers() {
        const UINT stride = 32, offset = 0;
        ctx->IASetVertexBuffers(0, 1, vertices.data.GetAddressOf(), &stride, &offset);
        ctx->VSSetShader(layerVertex.Get(), nullptr, 0);
    }
    /// With the pixel shader and the texture that are set. `picture`: the target or one of its size.
    void drawLayer(const MDLayers& frame, int i, const Image& picture, const float* color = nullptr) {
        static constexpr D3D11_PRIMITIVE_TOPOLOGY topologies[]{D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP, D3D11_PRIMITIVE_TOPOLOGY_LINELIST,
            D3D11_PRIMITIVE_TOPOLOGY_LINESTRIP, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST,
            D3D11_PRIMITIVE_TOPOLOGY_TRIANGLELIST, D3D11_PRIMITIVE_TOPOLOGY_LINESTRIP, D3D11_PRIMITIVE_TOPOLOGY_TRIANGLESTRIP};
        const auto& draw = frame.draws[i];
        const bool points = draw.primitive == MD_POINT;
        const auto c = color ? color : black;
        set({points ? draw.pointSize / picture.width : 0, points ? draw.pointSize / picture.height : 0, 0, 0, c[0], c[1], c[2], c[3]});
        blending(draw.blend);
        ctx->IASetInputLayout((points ? pointLayout : layerLayout).Get());
        ctx->IASetPrimitiveTopology(topologies[draw.primitive]);
        if (points) ctx->DrawInstanced(4, draw.count, 0, draw.first);
        else if (draw.primitive == MD_TRIANGLES_FAN || draw.primitive == MD_LINE_LOOP) {
            ctx->IASetIndexBuffer(fans.data.Get(), DXGI_FORMAT_R32_UINT, 0);
            ctx->DrawIndexed(runs[i].second, runs[i].first, 0);
        } else ctx->Draw(draw.count, draw.first);
    }

    /// `passes`: the HLSL of the mode.
    LayerPainter(Device& device, const std::string& passes) : d(device), ctx(device.context.Get()), source(std::string(layerPasses) + passes) {
        vertex("quadVS", quadVertex);
        vertex("layerVS", layerVertex, {{2, 0}, {4, 16}, {2, 8}}, &layerLayout, &pointLayout);
        fragment("plainPS", plainPixel);
        fragment("picturePS", picturePixel);
        fragment("showPS", showPixel);
        D3D11_RASTERIZER_DESC lines{};
        lines.FillMode = D3D11_FILL_SOLID;
        lines.CullMode = D3D11_CULL_NONE;
        lines.DepthClipEnable = TRUE;
        check(d.device->CreateRasterizerState(&lines, &raster));
        static constexpr D3D11_BLEND factors[][2]{{D3D11_BLEND_SRC_ALPHA, D3D11_BLEND_INV_SRC_ALPHA}, {D3D11_BLEND_SRC_ALPHA, D3D11_BLEND_ONE},
            {D3D11_BLEND_ONE, D3D11_BLEND_ZERO}, {D3D11_BLEND_ONE, D3D11_BLEND_ONE}, {D3D11_BLEND_INV_DEST_COLOR, D3D11_BLEND_ZERO},
            {D3D11_BLEND_ZERO, D3D11_BLEND_DEST_COLOR}, {D3D11_BLEND_ZERO, D3D11_BLEND_INV_DEST_COLOR}, {D3D11_BLEND_DEST_COLOR, D3D11_BLEND_ONE}};
        const auto ofAlpha = [](D3D11_BLEND b) { return b == D3D11_BLEND_DEST_COLOR ? D3D11_BLEND_DEST_ALPHA : b == D3D11_BLEND_INV_DEST_COLOR ? D3D11_BLEND_INV_DEST_ALPHA : b; };
        for (int i = 0; i < 8; ++i) {
            D3D11_BLEND_DESC desc{};
            desc.RenderTarget[0] = {TRUE, factors[i][0], factors[i][1], D3D11_BLEND_OP_ADD, ofAlpha(factors[i][0]), ofAlpha(factors[i][1]), D3D11_BLEND_OP_ADD,
                                    D3D11_COLOR_WRITE_ENABLE_ALL};
            check(d.device->CreateBlendState(&desc, &blends[i]));
        }
        D3D11_SAMPLER_DESC desc{};
        desc.AddressU = desc.AddressV = desc.AddressW = D3D11_TEXTURE_ADDRESS_WRAP;
        desc.Filter = D3D11_FILTER_MIN_MAG_MIP_POINT;
        desc.MaxLOD = D3D11_FLOAT32_MAX;
        desc.MaxAnisotropy = 1;
        desc.ComparisonFunc = D3D11_COMPARISON_NEVER;
        check(d.device->CreateSamplerState(&desc, &exact));
    }
public:
    LayerPainter(const LayerPainter&) = delete;
    LayerPainter& operator=(const LayerPainter&) = delete;
    /// Puts a picture into the target that is set, whose first row is the top one.
    void present(const Image& result) {
        set({});
        bind(result, exact);
        blending(-1);
        quad(showPixel);
        unbind();
    }
};
}
