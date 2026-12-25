// Gives jobs to the browsers that have its page open, and their pictures to the callers.
//
//   node Web/test/server.mjs [PORT]        then open http://localhost:PORT/?workers=4 in a browser
//   POST /draw {preset, out, frames, width, height, profile, mode, original}   answers when the frames are in the folder `out`, as FRAME.rgba
//        previous, lead, blend         start with the preset `previous`. `preset` replaces it at frame `lead`, over `blend` seconds
//        next, gap                     one more change, `gap` frames later
//                                      The mode `butterchurn-reference` needs http://localhost:PORT/?workers=4&reference
//   GET /next-report                   answers when a browser ends the checks of http://localhost:PORT/test/api.html
//
// CACHE is a folder with index.json, datasets/ and chunks/ as the preset cache has them, for the check of `PresetCache`.
// AUDIO and IMAGES are the 8-bit test sound and the folder of images. BUTTERCHURN_PRESET is a preset of butterchurn-presets.
import { createServer } from 'node:http'
import { readFile, readdir, writeFile, mkdir } from 'node:fs/promises'
import { extname, join, normalize } from 'node:path'
import { fileURLToPath } from 'node:url'

const root = fileURLToPath(new URL('..', import.meta.url)), port = Number(process.argv[2] ?? 8911)
const { AUDIO, IMAGES = join(root, 'dist/textures') } = process.env
const types = { '.html': 'text/html', '.js': 'text/javascript', '.wasm': 'application/wasm', '.json': 'application/json', '.png': 'image/png', '.jpg': 'image/jpeg', '.milk': 'text/plain' }
const page = `<!doctype html><meta charset="utf-8"><title>Renderer test</title><script type="module">
for (let i = 0; i < Number(new URLSearchParams(location.search).get('workers') ?? 1); ++i) new Worker('/test/worker.js', { type: 'module' })
if (new URLSearchParams(location.search).has('reference')) document.body.append(Object.assign(document.createElement('iframe'), { src: '/test/butterchurn.html' }))
</script>`

const reference = 'butterchurn-reference'
const waiting = [], idle = [], running = new Map()
let count = 0, report = null

const body = async request => {
  const parts = []
  for await (const part of request) parts.push(part)
  return Buffer.concat(parts)
}
function next() {
  for (let i = 0; i < idle.length;) {
    // One page draws with butterchurn, the others with this library.
    const worker = idle[i], at = worker.destroyed ? -1 : waiting.findIndex(job => (job.input.mode === reference) === worker.isReference)
    if (at < 0 && !worker.destroyed) { ++i; continue }
    idle.splice(i, 1)
    if (at < 0) continue
    const [job] = waiting.splice(at, 1)
    running.set(job.id, job)
    worker.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify({ ...job.input, id: job.id }))
  }
}
/// A part of a file, as `Range: bytes=FIRST-LAST` asks for.
async function part(response, path, range) {
  const [, first, last] = /^bytes=(\d+)-(\d+)$/.exec(range).map(Number)
  const data = (await readFile(path)).subarray(first, last + 1)
  response.writeHead(206, { 'Content-Range': `bytes ${first}-${first + data.length - 1}/*`, 'Cache-Control': 'no-store' }).end(data)
}
async function file(response, path) {
  try {
    const data = await readFile(path)
    response.writeHead(200, { 'Content-Type': types[extname(path)] ?? 'application/octet-stream', 'Cache-Control': 'no-store' }).end(data)
  } catch { response.writeHead(404).end() }
}

createServer(async (request, response) => {
  const url = new URL(request.url, 'http://localhost'), path = decodeURIComponent(url.pathname)
  const job = running.get(Number(url.searchParams.get('id')))
  try {
    if (path === '/') return response.writeHead(200, { 'Content-Type': 'text/html' }).end(page)
    if (path === '/audio') return await file(response, AUDIO)
    if (path === '/original-shaders') return await file(response, join(root, 'dist/original-shaders.bin'))
    if (path === '/images/index.json') {
      const names = (await readdir(IMAGES)).filter(name => /\.(png|jpe?g|bmp)$/i.test(name)).sort()
      return response.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify(names))
    }
    if (path.startsWith('/images/')) return await file(response, join(IMAGES, normalize(path.slice(8))))
    if (path.startsWith('/reference/')) return await file(response, join(root, '../Tests/MilkDropParityTests/Reference', normalize(path.slice(11))))
    if (path.startsWith('/cache/') && process.env.CACHE) {
      const at = join(process.env.CACHE, normalize(path.slice(7)))
      return request.headers.range ? await part(response, at, request.headers.range) : await file(response, at)
    }
    if (path === '/demo') return response.writeHead(301, { Location: '/demo/' }).end()
    if (path === '/demo/') return await file(response, join(root, 'demo/index.html'))
    if (/^\/(?:dist|test|demo)\//.test(path)) return await file(response, join(root, normalize(path)))
    if (path === '/job') {
      response.isReference = url.searchParams.get('mode') === reference
      idle.push(response)
      setTimeout(() => {
        const at = idle.indexOf(response)
        if (at >= 0) { idle.splice(at, 1); response.writeHead(204).end() }
      }, 20000)
      return next()
    }
    if (path === '/draw') {
      const input = JSON.parse(await body(request))
      await mkdir(input.out, { recursive: true })
      const texts = {}
      for (const name of ['preset', 'previous', 'next']) if (input[name]) texts[name] = (await readFile(input[name])).toString('base64')
      waiting.push({ id: ++count, input: { width: 256, height: 192, profile: 'original', original: true, ...input, ...texts }, out: input.out, response })
      return next()
    }
    if (path === '/frame' && job) {
      await writeFile(join(job.out, `${Number(url.searchParams.get('frame'))}.rgba`), await body(request))
      return response.writeHead(204).end()
    }
    if (path === '/done' && job) {
      running.delete(job.id)
      job.response.writeHead(200, { 'Content-Type': 'application/json' }).end(await body(request))
      return response.writeHead(204).end()
    }
    if (path === '/butterchurn-preset') return await file(response, process.env.BUTTERCHURN_PRESET)
    if (path === '/report') { report?.(await body(request)); return response.writeHead(204).end() }
    if (path === '/next-report') return new Promise(resolve => { report = resolve }).then(text => response.end(text))
    if (path === '/problem') { console.error((await body(request)).toString()); return response.writeHead(204).end() }
    response.writeHead(404).end()
  } catch (error) { console.error(error); response.destroy() }
}).listen(port, () => console.log(`http://localhost:${port}/`))
