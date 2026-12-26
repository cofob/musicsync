// What plays now: the samples for the renderer, the mood of the music and the places where it changes.

const size = 2048, step = 0.1, kept = 200 // 20 seconds
const scaled = (x, low, high) => Math.min(Math.max((x - low) / (high - low), 0), 1)
const mean = values => values.reduce((sum, value) => sum + value, 0) / values.length

// The formulas are those of `MoodMeter.swift`, so that songs and presets are in the same space as in the apps.
const major = [6.35, 2.23, 3.48, 2.33, 4.38, 4.09, 2.52, 5.19, 2.39, 3.66, 2.29, 2.88], minor = [6.33, 2.68, 3.52, 5.38, 2.60, 3.53, 2.54, 4.75, 3.98, 2.69, 3.34, 3.17]
const roughness = [0, 1, 0.3, 0, 0, 0, 0.6]
const correlation = (a, b) => {
  const ma = mean(a), mb = mean(b), norm = Math.sqrt(a.reduce((s, x) => s + (x - ma) ** 2, 0) * b.reduce((s, x) => s + (x - mb) ** 2, 0))
  return norm > 0 ? a.reduce((s, x, i) => s + (x - ma) * (b[i] - mb), 0) / norm : 0
}
const fits = (chroma, profile) => Math.max(...chroma.map((_, tonic) => correlation(chroma, chroma.map((_, i) => profile[(i - tonic + 12) % 12]))))
const dissonance = chroma => {
  let rough = 0, all = 0
  for (let i = 0; i < 12; ++i) for (let j = i + 1; j < 12; ++j) {
    const pair = chroma[i] * chroma[j]
    rough += pair * roughness[Math.min(j - i, 12 - j + i)]
    all += pair
  }
  return all > 0 ? rough / all : 0
}

/// Without a sound the renderer gets a soft wave that never changes. Some presets stay black in silence, and with a beat that nobody
/// hears the pictures would jump for no visible reason.
const wave = phase => Float32Array.from({ length: size }, (_, i) => [2, 5, 11].reduce((sum, turns) => sum + 0.04 * Math.sin(2 * Math.PI * turns * i / 1024 + phase * turns), 0))
const calm = { left: wave(0), right: wave(0.4), rate: 44100 }

export class Listener {
  left = new Float32Array(size)
  right = new Float32Array(size)
  context = null
  node = null
  frames = []
  next = 0

  /// Call it in the task of a click.
  async open() {
    if (!this.context) {
      const context = this.context = new AudioContext()
      this.bus = new GainNode(context, { channelCount: 2, channelCountMode: 'explicit', channelInterpretation: 'speakers' })
      const splitter = new ChannelSplitterNode(context, { numberOfOutputs: 2 })
      this.bus.connect(splitter)
      this.sides = [0, 1].map(side => {
        const analyser = new AnalyserNode(context, { fftSize: size, smoothingTimeConstant: 0 })
        splitter.connect(analyser, side)
        return analyser
      })
      this.wide = new AnalyserNode(context, { fftSize: 8192, smoothingTimeConstant: 0, minDecibels: -120 })
      this.bus.connect(this.wide)
      this.spectrum = new Float32Array(this.wide.frequencyBinCount)
    }
    await this.context.resume()
    return this.context
  }

  connect(node) {
    this.node = node
    this.frames = []
    node.connect(this.bus)
  }
  disconnect(node) {
    node.disconnect(this.bus)
    this.node = null
    this.frames = []
  }

  samples(now) {
    if (!this.node) return calm
    this.sides[0].getFloatTimeDomainData(this.left)
    this.sides[1].getFloatTimeDomainData(this.right)
    this.look(now)
    return { left: this.left, right: this.right, rate: this.context.sampleRate }
  }

  look(now) {
    if (now < this.next) return
    this.next = now + step
    this.wide.getFloatFrequencyData(this.spectrum)
    const width = this.context.sampleRate / this.wide.fftSize, bands = new Array(10).fill(0), chroma = new Array(12).fill(0)
    let power = 0, centre = 0
    for (let i = Math.ceil(40 / width); i * width < 16000 && i < this.spectrum.length; ++i) {
      const f = i * width, p = 10 ** (this.spectrum[i] / 10)
      power += p
      centre += p * f
      bands[Math.min(9, Math.floor(Math.log2(f / 40) * 10 / Math.log2(400)))] += p
      if (f > 100 && f < 5000) chroma[(Math.round(12 * Math.log2(f / 440)) % 12 + 21) % 12] += p
    }
    let square = 0
    for (let i = 0; i < size; ++i) square += (this.left[i] ** 2 + this.right[i] ** 2) / 2
    const db = 10 * Math.log10(square / size + 1e-12), sum = mean(chroma) * 12
    this.frames.push({ db, sounds: db > -55 && power > 0, centroid: power > 0 ? centre / power : 0, bands: bands.map(p => 10 * Math.log10(p + 1e-9)), chroma: chroma.map(c => sum > 0 ? c / sum : 0) })
    if (this.frames.length > kept) this.frames.shift()
  }

  /// The mood of the last seconds, or null without enough sound.
  mood() {
    const used = this.frames.slice(-80).filter(frame => frame.sounds)
    if (used.length < 20) return null
    const db = used.map(frame => frame.db), average = mean(db), chroma = used[0].chroma.map((_, i) => mean(used.map(frame => frame.chroma[i])))
    const loudness = scaled(10 * Math.log10(mean(db.map(value => 10 ** (value / 10)))), -40, -10)
    // Onsets: sudden rises in several bands.
    const rises = used.slice(1).map((frame, i) => mean(frame.bands.map((value, b) => Math.max(0, value - used[i].bands[b])))), bar = 1.5 * mean(rises)
    const onsets = rises.filter((value, i) => value > bar && value >= (rises[i - 1] ?? 0) && value > (rises[i + 1] ?? 0)).length
    const density = scaled(onsets / (used.length * step), 0.5, 6)
    const mode = scaled(fits(chroma, major) - fits(chroma, minor), -0.3, 0.3), brightness = scaled(mean(used.map(frame => Math.log2(Math.max(frame.centroid, 1)))), Math.log2(400), Math.log2(3200))
    const spread = Math.sqrt(mean(db.map(value => (value - average) ** 2)))
    // The tempo is not known here. `MoodMeter` then takes the middle.
    return [0.4 * loudness + 0.3 * density + 0.15, 0.55 * mode + 0.45 * brightness, 0.6 * scaled(dissonance(chroma), 0.05, 0.3) + 0.4 * scaled(spread, 0, 8)]
  }

  /// Whether another part of the song has just started: the last 3 seconds sound unlike the 8 before them.
  newPart() {
    const { frames } = this
    if (frames.length < 110) return false
    const last = frames.slice(-30), before = frames.slice(-110, -30), level = (part, b) => mean(part.map(frame => Math.max(frame.bands[b], -80)))
    const change = Math.sqrt(mean(frames[0].bands.map((_, b) => (level(last, b) - level(before, b)) ** 2)))
    if (change < 6) return false
    this.frames = last
    return true
  }
}
