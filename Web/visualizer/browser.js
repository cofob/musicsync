// The preset browser of the apps: categories, search, pictures, and the preset under the pointer live on the music.
import { createDialogController } from '@cofob2/design-system-css'
import { format, say } from './words.js'

const at = id => document.getElementById(id), text = 45
const icon = path => {
  const holder = document.createElement('template')
  holder.innerHTML = `<svg viewBox="0 0 24 24" fill="none" stroke="currentColor" stroke-width="2" stroke-linejoin="round" aria-hidden="true"><path d="${path}" /></svg>`
  return holder.content.firstChild
}
const star = 'm12 3 2.8 5.7 6.2.9-4.5 4.4 1.1 6.2-5.6-2.9-5.6 2.9 1.1-6.2L3 9.6l6.2-.9z', warning = 'M12 3 2 20h20zM12 10v4M12 17v.5'
const node = (name, attributes = {}, ...children) => {
  const element = Object.assign(document.createElement(name), attributes)
  element.append(...children)
  return element
}

export class Browser {
  entries = []
  shown = []
  category = 'all'
  cards = new Map()
  pictures = new Map()
  live = null
  hovered = null
  ticket = 0

  constructor(options) {
    this.options = options
    this.dialog = createDialogController(at('browser'), { onOpenChange: open => { if (!open) this.leave() } })
    at('query').addEventListener('input', () => this.filter())
    at('query').addEventListener('keydown', event => {
      if (event.key === 'Enter' && this.shown[0]) this.pick(this.shown[0])
      else if (event.key === 'ArrowDown') {
        event.preventDefault()
        this.focus(Math.ceil(at('view').scrollTop / this.height) * this.columns)
      }
    })
    at('category').addEventListener('change', event => this.select(event.target.value))
    at('view').addEventListener('scroll', () => this.fill())
    at('grid').addEventListener('keydown', event => this.move(event))
    new ResizeObserver(() => this.isOpen && this.layout()).observe(at('view'))
  }

  get isOpen() { return at('browser').open }

  open(current) {
    this.current = current
    this.dialog.open()
    this.filter(true)
    at('query').focus()
  }
  leave() {
    this.stop()
    this.clear()
    for (const address of this.pictures.values()) void address.then(url => url && URL.revokeObjectURL(url))
    this.pictures.clear()
  }
  pick(entry) {
    this.dialog.close()
    this.options.pick(entry)
  }

  /// The presets that the settings allow.
  show(entries, current) {
    this.entries = entries
    this.current = current
    if (this.isOpen) this.filter()
  }
  mark(current) {
    this.current = current
    for (const [i, card] of this.cards) card.dataset.current = String(this.shown[i] === current)
  }
  select(category) {
    this.category = category
    this.filter(true)
  }

  filter(centre = false) {
    if (!this.isOpen) return
    const { stars, flashing } = this.options.settings, words = at('query').value.trim().toLowerCase().split(/\s+/)
    const found = this.entries.filter(entry => words.every(word => entry.name.toLowerCase().includes(word))), starred = found.filter(entry => stars.includes(entry.id))
    const packs = Map.groupBy(found, entry => entry.pack), first = ['Built-in', 'own'], names = new Set(this.entries.map(entry => entry.pack))
    const all = ['all', 'favorites', ...first.filter(name => names.has(name)), ...[...names].filter(name => !first.includes(name)).sort()]
    if (!all.includes(this.category)) this.category = 'all'
    const title = name => ['all', 'favorites', ...first].includes(name) ? say(name) : name, count = name => (name === 'all' ? found : name === 'favorites' ? starred : packs.get(name) ?? []).length
    at('categories').replaceChildren(...all.map(name => {
      const button = node('button', { type: 'button', onclick: () => this.select(name) }, node('span', { textContent: title(name) }), node('span', { textContent: format(count(name)) }))
      button.setAttribute('aria-current', String(name === this.category))
      return button
    }))
    at('category').replaceChildren(...all.map(name => new Option(`${title(name)} (${format(count(name))})`, name, false, name === this.category)))
    this.shown = this.category === 'all' ? found : this.category === 'favorites' ? starred : packs.get(this.category) ?? []
    at('none').hidden = this.shown.length > 0
    at('none').textContent = say(this.category === 'favorites' && !stars.length ? 'emptyStars' : 'empty')
    at('summary').textContent = [say('count', this.shown.length), say('hover'), flashing && say('reduced')].filter(Boolean).join(' · ')
    if (centre) at('view').scrollTop = 0
    this.layout()
    const place = centre ? this.shown.indexOf(this.current) : -1
    if (place >= 0) at('view').scrollTop = Math.max(0, Math.floor(place / this.columns) * this.height - at('view').clientHeight * 0.32)
    this.fill()
  }

  layout() {
    const width = at('view').clientWidth
    this.columns = Math.min(4, Math.max(1, Math.floor(width / 170)))
    this.width = width / this.columns
    this.height = Math.floor((this.width - 8) * 9 / 16) + text + 10
    at('grid').style.blockSize = `${Math.ceil(this.shown.length / this.columns) * this.height}px`
    this.clear()
    this.fill()
  }
  clear() {
    this.stop()
    this.cards.clear()
    at('grid').replaceChildren()
  }

  /// Makes only the cards that are in view: the list has thousands.
  fill() {
    const { scrollTop, clientHeight } = at('view'), first = Math.max(0, Math.floor(scrollTop / this.height)) * this.columns
    const end = Math.min(this.shown.length, (Math.floor((scrollTop + clientHeight) / this.height) + 2) * this.columns)
    for (const [i, card] of this.cards) {
      if (i >= first && i < end) continue
      card.remove()
      this.cards.delete(i)
    }
    for (let i = first; i < end; ++i) if (!this.cards.has(i)) this.cards.set(i, this.card(i))
  }
  card(i) {
    const entry = this.shown[i], isStar = this.options.settings.stars.includes(entry.id), notes = [entry.safe === false && say('flashes'), ...entry.defects.map(say)].filter(Boolean)
    const screen = node('span', { className: 'screen' }), pick = node('button', { type: 'button', className: 'pick', title: entry.name, onclick: () => this.pick(entry) }, screen, node('span', { className: 'title', textContent: entry.name }))
    pick.setAttribute('aria-label', [entry.name, ...notes].join('. '))
    const mark = node('button', { type: 'button', className: 'mark star', title: say(isStar ? 'removeStar' : 'addStar'), onclick: () => this.options.star(entry.id) }, icon(star))
    mark.setAttribute('aria-label', `${mark.title}: ${entry.name}`)
    if (isStar) mark.firstChild.style.cssText = 'fill:#ffd157;stroke:#ffd157'
    const card = node('div', { className: 'card' }, pick, mark)
    if (notes.length) card.append(node('span', { className: 'mark warn', title: notes.join('\n') }, icon(warning)))
    card.dataset.current = String(entry === this.current)
    card.dataset.place = i
    card.style.cssText = `inline-size:${this.width}px;inset-inline-start:${i % this.columns * this.width}px;inset-block-start:${Math.floor(i / this.columns) * this.height}px`
    card.addEventListener('pointerenter', event => event.pointerType !== 'touch' && this.hover(entry, screen))
    card.addEventListener('pointerleave', () => this.stop())
    pick.addEventListener('focus', () => { if (pick.matches(':focus-visible')) void this.hover(entry, screen) })
    at('grid').append(card)
    if (entry.picture) void this.picture(entry).then(url => { if (url && screen.isConnected) screen.prepend(node('img', { src: url, alt: '' })) })
    return card
  }
  picture(entry) {
    if (!this.pictures.has(entry.id)) {
      this.pictures.set(entry.id, entry.picture().then(blob => blob && URL.createObjectURL(blob)).catch(error => {
        console.warn(error)
        this.pictures.delete(entry.id)
        return null
      }))
    }
    return this.pictures.get(entry.id)
  }

  focus(i) {
    if (!this.shown.length) return
    const place = Math.min(Math.max(i, 0), this.shown.length - 1), top = Math.floor(place / this.columns) * this.height, view = at('view')
    if (top < view.scrollTop) view.scrollTop = top
    else if (top + this.height > view.scrollTop + view.clientHeight) view.scrollTop = top + this.height - view.clientHeight
    this.fill()
    this.cards.get(place)?.querySelector('.pick').focus({ preventScroll: true, focusVisible: true })
  }
  move(event) {
    const card = event.target.closest('.card'), place = Number(card?.dataset.place), page = this.columns * Math.max(1, Math.floor(at('view').clientHeight / this.height))
    const by = { ArrowUp: -this.columns, ArrowDown: this.columns, ArrowLeft: -1, ArrowRight: 1, Home: -place, End: this.shown.length, PageUp: -page, PageDown: page }[event.key]
    if (!card || by === undefined) return
    event.preventDefault()
    if (event.key === 'ArrowUp' && place < this.columns) at('query').focus()
    else this.focus(place + by)
  }

  /// The preset under the pointer, on its own small renderer. The large picture goes on.
  async hover(entry, screen) {
    this.stop()
    const mine = this.ticket
    await new Promise(resolve => setTimeout(resolve, 230))
    if (mine !== this.ticket) return
    try {
      this.live ??= this.options.make(node('canvas', { width: 384, height: 216 }), { width: 384, height: 216 })
      const renderer = await this.live, bytes = await entry.load()
      if (mine !== this.ticket || !await renderer.loadPreset(bytes) || mine !== this.ticket) return
      const draw = () => {
        if (mine !== this.ticket) return
        renderer.render({ samples: this.options.samples() ?? undefined })
        requestAnimationFrame(draw)
      }
      draw()
      screen.append(renderer.canvas)
    } catch (error) {
      console.warn(error)
      if (mine === this.ticket) this.live = null
    }
  }
  stop() {
    ++this.ticket
    void this.live?.then(renderer => renderer.canvas.remove(), () => {})
  }
  /// Other settings of the picture: the next preview makes a new renderer.
  forget() {
    this.stop()
    void this.live?.then(renderer => {
      renderer.destroy()
      renderer.gl.getExtension('WEBGL_lose_context')?.loseContext()
    }, () => {})
    this.live = null
  }
}
