#pragma once
// OpenGL ES 3 of the Windows driver of the GPU, without EGL. The driver of NVIDIA is the one that has `precise` and `fma` on the
// same GPU as the original, so a difference is one of the engine and not of a layer such as Mesa's d3d12 or ANGLE.
// The functions are those that GLES.hpp and the capture call.
#define WIN32_LEAN_AND_MEAN
#define NOMINMAX
#include <windows.h>
#define KHRONOS_STATIC
#include <GLES3/gl3.h>
#include <stdexcept>
#pragma comment(lib, "opengl32")
#pragma comment(lib, "gdi32")
#pragma comment(lib, "user32")

namespace milk::windows {
inline void* function(const char* name) {
    void* f = reinterpret_cast<void*>(wglGetProcAddress(name));
    if (!f) f = reinterpret_cast<void*>(GetProcAddress(GetModuleHandleW(L"opengl32.dll"),name)); // Those of OpenGL 1.1.
    if (!f) throw std::runtime_error(std::string("The driver has no ") + name);
    return f;
}

/// Makes a context current with a hidden window of the size.
struct Context {
    HWND window = nullptr;
    HDC dc = nullptr;
    HGLRC context = nullptr;
    Context(int width, int height) {
        window = CreateWindowW(L"STATIC",L"",WS_POPUP,0,0,width,height,nullptr,nullptr,nullptr,nullptr);
        dc = GetDC(window);
        PIXELFORMATDESCRIPTOR format{sizeof format,1,PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER,PFD_TYPE_RGBA,32};
        format.cAlphaBits = 8;
        if (!SetPixelFormat(dc,ChoosePixelFormat(dc,&format),&format)) throw std::runtime_error("No pixel format");
        auto first = wglCreateContext(dc);
        wglMakeCurrent(dc,first);
        using Create = HGLRC(WINAPI*)(HDC,HGLRC,const int*);
        auto create = reinterpret_cast<Create>(wglGetProcAddress("wglCreateContextAttribsARB"));
        // WGL_CONTEXT_MAJOR_VERSION, WGL_CONTEXT_MINOR_VERSION, WGL_CONTEXT_PROFILE_MASK: WGL_CONTEXT_ES2_PROFILE_BIT.
        const int attributes[] = {0x2091,3,0x2092,2,0x9126,4,0};
        if (create) context = create(dc,nullptr,attributes);
        wglMakeCurrent(nullptr,nullptr);
        wglDeleteContext(first);
        if (!context || !wglMakeCurrent(dc,context)) throw std::runtime_error("The driver has no OpenGL ES 3.2");
    }
    ~Context() {
        wglMakeCurrent(nullptr,nullptr);
        wglDeleteContext(context);
        DestroyWindow(window);
    }
};
}

#define GLES(result, name, parameters, arguments) \
    extern "C" inline result GL_APIENTRY name parameters { \
        static const auto f = reinterpret_cast<result(GL_APIENTRY*) parameters>(milk::windows::function(#name)); \
        return f arguments; \
    }
GLES(void, glActiveTexture, (GLenum texture), (texture))
GLES(void, glAttachShader, (GLuint program, GLuint shader), (program, shader))
GLES(void, glBindBuffer, (GLenum target, GLuint buffer), (target, buffer))
GLES(void, glBindBufferBase, (GLenum target, GLuint index, GLuint buffer), (target, index, buffer))
GLES(void, glBindFramebuffer, (GLenum target, GLuint framebuffer), (target, framebuffer))
GLES(void, glBindSampler, (GLuint unit, GLuint sampler), (unit, sampler))
GLES(void, glBindTexture, (GLenum target, GLuint texture), (target, texture))
GLES(void, glBindVertexArray, (GLuint array), (array))
GLES(void, glBlendEquation, (GLenum mode), (mode))
GLES(void, glBlendFuncSeparate, (GLenum sfactorRGB, GLenum dfactorRGB, GLenum sfactorAlpha, GLenum dfactorAlpha), (sfactorRGB, dfactorRGB, sfactorAlpha, dfactorAlpha))
GLES(void, glBlitFramebuffer, (GLint srcX0, GLint srcY0, GLint srcX1, GLint srcY1, GLint dstX0, GLint dstY0, GLint dstX1, GLint dstY1, GLbitfield mask, GLenum filter), (srcX0, srcY0, srcX1, srcY1, dstX0, dstY0, dstX1, dstY1, mask, filter))
GLES(void, glBufferData, (GLenum target, GLsizeiptr size, const void *data, GLenum usage), (target, size, data, usage))
GLES(GLenum, glCheckFramebufferStatus, (GLenum target), (target))
GLES(void, glClear, (GLbitfield mask), (mask))
GLES(void, glClearBufferuiv, (GLenum buffer, GLint drawbuffer, const GLuint *value), (buffer, drawbuffer, value))
GLES(void, glClearColor, (GLfloat red, GLfloat green, GLfloat blue, GLfloat alpha), (red, green, blue, alpha))
GLES(void, glColorMask, (GLboolean red, GLboolean green, GLboolean blue, GLboolean alpha), (red, green, blue, alpha))
GLES(void, glCompileShader, (GLuint shader), (shader))
GLES(GLuint, glCreateProgram, (), ())
GLES(GLuint, glCreateShader, (GLenum type), (type))
GLES(void, glDeleteBuffers, (GLsizei n, const GLuint *buffers), (n, buffers))
GLES(void, glDeleteFramebuffers, (GLsizei n, const GLuint *framebuffers), (n, framebuffers))
GLES(void, glDeleteProgram, (GLuint program), (program))
GLES(void, glDeleteSamplers, (GLsizei count, const GLuint *samplers), (count, samplers))
GLES(void, glDeleteShader, (GLuint shader), (shader))
GLES(void, glDeleteTextures, (GLsizei n, const GLuint *textures), (n, textures))
GLES(void, glDeleteVertexArrays, (GLsizei n, const GLuint *arrays), (n, arrays))
GLES(void, glDisable, (GLenum cap), (cap))
GLES(void, glDrawArrays, (GLenum mode, GLint first, GLsizei count), (mode, first, count))
GLES(void, glDrawBuffers, (GLsizei n, const GLenum *bufs), (n, bufs))
GLES(void, glDrawElements, (GLenum mode, GLsizei count, GLenum type, const void *indices), (mode, count, type, indices))
GLES(void, glEnable, (GLenum cap), (cap))
GLES(void, glEnableVertexAttribArray, (GLuint index), (index))
GLES(void, glFinish, (), ())
GLES(void, glFramebufferTexture2D, (GLenum target, GLenum attachment, GLenum textarget, GLuint texture, GLint level), (target, attachment, textarget, texture, level))
GLES(void, glGenBuffers, (GLsizei n, GLuint *buffers), (n, buffers))
GLES(void, glGenFramebuffers, (GLsizei n, GLuint *framebuffers), (n, framebuffers))
GLES(void, glGenSamplers, (GLsizei count, GLuint *samplers), (count, samplers))
GLES(void, glGenTextures, (GLsizei n, GLuint *textures), (n, textures))
GLES(void, glGenVertexArrays, (GLsizei n, GLuint *arrays), (n, arrays))
GLES(void, glGenerateMipmap, (GLenum target), (target))
GLES(void, glGetActiveUniform, (GLuint program, GLuint index, GLsizei bufSize, GLsizei *length, GLint *size, GLenum *type, GLchar *name), (program, index, bufSize, length, size, type, name))
GLES(void, glGetAttachedShaders, (GLuint program, GLsizei maxCount, GLsizei *count, GLuint *shaders), (program, maxCount, count, shaders))
GLES(GLenum, glGetError, (), ())
GLES(void, glGetIntegerv, (GLenum pname, GLint *data), (pname, data))
GLES(void, glGetProgramBinary, (GLuint program, GLsizei bufSize, GLsizei *length, GLenum *binaryFormat, void *binary), (program, bufSize, length, binaryFormat, binary))
GLES(void, glGetProgramInfoLog, (GLuint program, GLsizei bufSize, GLsizei *length, GLchar *infoLog), (program, bufSize, length, infoLog))
GLES(void, glGetProgramiv, (GLuint program, GLenum pname, GLint *params), (program, pname, params))
GLES(void, glGetShaderInfoLog, (GLuint shader, GLsizei bufSize, GLsizei *length, GLchar *infoLog), (shader, bufSize, length, infoLog))
GLES(void, glGetShaderiv, (GLuint shader, GLenum pname, GLint *params), (shader, pname, params))
GLES(const GLubyte *, glGetString, (GLenum name), (name))
GLES(GLuint, glGetUniformBlockIndex, (GLuint program, const GLchar *uniformBlockName), (program, uniformBlockName))
GLES(GLint, glGetUniformLocation, (GLuint program, const GLchar *name), (program, name))
GLES(void, glInvalidateFramebuffer, (GLenum target, GLsizei numAttachments, const GLenum *attachments), (target, numAttachments, attachments))
GLES(GLboolean, glIsProgram, (GLuint program), (program))
GLES(void, glLinkProgram, (GLuint program), (program))
GLES(void, glProgramBinary, (GLuint program, GLenum binaryFormat, const void *binary, GLsizei length), (program, binaryFormat, binary, length))
GLES(void, glProgramParameteri, (GLuint program, GLenum pname, GLint value), (program, pname, value))
GLES(void, glReadPixels, (GLint x, GLint y, GLsizei width, GLsizei height, GLenum format, GLenum type, void *pixels), (x, y, width, height, format, type, pixels))
GLES(void, glSamplerParameteri, (GLuint sampler, GLenum pname, GLint param), (sampler, pname, param))
GLES(void, glShaderSource, (GLuint shader, GLsizei count, const GLchar *const*string, const GLint *length), (shader, count, string, length))
GLES(void, glTexStorage2D, (GLenum target, GLsizei levels, GLenum internalformat, GLsizei width, GLsizei height), (target, levels, internalformat, width, height))
GLES(void, glTexImage3D, (GLenum target, GLint level, GLint internalformat, GLsizei width, GLsizei height, GLsizei depth, GLint border, GLenum format, GLenum type, const void *pixels), (target, level, internalformat, width, height, depth, border, format, type, pixels))
GLES(void, glTexStorage3D, (GLenum target, GLsizei levels, GLenum internalformat, GLsizei width, GLsizei height, GLsizei depth), (target, levels, internalformat, width, height, depth))
GLES(void, glTexSubImage2D, (GLenum target, GLint level, GLint xoffset, GLint yoffset, GLsizei width, GLsizei height, GLenum format, GLenum type, const void *pixels), (target, level, xoffset, yoffset, width, height, format, type, pixels))
GLES(void, glTexSubImage3D, (GLenum target, GLint level, GLint xoffset, GLint yoffset, GLint zoffset, GLsizei width, GLsizei height, GLsizei depth, GLenum format, GLenum type, const void *pixels), (target, level, xoffset, yoffset, zoffset, width, height, depth, format, type, pixels))
GLES(void, glUniform1f, (GLint location, GLfloat v0), (location, v0))
GLES(void, glUniform1i, (GLint location, GLint v0), (location, v0))
GLES(void, glUniform2f, (GLint location, GLfloat v0, GLfloat v1), (location, v0, v1))
GLES(void, glUniform2i, (GLint location, GLint v0, GLint v1), (location, v0, v1))
GLES(void, glUniform3f, (GLint location, GLfloat v0, GLfloat v1, GLfloat v2), (location, v0, v1, v2))
GLES(void, glUniform4f, (GLint location, GLfloat v0, GLfloat v1, GLfloat v2, GLfloat v3), (location, v0, v1, v2, v3))
GLES(void, glUniform4fv, (GLint location, GLsizei count, const GLfloat *value), (location, count, value))
GLES(void, glUniformBlockBinding, (GLuint program, GLuint uniformBlockIndex, GLuint uniformBlockBinding), (program, uniformBlockIndex, uniformBlockBinding))
GLES(void, glUniformMatrix3x4fv, (GLint location, GLsizei count, GLboolean transpose, const GLfloat *value), (location, count, transpose, value))
GLES(void, glUniformMatrix4fv, (GLint location, GLsizei count, GLboolean transpose, const GLfloat *value), (location, count, transpose, value))
GLES(void, glUseProgram, (GLuint program), (program))
GLES(void, glVertexAttrib4fv, (GLuint index, const GLfloat *v), (index, v))
GLES(void, glVertexAttribIPointer, (GLuint index, GLint size, GLenum type, GLsizei stride, const void* pointer), (index, size, type, stride, pointer))
GLES(void, glVertexAttribPointer, (GLuint index, GLint size, GLenum type, GLboolean normalized, GLsizei stride, const void *pointer), (index, size, type, normalized, stride, pointer))
GLES(void, glViewport, (GLint x, GLint y, GLsizei width, GLsizei height), (x, y, width, height))
#undef GLES
