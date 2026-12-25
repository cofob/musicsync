import { initDesignSystem } from '@cofob2/design-system-css'
import { isButterchurnPreset, Renderer, toMilk } from '@cofob2/milkdrop'
import { playBeat } from './beat.js'

const at = id => document.getElementById(id)
const toasts = initDesignSystem().getToastController()
const canvas = at('canvas'), status = at('status'), list = at('presets'), file = at('file')
const problem = (title, error) => {
  console.error(error)
  toasts.toast({ title, description: String(error?.message ?? error).slice(0, 200), tone: 'danger' })
}

let context = null, source = null, stop = null
/// Plays one source at a time. `heard`: also through the speakers.
function listen(node, end, heard = true) {
  stop?.()
  source = node
  renderer.connectAudio(node)
  if (heard) node.connect(context.destination)
  stop = () => {
    renderer.disconnectAudio(node)
    if (heard) node.disconnect(context.destination)
    end()
    at('beat').setAttribute('aria-pressed', 'false')
    at('beat').textContent = 'Play the test beat'
    source = stop = null
  }
}
const sound = async () => {
  context ??= new AudioContext()
  await context.resume()
  return context
}

const renderer = await Renderer.create(canvas).catch(error => {
  status.textContent = `The renderer does not work here: ${error.message}`
  throw error
})

const names = await (await fetch('./presets/index.json')).json()
let current = null
const text = name => fetch(`./presets/${encodeURIComponent(name)}`).then(answer => {
  if (!answer.ok) throw new Error(`${answer.status} ${name}`)
  return answer.text()
})
async function show(name, preset) {
  try {
    current = name
    for (const option of list.children) option.setAttribute('aria-selected', String(option.dataset.value === name))
    const shown = await renderer.loadPreset(await preset, Number(at('blend').value))
    if (shown && current === name) status.textContent = shown.complete ? name : `${name}. One of its shaders has an error.`
  } catch (error) {
    if (current === name) status.textContent = `${name} does not work.`
    problem('This preset does not work', error)
  }
}

const title = name => name.replace(/\.milk$/, '')
list.append(...names.map(name => {
  const option = document.createElement('li')
  option.className = 'cf-listbox__option'
  option.role = 'option'
  option.dataset.value = title(name)
  option.setAttribute('aria-selected', 'false')
  const content = document.createElement('span'), label = document.createElement('span')
  content.className = 'cf-listbox__content'
  label.className = 'cf-listbox__label'
  label.textContent = title(name)
  content.append(label)
  option.append(content)
  return option
}))
initDesignSystem(list.parentElement)
list.addEventListener('click', event => {
  const name = event.target.closest('[role=option]')?.dataset.value
  if (name) void show(name, text(`${name}.milk`))
})
list.addEventListener('keydown', event => {
  const name = event.key === 'Enter' && (list.querySelector('[aria-selected=true]')?.dataset.value)
  if (name) void show(name, text(`${name}.milk`))
})
at('query').addEventListener('input', event => {
  const words = event.target.value.toLowerCase().split(/\s+/)
  for (const option of list.children) option.hidden = !words.every(word => option.dataset.value.toLowerCase().includes(word))
})
const random = () => {
  const name = title(names[Math.floor(Math.random() * names.length)])
  void show(name, text(`${name}.milk`)).then(() => list.querySelector('[aria-selected=true]')?.scrollIntoView({ block: 'nearest' }))
}
at('random').addEventListener('click', random)
at('blend').addEventListener('input', event => { at('blend-value').value = `${Number(event.target.value).toFixed(1)} s` })
at('flashes').addEventListener('change', event => renderer.limitFlashes(event.target.checked))
at('full').addEventListener('click', () => at('screen').requestFullscreen().catch(error => problem('Full screen does not work', error)))

at('beat').addEventListener('click', async event => {
  if (event.target.getAttribute('aria-pressed') === 'true') return stop?.()
  const { node, end } = playBeat(await sound())
  listen(node, end)
  event.target.setAttribute('aria-pressed', 'true')
  event.target.textContent = 'Stop the test beat'
})
at('microphone').addEventListener('click', async () => {
  try {
    const stream = await navigator.mediaDevices.getUserMedia({ audio: { echoCancellation: false, noiseSuppression: false, autoGainControl: false } })
    listen((await sound()).createMediaStreamSource(stream), () => stream.getTracks().forEach(track => track.stop()), false)
  } catch (error) { problem('The microphone does not work', error) }
})
for (const id of ['open', 'own']) {
  at(id).addEventListener('click', () => {
    file.accept = id === 'open' ? 'audio/*' : '.milk,.json'
    file.click()
  })
}

async function take(picked) {
  if (!picked) return
  try {
    if (/\.milk$/i.test(picked.name)) return await show(title(picked.name), picked.text())
    if (/\.json$/i.test(picked.name)) {
      const preset = JSON.parse(await picked.text())
      if (!isButterchurnPreset(preset)) throw new Error('This file is not a preset of butterchurn')
      return await show(picked.name.replace(/\.json$/, ''), toMilk(preset))
    }
    const player = new Audio(URL.createObjectURL(picked))
    player.loop = true
    listen((await sound()).createMediaElementSource(player), () => {
      player.pause()
      URL.revokeObjectURL(player.src)
    })
    await player.play()
    renderer.showTitle(picked.name.replace(/\.\w+$/, ''))
  } catch (error) { problem('This file does not work', error) }
}
file.addEventListener('change', () => {
  void take(file.files[0])
  file.value = ''
})
addEventListener('dragover', event => event.preventDefault())
addEventListener('drop', event => {
  event.preventDefault()
  void take(event.dataTransfer.files[0])
})

new ResizeObserver(([entry]) => {
  const { inlineSize, blockSize } = entry.contentBoxSize[0], ratio = Math.min(devicePixelRatio, 2)
  if (inlineSize && blockSize) renderer.resize(inlineSize * ratio, blockSize * ratio)
}).observe(at('screen'))
requestAnimationFrame(function draw() {
  renderer.render()
  requestAnimationFrame(draw)
})
const wanted = new URLSearchParams(location.search).get('preset')
if (names.includes(`${wanted}.milk`)) void show(wanted, text(`${wanted}.milk`))
else random()
