#pragma once

namespace milk::metal {
/// The types and functions of OpenGL ES 3.2 shaders in the Metal shading language. `MD_VERTEX` is set for a vertex shader, which has no slopes.
/// The names of vectors are types, and macros where a parenthesis follows, since only OpenGL makes a vector from longer ones and other types.
inline constexpr char prelude[] = R"(#include <metal_stdlib>
using namespace metal;
#undef __VERSION__
#define __VERSION__ 320
#define MD_TYPES(E, K) \
typedef E##2 K##2; \
typedef E##3 K##3; \
typedef E##4 K##4; \
template<class T> inline E md_as_##E(T x) { return E(x); } \
template<class T, int N> inline vec<E, N> md_as_##E(vec<T, N> x) { return vec<E, N>(x); } \
template<class T> inline E##2 md_##K##2(T x) { return E##2(E(x)); } \
template<class T, int N> inline E##2 md_##K##2(vec<T, N> x) { return E##2(x.xy); } \
template<class A, class B> inline E##2 md_##K##2(A a, B b) { return E##2(E(a), E(b)); } \
template<class T> inline E##3 md_##K##3(T x) { return E##3(E(x)); } \
template<class T, int N> inline E##3 md_##K##3(vec<T, N> x) { return E##3(x.xyz); } \
template<class A, class B> inline E##3 md_##K##3(A a, B b) { return E##3(md_as_##E(a), md_as_##E(b)); } \
template<class A, class B, class C> inline E##3 md_##K##3(A a, B b, C c) { return E##3(E(a), E(b), E(c)); } \
template<class T> inline E##4 md_##K##4(T x) { return E##4(E(x)); } \
template<class T, int N> inline E##4 md_##K##4(vec<T, N> x) { return E##4(x); } \
template<class A, class B> inline E##4 md_##K##4(A a, B b) { return E##4(md_as_##E(a), md_as_##E(b)); } \
template<class A, class B, class C> inline E##4 md_##K##4(A a, B b, C c) { return E##4(md_as_##E(a), md_as_##E(b), md_as_##E(c)); } \
template<class A, class B, class C, class D> inline E##4 md_##K##4(A a, B b, C c, D d) { return E##4(E(a), E(b), E(c), E(d)); }
MD_TYPES(float, vec)
MD_TYPES(int, ivec)
MD_TYPES(uint, uvec)
MD_TYPES(bool, bvec)
// A number from a vector is its first part.
#define MD_NUMBER(E) \
template<class T> inline E md_##E(T x) { return E(x); } \
template<class T, int N> inline E md_##E(vec<T, N> x) { return E(x.x); } \
template<class T, int M, int N> inline E md_##E(matrix<T, M, N> x) { return E(x[0][0]); }
MD_NUMBER(float)
MD_NUMBER(int)
MD_NUMBER(uint)
MD_NUMBER(bool)
#define vec2(...) md_vec2(__VA_ARGS__)
#define vec3(...) md_vec3(__VA_ARGS__)
#define vec4(...) md_vec4(__VA_ARGS__)
#define ivec2(...) md_ivec2(__VA_ARGS__)
#define ivec3(...) md_ivec3(__VA_ARGS__)
#define ivec4(...) md_ivec4(__VA_ARGS__)
#define uvec2(...) md_uvec2(__VA_ARGS__)
#define uvec3(...) md_uvec3(__VA_ARGS__)
#define uvec4(...) md_uvec4(__VA_ARGS__)
#define bvec2(...) md_bvec2(__VA_ARGS__)
#define bvec3(...) md_bvec3(__VA_ARGS__)
#define bvec4(...) md_bvec4(__VA_ARGS__)

// The numbers of a matrix, column after column.
struct md_numbers {
    float v[16];
    int count = 0;
    template<class T> void add(T x) { v[count++] = float(x); }
    template<class T, int N> void add(vec<T, N> x) { for (int i = 0; i < N; ++i) v[count++] = float(x[i]); }
    void all() {}
    template<class A, class... Rest> void all(A a, Rest... rest) { add(a); all(rest...); }
};
#define MD_MATRIX(C, R, K) \
typedef float##C##x##R K; \
inline float##C##x##R md_##K(float x) { return float##C##x##R(x); } \
template<int M, int N> inline float##C##x##R md_##K(matrix<float, M, N> x) { \
    float##C##x##R r; \
    for (int i = 0; i < C; ++i) for (int k = 0; k < R; ++k) r[i][k] = i < M && k < N ? x[i][k] : i == k ? 1.0f : 0.0f; \
    return r; \
} \
template<class A, class B, class... Rest> inline float##C##x##R md_##K(A a, B b, Rest... rest) { \
    md_numbers n; \
    n.all(a, b, rest...); \
    float##C##x##R r; \
    for (int i = 0; i < C; ++i) for (int k = 0; k < R; ++k) r[i][k] = n.v[i * R + k]; \
    return r; \
}
MD_MATRIX(2, 2, mat2)
MD_MATRIX(3, 3, mat3)
MD_MATRIX(4, 4, mat4)
MD_MATRIX(2, 3, mat2x3)
MD_MATRIX(2, 4, mat2x4)
MD_MATRIX(3, 2, mat3x2)
MD_MATRIX(3, 4, mat3x4)
MD_MATRIX(4, 2, mat4x2)
MD_MATRIX(4, 3, mat4x3)
typedef float2x2 mat2x2;
typedef float3x3 mat3x3;
typedef float4x4 mat4x4;
#define mat2(...) md_mat2(__VA_ARGS__)
#define mat3(...) md_mat3(__VA_ARGS__)
#define mat4(...) md_mat4(__VA_ARGS__)
#define mat2x2(...) md_mat2(__VA_ARGS__)
#define mat3x3(...) md_mat3(__VA_ARGS__)
#define mat4x4(...) md_mat4(__VA_ARGS__)
#define mat2x3(...) md_mat2x3(__VA_ARGS__)
#define mat2x4(...) md_mat2x4(__VA_ARGS__)
#define mat3x2(...) md_mat3x2(__VA_ARGS__)
#define mat3x4(...) md_mat3x4(__VA_ARGS__)
#define mat4x2(...) md_mat4x2(__VA_ARGS__)
#define mat4x3(...) md_mat4x3(__VA_ARGS__)
template<int M, int N> inline matrix<float, M, N> matrixCompMult(matrix<float, M, N> a, matrix<float, M, N> b) {
    for (int i = 0; i < M; ++i) a[i] *= b[i];
    return a;
}
template<int M, int N> inline matrix<float, M, N> operator/(matrix<float, M, N> a, matrix<float, M, N> b) {
    for (int i = 0; i < M; ++i) a[i] /= b[i];
    return a;
}
template<int M, int N> inline matrix<float, M, N> operator/(matrix<float, M, N> a, float b) {
    for (int i = 0; i < M; ++i) a[i] /= b;
    return a;
}
template<int M, int N> inline matrix<float, M, N> operator/(float a, matrix<float, M, N> b) {
    for (int i = 0; i < M; ++i) b[i] = a / b[i];
    return b;
}
template<int M, int N> inline matrix<float, M, N> operator+(matrix<float, M, N> a, float b) {
    for (int i = 0; i < M; ++i) a[i] += b;
    return a;
}
template<int M, int N> inline matrix<float, M, N> operator+(float a, matrix<float, M, N> b) { return b + a; }
template<int M, int N> inline matrix<float, M, N> operator-(matrix<float, M, N> a, float b) {
    for (int i = 0; i < M; ++i) a[i] -= b;
    return a;
}
template<int M, int N> inline matrix<float, M, N> operator-(float a, matrix<float, M, N> b) {
    for (int i = 0; i < M; ++i) b[i] = a - b[i];
    return b;
}
template<int M, int N> inline matrix<float, M, N> operator-(matrix<float, M, N> a) {
    for (int i = 0; i < M; ++i) a[i] = -a[i];
    return a;
}

template<class T> inline auto lessThan(T a, T b) { return a < b; }
template<class T> inline auto lessThanEqual(T a, T b) { return a <= b; }
template<class T> inline auto greaterThan(T a, T b) { return a > b; }
template<class T> inline auto greaterThanEqual(T a, T b) { return a >= b; }
template<class T> inline auto equal(T a, T b) { return a == b; }
template<class T> inline auto notEqual(T a, T b) { return a != b; }
template<int N> inline vec<bool, N> md_not(vec<bool, N> a) { return !a; }

template<class T> inline int md_bits_of(T) { return 0; }
inline int floatBitsToInt(float x) { return as_type<int>(x); }
inline int2 floatBitsToInt(float2 x) { return as_type<int2>(x); }
inline int3 floatBitsToInt(float3 x) { return as_type<int3>(x); }
inline int4 floatBitsToInt(float4 x) { return as_type<int4>(x); }
inline uint floatBitsToUint(float x) { return as_type<uint>(x); }
inline uint2 floatBitsToUint(float2 x) { return as_type<uint2>(x); }
inline uint3 floatBitsToUint(float3 x) { return as_type<uint3>(x); }
inline uint4 floatBitsToUint(float4 x) { return as_type<uint4>(x); }
inline float intBitsToFloat(int x) { return as_type<float>(x); }
inline float2 intBitsToFloat(int2 x) { return as_type<float2>(x); }
inline float3 intBitsToFloat(int3 x) { return as_type<float3>(x); }
inline float4 intBitsToFloat(int4 x) { return as_type<float4>(x); }
inline float uintBitsToFloat(uint x) { return as_type<float>(x); }
inline float2 uintBitsToFloat(uint2 x) { return as_type<float2>(x); }
inline float3 uintBitsToFloat(uint3 x) { return as_type<float3>(x); }
inline float4 uintBitsToFloat(uint4 x) { return as_type<float4>(x); }
inline int findMSB(int x) { return 31 - int(clz(uint(x < 0 ? ~x : x))); }

template<class T> inline T md_mix(T a, T b, T c) { return mix(a, b, c); }
template<int N> inline vec<float, N> md_mix(vec<float, N> a, vec<float, N> b, float c) { return mix(a, b, vec<float, N>(c)); }
template<class T, int N> inline vec<T, N> md_mix(vec<T, N> a, vec<T, N> b, vec<bool, N> c) { return select(a, b, c); }
template<class T> inline T md_mix(T a, T b, bool c) { return c ? b : a; }
#define mix(a, b, c) md_mix(a, b, c)
template<class T, class U> inline T mod(T x, U y) { return x - y * floor(x / y); }
template<class T> inline T inversesqrt(T x) { return rsqrt(x); }
template<class T> inline T roundEven(T x) { return rint(x); }
// Metal's own stays below 1, which gives almost 1 for a value that is not a number.
template<class T> inline T md_fract(T x) { return x - floor(x); }
#define fract md_fract
// The one of OpenGL's drivers and browsers gives no number for a value below 0. Metal's `pow` is that of C.
#define pow powr
template<class T> inline T atan(T y, T x) { return atan2(y, x); }
template<class T> inline T radians(T x) { return x * 0.017453292519943295f; }
template<class T> inline T degrees(T x) { return x * 57.29577951308232f; }
inline int sign(int x) { return clamp(x, -1, 1); }
inline int2 sign(int2 x) { return clamp(x, int2(-1), int2(1)); }
inline int3 sign(int3 x) { return clamp(x, int3(-1), int3(1)); }
inline int4 sign(int4 x) { return clamp(x, int4(-1), int4(1)); }
inline float dot(float a, float b) { return a * b; }
inline float length(float x) { return abs(x); }
inline float distance(float a, float b) { return abs(a - b); }
inline float normalize(float x) { return sign(x); }

template<class T> struct md_flat { texture2d<T> t; sampler s; };
template<class T> struct md_volume { texture3d<T> t; sampler s; };
typedef md_flat<float> sampler2D;
typedef md_flat<int> isampler2D;
typedef md_flat<uint> usampler2D;
typedef md_volume<float> sampler3D;
#ifdef MD_VERTEX
inline float4 texture(sampler2D i, float2 at) { return i.t.sample(i.s, at, level(0)); }
inline float4 texture(sampler3D i, float3 at) { return i.t.sample(i.s, at, level(0)); }
#else
inline float4 texture(sampler2D i, float2 at) { return i.t.sample(i.s, at); }
inline float4 texture(sampler3D i, float3 at) { return i.t.sample(i.s, at); }
inline float4 texture(sampler2D i, float2 at, float more) { return i.t.sample(i.s, at, bias(more)); }
inline float4 texture(sampler3D i, float3 at, float more) { return i.t.sample(i.s, at, bias(more)); }
template<class T> inline T dFdx(T x) { return dfdx(x); }
template<class T> inline T dFdy(T x) { return dfdy(x); }
#endif
inline float4 textureLod(sampler2D i, float2 at, float lod) { return i.t.sample(i.s, at, level(lod)); }
inline float4 textureLod(sampler3D i, float3 at, float lod) { return i.t.sample(i.s, at, level(lod)); }
inline float4 textureGrad(sampler2D i, float2 at, float2 dx, float2 dy) { return i.t.sample(i.s, at, gradient2d(dx, dy)); }
inline float4 textureGrad(sampler3D i, float3 at, float3 dx, float3 dy) { return i.t.sample(i.s, at, gradient3d(dx, dy)); }
template<class T> inline vec<T, 4> texelFetch(md_flat<T> i, int2 at, int lod) { return i.t.read(uint2(at), uint(lod)); }
template<class T> inline vec<T, 4> texelFetch(md_volume<T> i, int3 at, int lod) { return i.t.read(uint3(at), uint(lod)); }
template<class T> inline int2 textureSize(md_flat<T> i, int lod) { return int2(i.t.get_width(uint(lod)), i.t.get_height(uint(lod))); }
template<class T> inline int3 textureSize(md_volume<T> i, int lod) { return int3(i.t.get_width(uint(lod)), i.t.get_height(uint(lod)), i.t.get_depth(uint(lod))); }
inline float4 textureGather(sampler2D i, float2 at, int part) {
    switch (part) {
        case 0: return i.t.gather(i.s, at, int2(0), component::x);
        case 1: return i.t.gather(i.s, at, int2(0), component::y);
        case 2: return i.t.gather(i.s, at, int2(0), component::z);
        default: return i.t.gather(i.s, at, int2(0), component::w);
    }
}
#define float(...) md_float(__VA_ARGS__)
#define int(...) md_int(__VA_ARGS__)
#define uint(...) md_uint(__VA_ARGS__)
#define bool(...) md_bool(__VA_ARGS__)
)";
}
