// Presets that were made ready before: `scripts/preset-cache.sh` puts them on a server, and `PresetCatalog.swift` describes the list.

/// The versions of `Sources/MilkDropKit/CacheVersion.swift`. A set for another renderer has other shaders.
const format = 1, renderer = 6

/// The number of a chunk, the first byte in it and the length.
type Place = [number, number, number]
interface Row { name: string, category: number, error?: string, defects?: string[], picture?: Place, measure?: number[], gles?: Place, id?: string }
interface Catalog { format: number, renderer: number, categories: string[], chunks: string[], presets: Row[] }
interface Index { format: number, latest: Record<string, string>, datasets: { id: string, catalogs?: Record<string, string> }[] }

export interface CachedPreset {
  readonly name: string
  readonly category: string
  /// What is wrong with its file: `code`, `shader`, `image`, `blank`. Most lists leave these presets out.
  readonly defects: readonly string[]
  /// Whether it flashes less than the rules for photosensitive epilepsy allow, on a test track. null: nobody measured it.
  readonly isSafe: boolean | null
}

const unpack = async (stream: ReadableStream<Uint8Array<ArrayBuffer>>, kind: CompressionFormat): Promise<ArrayBuffer> =>
  new Response(stream.pipeThrough(new DecompressionStream(kind))).arrayBuffer()

/// The Cream of the Crop collection and the presets of the apps, about 10,000. The shaders are already translated, those of the original's
/// compiler among them, so `Renderer.useOriginalShaders` is not needed for them. A preset is one small request.
export class PresetCache {
  static readonly address = 'https://musicsync-cache.cfb.wtf/milkdrop/'
  readonly presets: readonly CachedPreset[]
  private readonly base: URL
  private readonly chunks: readonly string[]
  private readonly rows: ReadonlyMap<CachedPreset, Row>

  private constructor(base: URL, catalog: Catalog) {
    this.base = base
    this.chunks = catalog.chunks
    this.rows = new Map(catalog.presets.filter(row => row.error === undefined && row.gles).map(row => [{
      name: row.name,
      category: catalog.categories[row.category] ?? '',
      defects: row.defects ?? [],
      isSafe: row.measure ? row.measure[6] === 1 : null,
    }, row]))
    this.presets = [...this.rows.keys()]
  }

  /// null: the server has no presets for this version of the library.
  static async open(address: string | URL = PresetCache.address): Promise<PresetCache | null> {
    const base = new URL(address, globalThis.location?.href)
    if (!base.pathname.endsWith('/')) base.pathname += '/'
    const get = async (path: string): Promise<Response> => {
      const answer = await fetch(new URL(path, base))
      if (!answer.ok) throw new Error(`Cannot load the presets: ${answer.status} ${answer.url}`)
      return answer
    }
    const index = await (await get('index.json')).json() as Index
    const path = index.format === format ? index.datasets.find(set => set.id === index.latest[renderer])?.catalogs?.gles : undefined
    if (path === undefined) return null
    const list = new TextDecoder().decode(await unpack((await get(path)).body!, 'gzip'))
    const catalog = JSON.parse(list) as Catalog
    return catalog.format === format && catalog.renderer === renderer ? new PresetCache(base, catalog) : null
  }

  private async read([chunk, start, length]: Place): Promise<Blob> {
    const answer = await fetch(new URL(`chunks/${this.chunks[chunk]}.bin`, this.base), { headers: { Range: `bytes=${start}-${start + length - 1}` } })
    if (!answer.ok) throw new Error(`Cannot load a preset: ${answer.status} ${answer.url}`)
    const data = await answer.blob()
    // A server may ignore the range and send all of it.
    const part = answer.status === 206 ? data : data.slice(start, start + length)
    if (part.size !== length) throw new Error(`Cannot load a preset: ${answer.url} is not complete`)
    return part
  }

  private row(preset: CachedPreset): Row {
    const row = this.rows.get(preset)
    if (!row) throw new Error(`${preset.name} is not from this cache`)
    return row
  }

  /// The preset with the same content as a `.milk` file, whatever its name. null: the cache does not have it, or the page is not
  /// served over HTTPS, where the browser gives no hash.
  async find(file: Blob | BufferSource): Promise<CachedPreset | null> {
    if (!globalThis.crypto?.subtle) return null
    const hash = new Uint8Array(await crypto.subtle.digest('SHA-256', file instanceof Blob ? await file.arrayBuffer() : file))
    const id = Array.from(hash.subarray(0, 8), byte => byte.toString(16).padStart(2, '0')).join('')
    return this.presets.find(preset => this.rows.get(preset)!.id === id) ?? null
  }

  /// The bytes for `Renderer.loadPreset`.
  async load(preset: CachedPreset): Promise<Uint8Array> {
    return new Uint8Array(await unpack((await this.read(this.row(preset).gles!)).stream(), 'deflate-raw'))
  }

  /// A picture of 384 × 216, a JPEG file. null: there is none.
  async picture(preset: CachedPreset): Promise<Blob | null> {
    const { picture } = this.row(preset)
    return picture ? (await this.read(picture)).slice(0, picture[2], 'image/jpeg') : null
  }
}
