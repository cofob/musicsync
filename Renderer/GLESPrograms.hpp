#pragma once
#include <GLES3/gl3.h>
#include <algorithm>
#include <atomic>
#include <chrono>
#include <cstdint>
#include <cstdio>
#include <cstring>
#include <filesystem>
#include <fstream>
#include <string>
#include <utility>
#include <vector>

// Linked programs on disk. The driver of a Mali-G31 needs 0.3 s for the two programs of a preset, and seconds in the exact
// profile, but 2 ms for one that it made before.
namespace milk::gles::programs {
#if defined(__wasi__) || defined(__APPLE__)
// WebGL does not give its programs, and neither does our OpenGL on Metal. The browser and macOS keep them themselves.
struct Key {};
inline Key key(std::initializer_list<const char*>) { return {}; }
inline bool load(GLuint, const Key&) { return false; }
inline void save(GLuint, const Key&) {}
#else
namespace fs = std::filesystem;

/// Two digests of the texts and the driver: the first is the name of the file, the second is in it.
struct Key {
    uint64_t name = 0, check = 0;
    explicit operator bool() const { return name; }
};

struct Header {
    char magic[4] = {'M', 'D', 'P', '1'};
    uint32_t format = 0;
    uint64_t check = 0, body = 0;
};

inline fs::path& folder() {
    static fs::path path;
    return path;
}

inline uint64_t digest(const void* data, size_t size, uint64_t start = 0xcbf29ce484222325) {
    for (size_t i = 0; i < size; ++i) start = (start ^ static_cast<const uint8_t*>(data)[i]) * 0x100000001b3;
    return start;
}

/// Keeps programs in this folder from now on, and removes those that were not used for the longest time when they are larger than
/// `limit`. An empty path turns this off. Not while another thread makes programs.
inline void use(const fs::path& path, uintmax_t limit = 64 << 20) {
    folder() = path;
    if (path.empty()) return;
    std::error_code ec;
    fs::create_directories(path, ec);
    struct File { fs::file_time_type time; uintmax_t size; fs::path path; };
    std::vector<File> files;
    uintmax_t total = 0;
    for (fs::directory_iterator i(path, ec), end; !ec && i != end; i.increment(ec)) {
        std::error_code gone;
        const auto size = i->file_size(gone);
        const auto time = i->last_write_time(gone);
        if (gone || i->path().extension() != ".program") continue;
        files.push_back({time, size, i->path()});
        total += size;
    }
    std::sort(files.begin(), files.end(), [](const File& a, const File& b) { return a.time < b.time; });
    for (auto& file : files) {
        if (total <= limit) break;
        if (fs::remove(file.path, ec)) total -= file.size;
    }
}

inline Key key(std::initializer_list<const char*> texts) {
    if (folder().empty()) return {};
    static const bool able = [] {
        GLint formats = 0;
        glGetIntegerv(GL_NUM_PROGRAM_BINARY_FORMATS, &formats);
        return formats > 0;
    }();
    if (!able) return {};
    Key result{digest("", 1), digest("MilkDrop", 8)};
    const auto add = [&](const char* text) {
        if (!text) text = "";
        // With the 0 at the end, so that the borders between the texts count.
        const size_t size = std::strlen(text) + 1;
        result = {digest(text, size, result.name), digest(text, size, result.check)};
    };
    for (GLenum name : {GL_VENDOR, GL_RENDERER, GL_VERSION}) add(reinterpret_cast<const char*>(glGetString(name)));
    for (const char* text : texts) add(text);
    result.name += !result.name;
    return result;
}

inline fs::path file(const Key& key) {
    char name[32];
    std::snprintf(name, sizeof(name), "%016llx.program", static_cast<unsigned long long>(key.name));
    return folder() / name;
}

/// Whether `program` is now the one that `save` kept.
inline bool load(GLuint program, const Key& key) {
    if (!key) return false;
    const auto path = file(key);
    std::ifstream in(path, std::ios::binary);
    Header header;
    const Header mine;
    if (!in.read(reinterpret_cast<char*>(&header), sizeof(header)) || std::memcmp(header.magic, mine.magic, 4) || header.check != key.check) return false;
    const std::vector<char> body((std::istreambuf_iterator<char>(in)), {});
    if (body.empty() || digest(body.data(), body.size()) != header.body) return false;
    glProgramBinary(program, header.format, body.data(), static_cast<GLsizei>(body.size()));
    GLint ok = 0;
    glGetProgramiv(program, GL_LINK_STATUS, &ok);
    if (!ok) {
        while (glGetError() != GL_NO_ERROR) {}
        return false;
    }
    std::error_code ec;
    fs::last_write_time(path, fs::file_time_type::clock::now(), ec);
    return true;
}

/// A cache may fail: then the next start compiles again.
inline void save(GLuint program, const Key& key) {
    if (!key) return;
    GLint size = 0;
    glGetProgramiv(program, GL_PROGRAM_BINARY_LENGTH, &size);
    if (size <= 0) return;
    std::vector<char> body(size);
    Header header;
    GLsizei length = 0;
    glGetProgramBinary(program, size, &length, &header.format, body.data());
    if (length <= 0) return;
    header.check = key.check;
    header.body = digest(body.data(), length);
    const auto path = file(key);
    static std::atomic<unsigned> count;
    auto part = path;
    part += "." + std::to_string(count++);
    std::error_code ec;
    fs::create_directories(folder(), ec);
    {
        std::ofstream out(part, std::ios::binary);
        out.write(reinterpret_cast<const char*>(&header), sizeof(header));
        out.write(body.data(), length);
        out.close();
        if (!out) { fs::remove(part, ec); return; }
    }
    fs::rename(part, path, ec);
    if (ec) fs::remove(part, ec);
}
#endif

/// Starts to compile and link a program, whose texts get `version` in place of their first line. `key`: for `finish`, empty when
/// the program is ready.
inline GLuint start(const char* version, const char* vertex, const char* fragment, Key& key) {
    const GLuint program = glCreateProgram();
    key = programs::key({version, vertex, fragment});
    if (load(program, key)) {
        key = {};
        return program;
    }
#if !defined(__wasi__) && !defined(__APPLE__)
    if (key) glProgramParameteri(program, GL_PROGRAM_BINARY_RETRIEVABLE_HINT, GL_TRUE);
#endif
    const auto add = [&](GLenum type, const char* source) {
        auto object = glCreateShader(type);
        constexpr char old[] = "#version 300 es\n";
        const char* parts[] = {version, source + (std::strncmp(source,old,sizeof(old)-1) ? 0 : sizeof(old)-1)};
        glShaderSource(object, 2, parts, nullptr);
        glCompileShader(object);
        glAttachShader(program, object);
        glDeleteShader(object);  // the program keeps it
    };
    add(GL_VERTEX_SHADER, vertex);
    add(GL_FRAGMENT_SHADER, fragment);
    glLinkProgram(program);
    return program;
}

/// Whether the compiler has its answer about a program, so that `finish` does not wait. Also where the driver does not tell.
inline bool ready(GLuint program) {
    static const bool tells = [] {
        const auto* names = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        return names && std::strstr(names, "GL_KHR_parallel_shader_compile");
    }();
    GLint done = GL_TRUE;
    constexpr GLenum completion = 0x91B1;  // GL_COMPLETION_STATUS_KHR
    if (tells) glGetProgramiv(program, completion, &done);
    return done != GL_FALSE;
}

/// Waits for the program and deletes it if it is not made. `message`: then that of the compiler.
inline bool finish(GLuint program, const Key& key, std::string& message) {
    GLint ok = 0;
    glGetProgramiv(program, GL_LINK_STATUS, &ok);
    if (ok) {
        save(program, key);
        return true;
    }
    char log[2048]{};
    GLuint shaders[2]{};
    GLsizei count = 0;
    glGetAttachedShaders(program, 2, &count, shaders);
    for (GLsizei i = 0; i < count && !*log; ++i) {
        glGetShaderiv(shaders[i], GL_COMPILE_STATUS, &ok);
        if (!ok) glGetShaderInfoLog(shaders[i], sizeof(log), nullptr, log);
    }
    if (!*log) glGetProgramInfoLog(program, sizeof(log), nullptr, log);
    message = log;
    glDeleteProgram(program);
    return false;
}
}
