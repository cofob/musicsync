#pragma clang fp contract(off)
#include "Context.hpp"
#include "GLSL.hpp"
#include <GLES3/gl3.h>
#include <CommonCrypto/CommonDigest.h>
#include <array>
#include <cstring>
#include <mutex>
#include <unordered_map>

#if !__has_feature(objc_arc)
#error "GL.mm needs ARC"
#endif

namespace milk::metal {
namespace {
// GL_EXT_texture_filter_anisotropic and GL_KHR_parallel_shader_compile
constexpr GLenum anisotropy = 0x84FE, mostAnisotropy = 0x84FF, completion = 0x91B1;
constexpr int most = 16;  // textures and attributes of a shader

/// Objects with the numbers that OpenGL gives them. Several contexts can share them.
template<class T> class Names {
    mutable std::mutex lock;
    std::vector<std::shared_ptr<T>> items{nullptr};
    std::vector<GLuint> free;
public:
    GLuint add(std::shared_ptr<T> item) {
        std::lock_guard guard(lock);
        if (free.empty()) { items.push_back(std::move(item)); return GLuint(items.size() - 1); }
        const GLuint name = free.back();
        free.pop_back();
        items[name] = std::move(item);
        return name;
    }
    void add(GLsizei count, GLuint* out) { for (GLsizei i = 0; i < count; ++i) out[i] = add(std::make_shared<T>()); }
    T* get(GLuint name) const {
        std::lock_guard guard(lock);
        return name < items.size() ? items[name].get() : nullptr;
    }
    std::shared_ptr<T> share(GLuint name) const {
        std::lock_guard guard(lock);
        return name < items.size() ? items[name] : nullptr;
    }
    void remove(GLuint name) {
        std::shared_ptr<T> old;  // goes after the lock
        std::lock_guard guard(lock);
        if (name >= items.size() || !items[name]) return;
        old = std::exchange(items[name], nullptr);
        free.push_back(name);
    }
    void remove(GLsizei count, const GLuint* names) { for (GLsizei i = 0; i < count; ++i) remove(names[i]); }
};

/// Memory for the data of draws. It is used again when the GPU and all buffers of OpenGL are done with it.
struct Chunk {
    id<MTLBuffer> buffer;
    size_t used = 0;
    uint64_t turn = 0;  // of the last commands that use it
};
struct Pool {
    std::mutex lock;
    std::vector<std::shared_ptr<Chunk>> idle;
};
struct Slice {
    std::shared_ptr<Chunk> chunk;
    size_t offset = 0;
};

struct Filters {
    GLint less = GL_NEAREST_MIPMAP_LINEAR, more = GL_LINEAR, s = GL_REPEAT, t = GL_REPEAT, r = GL_REPEAT, anisotropy = 1;
    id<MTLSamplerState> state;
    void set(GLenum name, GLint value) {
        switch (name) {
            case GL_TEXTURE_MIN_FILTER: less = value; break;
            case GL_TEXTURE_MAG_FILTER: more = value; break;
            case GL_TEXTURE_WRAP_S: s = value; break;
            case GL_TEXTURE_WRAP_T: t = value; break;
            case GL_TEXTURE_WRAP_R: r = value; break;
            case metal::anisotropy: anisotropy = value; break;
            default: return;
        }
        state = nil;
    }
};
struct Texture { id<MTLTexture> image; Filters filters; bool isOpaque = false; };
struct Sampler { Filters filters; };
struct Buffer { Slice slice; size_t size = 0; };
struct Attribute { bool isOn = false; int count = 4, stride = 0, offset = 0; GLenum type = GL_FLOAT; GLuint buffer = 0; };
struct Array { std::array<Attribute, most> attributes; GLuint order = 0; };
struct Frame {
    std::shared_ptr<Texture> colors[2];
    MTLClearColor color{};
    bool clears = false, isNew = false;  // `isNew`: the old picture does not matter
};
struct Text { bool isVertex; std::string source; };

struct Blend {
    bool on = false;
    GLenum source = GL_ONE, target = GL_ZERO, sourceAlpha = GL_ONE, targetAlpha = GL_ZERO;
    bool operator==(const Blend&) const = default;
};
/// What a pipeline needs besides the shaders.
struct Shape {
    struct Input { int place = -1, count = 0, stride = 0, offset = 0, slot = 0; GLenum type = 0; bool operator==(const Input&) const = default; };
    std::array<Input, 8> inputs{};
    std::array<MTLPixelFormat, 2> formats{};
    std::array<bool, 2> opaque{};
    bool isQuad = false;  // a point as four corners (`md_point`)
    Blend blend;
    bool operator==(const Shape&) const = default;
};

MTLBlendFactor factor(GLenum f) {
    switch (f) {
        case GL_ZERO: return MTLBlendFactorZero;
        case GL_SRC_COLOR: return MTLBlendFactorSourceColor;
        case GL_ONE_MINUS_SRC_COLOR: return MTLBlendFactorOneMinusSourceColor;
        case GL_SRC_ALPHA: return MTLBlendFactorSourceAlpha;
        case GL_ONE_MINUS_SRC_ALPHA: return MTLBlendFactorOneMinusSourceAlpha;
        case GL_DST_COLOR: return MTLBlendFactorDestinationColor;
        case GL_ONE_MINUS_DST_COLOR: return MTLBlendFactorOneMinusDestinationColor;
        case GL_DST_ALPHA: return MTLBlendFactorDestinationAlpha;
        case GL_ONE_MINUS_DST_ALPHA: return MTLBlendFactorOneMinusDestinationAlpha;
        default: return MTLBlendFactorOne;
    }
}
MTLVertexFormat format(GLenum type, int count) {
    static constexpr MTLVertexFormat floats[]{MTLVertexFormatFloat, MTLVertexFormatFloat2, MTLVertexFormatFloat3, MTLVertexFormatFloat4};
    static constexpr MTLVertexFormat whole[]{MTLVertexFormatInt, MTLVertexFormatInt2, MTLVertexFormatInt3, MTLVertexFormatInt4};
    return (type == GL_INT ? whole : floats)[std::clamp(count, 1, 4) - 1];
}
constexpr int constantSlot = 28;  // of the values of attributes that are off

/// The shapes that programs with a vertex shader had, so that the next one can have its pipelines before its first draw.
struct Shapes {
    std::mutex lock;
    std::map<size_t, std::vector<Shape>> known;
    std::unordered_map<std::string, std::array<id<MTLFunction> __strong, 2>> vertices;
    /// The last fragment shaders, for a preset that comes again.
    std::vector<std::pair<std::string, id<MTLFunction>>> recent;
};

/// Where compiled shaders are, and where to write the texts of the others (see `setLibraries`).
struct Folders {
    std::mutex lock;
    std::string libraries, texts;
} folders;

/// Names a shader in the files of `Folders`.
std::string digest(const std::string& text) {
    unsigned char bytes[CC_SHA256_DIGEST_LENGTH];
    CC_SHA256(text.data(), CC_LONG(text.size()), bytes);
    std::string result;
    char part[3];
    for (int i = 0; i < 16; ++i) { std::snprintf(part, sizeof(part), "%02x", bytes[i]); result += part; }
    return result;
}

struct Program {
    struct Uniform { std::string type, name; int count; int offsets[2]{-1, -1}, slots[2]{-1, -1}; int unit = 0; };
    std::string texts[2];
    dispatch_group_t work = dispatch_group_create();
    std::string error;
    std::vector<Uniform> uniforms;
    std::vector<Block> blocks;
    std::vector<int> bindings;
    std::vector<uint8_t> bytes[2];
    std::vector<int> textures[2];  // uniforms, by their place in the shader
    std::vector<int> inputs;
    bool blockIn[2]{};
    id<MTLFunction> functions[3];  // the last one is `md_point`, if there is one
    size_t vertexKey = 0;
    std::string name;  // `digest` of the fragment shader
    std::mutex lock;
    std::vector<std::pair<Shape, id<MTLRenderPipelineState>>> pipelines;
    size_t last = 0;

    void wait() const { dispatch_group_wait(work, DISPATCH_TIME_FOREVER); }
    int find(std::string name) const {
        if (const auto open = name.find('['); open != std::string::npos) name.erase(open);
        for (size_t i = 0; i < uniforms.size(); ++i) if (uniforms[i].name == name) return int(i);
        return -1;
    }
    /// Reads both texts and gives those of Metal.
    std::array<std::string, 2> translate() {
        std::array<std::string, 2> result;
        for (int i = 0; i < 2; ++i) {
            const Shader shader = read(texts[i], i == 0);
            if (!shader.error.empty()) { error = shader.error; return {}; }
            const Uniforms list(shader);
            result[size_t(i)] = write(shader, list);
            bytes[i].assign(size_t(list.size), 0);
            for (const auto& item : list.items) {
                int at = find(item.name);
                if (at < 0) { at = int(uniforms.size()); uniforms.push_back({item.type, item.name, item.count}); }
                if (item.slot < 0) uniforms[size_t(at)].offsets[i] = item.offset;
                else { uniforms[size_t(at)].slots[i] = item.slot; textures[i].push_back(at); }
            }
            for (const auto& block : shader.blocks) { blocks.push_back(block); bindings.push_back(0); blockIn[i] = true; }
            if (i == 0) for (const auto& input : shader.inputs) inputs.push_back(input.location);
        }
        texts[0] = texts[1] = {};
        return result;
    }
    id<MTLRenderPipelineState> make(id<MTLDevice> device, const Shape& shape) {
        MTLRenderPipelineDescriptor* d = [MTLRenderPipelineDescriptor new];
        d.vertexFunction = functions[shape.isQuad ? 2 : 0];
        d.fragmentFunction = functions[1];
        MTLVertexDescriptor* v = [MTLVertexDescriptor vertexDescriptor];
        for (const auto& input : shape.inputs) {
            if (input.place < 0) continue;
            v.attributes[NSUInteger(input.place)].format = format(input.type, input.count);
            v.attributes[NSUInteger(input.place)].offset = NSUInteger(input.offset);
            v.attributes[NSUInteger(input.place)].bufferIndex = NSUInteger(input.slot);
            auto* layout = v.layouts[NSUInteger(input.slot)];
            layout.stride = NSUInteger(input.stride);
            layout.stepFunction = input.slot >= constantSlot ? MTLVertexStepFunctionConstant : shape.isQuad ? MTLVertexStepFunctionPerInstance : MTLVertexStepFunctionPerVertex;
            layout.stepRate = input.slot >= constantSlot ? 0 : 1;
        }
        d.vertexDescriptor = v;
        for (NSUInteger i = 0; i < 2; ++i) {
            auto* color = d.colorAttachments[i];
            color.pixelFormat = shape.formats[i];
            if (shape.formats[i] == MTLPixelFormatInvalid) continue;
            color.writeMask = shape.opaque[i] ? MTLColorWriteMaskAll & ~MTLColorWriteMaskAlpha : MTLColorWriteMaskAll;
            color.blendingEnabled = shape.blend.on;
            color.sourceRGBBlendFactor = factor(shape.blend.source);
            color.destinationRGBBlendFactor = factor(shape.blend.target);
            color.sourceAlphaBlendFactor = factor(shape.blend.sourceAlpha);
            color.destinationAlphaBlendFactor = factor(shape.blend.targetAlpha);
        }
        NSError* problem = nil;
        id<MTLRenderPipelineState> result = [device newRenderPipelineStateWithDescriptor:d error:&problem];
        if (!result) NSLog(@"MilkDrop pipeline: %@", problem.localizedDescription);
        return result;
    }
    id<MTLRenderPipelineState> pipeline(id<MTLDevice> device, const Shape& shape, Shapes& shapes) {
        std::unique_lock guard(lock);
        if (last < pipelines.size() && pipelines[last].first == shape) return pipelines[last].second;
        for (last = 0; last < pipelines.size(); ++last) if (pipelines[last].first == shape) return pipelines[last].second;
        guard.unlock();
        id<MTLRenderPipelineState> made = make(device, shape);
        guard.lock();
        last = pipelines.size();
        pipelines.push_back({shape, made});
        std::lock_guard other(shapes.lock);
        auto& list = shapes.known[vertexKey];
        if (std::find(list.begin(), list.end(), shape) == list.end() && list.size() < 8) list.push_back(shape);
        return made;
    }
};
}

/// What the contexts of a device have in common, so that one can compile what another draws with.
struct Shared {
    std::shared_ptr<Pool> pool = std::make_shared<Pool>();
    std::shared_ptr<Shapes> shapes = std::make_shared<Shapes>();
    Names<Texture> textures;
    Names<Sampler> samplers;
    Names<Buffer> buffers;
    Names<Text> texts;
    Names<Program> programs;
};
static std::shared_ptr<Shared> shared(id<MTLDevice> device) {
    static std::mutex lock;
    static std::map<uint64_t, std::shared_ptr<Shared>> all;
    std::lock_guard guard(lock);
    auto& known = all[device.registryID];
    if (!known) known = std::make_shared<Shared>();
    return known;
}

struct State {
    std::shared_ptr<Shared> common;
    id<MTLDevice> device;
    id<MTLCommandQueue> queue;
    id<MTLCommandBuffer> commands;
    id<MTLRenderCommandEncoder> render;
    id<MTLBlitCommandEncoder> blit;
    bool isOwn = true, isExact = true, isFar = false, onlyTexts = false;
    uint64_t turn = 1;
    std::shared_ptr<Pool> pool;
    std::shared_ptr<Chunk> chunk;
    std::vector<std::shared_ptr<Chunk>> held;  // by the commands of this turn
    std::shared_ptr<Shapes> shapes;

    Names<Texture>& textures;
    Names<Sampler>& samplers;
    Names<Buffer>& buffers;
    Names<Text>& texts;
    Names<Program>& programs;
    Names<Array> arrays;
    Names<Frame> frames;
    std::shared_ptr<Texture> screen = std::make_shared<Texture>();
    Frame window;
    Array none;

    struct Unit { GLuint flat = 0, volume = 0, sampler = 0; };
    std::array<Unit, 32> units{};
    int unit = 0;
    GLuint program = 0, array = 0, vertices = 0, uniforms = 0, blockBuffers[4]{};
    GLuint drawFrame = 0, readFrame = 0;
    Blend blend;
    MTLClearColor clearColor{};
    MTLViewport view{};
    std::array<std::array<float, 4>, most> values{};
    GLenum problem = GL_NO_ERROR;
    std::vector<std::pair<std::array<GLint, 6>, id<MTLSamplerState>>> samplerStates;
    id<MTLTexture> blacks[4];
    id<MTLRenderPipelineState> copies[2];
    std::string names[3];

    /// What the encoder has now.
    struct Bound {
        const Frame* frame = nullptr;
        __unsafe_unretained id<MTLRenderPipelineState> pipeline = nil;
        __unsafe_unretained id<MTLTexture> textures[2][most]{};
        __unsafe_unretained id<MTLSamplerState> samplers[2][most]{};
        __unsafe_unretained id<MTLBuffer> buffers[8]{};
        size_t offsets[8]{};
        MTLViewport view{};
    } bound;

    explicit State(id<MTLCommandQueue> commandQueue)
        : common(shared(commandQueue.device)), device(commandQueue.device), queue(commandQueue), pool(common->pool), shapes(common->shapes),
          textures(common->textures), samplers(common->samplers), buffers(common->buffers), texts(common->texts), programs(common->programs) {
        window.colors[0] = screen;
        for (auto& v : values) v = {0, 0, 0, 1};
        names[0] = std::string(device.name.UTF8String) + " Metal";
        names[1] = std::string([device supportsFamily:MTLGPUFamilyApple1] ? "GL_EXT_shader_framebuffer_fetch " : "")
            + "GL_EXT_texture_filter_anisotropic GL_KHR_parallel_shader_compile";
    }

    // Memory

    Slice take(size_t size) {
        constexpr size_t usual = 1 << 20;
        size = (size + 255) & ~size_t(255);
        if (!chunk || chunk->used + size > chunk->buffer.length) {
            chunk = nullptr;
            if (size <= usual) {
                std::lock_guard guard(pool->lock);
                for (auto& c : pool->idle) if (c.use_count() == 1) {
                    chunk = std::move(c);
                    c = std::move(pool->idle.back());
                    pool->idle.pop_back();
                    chunk->used = 0;
                    break;
                }
            }
            if (!chunk) {
                chunk = std::make_shared<Chunk>();
                chunk->buffer = [device newBufferWithLength:std::max(size, usual) options:MTLResourceStorageModeShared];
            }
        }
        const Slice slice{chunk, chunk->used};
        chunk->used += size;
        hold(slice);
        return slice;
    }
    Slice put(const void* data, size_t size) {
        const Slice slice = take(size);
        if (data) std::memcpy(static_cast<uint8_t*>(slice.chunk->buffer.contents) + slice.offset, data, size);
        return slice;
    }
    /// The commands of this turn use it.
    void hold(const Slice& slice) {
        if (!slice.chunk || slice.chunk->turn == turn) return;
        slice.chunk->turn = turn;
        held.push_back(slice.chunk);
    }

    // Commands

    id<MTLCommandBuffer> buffer() {
        if (!commands) commands = [queue commandBuffer];
        return commands;
    }
    void endEncoders() {
        if (render) [render endEncoding];
        if (blit) [blit endEncoding];
        render = nil;
        blit = nil;
        bound = {};
    }
    /// Gives the memory back when the GPU is done.
    void finishTurn() {
        endEncoders();
        ++turn;
        if (!commands) return;
        [commands addCompletedHandler:[pool = pool, list = std::make_shared<std::vector<std::shared_ptr<Chunk>>>(std::move(held))](id<MTLCommandBuffer> done) {
            if (done.error) NSLog(@"MilkDrop commands: %@", done.error.localizedDescription);
            std::lock_guard guard(pool->lock);
            for (auto& c : *list) if (c->buffer.length == 1 << 20) pool->idle.push_back(std::move(c));
            list->clear();
        }];
        held.clear();
        // The rest of the last chunk stays with its commands.
        chunk = nullptr;
    }
    void flush(bool waits = false) {
        settle();
        if (!commands && waits) commands = [queue commandBuffer];
        finishTurn();
        if (!commands || !isOwn) return;
        [commands commit];
        if (waits) [commands waitUntilCompleted];
        commands = nil;
    }
    id<MTLBlitCommandEncoder> copier() {
        if (blit) return blit;
        endEncoders();
        return blit = [buffer() blitCommandEncoder];
    }
    /// Clears the target before something else reads it.
    void settle() {
        Frame& f = target();
        if (f.clears) encoder(f);
    }

    Frame& target() { return drawFrame ? *frames.get(drawFrame) : window; }
    Frame& source() { return readFrame ? *frames.get(readFrame) : window; }

    id<MTLRenderCommandEncoder> encoder(Frame& frame) {
        if (render && bound.frame == &frame && !frame.clears) return render;
        endEncoders();
        MTLRenderPassDescriptor* pass = [MTLRenderPassDescriptor renderPassDescriptor];
        for (NSUInteger i = 0; i < 2; ++i) {
            if (!frame.colors[i] || !frame.colors[i]->image) continue;
            auto* color = pass.colorAttachments[i];
            color.texture = frame.colors[i]->image;
            color.loadAction = frame.clears ? MTLLoadActionClear : frame.isNew ? MTLLoadActionDontCare : MTLLoadActionLoad;
            color.clearColor = frame.color;
            if (frame.colors[i]->isOpaque) color.clearColor = MTLClearColorMake(frame.color.red, frame.color.green, frame.color.blue, 1);
            color.storeAction = MTLStoreActionStore;
        }
        frame.clears = frame.isNew = false;
        render = [buffer() renderCommandEncoderWithDescriptor:pass];
        bound.frame = &frame;
        return render;
    }

    // Textures

    static std::pair<MTLPixelFormat, int> pixels(GLenum format) {
        switch (format) {
            case GL_RGBA32I: return {MTLPixelFormatRGBA32Sint, 16};
            case GL_R16UI: return {MTLPixelFormatR16Uint, 2};
            case GL_RG16F: return {MTLPixelFormatRG16Float, 4};
            default: return {MTLPixelFormatRGBA8Unorm, 4};
        }
    }
    void allocate(Texture& texture, GLenum kind, int levels, GLenum format, int w, int h, int d) {
        MTLTextureDescriptor* t = [MTLTextureDescriptor new];
        t.textureType = kind == GL_TEXTURE_3D ? MTLTextureType3D : MTLTextureType2D;
        t.pixelFormat = pixels(format).first;
        t.width = NSUInteger(w);
        t.height = NSUInteger(h);
        t.depth = NSUInteger(d);
        t.mipmapLevelCount = NSUInteger(levels);
        t.storageMode = MTLStorageModePrivate;
        t.usage = MTLTextureUsageShaderRead;
        if (format != GL_RGBA32I && format != GL_R16UI && kind != GL_TEXTURE_3D) t.usage |= MTLTextureUsageRenderTarget;
        texture.image = [device newTextureWithDescriptor:t];
        texture.isOpaque = format == GL_RGB8;
        if (!texture.image) problem = GL_OUT_OF_MEMORY;
    }
    void upload(Texture& texture, int level, int x, int y, int z, int w, int h, int d, const void* data) {
        if (!data || !texture.image) return;
        const size_t row = size_t(w) * size_t(texture.image.pixelFormat == MTLPixelFormatRGBA32Sint ? 16 : texture.image.pixelFormat == MTLPixelFormatR16Uint ? 2 : 4);
        const Slice slice = put(data, row * size_t(h) * size_t(d));
        [copier() copyFromBuffer:slice.chunk->buffer sourceOffset:slice.offset sourceBytesPerRow:row sourceBytesPerImage:row * size_t(h)
                      sourceSize:MTLSizeMake(NSUInteger(w), NSUInteger(h), NSUInteger(d)) toTexture:texture.image destinationSlice:0 destinationLevel:NSUInteger(level)
               destinationOrigin:MTLOriginMake(NSUInteger(x), NSUInteger(y), NSUInteger(z))];
    }
    Texture* boundTexture(GLenum kind) {
        const auto& u = units[size_t(unit)];
        return textures.get(kind == GL_TEXTURE_3D ? u.volume : u.flat);
    }
    static bool fits(MTLPixelFormat format, char type) {
        return type == (format == MTLPixelFormatRGBA32Sint ? 'i' : format == MTLPixelFormatR16Uint ? 'u' : 's');
    }
    /// Without a texture a shader reads black.
    id<MTLTexture> black(const std::string& type) {
        const bool isVolume = type == "sampler3D", isFloat = type[0] == 's';
        auto& image = blacks[isVolume ? 1 : isFloat ? 0 : type[0] == 'i' ? 2 : 3];
        if (image) return image;
        MTLTextureDescriptor* t = [MTLTextureDescriptor new];
        t.textureType = isVolume ? MTLTextureType3D : MTLTextureType2D;
        t.pixelFormat = isFloat ? MTLPixelFormatRGBA8Unorm : type[0] == 'i' ? MTLPixelFormatRGBA8Sint : MTLPixelFormatRGBA8Uint;
        t.storageMode = MTLStorageModeShared;
        image = [device newTextureWithDescriptor:t];
        const uint8_t pixel[]{0, 0, 0, uint8_t(isFloat ? 255 : 1)};
        [image replaceRegion:isVolume ? MTLRegionMake3D(0, 0, 0, 1, 1, 1) : MTLRegionMake2D(0, 0, 1, 1) mipmapLevel:0 slice:0 withBytes:pixel bytesPerRow:4 bytesPerImage:4];
        return image;
    }
    id<MTLSamplerState> sampler(Filters& f) {
        if (f.state) return f.state;
        const std::array<GLint, 6> key{f.less, f.more, f.s, f.t, f.r, f.anisotropy};
        for (const auto& [known, state] : samplerStates) if (known == key) return f.state = state;
        const auto side = [](GLint wrap) {
            return wrap == GL_CLAMP_TO_EDGE ? MTLSamplerAddressModeClampToEdge : wrap == GL_MIRRORED_REPEAT ? MTLSamplerAddressModeMirrorRepeat : MTLSamplerAddressModeRepeat;
        };
        MTLSamplerDescriptor* d = [MTLSamplerDescriptor new];
        d.minFilter = f.less == GL_LINEAR || f.less == GL_LINEAR_MIPMAP_LINEAR || f.less == GL_LINEAR_MIPMAP_NEAREST ? MTLSamplerMinMagFilterLinear : MTLSamplerMinMagFilterNearest;
        d.magFilter = f.more == GL_LINEAR ? MTLSamplerMinMagFilterLinear : MTLSamplerMinMagFilterNearest;
        d.mipFilter = f.less == GL_LINEAR || f.less == GL_NEAREST ? MTLSamplerMipFilterNotMipmapped
            : f.less == GL_LINEAR_MIPMAP_LINEAR || f.less == GL_NEAREST_MIPMAP_LINEAR ? MTLSamplerMipFilterLinear : MTLSamplerMipFilterNearest;
        d.sAddressMode = side(f.s);
        d.tAddressMode = side(f.t);
        d.rAddressMode = side(f.r);
        d.maxAnisotropy = NSUInteger(std::clamp(f.anisotropy, 1, 16));
        f.state = [device newSamplerStateWithDescriptor:d];
        samplerStates.push_back({key, f.state});
        return f.state;
    }

    // Programs

    /// A fragment shader that was compiled before, or nil. Writes the text of one that was not where `setLibraries` says.
    static id<MTLLibrary> made(id<MTLDevice> device, const std::string& name, const std::string& text) {
        std::string from, to;
        {
            std::lock_guard guard(folders.lock);
            from = folders.libraries;
            to = folders.texts;
        }
        NSFileManager* files = NSFileManager.defaultManager;
        if (!from.empty()) {
            NSString* path = @((from + "/" + name + ".metallib").c_str());
            id<MTLLibrary> library = [files fileExistsAtPath:path] ? [device newLibraryWithURL:[NSURL fileURLWithPath:path] error:nil] : nil;
            if ([library.functionNames containsObject:@"md_fragment_entry"]) return library;
        }
        if (!to.empty()) {
            NSString* path = @((to + "/" + name + ".metal").c_str());
            if (![files fileExistsAtPath:path]) [@(text.c_str()) writeToFile:path atomically:YES encoding:NSUTF8StringEncoding error:nil];
        }
        return nil;
    }
    static id<MTLLibrary> plain(id<MTLDevice> device) {
        static id<MTLLibrary> library = [device newLibraryWithSource:@"fragment float4 md_fragment_entry() { return 0; }" options:nil error:nil];
        return library;
    }
    void link(const std::shared_ptr<Program>& p) {
        dispatch_group_enter(p->work);
        dispatch_async(dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), [p, device = device, shapes = shapes, exact = isExact, only = onlyTexts] { @autoreleasepool {
            const auto texts = p->translate();
            if (p->error.empty()) {
                p->vertexKey = std::hash<std::string>{}(texts[0]) ^ size_t(exact);
                std::string errors[2];
                Program* program = p.get();
                std::string* messages = errors;
                const std::string* sources = texts.data();
                dispatch_apply(2, dispatch_get_global_queue(QOS_CLASS_USER_INITIATED, 0), [&](size_t i) { @autoreleasepool {
                    // Even the safe mode rounds a product and the sum of one expression once.
                    const std::string text = (exact ? "#pragma METAL fp contract(off)\n" : "") + sources[i];
                    const std::string name = digest(text);
                    if (i == 0) {
                        std::lock_guard guard(shapes->lock);
                        if (const auto known = shapes->vertices.find(name); known != shapes->vertices.end()) {
                            program->functions[0] = known->second[0];
                            program->functions[2] = known->second[1];
                            return;
                        }
                    } else {
                        program->name = name;
                        std::lock_guard guard(shapes->lock);
                        for (const auto& [known, function] : shapes->recent) if (known == name) { program->functions[1] = function; return; }
                    }
                    NSError* problem = nil;
                    id<MTLLibrary> library = i ? made(device, name, text) : nil;
                    if (i && only) {
                        program->functions[1] = [(library ?: plain(device)) newFunctionWithName:@"md_fragment_entry"];
                        return;
                    }
                    if (!library) {
                        MTLCompileOptions* options = [MTLCompileOptions new];
                        options.mathMode = exact ? MTLMathModeSafe : MTLMathModeFast;
                        options.mathFloatingPointFunctions = exact ? MTLMathFloatingPointFunctionsPrecise : MTLMathFloatingPointFunctionsFast;
                        library = [device newLibraryWithSource:@(text.c_str()) options:options error:&problem];
                    }
                    if (!library) { messages[i] = problem.localizedDescription.UTF8String ?: "?"; return; }
                    program->functions[i] = [library newFunctionWithName:i ? @"md_fragment_entry" : @"md_vertex"];
                    std::lock_guard guard(shapes->lock);
                    if (i == 0) {
                        program->functions[2] = [library newFunctionWithName:@"md_point"];
                        shapes->vertices[name] = {program->functions[0], program->functions[2]};
                    } else {
                        auto& recent = shapes->recent;
                        if (recent.size() >= 8) recent.erase(recent.begin());
                        recent.push_back({name, program->functions[1]});
                    }
                } });
                p->error = errors[0] + errors[1];
            }
            if (p->error.empty()) {
                std::vector<Shape> list;
                {
                    std::lock_guard guard(shapes->lock);
                    list = shapes->known[p->vertexKey];
                }
                for (const auto& shape : list) if (id<MTLRenderPipelineState> made = p->make(device, shape)) {
                    std::lock_guard guard(p->lock);
                    p->pipelines.push_back({shape, made});
                }
            }
            dispatch_group_leave(p->work);
        } });
    }
    Program* current() { return programs.get(program); }
    void set(GLint location, const void* data, size_t size) {
        Program* p = current();
        if (!p || location < 0 || size_t(location) >= p->uniforms.size()) return;
        const auto& u = p->uniforms[size_t(location)];
        for (int i = 0; i < 2; ++i) if (u.offsets[i] >= 0) {
            auto& bytes = p->bytes[i];
            std::memcpy(bytes.data() + u.offsets[i], data, std::min(size, bytes.size() - size_t(u.offsets[i])));
        }
    }

    // Draws

    /// Sets everything for a draw, or nil when there is nothing to draw with.
    id<MTLRenderCommandEncoder> prepare(bool isPoint = false) {
        Program* p = current();
        Frame& frame = target();
        if (!p || !frame.colors[0] || !frame.colors[0]->image) return nil;
        p->wait();
        if (!p->error.empty()) return nil;
        const Array& own = array ? *arrays.get(array) : none;
        Shape shape;
        shape.blend = blend.on ? blend : Blend{};
        shape.isQuad = isPoint && p->functions[2];
        for (size_t i = 0; i < 2; ++i) if (frame.colors[i]) {
            shape.formats[i] = frame.colors[i]->image.pixelFormat;
            shape.opaque[i] = frame.colors[i]->isOpaque;
        }
        struct Stream { GLuint buffer; int stride; } streams[8];
        int count = 0, input = 0;
        for (const int place : p->inputs) {
            const auto& a = own.attributes[size_t(place)];
            auto& out = shape.inputs[size_t(input++)];
            out.place = place;
            if (!a.isOn) { out = {place, 4, 16 * most, 16 * place, constantSlot, GL_FLOAT}; continue; }
            const int stride = a.stride ? a.stride : a.count * 4;
            int slot = 0;
            while (slot < count && (streams[slot].buffer != a.buffer || streams[slot].stride != stride)) ++slot;
            if (slot == count) streams[count++] = {a.buffer, stride};
            out = {place, a.count, stride, a.offset, slot, a.type};
        }
        id<MTLRenderPipelineState> pipeline = p->pipeline(device, shape, *shapes);
        if (!pipeline) { problem = GL_INVALID_OPERATION; return nil; }
        id<MTLRenderCommandEncoder> e = encoder(frame);
        if (bound.pipeline != pipeline) [e setRenderPipelineState:bound.pipeline = pipeline];
        MTLViewport v = view;
        const bool isWindow = &frame == &window;
        if (isWindow) v.originY = double(screen->image.height) - view.originY - view.height;
        const float inner[]{float(v.width), float(v.height)};
        if (isExact) {
            // The GPU cuts triangles at the edges of the viewport, and the new corners move their sides a little. It leaves out a cut
            // triangle that is still larger than 4096 pixels.
            const auto room = [&](double size) { return isFar ? std::max(std::floor((4096 - size) / 2), 0.) : 4096.; };
            const double x = room(v.width), y = room(v.height);
            v = {v.originX - x, v.originY - y, v.width + 2 * x, v.height + 2 * y, v.znear, v.zfar};
        }
        if (std::memcmp(&v, &bound.view, sizeof(v))) [e setViewport:bound.view = v];
        for (int i = 0; i < count; ++i) {
            const Buffer* b = buffers.get(streams[i].buffer);
            if (!b || !b->slice.chunk) return nil;
            hold(b->slice);
            if (bound.buffers[i] == b->slice.chunk->buffer) {
                if (bound.offsets[i] != b->slice.offset) [e setVertexBufferOffset:b->slice.offset atIndex:NSUInteger(i)];
            } else [e setVertexBuffer:b->slice.chunk->buffer offset:b->slice.offset atIndex:NSUInteger(i)];
            bound.buffers[i] = b->slice.chunk->buffer;
            bound.offsets[i] = b->slice.offset;
        }
        for (const auto& i : shape.inputs) if (i.slot == constantSlot) { [e setVertexBytes:values.data() length:sizeof(values) atIndex:constantSlot]; break; }
        // `md_view` and `md_scale` of the vertex shader
        const float sizes[]{inner[0], inner[1], 0, 0, inner[0] / float(v.width), (isWindow ? 1 : -1) * inner[1] / float(v.height)};
        std::memcpy(p->bytes[0].data(), sizes, sizeof(sizes));
        for (int stage = 0; stage < 2; ++stage) {
            const auto& bytes = p->bytes[stage];
            if (bytes.size() <= 4096) {
                if (stage) [e setFragmentBytes:bytes.data() length:bytes.size() atIndex:uniformBuffer];
                else [e setVertexBytes:bytes.data() length:bytes.size() atIndex:uniformBuffer];
            } else {
                const Slice slice = put(bytes.data(), bytes.size());
                if (stage) [e setFragmentBuffer:slice.chunk->buffer offset:slice.offset atIndex:uniformBuffer];
                else [e setVertexBuffer:slice.chunk->buffer offset:slice.offset atIndex:uniformBuffer];
            }
            if (p->blockIn[stage]) if (const Buffer* b = buffers.get(blockBuffers[p->bindings[0] & 3]); b && b->slice.chunk) {
                hold(b->slice);
                if (stage) [e setFragmentBuffer:b->slice.chunk->buffer offset:b->slice.offset atIndex:blockBuffer];
                else [e setVertexBuffer:b->slice.chunk->buffer offset:b->slice.offset atIndex:blockBuffer];
            }
            const auto& list = p->textures[stage];
            for (size_t i = 0; i < list.size() && i < most; ++i) {
                const auto& u = p->uniforms[size_t(list[i])];
                const bool isVolume = u.type == "sampler3D";
                const auto& from = units[size_t(u.unit) % units.size()];
                Texture* texture = textures.get(isVolume ? from.volume : from.flat);
                // The unit of a sampler that nobody set can have an image of another kind.
                id<MTLTexture> image = texture && texture->image && fits(texture->image.pixelFormat, u.type[0]) ? texture->image : black(u.type);
                Sampler* other = samplers.get(from.sampler);
                Filters usual;
                id<MTLSamplerState> state = sampler(other ? other->filters : texture ? texture->filters : usual);
                if (bound.textures[stage][i] != image) {
                    if (stage) [e setFragmentTexture:image atIndex:i];
                    else [e setVertexTexture:image atIndex:i];
                    bound.textures[stage][i] = image;
                }
                if (bound.samplers[stage][i] != state) {
                    if (stage) [e setFragmentSamplerState:state atIndex:i];
                    else [e setVertexSamplerState:state atIndex:i];
                    bound.samplers[stage][i] = state;
                }
            }
        }
        return e;
    }
    void draw(GLenum mode, int first, int count) {
        if (count <= 0) return;
        id<MTLRenderCommandEncoder> e = prepare(mode == GL_POINTS);
        if (!e) return;
        if (mode == GL_POINTS && current()->functions[2]) {
            [e drawPrimitives:MTLPrimitiveTypeTriangleStrip vertexStart:0 vertexCount:4 instanceCount:NSUInteger(count) baseInstance:NSUInteger(first)];
            return;
        }
        std::vector<uint32_t> order;
        MTLPrimitiveType type = MTLPrimitiveTypeTriangle;
        switch (mode) {
            case GL_POINTS: type = MTLPrimitiveTypePoint; break;
            case GL_LINES: type = MTLPrimitiveTypeLine; break;
            case GL_LINE_STRIP: type = MTLPrimitiveTypeLineStrip; break;
            case GL_TRIANGLE_STRIP: type = MTLPrimitiveTypeTriangleStrip; break;
            case GL_LINE_LOOP:
                type = MTLPrimitiveTypeLineStrip;
                for (int i = 0; i < count; ++i) order.push_back(uint32_t(first + i));
                order.push_back(uint32_t(first));
                break;
            case GL_TRIANGLE_FAN:
                for (int i = 1; i + 1 < count; ++i) order.insert(order.end(), {uint32_t(first), uint32_t(first + i), uint32_t(first + i + 1)});
                if (order.empty()) return;
                break;
            default: break;
        }
        if (order.empty()) { [e drawPrimitives:type vertexStart:NSUInteger(first) vertexCount:NSUInteger(count)]; return; }
        const Slice slice = put(order.data(), order.size() * 4);
        [e drawIndexedPrimitives:type indexCount:order.size() indexType:MTLIndexTypeUInt32 indexBuffer:slice.chunk->buffer indexBufferOffset:slice.offset];
    }
    void drawElements(GLenum mode, int count, GLenum type, size_t offset) {
        const Array& own = array ? *arrays.get(array) : none;
        const Buffer* order = buffers.get(own.order);
        if (count <= 0 || !order || !order->slice.chunk || mode != GL_TRIANGLES) return;
        id<MTLRenderCommandEncoder> e = prepare();
        if (!e) return;
        hold(order->slice);
        [e drawIndexedPrimitives:MTLPrimitiveTypeTriangle indexCount:NSUInteger(count) indexType:type == GL_UNSIGNED_INT ? MTLIndexTypeUInt32 : MTLIndexTypeUInt16
                     indexBuffer:order->slice.chunk->buffer indexBufferOffset:order->slice.offset + offset];
    }

    /// The rows of the window go the other way.
    void copy(std::array<int, 4> from, std::array<int, 4> to, bool isSmooth) {
        Frame &a = source(), &b = target();
        if (!a.colors[0] || !b.colors[0] || !a.colors[0]->image || !b.colors[0]->image) return;
        id<MTLTexture> image = a.colors[0]->image, into = b.colors[0]->image;
        if (a.clears) encoder(a);
        const auto turn = [this](const Frame& f, std::array<int, 4>& r) {
            if (&f == &window) for (const size_t i : {1, 3}) r[i] = int(screen->image.height) - r[i];
        };
        turn(a, from);
        turn(b, to);
        const bool isWhole = to == std::array<int, 4>{0, 0, int(into.width), int(into.height)};
        if (from == to && isWhole && image.pixelFormat == into.pixelFormat && into.width == image.width && into.height == image.height && !into.framebufferOnly) {
            b.clears = b.isNew = false;
            [copier() copyFromTexture:image sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(0, 0, 0) sourceSize:MTLSizeMake(into.width, into.height, 1)
                            toTexture:into destinationSlice:0 destinationLevel:0 destinationOrigin:MTLOriginMake(0, 0, 0)];
            return;
        }
        if (isWhole && !b.clears) b.isNew = true;
        const bool isBGRA = into.pixelFormat != MTLPixelFormatRGBA8Unorm;
        auto& pipeline = copies[isBGRA];
        if (!pipeline || (isBGRA && copyFormat != into.pixelFormat)) {
            static NSString* const text = @"#include <metal_stdlib>\n"
                "using namespace metal;\n"
                "struct Out { float4 at [[position]]; float2 uv; };\n"
                "vertex Out corner(uint id [[vertex_id]], constant float4* r [[buffer(0)]]) {\n"
                "    const float2 k = float2(id & 1, id >> 1);\n"
                "    return {float4(mix(r[0].xy, r[0].zw, k), 0, 1), mix(r[1].xy, r[1].zw, k)};\n"
                "}\n"
                "fragment float4 copy(Out in [[stage_in]], texture2d<float> image [[texture(0)]], sampler s [[sampler(0)]]) { return image.sample(s, in.uv, level(0)); }\n";
            id<MTLLibrary> library = [device newLibraryWithSource:text options:nil error:nil];
            MTLRenderPipelineDescriptor* d = [MTLRenderPipelineDescriptor new];
            d.vertexFunction = [library newFunctionWithName:@"corner"];
            d.fragmentFunction = [library newFunctionWithName:@"copy"];
            d.colorAttachments[0].pixelFormat = copyFormat = into.pixelFormat;
            pipeline = [device newRenderPipelineStateWithDescriptor:d error:nil];
        }
        const float w = float(into.width), h = float(into.height), sw = float(image.width), sh = float(image.height);
        const float places[8]{float(to[0]) / w * 2 - 1, 1 - float(to[1]) / h * 2, float(to[2]) / w * 2 - 1, 1 - float(to[3]) / h * 2,
                              float(from[0]) / sw, float(from[1]) / sh, float(from[2]) / sw, float(from[3]) / sh};
        id<MTLRenderCommandEncoder> e = encoder(b);
        Filters filters;
        filters.less = filters.more = isSmooth ? GL_LINEAR : GL_NEAREST;
        filters.s = filters.t = filters.r = GL_CLAMP_TO_EDGE;
        [e setRenderPipelineState:pipeline];
        [e setViewport:MTLViewport{0, 0, w, h, 0, 1}];
        [e setVertexBytes:places length:sizeof(places) atIndex:0];
        [e setFragmentTexture:image atIndex:0];
        [e setFragmentSamplerState:sampler(filters) atIndex:0];
        [e drawPrimitives:MTLPrimitiveTypeTriangleStrip vertexStart:0 vertexCount:4];
        bound = {};
        bound.frame = &b;
    }
    MTLPixelFormat copyFormat = MTLPixelFormatInvalid;

    void read(int x, int y, int w, int h, uint8_t* out) {
        Frame& f = source();
        if (!f.colors[0] || !f.colors[0]->image) return;
        settle();
        id<MTLTexture> image = f.colors[0]->image;
        const bool isWindow = &f == &window;
        const Slice slice = take(size_t(w) * size_t(h) * 4);
        [copier() copyFromTexture:image sourceSlice:0 sourceLevel:0 sourceOrigin:MTLOriginMake(NSUInteger(x), NSUInteger(isWindow ? int(image.height) - y - h : y), 0)
                       sourceSize:MTLSizeMake(NSUInteger(w), NSUInteger(h), 1) toBuffer:slice.chunk->buffer destinationOffset:slice.offset
           destinationBytesPerRow:NSUInteger(w) * 4 destinationBytesPerImage:NSUInteger(w) * NSUInteger(h) * 4];
        flush(true);
        const auto* bytes = static_cast<const uint8_t*>(slice.chunk->buffer.contents) + slice.offset;
        for (int row = 0; row < h; ++row) std::memcpy(out + size_t(row) * size_t(w) * 4, bytes + size_t(isWindow ? h - 1 - row : row) * size_t(w) * 4, size_t(w) * 4);
        if (image.pixelFormat == MTLPixelFormatBGRA8Unorm || image.pixelFormat == MTLPixelFormatBGRA8Unorm_sRGB)
            for (size_t i = 0; i < size_t(w) * size_t(h); ++i) std::swap(out[4 * i], out[4 * i + 2]);
    }
};

namespace { thread_local State* state = nullptr; }

Context::Context(id<MTLCommandQueue> queue) : state(std::make_unique<State>(queue)) {}
Context::~Context() {
    state->endEncoders();
    if (metal::state == state.get()) metal::state = nullptr;
}
void Context::use() { metal::state = state.get(); }
void Context::setScreen(id<MTLTexture> texture) { state->screen->image = texture; }
void Context::setExact(bool exact) { state->isExact = exact; }
void Context::setTextsOnly(bool only) { state->onlyTexts = only; }
void Context::setFar(bool far) { milk::metal::state->isFar = far; }
void Context::begin(id<MTLCommandBuffer> buffer) {
    state->flush();
    state->commands = buffer;
    state->isOwn = false;
}
void Context::end() {
    state->flush();
    state->commands = nil;
    state->isOwn = true;
}
void Context::flush() { @autoreleasepool { state->flush(); } }
void Context::setLibraries(const std::string& libraries, const std::string& texts) {
    std::lock_guard guard(folders.lock);
    folders.libraries = libraries;
    folders.texts = texts;
}
std::string Context::fragment(unsigned program) {
    const auto p = milk::metal::state->programs.share(program);
    if (!p) return {};
    p->wait();
    return p->name;
}
}

using milk::metal::state;
using namespace milk::metal;

extern "C" {
void glActiveTexture(GLenum unit) { state->unit = int(unit - GL_TEXTURE0) & 31; }
void glAttachShader(GLuint program, GLuint shader) {
    const Text* text = state->texts.get(shader);
    if (auto* p = state->programs.get(program); p && text) p->texts[text->isVertex ? 0 : 1] = text->source;
}
void glBindBuffer(GLenum target, GLuint buffer) {
    if (target == GL_ELEMENT_ARRAY_BUFFER) (state->array ? *state->arrays.get(state->array) : state->none).order = buffer;
    else (target == GL_UNIFORM_BUFFER ? state->uniforms : state->vertices) = buffer;
}
void glBindBufferBase(GLenum, GLuint index, GLuint buffer) { state->uniforms = state->blockBuffers[index & 3] = buffer; }
void glBindFramebuffer(GLenum target, GLuint frame) {
    if (target != GL_READ_FRAMEBUFFER && frame != state->drawFrame) {
        @autoreleasepool { state->settle(); }
        state->drawFrame = frame;
    }
    if (target != GL_DRAW_FRAMEBUFFER) state->readFrame = frame;
}
void glBindSampler(GLuint unit, GLuint sampler) { state->units[unit & 31].sampler = sampler; }
void glBindTexture(GLenum target, GLuint texture) {
    auto& unit = state->units[size_t(state->unit)];
    (target == GL_TEXTURE_3D ? unit.volume : unit.flat) = texture;
}
void glBindVertexArray(GLuint array) { state->array = array; }
void glBlendEquation(GLenum) {}
void glBlendFunc(GLenum source, GLenum target) { glBlendFuncSeparate(source, target, source, target); }
void glBlendFuncSeparate(GLenum source, GLenum target, GLenum sourceAlpha, GLenum targetAlpha) {
    auto& b = state->blend;
    b = {b.on, source, target, sourceAlpha, targetAlpha};
}
void glBlitFramebuffer(GLint a, GLint b, GLint c, GLint d, GLint e, GLint f, GLint g, GLint h, GLbitfield, GLenum filter) {
    @autoreleasepool { state->copy({a, b, c, d}, {e, f, g, h}, filter == GL_LINEAR); }
}
void glBufferData(GLenum target, GLsizeiptr size, const void* data, GLenum usage) {
    const GLuint name = target == GL_UNIFORM_BUFFER ? state->uniforms : target == GL_ARRAY_BUFFER ? state->vertices
        : (state->array ? *state->arrays.get(state->array) : state->none).order;
    Buffer* buffer = state->buffers.get(name);
    if (!buffer || size <= 0) return;
    buffer->size = size_t(size);
    if (usage == GL_STATIC_DRAW) {
        auto own = std::make_shared<Chunk>();
        own->buffer = data ? [state->device newBufferWithBytes:data length:NSUInteger(size) options:MTLResourceStorageModeShared]
                           : [state->device newBufferWithLength:NSUInteger(size) options:MTLResourceStorageModeShared];
        buffer->slice = {own, 0};
    } else buffer->slice = state->put(data, size_t(size));
}
GLenum glCheckFramebufferStatus(GLenum) { return GL_FRAMEBUFFER_COMPLETE; }
void glClear(GLbitfield) {
    auto& frame = state->target();
    frame.clears = true;
    frame.color = state->clearColor;
}
void glClearColor(GLfloat r, GLfloat g, GLfloat b, GLfloat a) { state->clearColor = MTLClearColorMake(r, g, b, a); }
void glColorMask(GLboolean, GLboolean, GLboolean, GLboolean) {}
void glCompileShader(GLuint) {}
GLuint glCreateProgram() { return state->programs.add(std::make_shared<Program>()); }
GLuint glCreateShader(GLenum type) { return state->texts.add(std::make_shared<Text>(Text{type == GL_VERTEX_SHADER, {}})); }
void glDeleteBuffers(GLsizei n, const GLuint* names) { state->buffers.remove(n, names); }
void glDeleteFramebuffers(GLsizei n, const GLuint* names) {
    for (GLsizei i = 0; i < n; ++i) if (names[i]) {
        if (state->bound.frame == state->frames.get(names[i])) state->endEncoders();
        if (state->drawFrame == names[i]) state->drawFrame = 0;
        if (state->readFrame == names[i]) state->readFrame = 0;
    }
    state->frames.remove(n, names);
}
void glDeleteProgram(GLuint program) { state->programs.remove(program); }
void glDeleteSamplers(GLsizei n, const GLuint* names) { state->samplers.remove(n, names); }
void glDeleteShader(GLuint shader) { state->texts.remove(shader); }
void glDeleteTextures(GLsizei n, const GLuint* names) {
    for (GLsizei i = 0; i < n; ++i) for (auto& unit : state->units) {
        if (unit.flat == names[i]) unit.flat = 0;
        if (unit.volume == names[i]) unit.volume = 0;
    }
    state->textures.remove(n, names);
}
void glDeleteVertexArrays(GLsizei n, const GLuint* names) {
    for (GLsizei i = 0; i < n; ++i) if (state->array == names[i]) state->array = 0;
    state->arrays.remove(n, names);
}
void glDisable(GLenum what) { if (what == GL_BLEND) state->blend.on = false; }
void glEnable(GLenum what) { if (what == GL_BLEND) state->blend.on = true; }
void glDrawArrays(GLenum mode, GLint first, GLsizei count) { @autoreleasepool { state->draw(mode, first, count); } }
void glDrawBuffers(GLsizei, const GLenum*) {}
void glDrawElements(GLenum mode, GLsizei count, GLenum type, const void* offset) {
    @autoreleasepool { state->drawElements(mode, count, type, reinterpret_cast<size_t>(offset)); }
}
void glEnableVertexAttribArray(GLuint index) { if (state->array) state->arrays.get(state->array)->attributes[index & 15].isOn = true; }
void glFinish() { @autoreleasepool { state->flush(true); } }
void glFlush() { @autoreleasepool { state->flush(); } }
void glFramebufferTexture2D(GLenum target, GLenum attachment, GLenum, GLuint texture, GLint) {
    if (state->bound.frame == &(target == GL_READ_FRAMEBUFFER ? state->source() : state->target())) state->endEncoders();
    auto& frame = target == GL_READ_FRAMEBUFFER ? state->source() : state->target();
    frame.colors[(attachment - GL_COLOR_ATTACHMENT0) & 1] = state->textures.share(texture);
}
void glGenBuffers(GLsizei n, GLuint* names) { state->buffers.add(n, names); }
void glGenFramebuffers(GLsizei n, GLuint* names) { state->frames.add(n, names); }
void glGenSamplers(GLsizei n, GLuint* names) { state->samplers.add(n, names); }
void glGenTextures(GLsizei n, GLuint* names) { state->textures.add(n, names); }
void glGenVertexArrays(GLsizei n, GLuint* names) { state->arrays.add(n, names); }
void glGenerateMipmap(GLenum target) {
    const Texture* texture = state->boundTexture(target);
    if (!texture || texture->image.mipmapLevelCount < 2) return;
    @autoreleasepool {
        state->settle();
        [state->copier() generateMipmapsForTexture:texture->image];
    }
}
void glGetActiveUniform(GLuint program, GLuint index, GLsizei size, GLsizei* length, GLint* count, GLenum* type, GLchar* name) {
    const auto& u = state->programs.get(program)->uniforms.at(index);
    static const std::map<std::string, GLenum> kinds{{"sampler2D", GL_SAMPLER_2D}, {"sampler3D", GL_SAMPLER_3D}, {"isampler2D", GL_INT_SAMPLER_2D}, {"usampler2D", GL_UNSIGNED_INT_SAMPLER_2D}};
    const auto known = kinds.find(u.type);
    *type = known == kinds.end() ? GL_FLOAT_VEC4 : known->second;
    *count = std::max(u.count, 1);
    const int written = std::snprintf(name, size_t(size), "%s", u.name.c_str());
    if (length) *length = written;
}
void glGetAttachedShaders(GLuint, GLsizei, GLsizei* count, GLuint*) { if (count) *count = 0; }
GLenum glGetError() { return std::exchange(state->problem, GL_NO_ERROR); }
void glGetIntegerv(GLenum what, GLint* out) {
    if (what == GL_TEXTURE_BINDING_2D) *out = GLint(state->units[size_t(state->unit)].flat);
    else *out = what == mostAnisotropy ? 16 : 0;
}
void glGetProgramInfoLog(GLuint program, GLsizei size, GLsizei*, GLchar* out) {
    const Program* p = state->programs.get(program);
    p->wait();
    std::snprintf(out, size_t(size), "%s", p->error.c_str());
}
void glGetProgramiv(GLuint program, GLenum what, GLint* out) {
    const Program* p = state->programs.get(program);
    if (what == completion) { *out = dispatch_group_wait(p->work, DISPATCH_TIME_NOW) == 0; return; }
    p->wait();
    *out = what == GL_LINK_STATUS ? p->error.empty() : what == GL_ACTIVE_UNIFORMS ? GLint(p->uniforms.size()) : 0;
}
void glGetShaderInfoLog(GLuint, GLsizei size, GLsizei*, GLchar* out) { if (size) *out = 0; }
void glGetShaderiv(GLuint, GLenum, GLint* out) { *out = GL_TRUE; }  // the program tells of errors
const GLubyte* glGetString(GLenum name) {
    const char* text = name == GL_VERSION ? "OpenGL ES 3.2 Metal" : name == GL_VENDOR ? "Apple" : name == GL_RENDERER ? state->names[0].c_str() : state->names[1].c_str();
    return reinterpret_cast<const GLubyte*>(text);
}
GLuint glGetUniformBlockIndex(GLuint program, const GLchar* name) {
    const Program* p = state->programs.get(program);
    p->wait();
    for (size_t i = 0; i < p->blocks.size(); ++i) if (p->blocks[i].name == name) return GLuint(i);
    return GL_INVALID_INDEX;
}
GLint glGetUniformLocation(GLuint program, const GLchar* name) {
    const Program* p = state->programs.get(program);
    if (!p) return -1;
    p->wait();
    return p->find(name);
}
void glInvalidateFramebuffer(GLenum, GLsizei, const GLenum*) {
    auto& frame = state->target();
    if (state->bound.frame == &frame) state->endEncoders();
    frame.isNew = true;
}
void glLineWidth(GLfloat) {}
void glLinkProgram(GLuint program) { state->link(state->programs.share(program)); }
void glPixelStorei(GLenum, GLint) {}
void glReadPixels(GLint x, GLint y, GLsizei w, GLsizei h, GLenum, GLenum, void* out) { @autoreleasepool { state->read(x, y, w, h, static_cast<uint8_t*>(out)); } }
void glSamplerParameteri(GLuint sampler, GLenum name, GLint value) { if (auto* s = state->samplers.get(sampler)) s->filters.set(name, value); }
void glShaderSource(GLuint shader, GLsizei count, const GLchar* const* list, const GLint* lengths) {
    auto& source = state->texts.get(shader)->source;
    source.clear();
    for (GLsizei i = 0; i < count; ++i) source += lengths && lengths[i] >= 0 ? std::string(list[i], size_t(lengths[i])) : std::string(list[i]);
}
void glTexParameteri(GLenum target, GLenum name, GLint value) { if (auto* t = state->boundTexture(target)) t->filters.set(name, value); }
void glTexStorage2D(GLenum target, GLsizei levels, GLenum format, GLsizei w, GLsizei h) {
    @autoreleasepool { if (auto* t = state->boundTexture(target)) state->allocate(*t, target, levels, format, w, h, 1); }
}
void glTexStorage3D(GLenum target, GLsizei levels, GLenum format, GLsizei w, GLsizei h, GLsizei d) {
    @autoreleasepool { if (auto* t = state->boundTexture(target)) state->allocate(*t, target, levels, format, w, h, d); }
}
void glTexSubImage2D(GLenum target, GLint level, GLint x, GLint y, GLsizei w, GLsizei h, GLenum, GLenum, const void* data) {
    @autoreleasepool { if (auto* t = state->boundTexture(target)) state->upload(*t, level, x, y, 0, w, h, 1, data); }
}
void glTexSubImage3D(GLenum target, GLint level, GLint x, GLint y, GLint z, GLsizei w, GLsizei h, GLsizei d, GLenum, GLenum, const void* data) {
    @autoreleasepool { if (auto* t = state->boundTexture(target)) state->upload(*t, level, x, y, z, w, h, d, data); }
}
void glTexImage3D(GLenum target, GLint, GLint, GLsizei w, GLsizei h, GLsizei d, GLint, GLenum, GLenum, const void* data) {
    int levels = 1;
    while (std::max({w, h, d}) >> levels) ++levels;
    glTexStorage3D(target, levels, GL_RGBA8, w, h, d);
    glTexSubImage3D(target, 0, 0, 0, 0, w, h, d, GL_RGBA, GL_UNSIGNED_BYTE, data);
}
void glTexImage2D(GLenum target, GLint, GLint, GLsizei w, GLsizei h, GLint, GLenum, GLenum, const void* data) {
    int levels = 1;
    while (std::max(w, h) >> levels) ++levels;
    glTexStorage2D(target, levels, GL_RGBA8, w, h);
    glTexSubImage2D(target, 0, 0, 0, w, h, GL_RGBA, GL_UNSIGNED_BYTE, data);
}
void glUniform1f(GLint at, GLfloat x) { state->set(at, &x, 4); }
void glUniform1i(GLint at, GLint x) {
    Program* p = state->current();
    if (!p || at < 0 || size_t(at) >= p->uniforms.size()) return;
    auto& u = p->uniforms[size_t(at)];
    if (u.slots[0] >= 0 || u.slots[1] >= 0) u.unit = x;
    else state->set(at, &x, 4);
}
void glUniform2f(GLint at, GLfloat x, GLfloat y) { const float v[]{x, y}; state->set(at, v, sizeof(v)); }
void glUniform2i(GLint at, GLint x, GLint y) { const int v[]{x, y}; state->set(at, v, sizeof(v)); }
void glUniform4f(GLint at, GLfloat x, GLfloat y, GLfloat z, GLfloat w) { const float v[]{x, y, z, w}; state->set(at, v, sizeof(v)); }
void glUniform4fv(GLint at, GLsizei count, const GLfloat* v) { state->set(at, v, size_t(count) * 16); }
void glUniformMatrix3x4fv(GLint at, GLsizei count, GLboolean, const GLfloat* v) { state->set(at, v, size_t(count) * 48); }
void glUniformMatrix4fv(GLint at, GLsizei count, GLboolean, const GLfloat* v) { state->set(at, v, size_t(count) * 64); }
void glUniformBlockBinding(GLuint program, GLuint index, GLuint binding) { state->programs.get(program)->bindings.at(index) = int(binding); }
void glUseProgram(GLuint program) { state->program = program; }
void glVertexAttrib4fv(GLuint index, const GLfloat* v) { std::copy_n(v, 4, state->values[index & 15].begin()); }
void glVertexAttribIPointer(GLuint index, GLint count, GLenum type, GLsizei stride, const void* offset) {
    if (!state->array) return;
    auto& a = state->arrays.get(state->array)->attributes[index & 15];
    a = {a.isOn, count, stride, int(reinterpret_cast<intptr_t>(offset)), type, state->vertices};
}
void glVertexAttribPointer(GLuint index, GLint count, GLenum type, GLboolean, GLsizei stride, const void* offset) {
    glVertexAttribIPointer(index, count, type, stride, offset);
}
void glViewport(GLint x, GLint y, GLsizei w, GLsizei h) { state->view = MTLViewport{double(x), double(y), double(w), double(h), 0, 1}; }
}
