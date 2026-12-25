// The WebAssembly module of the renderer and its memory.
import { openGL, readText, type Heap } from './gl.ts'
import { wasi } from './wasi.ts'

export interface Pixels { width: number, height: number, data: Uint8Array | Uint8ClampedArray }

interface Exports {
  memory: WebAssembly.Memory
  _initialize(): void
  md_web_alloc(size: number): number
  md_web_free(memory: number): void
  md_web_original_shaders(bytes: number, length: number): number
  md_web_create(seed: number, profile: number): number
  md_web_destroy(web: number): void
  md_web_mode(mode: number): void
  md_web_reference(web: number, width: number, height: number, fps: number): void
  md_web_image(web: number, name: number, length: number): void
  md_web_load(web: number, bytes: number, length: number, again: number): number
  md_web_ready(web: number): number
  md_web_show(web: number, blend: number): number
  md_web_log(web: number): number
  md_web_limit(web: number, on: number): void
  md_web_render(web: number, stereo: number, width: number, height: number, rate: number, now: number, effectRate: number): number
  md_web_repeat(web: number): number
  md_web_step(web: number, stereo: number, width: number, height: number, rate: number, now: number): number
  md_web_feedback(web: number, rgba: number, width: number, height: number): number
  md_web_title(web: number, rgba: number, width: number, height: number, seconds: number): void
}

const encoder = new TextEncoder()

/// One copy of the module for one canvas: the renderer keeps the names of its OpenGL objects in it.
export class Module implements Heap {
  readonly calls: Exports
  /// Gives the pixels of an image, or null when they are not here yet.
  image: (name: string) => Pixels | null = () => null

  private constructor(calls: Exports) { this.calls = calls }

  get memory(): WebAssembly.Memory { return this.calls.memory }
  alloc(size: number): number { return this.calls.md_web_alloc(size) }

  static async open(code: WebAssembly.Module, gl: WebGL2RenderingContext): Promise<Module> {
    let module: Module | undefined
    const heap: Heap = {
      get memory() { return module!.memory },
      alloc: size => module!.alloc(size),
    }
    const instance = await WebAssembly.instantiate(code, {
      wasi_snapshot_preview1: wasi(() => heap.memory),
      env: {
        ...openGL(gl, heap),
        md_host_fail: (at: number, length: number) => { throw new Error(readText(heap, at, length)) },
        md_host_image: (at: number, length: number, width: number, height: number) => {
          const image = module!.image(readText(heap, at, length))
          if (!image) return 0
          const pixels = module!.put(image.data)
          const view = new DataView(heap.memory.buffer)
          view.setInt32(width, image.width, true)
          view.setInt32(height, image.height, true)
          return pixels
        },
      },
    })
    module = new Module(instance.exports as unknown as Exports)
    module.calls._initialize()
    return module
  }

  /// Copies bytes into the memory of the module. The caller releases them.
  put(data: ArrayBufferView): number {
    const at = this.alloc(data.byteLength)
    if (!at) throw new Error('The renderer has no memory left')
    new Uint8Array(this.memory.buffer).set(new Uint8Array(data.buffer, data.byteOffset, data.byteLength), at)
    return at
  }

  /// Lends bytes to a call.
  with<Result>(data: ArrayBufferView | string, call: (at: number, length: number) => Result): Result {
    const bytes = typeof data === 'string' ? encoder.encode(data) : data
    const at = this.put(bytes)
    try { return call(at, bytes.byteLength) } finally { this.calls.md_web_free(at) }
  }

  text(at: number): string { return readText(this, at) }
}
