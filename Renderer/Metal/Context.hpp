#pragma once
#import <Metal/Metal.h>
#include <memory>
#include <string>

/// OpenGL ES on Metal, as far as the renderer needs it: GLES.hpp and its modes call the functions of <GLES3/gl3.h>, and GL.mm gives them those
/// of Metal, as src/gl.ts of the web library does with WebGL.
namespace milk::metal {
struct State;

/// The state that the functions use. A context belongs to one thread at a time. Those of a device share textures, buffers, samplers and
/// programs, so that one can compile what another draws with: call `glFinish` first.
class Context {
public:
    explicit Context(id<MTLCommandQueue> queue);
    ~Context();
    Context(const Context&) = delete;
    Context& operator=(const Context&) = delete;
    /// The functions of this thread use it from now on.
    void use();
    /// The texture that stands for the window, whose first row is the top one.
    void setScreen(id<MTLTexture> texture);
    /// Whether new shaders keep the order of the operations and all roundings. On by default.
    void setExact(bool exact);
    /// Only writes the texts of the fragment shaders (see `setLibraries`). A plain one takes the place of each.
    void setTextsOnly(bool only);
    /// Tells the context of this thread that the next triangles have corners more than 4096 pixels outside the picture.
    static void setFar(bool far);
    /// Draws the next commands into this buffer, which the caller commits after `end`. Without it, the context makes its own ones.
    void begin(id<MTLCommandBuffer> buffer);
    void end();
    /// Sends the commands to the GPU.
    void flush();
    /// A fragment shader with the name X (`fragment`) comes from the file X.metallib of the first folder, when it is there. The text of
    /// another one goes to X.metal in the second folder. Empty: none.
    static void setLibraries(const std::string& libraries, const std::string& texts);
    /// The name of the fragment shader of a program of this thread's context, made from its text.
    static std::string fragment(unsigned program);

private:
    std::unique_ptr<State> state;
};
}
