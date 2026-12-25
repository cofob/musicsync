// Draws the pictures of one job after another, as Renderer/Tests/CorpusGLES.cpp does on other systems.
import { Module } from '/dist/module.js'
import { Images } from '/dist/images.js'

const samples = 1024, hop = 735
let code, audio, shaders, names
const bytes = async path => {
  const answer = await fetch(path)
  if (!answer.ok) throw new Error(`${answer.status} ${path}`)
  return new Uint8Array(await answer.arrayBuffer())
}

/// Names the call that makes an error. This is slow.
function checked(gl) {
  return new Proxy(gl, {
    get(_, name) {
      const value = gl[name]
      if (typeof value !== 'function') return value
      return (...values) => {
        const result = value.apply(gl, values), error = gl.getError()
        if (error) throw new Error(`${name}(${values.map(v => ArrayBuffer.isView(v) ? `${v.constructor.name} ${v.length}` : String(v)).join(', ')}): ${error}`)
        return result
      }
    },
  })
}

async function draw(job) {
  const canvas = new OffscreenCanvas(job.width, job.height)
  const gl = canvas.getContext('webgl2', { alpha: false, antialias: false, depth: false, stencil: false, powerPreference: 'high-performance' })
  if (!gl) throw new Error('No WebGL 2')
  try {
    const module = await Module.open(code, job.check ? checked(gl) : gl), { calls } = module
    const web = calls.md_web_create(job.seed ?? 1, { performance: 0, original: 1, exact: 2 }[job.profile])
    calls.md_web_mode({ projectm: 1, butterchurn: 2 }[job.mode] ?? 0)
    const images = new Images(gl, name => module.with(name, (at, length) => calls.md_web_image(web, at, length)))
    images.add(names)
    module.image = name => images.get(name)
    if (job.original) calls.md_web_original_shaders(module.put(shaders), shaders.length)
    calls.md_web_reference(web, job.width, job.height, 60)
    calls.md_web_limit(web, 0)
    const show = async (text, blend) => {
      const preset = Uint8Array.from(atob(text), c => c.charCodeAt(0))
      const load = again => module.with(preset, (at, length) => calls.md_web_load(web, at, length, again))
      for (let again = 0; load(again) > 0; again = 1) await images.settle()
      const status = calls.md_web_show(web, blend), log = module.text(calls.md_web_log(web))
      if (!status) throw new Error(`Cannot show the preset. ${log}`)
      return { status, log }
    }
    const started = performance.now(), { status, log } = await show(job.previous ?? job.preset, 0), loaded = performance.now() - started
    const last = Math.max(...job.frames), window = new Uint8Array(samples).fill(128)
    const stereo = module.alloc(8 * samples), pixels = new Uint8Array(4 * job.width * job.height)
    let spent = 0, since = 0
    // Waits for the graphics card.
    const settle = () => gl.readPixels(0, 0, 1, 1, gl.RGBA, gl.UNSIGNED_BYTE, new Uint8Array(4))
    for (let frame = 0; frame < last; ++frame) {
      // `preset` replaces `previous`, and `next` replaces `preset`.
      if (job.previous && frame === job.lead) await show(job.preset, job.blend)
      if (job.next && frame === job.lead + job.gap) await show(job.next, job.blend)
      window.copyWithin(0, hop)
      window.set(audio.subarray(frame * hop, (frame + 1) * hop), samples - hop)
      const out = new Float32Array(module.memory.buffer, stereo, 2 * samples)
      for (let i = 0; i < samples; ++i) out[2 * i] = out[2 * i + 1] = (window[i] - 128) / 128
      const start = performance.now()
      if (!calls.md_web_step(web, stereo, job.width, job.height, 44100, frame / 60)) throw new Error('No picture')
      spent += performance.now() - start
      if (frame === 9) { settle(); since = performance.now() }
      if (frame === last - 1 && frame > 9) { settle(); since = (performance.now() - since) / (frame - 9) }
      if (!job.frames.includes(frame + 1)) continue
      gl.readPixels(0, 0, job.width, job.height, gl.RGBA, gl.UNSIGNED_BYTE, pixels)
      const error = gl.getError()
      if (error) throw new Error(`WebGL error ${error}`)
      // The first row of WebGL is the bottom one.
      const row = 4 * job.width, rows = new Uint8Array(pixels.length)
      for (let y = 0; y < job.height; ++y) rows.set(pixels.subarray(y * row, (y + 1) * row), (job.height - 1 - y) * row)
      const answer = await fetch(`/frame?id=${job.id}&frame=${frame + 1}`, { method: 'POST', body: rows })
      if (!answer.ok) throw new Error('The server refused a frame')
    }
    return { status, log, loaded, submit: spent / last, frame: since }
  } finally {
    gl.getExtension('WEBGL_lose_context')?.loseContext()
  }
}

async function run() {
  code = await WebAssembly.compile(await bytes('/dist/milkdrop.wasm'))
  ;[audio, shaders] = await Promise.all([bytes('/audio'), bytes('/original-shaders')])
  names = await (await fetch('/images/index.json')).json()
  names = Object.fromEntries(names.map(name => [name, `/images/${encodeURIComponent(name)}`]))
  for (;;) {
    const answer = await fetch('/job')
    if (answer.status === 204) continue
    const job = await answer.json()
    let result
    try { result = await draw(job) } catch (error) { result = { error: String(error?.stack ?? error) } }
    await fetch(`/done?id=${job.id}`, { method: 'POST', body: JSON.stringify(result) })
  }
}
run().catch(error => fetch('/problem', { method: 'POST', body: String(error?.stack ?? error) }))
