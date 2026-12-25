// The speed of libprojectM 4 for Windows with the OpenGL driver of the GPU, measured as `bench` in
// Renderer/Tests/CorpusCapture.hpp does it for the other engines. Needs projectM-4.dll and glew32.dll beside it.
// Usage: projectm-bench <preset.milk> <width>x<height>x<frames> <pcm, 8 bit> <texture folder>
// Build: cl /O2 projectm-bench.c user32.lib gdi32.lib opengl32.lib
#define _CRT_SECURE_NO_WARNINGS
#include <windows.h>
#include <GL/gl.h>
#include <stdio.h>
#include <stdlib.h>

typedef void* Handle;
#define API(result, name, ...) typedef result(*name##_t)(__VA_ARGS__); static name##_t name
API(Handle, projectm_create, void);
API(void, projectm_set_texture_search_paths, Handle, const char**, size_t);
API(void, projectm_set_window_size, Handle, size_t, size_t);
API(void, projectm_set_mesh_size, Handle, size_t, size_t);
API(void, projectm_set_fps, Handle, int);
API(void, projectm_set_preset_locked, Handle, BOOLEAN);
API(void, projectm_set_hard_cut_enabled, Handle, BOOLEAN);
API(void, projectm_set_preset_duration, Handle, double);
API(void, projectm_set_preset_switch_failed_event_callback, Handle, void (*)(const char*, const char*, void*), void*);
API(void, projectm_load_preset_file, Handle, const char*, BOOLEAN);
API(void, projectm_pcm_add_float, Handle, const float*, unsigned, int);
API(void, projectm_opengl_render_frame, Handle);

static double milliseconds(void) {
    LARGE_INTEGER now, second;
    QueryPerformanceCounter(&now);
    QueryPerformanceFrequency(&second);
    return 1000. * now.QuadPart / second.QuadPart;
}
static int compare(const void* a, const void* b) {
    double x = *(const double*)a, y = *(const double*)b;
    return x < y ? -1 : x > y;
}
static void failed(const char* file, const char* message, void* data) {
    fprintf(stderr, "%s\n", message);
    exit(2);
}

int main(int argc, char** argv) {
    int width, height, count;
    if (argc < 5 || sscanf(argv[2], "%dx%dx%d", &width, &height, &count) != 3 || count < 1 || count > 4096) return 1;
    setvbuf(stdout, NULL, _IONBF, 0);
    HWND window = CreateWindowA("STATIC", "projectM", WS_POPUP, 0, 0, width, height, NULL, NULL, NULL, NULL);
    HDC dc = GetDC(window);
    PIXELFORMATDESCRIPTOR format = {sizeof format, 1, PFD_DRAW_TO_WINDOW | PFD_SUPPORT_OPENGL | PFD_DOUBLEBUFFER, PFD_TYPE_RGBA, 32};
    if (!SetPixelFormat(dc, ChoosePixelFormat(dc, &format), &format) || !wglMakeCurrent(dc, wglCreateContext(dc))) return 3;
    HMODULE library = LoadLibraryA("projectM-4.dll"), glew = LoadLibraryA("glew32.dll");
    unsigned(__stdcall * initialize)(void) = glew ? (unsigned(__stdcall*)(void))GetProcAddress(glew, "glewInit") : NULL;
    if (!library || !initialize || initialize()) return 3;  // The library shares the functions that GLEW finds.
#define GET(name) if (!(name = (name##_t)GetProcAddress(library, #name))) { fprintf(stderr, "no " #name "\n"); return 3; }
    GET(projectm_create) GET(projectm_set_texture_search_paths) GET(projectm_set_window_size) GET(projectm_set_mesh_size) GET(projectm_set_fps)
    GET(projectm_set_preset_locked) GET(projectm_set_hard_cut_enabled) GET(projectm_set_preset_duration) GET(projectm_set_preset_switch_failed_event_callback)
    GET(projectm_load_preset_file) GET(projectm_pcm_add_float) GET(projectm_opengl_render_frame)
    printf("%s, %s\n", glGetString(GL_RENDERER), glGetString(GL_VERSION));
    Handle pm = projectm_create();
    if (!pm) return 3;
    const char* folders[] = {argv[4]};
    projectm_set_texture_search_paths(pm, folders, 1);
    projectm_set_window_size(pm, width, height);
    projectm_set_mesh_size(pm, 48, 36);
    projectm_set_fps(pm, 60);
    projectm_set_preset_locked(pm, 1);
    projectm_set_hard_cut_enabled(pm, 0);
    projectm_set_preset_duration(pm, 1e6);
    projectm_set_preset_switch_failed_event_callback(pm, failed, NULL);
    FILE* audio = fopen(argv[3], "rb");
    if (!audio) return 4;
    static double frames[4096], parts[4096];
    const int warmup = 60;
    glFinish();
    double start = milliseconds();
    projectm_load_preset_file(pm, argv[1], 0);
    glFinish();
    double loaded = milliseconds() - start, first = 0, sum = 0;
    for (int f = 0; f < warmup + count; f++) {
        float pcm[735 * 2];
        for (int i = 0; i < 735; i++) {
            int b = fgetc(audio);
            if (b == EOF) { rewind(audio); b = fgetc(audio); }
            pcm[2 * i] = pcm[2 * i + 1] = (b - 128) / 128.f;
        }
        start = milliseconds();
        projectm_pcm_add_float(pm, pcm, 735, 2);
        projectm_opengl_render_frame(pm);
        double submitted = milliseconds() - start;
        glFinish();
        double total = milliseconds() - start;
        if (!f) first = total;
        if (f >= warmup) { frames[f - warmup] = total; parts[f - warmup] = submitted; sum += total; }
    }
    qsort(frames, count, sizeof(double), compare);
    qsort(parts, count, sizeof(double), compare);
    printf("bench {\"load\": %.3f, \"first\": %.3f, \"median\": %.4f, \"p95\": %.4f, \"mean\": %.4f, \"submit\": %.4f}\n", loaded, first,
           frames[count / 2], frames[count * 95 / 100], sum / count, parts[count / 2]);
    return 0;
}
