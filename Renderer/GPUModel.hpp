#pragma once
#include "GPUTables.hpp"
#include <algorithm>
#include <array>
#include <bit>
#include <cmath>
#include <cstdint>
#include <cstring>
#include <vector>

/// The interpolation of the reference GPU in integers. The rules and their numbers are in "Fixed functions of the GPU" in PARITY.md.
namespace milk::gpu {
/// `m * 2^(e - 23)` with 24 bits in `m`. The first bit is set, or `m` is 0.
struct Number {
    int32_t m = 0;
    int e = none;
    bool negative = false;
    static constexpr int none = -100000;
    Number() = default;
    Number(int32_t m, int e, bool negative) : m(m), e(e), negative(negative) {}
    explicit Number(float value) {
        uint32_t bits;
        std::memcpy(&bits, &value, 4);
        if (!(bits & 0x7f800000)) return;
        m = int32_t(bits & 0x7fffff) | 0x800000;
        e = int(bits >> 23 & 255) - 127;
        negative = bits >> 31;
    }
    /// A number of at most 24 bits.
    explicit Number(double value) {
        if (value == 0) return;
        int above;
        m = int32_t(std::frexp(std::abs(value), &above) * 0x1p24);
        e = above - 1;
        negative = value < 0;
    }
    /// `value * 2^unit`, cut to 24 bits.
    static Number cut(int64_t value, int unit) {
        if (!value) return {};
        const uint64_t size = value < 0 ? uint64_t(-value) : uint64_t(value);
        const int top = 63 - std::countl_zero(size);
        return {int32_t(top > 23 ? size >> (top - 23) : size << (23 - top)), top + unit, value < 0};
    }
    Number operator-() const { return {m, e, !negative}; }
    int64_t signedBy(int64_t size) const { return negative ? -size : size; }
};
inline int64_t shifted(int64_t value, int left) { return left >= 0 ? value << left : left < -62 ? value >> 62 : value >> -left; }

/// `a - b` with one bit more than the result.
inline Number difference(const Number& x, const Number& y) {
    const int top = std::max(x.e, y.e);
    if (top == Number::none) return {};
    const auto part = [top](const Number& n) { return n.m ? n.signedBy(shifted(int64_t(n.m) << 1, n.e - top)) : 0; };
    return Number::cut(part(x) - part(y), top - 24);
}
inline Number difference(float a, float b) { return difference(Number(a), Number(b)); }

/// `a - b` of two places in 1/256 pixel. It is exact up to 2^25, which is 131072 pixels.
inline int64_t side(int64_t a, int64_t b) {
    const auto size = a - b;
    if (std::abs(size) < 1 << 24) return size;
    const auto n = difference(float(a), float(b));
    return n.signedBy(shifted(n.m, n.e - 23));
}
/// A factor of the slopes: a side times the inverse of the determinant.
struct Side {
    Number value;
    uint32_t reversed = 0;  // bit p is bit 17 - p of the mantissa
    Side() = default;
    explicit Side(const Number& n) : value(n) {
        for (int p = 1; p <= 17; ++p) reversed |= uint32_t(n.m >> (17 - p) & 1) << p;
    }
};
/// Which cuts of a mantissa add one: bit p belongs to the cut below bit p.
inline uint32_t roundings(uint32_t d) {
    const uint32_t a = d << 1, b = d << 2, c = d << 3;
    const uint32_t odd = (a & b) | (a & c) | (b & c), even = (~d & (a | b)) | (a & b);
    const uint32_t first = (d & 1) << 1 | (~d >> 2 & d >> 1 & 1) << 2 | (d >> 2 & d >> 1 & 1) << 3;
    return (((odd & 0xaaaaaaaa) | (even & 0x55555555)) & 0x3fff0) | first;
}
/// The product of the mantissas in 2^21, with the rows that the multiplier cuts.
inline int64_t product(uint32_t d, const Side& side) {
    int64_t sum = int64_t(d) * (side.value.m >> 17);
    for (int p = 1; p <= 17; ++p) sum += (d >> p) & (0u - (side.reversed >> p & 1));
    return (sum + std::popcount(side.reversed & roundings(d)) + 8) >> 4;
}
inline Number slope(const Number& d1, const Side& w1, const Number& d2, const Side& w2) {
    const int r1 = d1.m && w1.value.m ? d1.e + w1.value.e : Number::none, r2 = d2.m && w2.value.m ? d2.e + w2.value.e : Number::none;
    const int top = std::max(r1, r2);
    if (top == Number::none) return {};
    int64_t sum = 0;
    if (r1 != Number::none) { const auto q = shifted(product(d1.m, w1), r1 - top); sum += d1.negative != w1.value.negative ? -q : q; }
    if (r2 != Number::none) { const auto q = shifted(product(d2.m, w2), r2 - top); sum += d2.negative != w2.value.negative ? -q : q; }
    return Number::cut(sum, top - 25);
}

/// A triangle without its values.
struct Triangle {
    uint8_t reference = 0, first = 0;  // the vertex of the differences and the one of the start value
    bool empty = true;
    int32_t blockX = 0, blockY = 0;    // pixels
    Number dx, dy;                     // from the first vertex to the block, in 1/256 pixel
    Side w[4];

    template<class T> struct PlaceOf {
        T v[2];  // 1/256 pixel, with 24 significant bits
        /// The exponent, and the sign with the mantissa, as the GPU compares them.
        uint32_t exponent(int axis) const { return bits(axis) >> 23 & 255; }
        uint32_t mantissa(int axis) const { return (bits(axis) & 0x7fffff) | bits(axis) >> 31 << 23; }
        uint32_t bits(int axis) const {
            const auto f = float(v[axis] / 256.);
            uint32_t b;
            std::memcpy(&b, &f, 4);
            return b;
        }
    };
    using Place = PlaceOf<int64_t>;
    static int32_t block(int64_t n, int size) { return int32_t(std::clamp<int64_t>(n, 0, (size - 1) >> 2)) * 4; }
    static int top(uint32_t bits) { return bits ? 32 - std::countl_zero(bits) : 0; }
    template<class T> static bool before(const PlaceOf<T>& a, const PlaceOf<T>& b) {
        const uint32_t ax = a.exponent(0), bx = b.exponent(0), ay = a.exponent(1), by = b.exponent(1);
        if (ax != bx || ay != by) {
            bool y = ay != by;
            if (ax != bx && ay != by) {
                const auto mx = std::max(ax, bx), my = std::max(ay, by);
                y = mx != my ? my > mx : top(ay ^ by) >= top(ax ^ bx);
            }
            return y ? ay < by : ax < bx;
        }
        const uint32_t px = a.mantissa(0), qx = b.mantissa(0), py = a.mantissa(1), qy = b.mantissa(1);
        return top(py ^ qy) >= top(px ^ qx) ? py < qy : px < qx;
    }

    Triangle() = default;
    Triangle(const std::array<Place, 3>& p, int width, int height) {
        const auto order = [&p](int a, int b, int axis) {
            return p[a].v[axis] != p[b].v[axis] ? p[a].v[axis] < p[b].v[axis] : p[a].v[1 - axis] < p[b].v[1 - axis];
        };
        int highest = 0, longest = 0;
        int64_t length[3];
        for (int k = 0; k < 3; ++k) {
            const auto &a = p[(k + 1) % 3], &b = p[(k + 2) % 3];
            length[k] = std::max(std::abs(a.v[0] - b.v[0]), std::abs(a.v[1] - b.v[1]));
        }
        for (int k = 1; k < 3; ++k) {
            if (before(p[k], p[first])) first = uint8_t(k);
            if (order(k, highest, 1)) highest = k;
            if (length[k] != length[longest] ? length[k] > length[longest] : order(k, longest, 0)) longest = k;
        }
        reference = length[0] == length[1] && length[1] == length[2] ? first : uint8_t(longest);
        const auto &a = p[reference], &b = p[(reference + 1) % 3], &c = p[(reference + 2) % 3];
        const auto e1x = side(b.v[0], a.v[0]), e1y = side(b.v[1], a.v[1]), e2x = side(c.v[0], a.v[0]), e2y = side(c.v[1], a.v[1]);
        const auto determinant = Number::cut(e1x * e2y - e2x * e1y, 0);
        if (!determinant.m) return;
        empty = false;
        const uint32_t rest = uint32_t(determinant.m) & 0x7fffff;
        const auto& curve = setupCurves[rest >> 16];
        const int64_t x = rest & 65535;
        const int64_t inverse = rest ? ((int64_t(curve.c0) << 16) + curve.c1 * x + curve.c2 * (x * x >> 16) * 2) >> 18 : 1 << 24;
        const int64_t sides[4] = {e2y, -e1y, -e2x, e1x};
        for (int k = 0; k < 4; ++k)
            w[k] = Side(Number::cut((determinant.negative ? -1 : 1) * inverse * sides[k], 8 - 24 - determinant.e));
        blockX = block(p[highest].v[0] >> 10, width);
        blockY = block(p[highest].v[1] >> 10, height);
        dx = Number::cut(side(blockX * 256, p[first].v[0]), 0);
        dy = Number::cut(side(blockY * 256, p[first].v[1]), 0);
    }
};

/// A value over a triangle: `value + x * a + y * b` from the block of the triangle, in pixels.
struct Plane { Number a, b, start; };
/// `slope * distance` in `2^(e(slope) + e(distance) - 27)`, and that exponent. Each row of the multiplier is cut.
inline int64_t offset(const Number& slope, const Number& distance, int& exponent) {
    if (!slope.m || !distance.m) { exponent = Number::none; return 0; }
    exponent = slope.e + distance.e - 8;
    int64_t sum = 0;
    for (uint32_t rest = uint32_t(distance.m); rest; rest &= rest - 1) sum += shifted(slope.m, std::countr_zero(rest) - 19);
    return slope.negative != distance.negative ? -sum : sum;
}
/// The value at the block: `v`, moved by `dx` and `dy` (1/256 pixel).
inline void moveStart(Plane& p, float v, const Number& dx, const Number& dy) {
    const Number start(v);
    int ex, ey;
    const auto px = offset(p.a, dx, ex), py = offset(p.b, dy, ey);
    const int top = std::max({start.m ? start.e : Number::none, ex, ey});
    if (top == Number::none) return;
    const auto part = [top](int64_t value, int e, int unit) {
        if (!value) return int64_t(0);
        const auto size = shifted(value < 0 ? -value : value, e - unit - top + 28);
        return value < 0 ? -size : size;
    };
    p.start = Number::cut(part(start.signedBy(start.m), start.e, 23) + part(px, ex, 27) + part(py, ey, 27), top - 28);
}
inline Plane plane(const Triangle& t, const float (&v)[3]) {
    Plane result;
    const float reference = v[t.reference];
    const auto d1 = difference(v[(t.reference + 1) % 3], reference), d2 = difference(v[(t.reference + 2) % 3], reference);
    result.a = slope(d1, t.w[0], d2, t.w[1]);
    result.b = slope(d1, t.w[2], d2, t.w[3]);
    moveStart(result, v[t.first], t.dx, t.dy);
    return result;
}

/// A line, one pixel wide: the pixels that it leaves through their diamond, and its values, which change along the longer axis only.
/// It has the members of a triangle that `pack` needs.
struct Line {
    /// An end can be 2^120 pixels away. Every product of two places is exact.
    using Place = Triangle::PlaceOf<double>;
    int32_t blockX = 0, blockY = 0;
    Number dx, dy;
    int axis = 0, first = 0;
    Side w;
    /// `a - b` of two places, exact up to 2^24.
    static Number side(double a, double b) {
        const double size = a - b;
        return std::abs(size) < 0x1p24 ? Number(size) : difference(Number(a), Number(b));
    }
    /// Whether a place is in the diamond of a pixel. Places on its edge count as moved a little to smaller y, and much less to smaller x.
    static bool inside(const Place& p, double x, double y) {
        const double dx = p.v[0] - (x * 256 + 128), dy = p.v[1] - (y * 256 + 128);
        const double size = std::abs(dx) + std::abs(dy);
        return size != 128 ? size < 128 : dy > 0;
    }
    /// The equation of a line: `256 * run * row = climb * column + high + low`, in 1/256 pixel from the corner. Its factors have
    /// 24 bits with a common last place, and its constant is exact. So a line of more than 2^16 pixels is a little off, by its place
    /// in the picture.
    struct Equation {
        int64_t run = 0, climb = 0;
        double high = 0, low = 0;
        Equation(const Place& a, const Place& b, int m) {
            const auto along = side(b.v[m], a.v[m]), across = side(b.v[1 - m], a.v[1 - m]);
            const int top = std::max(along.e, across.e);
            run = shifted(along.m, along.e - top);
            climb = shifted(across.m, across.e - top) * (across.negative != along.negative ? -1 : 1);
            const double sign = along.negative ? -1 : 1, plus = std::ldexp(sign * b.v[m] * a.v[1 - m], 23 - top), minus = std::ldexp(sign * b.v[1 - m] * a.v[m], 23 - top);
            sum(plus, -minus, high, low);
        }
        /// `a + b` as the nearest number and the rest.
        static void sum(double a, double b, double& high, double& low) {
            const volatile double all = a + b, more = all - a, less = all - more;
            const volatile double restA = a - less, restB = b - more;
            high = all;
            low = restA + restB;
        }
        bool isAbove(double center, double row) const {
            double most, rest;
            sum(double(climb) * center - 256. * double(run) * row, high, most, rest);
            return most + (rest + low) > 0;
        }
        /// On the border of two rows a line belongs to the one before.
        double row(double center) const {
            const double close = std::floor((double(climb) * center + high) / (256. * double(run)));
            if (!(std::abs(close) < 0x1p20)) return close;
            return !isAbove(center, close) ? close - 1 : isAbove(center, close + 1) ? close + 1 : close;
        }
    };
    /// Calls `put` with the pixel that the line leaves in a column (or in a row, if it is steep), if there is one.
    template<class Put> static void pixel(const Place& a, const Place& b, int m, const Equation& line, double c, Put put) {
        const double center = c * 256 + 128;
        const bool forward = b.v[m] > a.v[m];
        if (forward ? center >= b.v[m] : center <= b.v[m]) return;
        double row = line.row(center);
        const auto in = [m, c](const Place& p, double r) { return inside(p, m ? r : c, m ? c : r); };
        if (forward ? center < a.v[m] : center > a.v[m]) {
            // The line starts after the center, but it can still start in the diamond.
            if (in(a, row - 1)) --row;
            else if (in(a, row + 1)) ++row;
            else if (!in(a, row)) return;
        }
        if (!in(b, row)) put(m ? row : c, m ? c : row);
    }
    static int longer(const Place& a, const Place& b) { return std::abs(b.v[0] - a.v[0]) >= std::abs(b.v[1] - a.v[1]) ? 0 : 1; }
    /// Calls `put(x, y)` for the pixels in the target, along the line.
    template<class Put> static void pixels(const Place& a, const Place& b, int width, int height, Put put) {
        const int m = longer(a, b), size = m ? height : width;
        const Equation line(a, b, m);
        if (!line.run) return;
        const bool forward = b.v[m] > a.v[m];
        const int low = int(std::clamp(std::floor((std::min(a.v[m], b.v[m]) - 1) / 256), 0., double(size)));
        const int high = int(std::clamp(std::floor(std::max(a.v[m], b.v[m]) / 256), -1., double(size - 1)));
        for (int step = 0; step <= high - low; ++step)
            pixel(a, b, m, line, forward ? low + step : high - step, [&](double x, double y) {
                if (x >= 0 && y >= 0 && x < width && y < height) put(int(x), int(y));
            });
    }
    Line(const Place& a, const Place& b, int width, int height) {
        const Place* p[2] = {&a, &b};
        axis = longer(a, b);
        first = Triangle::before(a, b) ? 0 : 1;
        const auto length = side(b.v[axis], a.v[axis]);
        const uint32_t rest = uint32_t(length.m) & 0x7fffff;
        const auto& curve = setupCurves[rest >> 16];
        const int64_t x = rest & 65535;
        const int64_t inverse = rest ? ((int64_t(curve.c0) << 16) + curve.c1 * x + curve.c2 * (x * x >> 16) * 2) >> 18 : 1 << 24;
        w = Side(Number::cut(length.negative ? -inverse : inverse, 8 - 24 - length.e));
        // The block of the first pixel at the higher end. The GPU compares y in 1/16 pixel.
        const int top = std::floor(a.v[1] / 16) < std::floor(b.v[1] / 16) ? 0 : 1;
        double at[2] = {std::floor(p[top]->v[0] / 256), std::floor(p[top]->v[1] / 256)};
        const Equation line(a, b, axis);
        const double from = at[axis];
        const int step = p[1 - top]->v[axis] > p[top]->v[axis] ? 1 : -1;
        bool found = false;
        for (int k = 0; k < 4 && !found; ++k)
            pixel(a, b, axis, line, from + step * (k - 1), [&](double, double) { at[axis] = from + step * (k - 1); found = true; });
        const auto block = [](double n, int size) { return Triangle::block(int64_t(std::clamp(std::floor(n / 4), -1., 65536.)), size); };
        blockX = block(at[0], width);
        blockY = block(at[1], height);
        dx = side(blockX * 256, p[first]->v[0]);
        dy = side(blockY * 256, p[first]->v[1]);
    }
};
inline Plane plane(const Line& l, const float (&v)[2]) {
    Plane result;
    (l.axis ? result.b : result.a) = slope(difference(v[1], v[0]), l.w, {}, {});
    moveStart(result, v[l.first], l.dx, l.dy);
    return result;
}

/// A plane for the shader (`md_value` in GLESFixed.hpp). The sum counts from the corner of the picture, with 20 bits after the point.
struct PackedPlane {
    /// Slopes; the sum at the first quad; then the bits of one slope after the point (20), whether they belong to y, whether the plane is
    /// `wide`, a value that is the same everywhere, and the exponent of the last place plus 256.
    ///
    /// A wide plane has more of these bits, or both slopes have some. Its slopes are a mantissa (24), the power of two plus 36 (6), and
    /// the sign. Then the lower bits of the start value; the block, y in the upper half; and the 12 upper bits of the start value.
    uint32_t words[5];
};
template<class Shape> PackedPlane pack(const Shape& t, const Plane& p) {
    PackedPlane result{};
    const auto constant = [&result](const Number& n) {
        const uint32_t bits = !n.m || n.e < -126 ? 0 : n.e > 127 ? 0x7f800000 : uint32_t(n.e + 127) << 23 | (uint32_t(n.m) & 0x7fffff);
        result.words[2] = bits | uint32_t(n.negative) << 31;
        result.words[4] = 1u << 22;
        return result;
    };
    const int top = std::max(p.a.m ? p.a.e : Number::none, p.b.m ? p.b.e : Number::none);
    if (top == Number::none) return constant(p.start);
    // The last place of the sum. A slope counts with all its bits, or not at all if it is below 2^-13 of that place.
    const int unit = std::max(top - 29, p.start.m ? p.start.e - 41 : Number::none);
    const auto counts = [unit](const Number& n) { return n.m && n.e >= unit - 13 ? n : Number{}; };
    const Number x = counts(p.a), y = counts(p.b);
    if (!x.m && !y.m) return constant(p.start);
    if (unit < -256) return constant({});
    result.words[4] = uint32_t(unit + 256) << 23;
    const int64_t start = p.start.m ? p.start.signedBy(shifted(p.start.m, p.start.e - 23 - unit)) : 0;
    const auto rest = [unit](const Number& n) { return n.m ? std::max(0, 23 + unit - n.e - std::countr_zero(uint32_t(n.m))) : 0; };
    if (const int restX = rest(x), restY = rest(y); (restX && restY) || std::max(restX, restY) > 20) {
        const auto packed = [unit](const Number& n) { return n.m ? uint32_t(n.negative) << 31 | uint32_t(n.e - 23 - unit + 36) << 24 | uint32_t(n.m) : 0; };
        result.words[0] = packed(x);
        result.words[1] = packed(y);
        result.words[2] = uint32_t(start);
        result.words[3] = uint32_t(t.blockY) << 16 | uint32_t(t.blockX);
        result.words[4] |= 1u << 21 | (uint32_t(uint64_t(start) >> 32) & 4095);
        return result;
    }
    const auto fixed = [unit](const Number& n) { return n.m ? n.signedBy(shifted(n.m, n.e - 23 - unit + 20)) : 0; };
    const auto half = [](int64_t n) {
        const int64_t size = (n < 0 ? -n : n) >> 24 << 23;
        return n < 0 ? -size : size;
    };
    const int64_t a = fixed(x), b = fixed(y);
    const uint32_t restA = uint32_t(a & 0xfffff), restB = uint32_t(b & 0xfffff);
    result.words[0] = uint32_t(a >> 20);
    result.words[1] = uint32_t(b >> 20);
    // Parts of the sum can need more than 64 bits, but the sum does not.
    const uint64_t whole = uint64_t(a) * uint64_t(1 - int64_t(t.blockX)) + uint64_t(b) * uint64_t(1 - int64_t(t.blockY)) - uint64_t(half(a)) - uint64_t(half(b))
        + (uint64_t(start) << 20);
    result.words[2] = uint32_t(whole);
    result.words[3] = uint32_t(whole >> 32);
    result.words[4] |= (restB ? restB : restA) | uint32_t(restB != 0) << 20;
    return result;
}
/// The shader's calculation, for tests: the value at the center of the pixel.
inline float value(const PackedPlane& p, int x, int y) {
    float result;
    if (p.words[4] >> 22 & 1) { std::memcpy(&result, &p.words[2], 4); return result; }
    int64_t n;
    if (p.words[4] >> 21 & 1) {
        // Each product is rounded down.
        const auto part = [](uint32_t slope, int at, int block) {
            const int64_t m = slope & 0xffffff, distance = (at | 1) - block;
            const int move = int(slope >> 24 & 63) - 36;
            const bool negative = slope >> 31;
            const int64_t half = shifted(m, move) >> 4 << 3;
            return shifted(negative ? -m * distance : m * distance, move) + (negative == bool(at & 1) ? -half : half);
        };
        const uint64_t start = uint64_t(p.words[4] & 4095) << 32 | p.words[2];
        n = (int64_t(start << 20) >> 20) + part(p.words[0], x, int(p.words[3] & 0xffff)) + part(p.words[1], y, int(p.words[3] >> 16));
    } else {
        const int64_t a = int32_t(p.words[0]), b = int32_t(p.words[1]), rest = p.words[4] & 0xfffff;
        const bool ofY = p.words[4] >> 20 & 1;
        const auto cut = [](int64_t n, bool more) { return (n + (n < 0 ? 15 + more : 0)) & ~int64_t(15); };
        int64_t sum = int64_t(uint64_t(p.words[3]) << 32 | p.words[2]);
        sum += (a * (x & ~1) + b * (y & ~1)) * (1 << 20) + rest * (ofY ? y & ~1 : x & ~1);
        sum += ((x & 1 ? cut(a, rest && !ofY) : 0) + (y & 1 ? cut(b, rest && ofY) : 0)) * (1 << 20);
        n = sum >> 20;
    }
    const bool negative = n < 0;
    if (negative) n = ~n;
    const auto whole = Number::cut(n, int(p.words[4] >> 23) - 256);
    result = std::ldexp(float(whole.m), whole.m ? whole.e - 23 : 0);
    return negative ? -result : result;
}
}
