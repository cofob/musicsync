#pragma once
#include <cstdint>
#include <cstring>

// Compiled shaders of Direct3D 11 (a DXBC container).
namespace milk::dxbc {
// The block function of MD5. The container's checksum is MD5 with another end.
inline void digest(uint32_t (&state)[4], const uint32_t (&words)[16]) {
    static constexpr uint32_t add[64] = {
        0xd76aa478, 0xe8c7b756, 0x242070db, 0xc1bdceee, 0xf57c0faf, 0x4787c62a, 0xa8304613, 0xfd469501, 0x698098d8, 0x8b44f7af, 0xffff5bb1,
        0x895cd7be, 0x6b901122, 0xfd987193, 0xa679438e, 0x49b40821, 0xf61e2562, 0xc040b340, 0x265e5a51, 0xe9b6c7aa, 0xd62f105d, 0x02441453,
        0xd8a1e681, 0xe7d3fbc8, 0x21e1cde6, 0xc33707d6, 0xf4d50d87, 0x455a14ed, 0xa9e3e905, 0xfcefa3f8, 0x676f02d9, 0x8d2a4c8a, 0xfffa3942,
        0x8771f681, 0x6d9d6122, 0xfde5380c, 0xa4beea44, 0x4bdecfa9, 0xf6bb4b60, 0xbebfbc70, 0x289b7ec6, 0xeaa127fa, 0xd4ef3085, 0x04881d05,
        0xd9d4d039, 0xe6db99e5, 0x1fa27cf8, 0xc4ac5665, 0xf4292244, 0x432aff97, 0xab9423a7, 0xfc93a039, 0x655b59c3, 0x8f0ccc92, 0xffeff47d,
        0x85845dd1, 0x6fa87e4f, 0xfe2ce6e0, 0xa3014314, 0x4e0811a1, 0xf7537e82, 0xbd3af235, 0x2ad7d2bb, 0xeb86d391};
    static constexpr int turn[16] = {7, 12, 17, 22, 5, 9, 14, 20, 4, 11, 16, 23, 6, 10, 15, 21};
    auto [a, b, c, d] = state;
    for (int i = 0; i < 64; ++i) {
        uint32_t f;
        int word;
        switch (i / 16) {
        case 0: f = (b & c) | (~b & d), word = i; break;
        case 1: f = (d & b) | (~d & c), word = 5 * i + 1; break;
        case 2: f = b ^ c ^ d, word = 3 * i + 5; break;
        default: f = c ^ (b | ~d), word = 7 * i;
        }
        const uint32_t x = a + f + add[i] + words[word & 15];
        const int n = turn[i / 16 * 4 + (i & 3)];
        a = d, d = c, c = b;
        b += (x << n) | (x >> (32 - n));
    }
    state[0] += a, state[1] += b, state[2] += c, state[3] += d;
}

// Writes the checksum of the container. Direct3D takes no shader with a wrong one.
inline void sign(uint8_t* bytes, uint32_t size) {
    uint32_t state[4]{0x67452301, 0xefcdab89, 0x98badcfe, 0x10325476}, words[16];
    const uint32_t bits = (size - 20) * 8;
    const uint8_t* at = bytes + 20;
    uint32_t left = size - 20;
    for (; left >= 64; left -= 64, at += 64) {
        std::memcpy(words, at, 64);
        digest(state, words);
    }
    uint8_t last[64]{};
    if (left >= 56) {
        std::memcpy(last, at, left);
        last[left] = 0x80;
        std::memcpy(words, last, 64);
        digest(state, words);
        std::memset(words, 0, 64);
        words[0] = bits;
    } else {
        std::memcpy(last, &bits, 4);
        std::memcpy(last + 4, at, left);
        last[4 + left] = 0x80;
        std::memcpy(words, last, 64);
    }
    words[15] = (bits >> 2) | 1;
    digest(state, words);
    std::memcpy(bytes + 4, state, 16);
}

// Clears the `precise` flags of all instructions. The compiler has kept the written order then, and the driver may still join
// a product and a sum with one rounding, as it does for shaders of Direct3D 9. false: not a shader, nothing is changed.
inline bool loosen(uint8_t* bytes, size_t size) {
    auto number = [&](size_t at) { uint32_t n; std::memcpy(&n, bytes + at, 4); return n; };
    if (size < 36 || std::memcmp(bytes, "DXBC", 4) || number(24) != size) return false;
    const uint32_t chunks = number(28);
    if (size < 32 + size_t(4) * chunks) return false;
    for (int pass = 0; pass < 2; ++pass)  // First only checks.
        for (uint32_t i = 0; i < chunks; ++i) {
            const size_t chunk = number(32 + 4 * i);
            if (chunk + 16 > size) return false;
            if (std::memcmp(bytes + chunk, "SHEX", 4) && std::memcmp(bytes + chunk, "SHDR", 4)) continue;
            const size_t start = chunk + 8, words = number(start + 4);
            if (start + 4 * words > size) return false;
            for (size_t k = 2; k < words;) {
                const uint32_t token = number(start + 4 * k), operation = token & 0x7ff;
                // A block of data has its length in the next word.
                const uint32_t length = operation == 53 ? (k + 1 < words ? number(start + 4 * k + 4) : 0) : token >> 24 & 0x7f;
                if (!length) return false;
                // In declarations (88...106) these bits mean something else.
                if (pass && operation != 53 && (operation < 88 || operation > 106)) {
                    const uint32_t loose = token & ~0x780000u;
                    std::memcpy(bytes + start + 4 * k, &loose, 4);
                }
                k += length;
            }
        }
    sign(bytes, uint32_t(size));
    return true;
}
}
