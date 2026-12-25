// The OpenGL ES functions that the renderer calls, on a WebGL 2 context. OpenGL names its objects with numbers, so each kind has a
// table. The names of the functions and constants are those of OpenGL.

/// The memory of the module. Its buffer changes when the module grows, so read it again for each call.
export interface Heap {
  readonly memory: WebAssembly.Memory
  alloc(size: number): number
}

/// GL_EXTENSIONS and GL_COMPLETION_STATUS_KHR, which the types of WebGL do not have.
const extensions = 0x1f03, completion = 0x91b1

const text = new TextDecoder()
const encoder = new TextEncoder()

export function readText(heap: Heap, at: number, length = -1): string {
  const bytes = new Uint8Array(heap.memory.buffer)
  const end = length < 0 ? bytes.indexOf(0, at) : at + length
  return text.decode(bytes.slice(at, end))
}

class Names<T extends object> {
  private readonly items: (T | null)[] = [null]
  private readonly free: number[] = []
  private readonly numbers = new WeakMap<T, number>()

  add(item: T): number {
    const name = this.free.pop() ?? this.items.length
    this.items[name] = item
    this.numbers.set(item, name)
    return name
  }
  get(name: number): T | null { return this.items[name] ?? null }
  /// 0 for one that `take` took.
  of(item: T | null): number {
    const name = item ? this.numbers.get(item) ?? 0 : 0
    return this.items[name] === item ? name : 0
  }
  take(name: number): T | null {
    const item = this.get(name)
    if (item) {
      this.items[name] = null
      this.free.push(name)
    }
    return item
  }
}

interface Linked { program: WebGLProgram, places: (WebGLUniformLocation | null)[], known: Map<string, number> }

export function openGL(gl: WebGL2RenderingContext, heap: Heap): Record<string, (...values: number[]) => number | void> {
  const buffers = new Names<WebGLBuffer>(), arrays = new Names<WebGLVertexArrayObject>(), textures = new Names<WebGLTexture>()
  const frames = new Names<WebGLFramebuffer>(), samplers = new Names<WebGLSampler>(), shaders = new Names<WebGLShader>()
  const programs = new Names<Linked>()
  const parallel = gl.getExtension('KHR_parallel_shader_compile')
  // For the pictures with places in projectM's mode.
  gl.getExtension('EXT_color_buffer_float') ?? gl.getExtension('EXT_color_buffer_half_float')
  // The first is for the textures of butterchurn's mode.
  const known = [gl.getExtension('EXT_texture_filter_anisotropic') && 'GL_EXT_texture_filter_anisotropic', parallel && 'GL_KHR_parallel_shader_compile']
    .filter(Boolean).join(' ')
  const strings = new Map<number, number>()
  let current: Linked | null = null

  const view = (): DataView => new DataView(heap.memory.buffer)
  const bytes = (at: number, size: number): Uint8Array<ArrayBuffer> => new Uint8Array(heap.memory.buffer as ArrayBuffer, at, size)
  const place = (location: number): WebGLUniformLocation | null => current?.places[location] ?? null
  const floats = (at: number, count: number): Float32Array<ArrayBuffer> => new Float32Array(heap.memory.buffer as ArrayBuffer, at, count)
  const program = (name: number): WebGLProgram => programs.get(name)!.program
  /// The name with what is below WebGL: "ANGLE (..., D3D11)".
  const renderer = (): string => {
    const names = gl.getExtension('WEBGL_debug_renderer_info')
    return String(gl.getParameter(names ? names.UNMASKED_RENDERER_WEBGL : gl.RENDERER))
  }

  function generate<T extends object>(names: Names<T>, make: () => T): (count: number, out: number) => void {
    return (count, out) => {
      for (let i = 0; i < count; ++i) view().setUint32(out + 4 * i, names.add(make()), true)
    }
  }
  function remove<T extends object>(names: Names<T>, drop: (item: T) => void): (count: number, list: number) => void {
    return (count, list) => {
      for (let i = 0; i < count; ++i) {
        const item = names.take(view().getUint32(list + 4 * i, true))
        if (item) drop(item)
      }
    }
  }
  /// Writes at most `size` bytes with the 0 at the end.
  function writeText(value: string, size: number, length: number, out: number): void {
    const data = encoder.encode(value).subarray(0, Math.max(size - 1, 0))
    if (size > 0) {
      bytes(out, data.length).set(data)
      view().setUint8(out + data.length, 0)
    }
    if (length) view().setInt32(length, data.length, true)
  }
  /// The pixels of an upload in the array that WebGL wants for their type.
  function pixels(at: number, count: number, format: number, type: number): ArrayBufferView | null {
    if (!at) return null
    const parts = count * (format === gl.RED_INTEGER ? 1 : 4)
    switch (type) {
      case gl.INT: return new Int32Array(heap.memory.buffer, at, parts)
      case gl.UNSIGNED_SHORT: return new Uint16Array(heap.memory.buffer, at, parts)
      default: return new Uint8Array(heap.memory.buffer, at, parts)
    }
  }

  return {
    glActiveTexture: unit => gl.activeTexture(unit),
    glAttachShader: (name, shader) => gl.attachShader(program(name), shaders.get(shader)!),
    glBindBuffer: (target, name) => gl.bindBuffer(target, buffers.get(name)),
    glBindBufferBase: (target, index, name) => gl.bindBufferBase(target, index, buffers.get(name)),
    glBindFramebuffer: (target, name) => gl.bindFramebuffer(target, frames.get(name)),
    glBindSampler: (unit, name) => gl.bindSampler(unit, samplers.get(name)),
    glBindTexture: (target, name) => gl.bindTexture(target, textures.get(name)),
    glBindVertexArray: name => gl.bindVertexArray(arrays.get(name)),
    glBlendEquation: mode => gl.blendEquation(mode),
    glBlendFunc: (a, b) => gl.blendFunc(a, b),
    glBlendFuncSeparate: (a, b, c, d) => gl.blendFuncSeparate(a, b, c, d),
    glBlitFramebuffer: (a, b, c, d, e, f, g, h, mask, filter) => gl.blitFramebuffer(a, b, c, d, e, f, g, h, mask, filter),
    glBufferData: (target, size, data, usage) => data ? gl.bufferData(target, bytes(data, size), usage) : gl.bufferData(target, size, usage),
    glCheckFramebufferStatus: target => gl.checkFramebufferStatus(target),
    glClear: mask => gl.clear(mask),
    glClearColor: (r, g, b, a) => gl.clearColor(r, g, b, a),
    glColorMask: (r, g, b, a) => gl.colorMask(!!r, !!g, !!b, !!a),
    glCompileShader: name => gl.compileShader(shaders.get(name)!),
    glCreateProgram: () => programs.add({ program: gl.createProgram(), places: [], known: new Map() }),
    glCreateShader: type => shaders.add(gl.createShader(type)!),
    glDeleteBuffers: remove(buffers, item => gl.deleteBuffer(item)),
    glDeleteFramebuffers: remove(frames, item => gl.deleteFramebuffer(item)),
    glDeleteProgram: name => {
      const item = programs.take(name)
      if (item) gl.deleteProgram(item.program)
    },
    glDeleteSamplers: remove(samplers, item => gl.deleteSampler(item)),
    glDeleteShader: name => gl.deleteShader(shaders.take(name)),
    glDeleteTextures: remove(textures, item => gl.deleteTexture(item)),
    glDeleteVertexArrays: remove(arrays, item => gl.deleteVertexArray(item)),
    glDisable: feature => gl.disable(feature),
    glDrawArrays: (mode, first, count) => gl.drawArrays(mode, first, count),
    glDrawBuffers: (count, list) => gl.drawBuffers(Array.from(new Uint32Array(heap.memory.buffer, list, count))),
    glDrawElements: (mode, count, type, offset) => gl.drawElements(mode, count, type, offset),
    glEnable: feature => gl.enable(feature),
    glEnableVertexAttribArray: index => gl.enableVertexAttribArray(index),
    glFramebufferTexture2D: (target, attachment, kind, name, level) => gl.framebufferTexture2D(target, attachment, kind, textures.get(name), level),
    glGenBuffers: generate(buffers, () => gl.createBuffer()),
    glGenFramebuffers: generate(frames, () => gl.createFramebuffer()),
    glGenSamplers: generate(samplers, () => gl.createSampler()),
    glGenTextures: generate(textures, () => gl.createTexture()),
    glGenVertexArrays: generate(arrays, () => gl.createVertexArray()),
    glGenerateMipmap: target => gl.generateMipmap(target),
    glGetActiveUniform: (name, index, size, length, count, type, out) => {
      const info = gl.getActiveUniform(program(name), index)
      if (!info) return
      view().setInt32(count, info.size, true)
      view().setUint32(type, info.type, true)
      writeText(info.name, size, length, out)
    },
    // The attached shaders stay known until the program is gone. See glDeleteShader.
    glGetAttachedShaders: (name, most, count, out) => {
      const list = (gl.getAttachedShaders(program(name)) ?? []).slice(0, most)
      if (count) view().setInt32(count, list.length, true)
      list.forEach((shader, i) => view().setUint32(out + 4 * i, shaders.of(shader) || shaders.add(shader), true))
    },
    glGetIntegerv: (name, out) => {
      const value: unknown = gl.getParameter(name)
      view().setInt32(out, name === gl.TEXTURE_BINDING_2D ? textures.of(value as WebGLTexture | null) : Number(value), true)
    },
    glGetProgramInfoLog: (name, size, length, out) => writeText(gl.getProgramInfoLog(program(name)) ?? '', size, length, out),
    glGetProgramiv: (name, what, out) => {
      const waits = parallel && what === completion
      const value: unknown = what === completion && !waits ? true : gl.getProgramParameter(program(name), what)
      view().setInt32(out, Number(value), true)
    },
    glGetShaderInfoLog: (name, size, length, out) => writeText(gl.getShaderInfoLog(shaders.get(name)!) ?? '', size, length, out),
    glGetShaderiv: (name, what, out) => view().setInt32(out, Number(gl.getShaderParameter(shaders.get(name)!, what)), true),
    glGetString: name => {
      let at = strings.get(name)
      if (at === undefined) {
        const value = encoder.encode(name === gl.VERSION ? 'OpenGL ES 3.0\0' : name === extensions ? `${known}\0` : name === gl.RENDERER ? `${renderer()}\0` : 'WebGL\0')
        at = heap.alloc(value.length)
        bytes(at, value.length).set(value)
        strings.set(name, at)
      }
      return at
    },
    glGetUniformBlockIndex: (name, at) => gl.getUniformBlockIndex(program(name), readText(heap, at)),
    glGetUniformLocation: (name, at) => {
      const item = programs.get(name)!, key = readText(heap, at)
      let known = item.known.get(key)
      if (known === undefined) {
        const location = gl.getUniformLocation(item.program, key)
        known = location ? item.places.push(location) - 1 : -1
        item.known.set(key, known)
      }
      return known
    },
    glInvalidateFramebuffer: (target, count, list) => gl.invalidateFramebuffer(target, Array.from(new Uint32Array(heap.memory.buffer, list, count))),
    glLineWidth: width => gl.lineWidth(width),
    glLinkProgram: name => gl.linkProgram(program(name)),
    glPixelStorei: (name, value) => gl.pixelStorei(name, value),
    glReadPixels: (x, y, w, h, format, type, out) => gl.readPixels(x, y, w, h, format, type, bytes(out, 4 * w * h)),
    glSamplerParameteri: (name, what, value) => gl.samplerParameteri(samplers.get(name)!, what, value),
    glShaderSource: (name, count, list, lengths) => {
      let source = ''
      for (let i = 0; i < count; ++i)
        source += readText(heap, view().getUint32(list + 4 * i, true), lengths ? view().getInt32(lengths + 4 * i, true) : -1)
      gl.shaderSource(shaders.get(name)!, source)
    },
    glTexImage2D: (target, level, inside, w, h, border, format, type, data) =>
      gl.texImage2D(target, level, inside, w, h, border, format, type, pixels(data, w * h, format, type)),
    glTexImage3D: (target, level, inside, w, h, d, border, format, type, data) =>
      gl.texImage3D(target, level, inside, w, h, d, border, format, type, pixels(data, w * h * d, format, type)),
    glTexParameteri: (target, name, value) => gl.texParameteri(target, name, value),
    glTexStorage2D: (target, levels, format, w, h) => gl.texStorage2D(target, levels, format, w, h),
    glTexStorage3D: (target, levels, format, w, h, d) => gl.texStorage3D(target, levels, format, w, h, d),
    glTexSubImage2D: (target, level, x, y, w, h, format, type, data) =>
      gl.texSubImage2D(target, level, x, y, w, h, format, type, pixels(data, w * h, format, type)),
    glTexSubImage3D: (target, level, x, y, z, w, h, d, format, type, data) =>
      gl.texSubImage3D(target, level, x, y, z, w, h, d, format, type, pixels(data, w * h * d, format, type)),
    glUniform1f: (location, a) => gl.uniform1f(place(location), a),
    glUniform1i: (location, a) => gl.uniform1i(place(location), a),
    glUniform2f: (location, a, b) => gl.uniform2f(place(location), a, b),
    glUniform2i: (location, a, b) => gl.uniform2i(place(location), a, b),
    glUniform4f: (location, a, b, c, d) => gl.uniform4f(place(location), a, b, c, d),
    glUniform4fv: (location, count, data) => gl.uniform4fv(place(location), floats(data, 4 * count)),
    glUniformMatrix3x4fv: (location, count, turned, data) => gl.uniformMatrix3x4fv(place(location), !!turned, floats(data, 12 * count)),
    glUniformMatrix4fv: (location, count, turned, data) => gl.uniformMatrix4fv(place(location), !!turned, floats(data, 16 * count)),
    glUniformBlockBinding: (name, index, binding) => gl.uniformBlockBinding(program(name), index, binding),
    glUseProgram: name => {
      current = programs.get(name)
      gl.useProgram(current?.program ?? null)
    },
    glVertexAttrib4fv: (index, data) => gl.vertexAttrib4fv(index, floats(data, 4)),
    glVertexAttribIPointer: (index, size, type, stride, offset) => gl.vertexAttribIPointer(index, size, type, stride, offset),
    glVertexAttribPointer: (index, size, type, normalized, stride, offset) => gl.vertexAttribPointer(index, size, type, !!normalized, stride, offset),
    glViewport: (x, y, w, h) => gl.viewport(x, y, w, h),
  }
}
