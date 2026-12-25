// Gives jobs to the browsers that have its page open, and their pictures to the callers.
//
//   node Web/test/server.mjs [PORT]        then open http://localhost:PORT/?workers=4 in a browser
//   POST /draw {preset, out, frames, width, height, profile, original}   answers when the frames are in the folder `out`, as FRAME.rgba
//   GET /next-report                   answers when a browser ends the checks of http://localhost:PORT/test/api.html
//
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
</script>`

const waiting = [], idle = [], running = new Map()
let count = 0, report = null

const body = async request => {
  const parts = []
  for await (const part of request) parts.push(part)
  return Buffer.concat(parts)
}
function next() {
  while (waiting.length && idle.length) {
    const job = waiting.shift(), worker = idle.shift()
    if (worker.destroyed) { waiting.unshift(job); continue }
    running.set(job.id, job)
    worker.writeHead(200, { 'Content-Type': 'application/json' }).end(JSON.stringify({ ...job.input, id: job.id }))
  }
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
    if (path === '/demo') return response.writeHead(301, { Location: '/demo/' }).end()
    if (path === '/demo/') return await file(response, join(root, 'demo/index.html'))
    if (/^\/(?:dist|test|demo)\//.test(path)) return await file(response, join(root, normalize(path)))
    if (path === '/job') {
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
      const text = (await readFile(input.preset)).toString('base64')
      waiting.push({ id: ++count, input: { width: 256, height: 192, profile: 'original', original: true, ...input, preset: text }, out: input.out, response })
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
