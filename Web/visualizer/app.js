// https://visualizer.cfb.wtf: the standalone visualizer of the apps as a page. The README of the library describes the address.
import './style.css'
import { createDialogController, initDesignSystem } from '@cofob2/design-system-css'
import { PresetCache, Renderer } from '../dist/index.js'
import { playBeat } from '../demo/beat.js'
import { Browser } from './browser.js'
import { Listener } from './listener.js'
import { ru, say, translate } from './words.js'

const at = id => document.getElementById(id)
translate(document)
const toasts = initDesignSystem().getToastController()
const tell = (title, error, tone = 'danger') => {
  if (error instanceof Error) console.error(error)
  toasts.toast({ title, ...(error ? { description: String(error.message ?? error).slice(0, 200), tone } : {}) })
}
const wait = text => {
  at('wait').hidden = text === null
  at('spinner').hidden = text !== say('loading')
  at('retry').hidden = text === say('loading')
  at('status').textContent = text ?? ''
}
wait(say('loading'))

// ---- Settings. They stay on this computer.

const asked = new URLSearchParams(location.search), linked = ['hash', 'url', 'name'].some(key => asked.has(key))
const settings = {
  // The apps follow Reduce Motion of the system for the two about flashes. Here people come from links and do not know what waits for them.
  change: 'timer', seconds: 20, order: 'random', blend: 2.7, flashing: true, limit: true, mode: 'milkdrop', profile: 'original', quality: 1, rate: 60, builtIn: true, broken: false, rotate: false, stars: [],
}
try { Object.assign(settings, JSON.parse(localStorage.getItem('visualizer') ?? '{}')) } catch { /* No storage: the settings last until the page closes. */ }
const kept = { ...settings }
// What the address asks for is not a choice for the next visit. A preset from a link stays until somebody changes it.
if (linked) settings.change = 'never'
if (['milkdrop', 'projectm', 'butterchurn'].includes(asked.get('mode'))) settings.mode = asked.get('mode')
const set = (key, value) => {
  settings[key] = kept[key] = value
  try { localStorage.setItem('visualizer', JSON.stringify(kept)) } catch { /* See above. */ }
}

// ---- The renderer

const listener = new Listener()
const opened = PresetCache.open().catch(error => {
  console.error(error)
  return null
})
/// One download for all renderers. Some servers send another type, and the streaming compiler refuses it.
const compile = async answer => {
  if (!answer.ok) throw new Error(`${answer.status} ${answer.url}`)
  return answer.headers.get('Content-Type')?.startsWith('application/wasm') ? WebAssembly.compileStreaming(answer) : WebAssembly.compile(await answer.arrayBuffer())
}
const code = fetch(MODULE).then(compile)
let originals = null
const make = async (canvas, options = {}) => {
  const renderer = await Renderer.create(canvas, { module: await code, images: '/textures/', profile: settings.profile, mode: settings.mode, effectRate: settings.rate, limitFlashes: settings.limit, ...options })
  if (originals) renderer.useOriginalShaders(await originals)
  return renderer
}
/// A canvas keeps the WebGL state of its renderer, so each one gets its own.
const large = async () => {
  const canvas = document.createElement('canvas')
  canvas.role = 'img'
  canvas.ariaLabel = say('canvas')
  const made = await make(canvas)
  at('stage').replaceChildren(canvas)
  return made
}
let renderer = await large().catch(error => {
  wait(`${say('noWebGL')}. ${error.message}`)
  at('retry').hidden = true
  throw error
})
const browser = new Browser({ make, samples: () => heard, settings, star: id => star(id), pick: entry => void show(entry, { manual: true }), tell })
/// Files that are not from the cache need the shaders of the original compiler. That is one download of 7 MB.
async function complete() {
  originals ??= fetch(SHADERS).then(async answer => {
    if (!answer.ok) throw new Error(`${answer.status} ${answer.url}`)
    return new Uint8Array(await answer.arrayBuffer())
  })
  try { renderer.useOriginalShaders(await originals) } catch (error) {
    originals = null
    console.warn(error)
  }
}

// ---- Presets. An entry: id (the start of the hash of the file), name, pack, safe, defects, mood, load.

let entries = [], pool = [], current = null, upcoming = null, passed = [], turn = 0, changed = 0, recent = []
const compare = new Intl.Collator(undefined, { sensitivity: 'base' }).compare
const clock = () => performance.now() / 1000
const allowed = entry => entry.pack === 'own' || ((settings.builtIn || entry.pack !== 'Built-in') && (settings.broken || !entry.defects.length) && (!settings.flashing || entry.safe))

function list() {
  const shown = entries.filter(allowed), stars = settings.rotate ? shown.filter(entry => settings.stars.includes(entry.id)) : []
  pool = stars.length ? stars : shown
  browser.show(shown, current)
  plan()
}
/// The one before or after the present preset by name, also when the settings leave that one out.
const neighbour = by => {
  const place = pool.indexOf(current), after = current ? pool.findIndex(entry => compare(entry.name, current.name) > 0) : 0
  return pool.at(place >= 0 ? (place + by) % pool.length : by > 0 ? Math.max(after, 0) : after - 1)
}
/// The next preset is known in advance, so that its file is here when it shows.
function plan() {
  upcoming = (settings.order === 'name' ? neighbour(1) : pool[Math.floor(Math.random() * pool.length)]) ?? null
  if (upcoming === current && pool.length > 1) return plan()
  if (upcoming) (upcoming.bytes ??= upcoming.load()).catch(() => {})
}
const bytesOf = async entry => {
  try { return await (entry.bytes ??= entry.load()) } finally { entry.bytes = null }
}
const link = entry => {
  const query = new URLSearchParams()
  for (const [key, value] of Object.entries({ hash: entry.hash ?? entry.id, pack: entry.pack === 'own' ? '' : entry.pack, name: entry.name, url: entry.url, mode: settings.mode === 'milkdrop' ? '' : settings.mode })) if (value) query.set(key, value)
  return `/?${query}`
}
function label() {
  if (!current) return
  document.title = at('name').textContent = at('name').title = current.name
  at('about').textContent = [current.pack && (current.pack === 'own' || current.pack === 'Built-in' ? say(current.pack) : current.pack), playing?.name ?? say('noSource')].filter(Boolean).join(' · ')
  at('star').setAttribute('aria-pressed', String(settings.stars.includes(current.id)))
  at('back').disabled = passed.length === 0 && settings.order === 'random'
}
/// `manual`: the person chose this one.
async function show(entry, { back = false, blend = settings.blend, manual = false } = {}) {
  const mine = ++turn
  try {
    const bytes = await bytesOf(entry)
    if (mine !== turn) return
    renderer.mode = settings.mode
    const shown = await renderer.loadPreset(bytes, current ? blend : 0)
    if (!shown || mine !== turn) return
    if (!shown.complete) console.warn(`${entry.name}: ${shown.log}`)
    if (current && current !== entry && !back) passed = [...passed.slice(-99), current]
    current = entry
    changed = clock()
    wait(null)
    label()
    browser.mark(current)
    const page = /^https:\/\/milkdrop\.cfb\.wtf\/milk\/(\w+)\.milk$/.exec(entry.url ?? '')
    at('compare').href = `https://milkdrop.cfb.wtf/${ru ? 'ru/' : ''}${page ? `presets/${page[1]}.html` : ''}`
    history.replaceState(null, '', entry.file ? '/' : link(entry))
    plan()
  } catch (error) {
    if (mine !== turn) return
    changed = clock()
    console.error(error)
    if (!current) return wait(`${say('noPreset')}. ${error.message}`)
    if (manual) tell(`${say('noPreset')}: ${entry.name}`, error)
    plan()
  }
}
const none = () => {
  const text = say(entries.length ? 'noneLeft' : 'noCache')
  if (current) tell(text, ' ', 'warning')
  else wait(text)
}
const advance = () => upcoming ? show(upcoming) : none()
const random = () => pool.length ? show(settings.order === 'random' && upcoming ? upcoming : pool[Math.floor(Math.random() * pool.length)]) : none()
const previous = () => {
  const last = passed.pop()
  if (last) return show(last, { back: true })
  if (settings.order === 'name' && pool.length) return show(neighbour(-1), { back: true })
}
/// One of the five presets that are closest to the mood of the music. Those that showed lately wait.
function match() {
  const mood = listener.mood(), known = pool.filter(entry => entry.mood && entry !== current && !recent.includes(entry.id))
  if (!mood || known.length < 8) return advance()
  const far = entry => Math.hypot(...entry.mood.map((value, i) => value - mood[i]))
  const near = known.map(entry => [far(entry), entry]).sort((a, b) => a[0] - b[0]).slice(0, 5), entry = near[Math.floor(Math.random() * near.length)][1]
  recent = [...recent, entry.id].slice(-Math.min(40, Math.floor(known.length / 2)))
  return show(entry)
}
function tick(now) {
  if (settings.change === 'never' || !current || browser.isOpen) return
  const follows = settings.change !== 'timer' && playing
  if (follows && now - changed > 8 && listener.newPart()) return void (changed = now, settings.change === 'mood' ? match() : advance())
  if (now - changed > settings.seconds) {
    changed = now
    void (follows && settings.change === 'mood' ? match() : advance())
  }
}
function star(id) {
  set('stars', settings.stars.includes(id) ? settings.stars.filter(other => other !== id) : [...settings.stars, id])
  if (!settings.stars.length) set('rotate', false)
  label()
  controls()
  list()
}

const digits = async bytes => Array.from(new Uint8Array(await crypto.subtle.digest('SHA-256', bytes)), byte => byte.toString(16).padStart(2, '0')).join('')
const plain = (name, more) => ({ id: '', name, pack: '', safe: null, defects: [], mood: null, file: false, bytes: null, ...more })
/// The preset of the address: from the cache by its hash, else the file, else by its name.
async function first() {
  const hash = (asked.get('hash') ?? '').toLowerCase(), url = asked.get('url') ?? '', name = asked.get('name') ?? '', pack = asked.get('pack') ?? ''
  const known = hash ? entries.find(entry => entry.id === hash.slice(0, 16) && hash.length >= 16) : url ? null : entries.find(entry => entry.name === name && (!pack || entry.pack === pack))
  if (known) {
    known.url = url
    if (hash.length === 64) known.hash = hash
    return show(known)
  }
  if (!url) return linked ? wait(say(entries.length ? 'unknown' : 'noCache')) : advance()
  return show(plain(name || decodeURIComponent(url.split('/').at(-1)).replace(/\.milk$/i, ''), {
    id: hash.slice(0, 16), pack, hash, url, load: async () => {
      if (!url.startsWith('https://')) throw new Error(say('address'))
      const [answer] = await Promise.all([fetch(url), complete()])
      if (!answer.ok) throw new Error(`${answer.status} ${url}`)
      const bytes = new Uint8Array(await answer.arrayBuffer())
      if (hash && !(await digits(bytes)).startsWith(hash)) throw new Error(say('other'))
      return bytes
    },
  }))
}
/// Files of the person: they stay in the list until the page closes, and nothing sends them anywhere.
async function take(files) {
  const added = []
  for (const file of files) {
    const bytes = new Uint8Array(await file.arrayBuffer()), id = (await digits(bytes)).slice(0, 16)
    let entry = entries.find(entry => entry.id === id)
    if (!entry) {
      await complete()
      entry = plain(file.name.replace(/\.milk$/i, ''), { id, pack: 'own', file: true, load: async () => bytes })
      entries.push(entry)
    }
    added.push(entry)
  }
  entries.sort((a, b) => compare(a.name, b.name))
  list()
  if (added.length) await show(added[0], { manual: true })
}

// ---- Sound: one source at a time

let playing = null, heard = null
const buttons = Object.fromEntries([...document.querySelectorAll('[data-source]')].map(button => [button.dataset.source, button]))
const sources = () => {
  for (const [name, button] of Object.entries(buttons)) button.setAttribute('aria-pressed', String(playing?.source === name))
  label()
}
/// `loud`: this page plays it, so it also goes to the speakers.
function listen(source, name, node, end, loud) {
  playing?.stop()
  listener.connect(node)
  if (loud) node.connect(listener.context.destination)
  playing = {
    source, name, stop() {
      playing = null
      listener.disconnect(node)
      if (loud) node.disconnect(listener.context.destination)
      end()
      sources()
    },
  }
  sources()
}
const record = (source, name, stream, close = () => {}) => {
  listen(source, name, listener.context.createMediaStreamSource(stream), () => {
    stream.getTracks().forEach(track => track.stop())
    close()
  }, false)
  const mine = playing
  stream.getAudioTracks()[0].addEventListener('ended', () => { if (playing === mine) mine.stop() })
}
const start = async action => {
  // The person closed the window of the browser: nothing to tell.
  try { await action() } catch (error) { if (error.name !== 'NotAllowedError') tell(say('noSound'), error) }
}
const raw = { echoCancellation: false, noiseSuppression: false, autoGainControl: false }
async function play(source, address, file) {
  const player = new Audio(), name = file.replace(/\.\w+$/, ''), free = () => address.startsWith('blob:') && URL.revokeObjectURL(address)
  player.crossOrigin = 'anonymous'
  player.controls = player.loop = true
  player.src = address
  await listener.open()
  try { await player.play() } catch (error) {
    free()
    throw error.name === 'NotSupportedError' ? new Error(say('noFile')) : error
  }
  listen(source, name, listener.context.createMediaElementSource(player), () => {
    player.pause()
    free()
    player.remove()
  }, true)
  at('sound').replaceChildren(player)
  renderer.showTitle(name)
}
/// The number of a video and its first second, or null for another address.
function video({ hostname, pathname, searchParams }) {
  const host = hostname.replace(/^(www|m|music)\./, '')
  const id = host === 'youtu.be' ? pathname.slice(1) : /^youtube(-nocookie)?\.com$/.test(host) ? searchParams.get('v') ?? /^\/(?:shorts|live|embed|v)\/([^/]+)/.exec(pathname)?.[1] : null
  if (!/^[\w-]{11}$/.test(id ?? '')) return null
  const time = /^(?:(\d+)h)?(?:(\d+)m)?(?:(\d+)s?)?$/.exec(searchParams.get('t') ?? '') ?? []
  return { id, from: 3600 * (time[1] ?? 0) + 60 * (time[2] ?? 0) + Number(time[3] ?? 0) }
}
const closeVideo = () => {
  at('frame').replaceChildren()
  at('video').hidden = true
}
/// Firefox and Safari share a screen without its sound. They do not know this constraint either.
const sharesSound = () => Boolean(navigator.mediaDevices?.getDisplayMedia && navigator.mediaDevices.getSupportedConstraints().suppressLocalAudioPlayback)
/// A page cannot read the sound of the YouTube player, but it can record its own tab when the person allows it.
async function youtube({ id, from }) {
  // The window of the browser needs the click, so it comes before everything that waits.
  const asking = navigator.mediaDevices.getDisplayMedia({ video: { frameRate: 1 }, audio: { ...raw, suppressLocalAudioPlayback: false }, preferCurrentTab: true, selfBrowserSurface: 'include' })
  const open = listener.open(), stream = await asking.catch(error => {
    if (error.name !== 'NotAllowedError') throw error
    return null
  })
  await open
  playing?.stop()
  const frame = document.createElement('iframe')
  frame.src = `https://www.youtube-nocookie.com/embed/${id}?${new URLSearchParams({ autoplay: 1, playsinline: 1, loop: 1, playlist: id, start: from })}`
  frame.allow = 'autoplay; encrypted-media; picture-in-picture'
  frame.referrerPolicy = 'strict-origin-when-cross-origin'
  frame.title = 'YouTube'
  closeVideo()
  if (stream?.getAudioTracks().length) record('link', 'YouTube', stream, closeVideo)
  else {
    stream?.getTracks().forEach(track => track.stop())
    tell(say('refused'), say('refusedHint'), 'warning')
  }
  at('frame').replaceChildren(frame)
  at('video').hidden = false
}
const links = createDialogController(at('links'))
const wrong = text => {
  at('links-error').textContent = text
  at('links-field').dataset.invalid = String(Boolean(text))
  at('address').setAttribute('aria-invalid', String(Boolean(text)))
}
const actions = {
  file: () => at('audio').click(),
  link() {
    wrong('')
    links.open()
    at('address').focus()
    at('address').select()
  },
  microphone: () => start(async () => {
    const stream = await navigator.mediaDevices.getUserMedia({ audio: raw })
    await listener.open()
    record('microphone', say('microphone'), stream)
  }),
  screen: () => start(async () => {
    if (!sharesSound()) throw new Error(say('noScreen'))
    const stream = await navigator.mediaDevices.getDisplayMedia({ video: { frameRate: 1 }, audio: { ...raw, suppressLocalAudioPlayback: false }, systemAudio: 'include' })
    if (!stream.getAudioTracks().length) {
      stream.getTracks().forEach(track => track.stop())
      throw new Error(say('noAudio'))
    }
    await listener.open()
    record('screen', say('screen'), stream)
  }),
  beat: () => start(async () => {
    const { node, end } = playBeat(await listener.open())
    listen('beat', say('beat'), node, end, true)
  }),
}
for (const [name, button] of Object.entries(buttons)) button.addEventListener('click', () => playing?.source === name && name !== 'link' && name !== 'file' ? playing.stop() : void actions[name]())
at('stop').addEventListener('click', () => {
  if (playing?.source === 'link') playing.stop()
  closeVideo()
})
at('links-form').addEventListener('submit', event => {
  event.preventDefault()
  const text = at('address').value.trim(), whole = /^[a-z]+:\/\//i.test(text) ? text : `https://${text}`
  const address = URL.canParse(whole) ? new URL(whole) : null, found = address && video(address)
  if (!found && (address?.protocol !== 'https:' || !address.hostname.includes('.') || /(^|\.)(youtube(-nocookie)?\.com|youtu\.be)$/.test(address.hostname))) return wrong(say('notLink'))
  if (found && !sharesSound()) return wrong(say('chrome'))
  links.close()
  void start(() => found ? youtube(found) : play('link', address.href, decodeURIComponent(address.pathname.split('/').at(-1)) || address.hostname))
})
const drop = files => {
  const milk = files.filter(file => /\.milk$/i.test(file.name)), sound = files.find(file => !/\.milk$/i.test(file.name))
  if (milk.length) void take(milk).catch(error => tell(say('noPreset'), error))
  if (sound) void start(() => play('file', URL.createObjectURL(sound), sound.name))
}
for (const id of ['audio', 'milk']) {
  at(id).addEventListener('change', () => {
    drop([...at(id).files])
    at(id).value = ''
  })
}
addEventListener('dragover', event => event.preventDefault())
addEventListener('drop', event => {
  event.preventDefault()
  drop([...event.dataTransfer.files])
})

// ---- Controls

function controls() {
  for (const item of document.querySelectorAll('#menu-changes [value]')) item.setAttribute('aria-checked', String(item.value === settings.change))
  for (const node of document.querySelectorAll('[data-t=timer]')) node.textContent = say('timer', settings.seconds)
  at('rotate').hidden = !settings.stars.length
  at('rotate').setAttribute('aria-checked', String(settings.rotate))
  for (const id of ['change', 'seconds', 'order', 'blend', 'mode', 'profile', 'quality', 'rate']) at(id).value = settings[id]
  for (const id of ['flashing', 'limit', 'builtIn', 'broken']) at(id).checked = settings[id]
  at('blend-value').value = settings.blend ? say('short', settings.blend) : say('cut')
  at('seconds-field').hidden = settings.change === 'never'
  at('seconds-label').textContent = say(settings.change === 'timer' ? 'every' : 'everyParts')
  // The other engines have one picture.
  at('profile').disabled = settings.mode !== 'milkdrop'
}
const size = () => {
  const { clientWidth: width, clientHeight: height } = renderer.canvas, ratio = Math.min(settings.quality * (settings.quality > 1 ? devicePixelRatio / 2 : 1), 2048 / Math.max(width, height, 1))
  if (width && height) renderer.resize(width * ratio, height * ratio)
}
const retire = old => {
  old.destroy()
  old.gl.getExtension('WEBGL_lose_context')?.loseContext()
}
/// Another profile needs another renderer. It starts with a black picture.
async function restart() {
  const old = renderer, preset = current
  renderer = await large()
  retire(old)
  size()
  if (preset) await show(preset, { blend: 0, back: true })
}
const effects = {
  change() { changed = clock() },
  seconds() {}, blend() {},
  order: plan, flashing: list, builtIn: list, broken: list, quality: size,
  limit: () => renderer.limitFlashes(settings.limit),
  rate: () => { renderer.effectRate = settings.rate },
  // The renderer cannot blend the presets of two engines.
  mode: () => current && show(current, { back: true, blend: 0 }),
  profile: restart,
}
for (const id of Object.keys(effects)) {
  at(id).addEventListener(id === 'blend' ? 'input' : 'change', ({ target }) => {
    set(id, target.type === 'checkbox' ? target.checked : typeof kept[id] === 'number' ? Number(target.value) : target.value)
    controls()
    void effects[id]()
    if (id === 'mode' || id === 'profile' || id === 'limit') browser.forget()
  })
}
at('menu-changes').addEventListener('change', event => {
  set('change', event.target.value)
  effects.change()
  controls()
})
at('rotate').addEventListener('click', () => {
  set('rotate', !settings.rotate)
  controls()
  list()
})
const full = () => document.fullscreenElement ? document.exitFullscreen() : document.documentElement.requestFullscreen?.().catch(error => tell(say('full'), error))
at('full').hidden = !document.documentElement.requestFullscreen
at('full').addEventListener('click', full)
at('stage').addEventListener('dblclick', full)
at('next').addEventListener('click', advance)
at('back').addEventListener('click', previous)
at('random').addEventListener('click', random)
at('retry').addEventListener('click', random)
at('star').addEventListener('click', () => { if (current) star(current.id) })
at('browse').addEventListener('click', () => browser.open(current))
at('import').addEventListener('click', () => at('milk').click())
at('copy').addEventListener('click', () => navigator.clipboard.writeText(location.href).then(() => tell(say('copied')), error => tell(say('noCopy'), error)))

const busy = () => document.querySelector('dialog[open], [popover]:popover-open') !== null
let moved = clock()
const wake = () => {
  moved = clock()
  document.body.classList.remove('idle')
}
for (const event of ['pointerdown', 'keydown', 'focusin']) addEventListener(event, wake)
let mouse = ''
addEventListener('pointermove', event => {
  // Browsers also send this event when only the page under the pointer changes.
  const place = `${event.screenX} ${event.screenY}`
  if (place !== mouse) wake()
  mouse = place
})
addEventListener('keydown', event => {
  if (busy() || event.ctrlKey || event.metaKey || event.altKey || event.target.closest?.('input, select, audio')) return
  if (event.key === 'ArrowRight') void advance()
  else if (event.key === 'ArrowLeft') void previous()
  else if (event.code === 'KeyB') browser.open(current)
  else if (event.code === 'KeyF') void full()
})

controls()
new ResizeObserver(size).observe(document.body)
requestAnimationFrame(function draw() {
  const now = clock()
  heard = listener.samples(now)
  renderer.render({ samples: heard })
  tick(now)
  if (now - moved > 2.5 && !document.body.classList.contains('idle') && !busy() && at('wait').hidden && !at('bar').matches(':hover, :has(:focus-visible)')) document.body.classList.add('idle')
  requestAnimationFrame(draw)
})
const cache = await opened
entries = (cache?.presets ?? []).map(preset => plain(preset.name, {
  id: preset.id, pack: preset.category, safe: preset.isSafe, defects: preset.defects, mood: preset.mood, load: () => cache.load(preset), picture: () => cache.picture(preset),
})).sort((a, b) => compare(a.name, b.name))
list()
await first()
