import type { Pixels } from './module.ts'

/// The white text of a title, in the middle of a transparent picture. The renderer reads only its alpha. Lines that are wider than
/// the picture are broken: MilkDrop cuts them.
export function titlePicture(text: string, width: number, height: number): Pixels {
  const canvas = new OffscreenCanvas(width, height), pen = canvas.getContext('2d', { willReadFrequently: true })!
  const size = Math.max(6, width / 16), pitch = 1.15 * size
  pen.font = `italic ${size}px Georgia, "Times New Roman", serif`
  pen.fillStyle = 'white'
  pen.textAlign = 'center'
  // The title waves, so lines end a little before the edge. Its mesh shows a part of the picture that is nearly square.
  const wide = .94 * width, most = Math.max(1, Math.floor(.9 * Math.min(height, .75 * Math.max(width, height)) / pitch))
  const lines: string[] = []
  let line = ''
  for (const word of text.split(/\s+/).filter(Boolean)) {
    const longer = line ? `${line} ${word}` : word
    if (line && pen.measureText(longer).width > wide) {
      lines.push(line)
      line = word
    } else {
      line = longer
    }
  }
  if (line) lines.push(line)
  if (lines.length > most) {
    lines.length = most
    lines[most - 1] += '…'
  }
  // The baseline of a single line is in the middle. More lines have their middle there.
  lines.forEach((value, i) => pen.fillText(value, width / 2, height / 2 + (i - (lines.length - 1) / 2) * pitch, width))
  const { data } = pen.getImageData(0, 0, width, height)
  return { width, height, data }
}
