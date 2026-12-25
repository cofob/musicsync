#pragma once
#include "GLES.hpp"
#include <EGL/egl.h>
#include <future>

namespace milk::gles {

// Build only shareable objects here (programs and sampled textures).
// Framebuffers, VAOs, blend state and the Swift simulation stay on the
// display thread. One pending request bounds memory when skipping rapidly.
class Compiler {
    EGLDisplay display = EGL_NO_DISPLAY;
    EGLContext worker = EGL_NO_CONTEXT;
    EGLSurface surface = EGL_NO_SURFACE;
    using Result = std::unique_ptr<Compiled>;
    std::future<Result> pending;
    fs::path compiling, stagedFile;
    Result staged;
    bool separate = false;

    void open() {
        display = eglGetCurrentDisplay();
        auto parent = eglGetCurrentContext();
        EGLint id = 0, count = 0;
        if (parent == EGL_NO_CONTEXT || display == EGL_NO_DISPLAY ||
            !eglQueryContext(display,parent,EGL_CONFIG_ID,&id)) return;
        const EGLint requested[] = { EGL_CONFIG_ID, id, EGL_NONE };
        EGLConfig config = nullptr;
        if (!eglChooseConfig(display,requested,&config,1,&count) || count == 0) return;
        const EGLint attributes[] = { EGL_CONTEXT_CLIENT_VERSION, 3, EGL_NONE };
        worker = eglCreateContext(display,config,parent,attributes);
        if (worker == EGL_NO_CONTEXT) return;
        EGLint supported = 0;
        if (eglGetConfigAttrib(display,config,EGL_SURFACE_TYPE,&supported) && (supported & EGL_PBUFFER_BIT)) {
            const EGLint size[] = { EGL_WIDTH,1,EGL_HEIGHT,1,EGL_NONE };
            surface = eglCreatePbufferSurface(display,config,size);
        }
        // Some window configurations only allow a surfaceless context.
        // Fall back to the display context if neither mode works.
        separate = true;
    }

    // Receivers name preset files by the digest of the asset.
    static uint64_t digest(const std::string& name) {
        if (name.size() != 64 || name.find_first_not_of("0123456789abcdef") != std::string::npos) return 0;
        return std::stoull(name.substr(0,16),nullptr,16);
    }

    static Result prepare(const fs::path& path, Textures folders, const Loader& loader) {
        auto prepared = std::make_unique<Compiled>(loader);
        prepared->shaders.directories = std::move(folders);
        if (!prepared->load(path,MD_GLES)) prepared.reset();
        else prepared->id = digest(path.stem().string());
        return prepared;
    }

    Result background(const fs::path& path, Textures folders, const Loader& loader) {
        if (!eglBindAPI(EGL_OPENGL_ES_API) || !eglMakeCurrent(display,surface,surface,worker)) {
            eglReleaseThread();
            throw std::runtime_error("EGL compiler context unavailable");
        }
        struct Release {
            EGLDisplay display;
            ~Release() {
                eglMakeCurrent(display,EGL_NO_SURFACE,EGL_NO_SURFACE,EGL_NO_CONTEXT);
                eglReleaseThread();
            }
        } release{display};
        auto prepared = prepare(path,std::move(folders),loader);
        // Wait on the worker, never on a frame deadline. Program uniform
        // changes and all mip levels must be visible to the drawing context.
        glFinish();
        if (glGetError() != GL_NO_ERROR) throw std::runtime_error("GLES preparation failed");
        return prepared;
    }

public:
    Compiler() { open(); }
    Compiler(const Compiler&) = delete;
    Compiler& operator=(const Compiler&) = delete;

    ~Compiler() {
        if (pending.valid()) {
            try { pending.get(); } catch (...) {}
        }
        if (surface != EGL_NO_SURFACE) eglDestroySurface(display,surface);
        if (worker != EGL_NO_CONTEXT) eglDestroyContext(display,worker);
    }

    bool asynchronous() const { return separate; }
    std::string log;

    // 0 keeps the previous frame source alive, -1 rejects a bad preset.
    // 1 and 2 have the same meaning as md_show.
    int poll(Engine& scene, const fs::path& file, double blend, const Textures& folders, const Loader& loader,
             bool preload = false, bool remote = false) {
        Result prepared;
        if (staged) {
            if (stagedFile == file) {
                if (preload) return 1;
                prepared = std::move(staged);
            } else staged.reset();
            stagedFile.clear();
        }
        if (pending.valid()) {
            if (pending.wait_for(std::chrono::seconds(0)) != std::future_status::ready) return 0;
            try {
                prepared = pending.get();
                if (compiling != file) prepared.reset();
                else if (!prepared) return -1;
                else if (!glIsProgram(prepared->shaders.passes[0].id) ||
                         !glIsProgram(prepared->shaders.passes[1].id)) {
                    separate = false;
                    prepared.reset();
                }
            } catch (const std::exception&) {
                separate = false;
            }
        }
        if (!prepared && separate && scene.active()) {
            compiling = file;
            try {
                pending = std::async(std::launch::async,[this,file,folders,loader] {
                    return background(file,folders,loader);
                });
                return 0;
            } catch (const std::system_error&) { separate = false; }
        }
        // Speculative work must never block the render thread.
        if (preload) {
            if (!prepared) return -1;
            stagedFile = file;
            staged = std::move(prepared);
            return 1;
        }
        if (!prepared) prepared = prepare(file,folders,loader);
        if (!prepared) return -1;
        log = prepared->shaders.log;
        auto status = scene.show(std::move(prepared),blend,remote);
        return status ? status : -1;
    }
};
}
