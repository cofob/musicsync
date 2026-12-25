// The interface of butterchurn 2.6.7 on this renderer. Projects with butterchurn need one other import:
//
//   import butterchurn from '@cofob2/milkdrop/butterchurn'
//
// It takes the presets of `butterchurn-presets` and the texts of .milk files. The renderer loads in the background, so the first
// pictures come a moment after `createVisualizer`; calls before that wait for it.
import { type ButterchurnPreset, isButterchurnPreset, toMilk } from './convert/preset.ts'
import type { ImageSource } from './images.ts'
import type { Pixels } from './module.ts'
import { type Options, Renderer } from './renderer.ts'

export type { ButterchurnPreset }

/// The pictures are those of butterchurn. `mode: 'milkdrop'` gives those of MilkDrop.
export interface VisualizerOptions extends Options {
  // The renderer draws in the size of the canvas and has the mesh of MilkDrop, so it does not use these.
  meshWidth?: number
  meshHeight?: number
  pixelRatio?: number
  textureRatio?: number
  outputFXAA?: boolean
}

export interface RenderOptions {
  /// 1024 samples from an AnalyserNode in place of the connected source.
  audioLevels?: { timeByteArray: Uint8Array, timeByteArrayL: Uint8Array, timeByteArrayR: Uint8Array }
  /// Seconds since the last picture in place of the real time.
  elapsedTime?: number
}

export interface ExtraImage { data: string, width: number, height: number }

const samples = (bytes: Uint8Array): Float32Array => Float32Array.from(bytes, value => (value - 128) / 128)

function toDataURL(picture: Pixels): string {
  const canvas = document.createElement('canvas')
  canvas.width = picture.width
  canvas.height = picture.height
  const image = new ImageData(picture.width, picture.height)
  image.data.set(picture.data)
  canvas.getContext('2d')!.putImageData(image, 0, 0)
  return canvas.toDataURL()
}

/// What butterchurn shows before the first preset: a wave. A blend to the first preset starts from it.
export const blankPreset: ButterchurnPreset = {
  baseVals: {
    gammaadj: 1.25, wave_mode: 0, wave_r: 0.5, wave_g: 0.5, wave_b: 0.5, wave_a: 1, wave_mystery: -0.2, wave_brighten: 0, wrap: 0, echo_zoom: 1,
    decay: 0.9, warp: 0.01, ib_r: 0.5, ib_g: 0.5, ib_b: 0.5, ib_size: 0, ob_r: 0.5, ob_g: 0.5, ob_b: 0.5, ob_size: 0, mv_r: 0.5, mv_g: 0.5, mv_b: 0.5,
    mv_a: 0, mv_l: 0,
  },
  frame_eqs_eel: 'zoom = 1.01 + (0.02 * treb_att);\nwarp = 0.15 + (0.25 * bass_att);',
  pixel_eqs_eel: 'warp = warp + (0.15 * rad);',
  warp: 'shader_body {\nret = texture2D(sampler_main, uv).rgb;\nret -= 0.004;\n}\n',
  comp: 'shader_body {\nret = texture2D(sampler_main, uv).rgb;\nret *= hue_shader;\n}\n',
}

export class Visualizer {
  /// Resolves when the renderer is here. It is not in butterchurn.
  readonly ready: Promise<Renderer>
  private renderer: Renderer | null = null
  private readonly canvas: HTMLCanvasElement
  private clock = 0
  private before = performance.now()

  constructor(_context: BaseAudioContext | null, canvas: HTMLCanvasElement, options: VisualizerOptions = {}) {
    this.canvas = canvas
    this.ready = Renderer.create(canvas, { mode: 'butterchurn', ...options }).then(async renderer => {
      if (renderer.mode === 'butterchurn') await renderer.loadPreset(toMilk(blankPreset, true))
      return this.renderer = renderer
    })
    this.ready.catch((error: unknown) => console.error(error))
  }

  /// Now, or when the renderer is here.
  private call(use: (renderer: Renderer) => void): void {
    if (this.renderer) use(this.renderer)
    else void this.ready.then(use, () => {})
  }

  connectAudio(node: AudioNode): void { this.call(renderer => renderer.connectAudio(node)) }
  disconnectAudio(node: AudioNode): void { this.call(renderer => renderer.disconnectAudio(node)) }

  /// A preset that has an error leaves the last one on the screen. The promise tells when the preset shows, or why it does not.
  loadPreset(preset: ButterchurnPreset | string, blendTime = 0): Promise<void> {
    const shown = this.ready.then(async renderer => {
      const text = isButterchurnPreset(preset) ? toMilk(preset, renderer.mode === 'butterchurn') : preset
      const result = await renderer.loadPreset(text, blendTime)
      if (result && !result.complete) console.warn('A shader of this preset does not compile.', result.log)
    })
    shown.catch((error: unknown) => console.error(error))
    return shown
  }

  loadExtraImages(images: Record<string, ExtraImage>): void {
    const list: Record<string, ImageSource> = {}
    for (const [name, image] of Object.entries(images)) list[name] = image.data
    this.call(renderer => renderer.addImages(list))
  }

  setRendererSize(width: number, height: number, _options?: VisualizerOptions): void { this.call(renderer => renderer.resize(width, height)) }
  /// The mesh has always the size of MilkDrop's.
  setInternalMeshSize(_width: number, _height: number): void {}
  /// The pictures come without smoothing, as those of MilkDrop.
  setOutputAA(_on: boolean): void {}

  render({ audioLevels, elapsedTime }: RenderOptions = {}): void {
    const now = performance.now()
    this.clock += elapsedTime ?? (now - this.before) / 1000
    this.before = now
    this.renderer?.render(audioLevels
      ? { now: this.clock, samples: { left: samples(audioLevels.timeByteArrayL), right: samples(audioLevels.timeByteArrayR) } }
      : { now: this.clock })
  }

  launchSongTitleAnim(text: string): void { this.call(renderer => renderer.showTitle(text, 1.7)) }

  toDataURL(): string {
    this.renderer?.repeat()
    return this.canvas.toDataURL()
  }
  /// The picture that the next frame warps.
  warpBufferToDataURL(): string {
    const picture = this.renderer?.feedback()
    return picture ? toDataURL(picture) : 'data:,'
  }
}

export default class Butterchurn {
  static createVisualizer(context: BaseAudioContext | null, canvas: HTMLCanvasElement, options?: VisualizerOptions): Visualizer {
    return new Visualizer(context, canvas, options)
  }
}

/// As `butterchurn/lib/isSupported.min.js`.
export function isSupported(): boolean {
  return typeof WebAssembly === 'object' && !!document.createElement('canvas').getContext('webgl2')
}
