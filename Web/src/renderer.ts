// The API of the library: one renderer on one canvas.
import { SteadyClock } from './pace.ts'
import { AudioInput } from './audio.ts'
import { type ImageSource, Images } from './images.ts'
import { Module, type Pixels } from './module.ts'
import { titlePicture } from './title.ts'

export type Profile = 'original' | 'exact' | 'performance'
const profiles: Record<Profile, number> = { performance: 0, original: 1, exact: 2 }

/// The engine whose pictures the presets give.
export type Mode = 'milkdrop' | 'projectm' | 'butterchurn'
const modes: Record<Mode, number> = { milkdrop: 0, projectm: 1, butterchurn: 2 }

export interface Options {
  /// The size of the picture in pixels. Without it, that of the canvas.
  width?: number
  height?: number
  /// The module: its address, its bytes or its compiled code. Without it, `milkdrop.wasm` next to this script.
  module?: string | URL | Response | BufferSource | WebAssembly.Module
  /// The folder with the images that presets use, or null for none. Without it, `textures/` next to this script.
  images?: string | URL | null
  /// - `original`, without this option: the calculations of the original, with the functions of this graphics card.
  /// - `exact`: also the functions and the filters of the original's card. Every pixel is the same, but it is slow.
  /// - `performance`: for weak devices. The compiler may change the order of the calculations. Few presets look different after a time.
  profile?: Profile
  /// - `milkdrop`, without this option: MilkDrop 2.25c.
  /// - `projectm`: projectM 4.1.8, for presets made with it.
  /// - `butterchurn`: butterchurn 2.6.7 with the presets that its converter makes.
  /// The profiles have no effect on the pictures of the last two.
  mode?: Mode
  /// Repeats the random values of the presets.
  seed?: number
  /// Steps of the effects in a second. 0: one for each picture, as MilkDrop does. 60 looks the same on a display of any speed.
  effectRate?: number
  /// Dims flashes that are not safe for people with photosensitive epilepsy.
  limitFlashes?: boolean
}

export interface Shown {
  /// false: a shader of the preset did not compile, and a plain one takes its place.
  complete: boolean
  /// What the compiler of the browser said.
  log: string
}

/// Raw samples in place of a connected source: the last 2048 of each side, from -1 to 1.
export interface Samples { left: Float32Array, right: Float32Array, rate?: number }

/// What `render` needs from the caller.
export interface Frame {
  samples?: Samples
  /// Seconds on the clock of the effects, for pictures that do not follow the real one.
  now?: number
}

const frames = 2048

async function compile(source: Options['module']): Promise<WebAssembly.Module> {
  if (source instanceof WebAssembly.Module) return source
  if (source instanceof ArrayBuffer || ArrayBuffer.isView(source)) return WebAssembly.compile(source as BufferSource)
  const response = source instanceof Response ? source : await fetch((source as string | URL | undefined) ?? new URL('./milkdrop.wasm', import.meta.url))
  if (!response.ok) throw new Error(`Cannot load the renderer: ${response.status} ${response.url}`)
  // Some servers send another type, and the streaming compiler refuses it.
  return response.headers.get('Content-Type')?.startsWith('application/wasm')
    ? WebAssembly.compileStreaming(response)
    : WebAssembly.compile(await response.arrayBuffer())
}

/// A module with its objects on the graphics card. A lost context takes them all.
interface Live { module: Module, handle: number, stereo: number }

export class Renderer {
  readonly canvas: HTMLCanvasElement | OffscreenCanvas
  readonly gl: WebGL2RenderingContext
  /// Steps of the effects in a second. See `Options.effectRate`.
  effectRate: number
  /// For the next presets. See `Options.mode`.
  mode: Mode
  private readonly code: WebAssembly.Module
  private readonly options: Options
  private readonly images: Images
  private readonly audio = new AudioInput(frames)
  private live: Live | null = null
  private shaders: Uint8Array | null = null
  private shown: string | Uint8Array | null = null
  private flashes: boolean
  private width = 1
  private height = 1
  private loads = 0
  private readonly started = performance.now()
  private readonly clock = new SteadyClock()

  private constructor(canvas: HTMLCanvasElement | OffscreenCanvas, gl: WebGL2RenderingContext, code: WebAssembly.Module, options: Options) {
    this.canvas = canvas
    this.gl = gl
    this.code = code
    this.options = options
    this.effectRate = options.effectRate ?? 60
    this.mode = options.mode ?? 'milkdrop'
    this.flashes = options.limitFlashes ?? false
    this.images = new Images(gl, name => this.announce(name))
    this.resize(options.width ?? canvas.width, options.height ?? canvas.height)
  }

  static async create(canvas: HTMLCanvasElement | OffscreenCanvas, options: Options = {}): Promise<Renderer> {
    const gl = canvas.getContext('webgl2', {
      alpha: false, antialias: false, depth: false, stencil: false, powerPreference: 'high-performance',
    }) as WebGL2RenderingContext | null
    if (!gl) throw new Error('This browser has no WebGL 2')
    const folder = options.images === undefined ? new URL('./textures/', import.meta.url) : options.images
    const [code, list] = await Promise.all([
      compile(options.module),
      // Most presets need no images.
      Images.list(folder).catch((error: unknown) => {
        console.warn('MilkDrop has no images for its presets.', error)
        return {}
      }),
    ])
    const renderer = new Renderer(canvas, gl, code, options)
    renderer.images.add(list)
    await renderer.open()
    canvas.addEventListener('webglcontextlost', renderer.lose)
    canvas.addEventListener('webglcontextrestored', renderer.restore)
    return renderer
  }

  private async open(): Promise<void> {
    const module = await Module.open(this.code, this.gl), { calls } = module
    module.image = name => this.images.get(name)
    const handle = calls.md_web_create(this.options.seed ?? 0, profiles[this.options.profile ?? 'original'])
    this.live = { module, handle, stereo: module.alloc(8 * frames) }
    calls.md_web_limit(handle, this.flashes ? 1 : 0)
    for (const name of this.images.names) this.announce(name)
    if (this.shaders) this.useOriginalShaders(this.shaders)
  }

  private readonly lose = (event: Event): void => {
    // Without this, the browser does not give the context back.
    event.preventDefault()
    this.live = null
    ++this.loads
  }
  private readonly restore = (): void => {
    void this.open().then(() => this.shown === null ? null : this.loadPreset(this.shown)).catch((error: unknown) => console.error(error))
  }

  private announce(name: string): void {
    const { live } = this
    live?.module.with(name, (at, length) => live.module.calls.md_web_image(live.handle, at, length))
  }

  /// More images for the presets, by the name of their file or by the name that shaders use.
  addImages(images: Record<string, ImageSource>): void { this.images.add(images) }

  /// The shaders of known presets as the original's compiler made them: `original-shaders.bin`. Call it before `loadPreset`.
  useOriginalShaders(bytes: Uint8Array): void {
    this.shaders = bytes
    const { live } = this
    if (live && !live.module.calls.md_web_original_shaders(live.module.put(bytes), bytes.byteLength)) throw new Error('This is not a file of original shaders')
  }

  /// The size of the picture and of the canvas, in pixels.
  resize(width: number, height: number): void {
    this.width = Math.max(1, Math.round(width))
    this.height = Math.max(1, Math.round(height))
    if (this.canvas.width !== this.width) this.canvas.width = this.width
    if (this.canvas.height !== this.height) this.canvas.height = this.height
  }

  /// Compiles the text of a .milk file and shows it, over `blend` seconds. The last preset stays on the screen until then.
  /// Resolves to null when another preset was loaded in the meantime.
  async loadPreset(preset: string | Uint8Array, blend = 0): Promise<Shown | null> {
    const load = ++this.loads, { live } = this
    if (!live) {
      this.shown = preset
      return null
    }
    const { module, handle } = live, { calls } = module
    calls.md_web_mode(modes[this.mode])
    const start = (again: number): number => module.with(preset, (at, length) => calls.md_web_load(handle, at, length, again))
    for (let again = 0; start(again) > 0; again = 1) {
      await this.images.settle()
      if (load !== this.loads) return null
    }
    while (!calls.md_web_ready(handle)) {
      await new Promise(resolve => setTimeout(resolve, 4))
      if (load !== this.loads) return null
    }
    const status = calls.md_web_show(handle, blend), log = module.text(calls.md_web_log(handle))
    if (!status) throw new Error(`The preset has an error. ${log}`)
    this.shown = preset
    return { complete: status === 1, log }
  }

  /// Listens to a node of the Web Audio API.
  connectAudio(node: AudioNode): void { this.audio.connect(node) }
  /// Without a node: all of them.
  disconnectAudio(node?: AudioNode): void { this.audio.disconnect(node) }

  /// Draws a picture. Call it from `requestAnimationFrame`. Returns false without a preset.
  render({ samples = this.audio.read(), now = this.clock.tick((performance.now() - this.started) / 1000) }: Frame = {}): boolean {
    const { live } = this, { left, right, rate = 44100 } = samples
    if (!live) return false
    const out = new Float32Array(live.module.memory.buffer, live.stereo, 2 * frames)
    for (let i = 0; i < frames; ++i) {
      out[2 * i] = left[i + left.length - frames] ?? 0
      out[2 * i + 1] = right[i + right.length - frames] ?? 0
    }
    return live.module.calls.md_web_render(live.handle, live.stereo, this.width, this.height, rate, now, this.effectRate) !== 0
  }

  /// Draws the last picture again. A canvas can be read only in the task that drew on it.
  repeat(): boolean { return this.live !== null && this.live.module.calls.md_web_repeat(this.live.handle) !== 0 }

  /// The picture that the next frame warps, without the composite shader. Null before the first frame.
  feedback(): Pixels | null {
    const { live, width, height } = this
    if (!live) return null
    const size = 4 * width * height, { module, handle } = live, at = module.alloc(size)
    try {
      return module.calls.md_web_feedback(handle, at, width, height)
        ? { width, height, data: new Uint8ClampedArray(module.memory.buffer, at, size).slice() } : null
    } finally { module.calls.md_web_free(at) }
  }

  /// Shows a title that then melts into the effect, as MilkDrop does with the name of a song.
  showTitle(text: string, seconds = 5): void {
    const { live } = this
    if (!live) return
    const { width, height, data } = titlePicture(text, this.width, this.height)
    live.module.with(data, at => live.module.calls.md_web_title(live.handle, at, width, height, seconds))
  }

  /// See `Options.limitFlashes`.
  limitFlashes(on: boolean): void {
    this.flashes = on
    this.live?.module.calls.md_web_limit(this.live.handle, on ? 1 : 0)
  }

  destroy(): void {
    this.canvas.removeEventListener('webglcontextlost', this.lose)
    this.canvas.removeEventListener('webglcontextrestored', this.restore)
    ++this.loads
    this.audio.disconnect()
    this.live?.module.calls.md_web_destroy(this.live.handle)
    this.live = null
  }
}
