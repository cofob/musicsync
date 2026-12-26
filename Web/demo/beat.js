/// A short loop of drums and a bass, for a page without a sound file.
export function playBeat(context) {
  const node = new GainNode(context, { gain: 0.3 }), step = 60 / 124 / 4
  const noise = new AudioBuffer({ length: context.sampleRate, sampleRate: context.sampleRate }), data = noise.getChannelData(0)
  for (let i = 0; i < data.length; ++i) data[i] = Math.random() * 2 - 1

  const tone = (time, from, to, seconds, level, type = 'sine') => {
    const sound = new OscillatorNode(context, { type, frequency: from }), gain = new GainNode(context, { gain: level })
    sound.frequency.setValueAtTime(from, time)
    sound.frequency.exponentialRampToValueAtTime(to, time + seconds)
    gain.gain.setValueAtTime(level, time)
    gain.gain.exponentialRampToValueAtTime(0.001, time + seconds)
    sound.connect(gain).connect(node)
    sound.start(time)
    sound.stop(time + seconds)
  }
  const hiss = (time, seconds, level, frequency) => {
    const sound = new AudioBufferSourceNode(context, { buffer: noise }), gain = new GainNode(context, { gain: level })
    gain.gain.setValueAtTime(level, time)
    gain.gain.exponentialRampToValueAtTime(0.001, time + seconds)
    sound.connect(new BiquadFilterNode(context, { type: 'highpass', frequency })).connect(gain).connect(node)
    sound.start(time, Math.random() * 0.5, seconds)
  }
  const bass = [55, 55, 82.4, 55, 65.4, 55, 49, 73.4]
  let next = context.currentTime + 0.05, count = 0
  const fill = () => {
    for (; next < context.currentTime + 0.4; next += step, ++count) {
      const beat = count % 16
      if (beat % 4 === 0) tone(next, 130, 50, 0.22, 0.28)
      if (beat % 8 === 4) hiss(next, 0.16, 0.1, 1500)
      if (beat % 4 === 2) hiss(next, 0.05, 0.07, 8000)
      if (beat % 2 === 1 || beat % 8 === 6) tone(next, bass[(count >> 1) % 8] * 2, bass[(count >> 1) % 8], step * 1.6, 0.22, 'sawtooth')
      if (beat % 16 === 0) for (const f of [220, 277.2, 329.6]) tone(next, f * (count % 64 < 32 ? 1 : 0.89), f * (count % 64 < 32 ? 1 : 0.89), step * 18, 0.12, 'triangle')
    }
  }
  fill()
  const timer = setInterval(fill, 100)
  return { node, end: () => { clearInterval(timer); node.gain.value = 0 } }
}
