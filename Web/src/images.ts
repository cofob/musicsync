import type { Pixels } from './module.ts'

/// An address, or something that is already loaded.
export type ImageSource = string | URL | Blob | ImageBitmapSource | Pixels

const isPixels = (source: ImageSource): source is Pixels =>
  typeof source === 'object' && 'data' in source && 'width' in source && !(source instanceof ImageData)

/// The images that the shaders of presets name. Each one is loaded when the first preset wants it.
export class Images {
  private readonly gl: WebGL2RenderingContext
  private readonly announce: (name: string) => void
  private readonly sources = new Map<string, ImageSource>()
  private readonly ready = new Map<string, Pixels>()
  private readonly loading = new Map<string, Promise<void>>()

  constructor(gl: WebGL2RenderingContext, announce: (name: string) => void) {
    this.gl = gl
    this.announce = announce
  }

  /// The images of a folder with an `index.json`, which is a list of the names of its files.
  static async list(folder: string | URL | null): Promise<Record<string, ImageSource>> {
    if (folder === null) return {}
    const base = new URL(folder, globalThis.location?.href ?? import.meta.url)
    if (!base.pathname.endsWith('/')) base.pathname += '/'
    const answer = await fetch(new URL('index.json', base))
    if (!answer.ok) throw new Error(`Cannot load the list of images: ${answer.status} ${answer.url}`)
    const names = await answer.json() as string[]
    return Object.fromEntries(names.map(name => [name, new URL(encodeURIComponent(name), base)]))
  }

  add(images: Record<string, ImageSource>): void {
    for (const [name, source] of Object.entries(images)) {
      this.sources.set(name, source)
      this.ready.delete(name)
      this.announce(name)
    }
  }

  get names(): Iterable<string> { return this.sources.keys() }

  /// The pixels, once. The renderer keeps its own copy. Without them, starts to load the image.
  get(name: string): Pixels | null {
    const pixels = this.ready.get(name)
    if (pixels) return pixels
    const source = this.sources.get(name)
    if (source !== undefined && !this.loading.has(name)) {
      // An image that does not load is black, so that its presets still show.
      const load = this.decode(source).catch((error: unknown) => {
        console.warn(`Cannot load the image ${name}`, error)
        return { width: 1, height: 1, data: new Uint8Array([0, 0, 0, 255]) }
      }).then(pixels => { this.ready.set(name, pixels) }).finally(() => this.loading.delete(name))
      this.loading.set(name, load)
    }
    return null
  }

  /// Waits for the images that `get` started to load.
  async settle(): Promise<void> { await Promise.all(this.loading.values()) }

  private async decode(source: ImageSource): Promise<Pixels> {
    if (isPixels(source)) return source
    let data: ImageBitmapSource
    if (typeof source === 'string' || source instanceof URL) {
      const answer = await fetch(source)
      if (!answer.ok) throw new Error(`${answer.status} ${answer.url}`)
      data = await answer.blob()
    } else {
      data = source
    }
    const bitmap = await createImageBitmap(data, { premultiplyAlpha: 'none', colorSpaceConversion: 'none' })
    try { return this.read(bitmap) } finally { bitmap.close() }
  }

  /// The pixels of a bitmap as they are in the file. A 2D canvas would multiply them by their alpha.
  private read(bitmap: ImageBitmap): Pixels {
    const { gl } = this, { width, height } = bitmap
    const unit = gl.getParameter(gl.ACTIVE_TEXTURE) as number
    gl.activeTexture(gl.TEXTURE0)
    const bound = gl.getParameter(gl.TEXTURE_BINDING_2D) as WebGLTexture | null
    const texture = gl.createTexture(), frame = gl.createFramebuffer(), data = new Uint8Array(4 * width * height)
    gl.bindTexture(gl.TEXTURE_2D, texture)
    gl.pixelStorei(gl.UNPACK_COLORSPACE_CONVERSION_WEBGL, gl.NONE)
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA8, width, height, 0, gl.RGBA, gl.UNSIGNED_BYTE, bitmap)
    gl.bindFramebuffer(gl.FRAMEBUFFER, frame)
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, 0)
    gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, data)
    gl.bindFramebuffer(gl.FRAMEBUFFER, null)
    gl.deleteFramebuffer(frame)
    gl.bindTexture(gl.TEXTURE_2D, bound)
    gl.deleteTexture(texture)
    gl.activeTexture(unit)
    return { width, height, data }
  }
}
