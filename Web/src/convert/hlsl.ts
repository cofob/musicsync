// Turns the GLSL of a butterchurn preset back into the HLSL of MilkDrop, so that all presets go one way through the renderer.
// Butterchurn's converter wrote that GLSL with glsl-optimizer: every operation of two values has its own parentheses.

type Node = string | Group
interface Group { open: string, nodes: Node[] }

const close: Record<string, string> = { '(': ')', '[': ']', '{': '}' }
const names: Record<string, string> = {
  fract: 'frac', mix: 'lerp', inversesqrt: 'rsqrt', dFdx: 'ddx', dFdy: 'ddy', resolution: 'texsize.xy',
  uint: 'int', bvec2: 'bool2', bvec3: 'bool3', bvec4: 'bool4',
}
const compare: Record<string, string> = { greaterThan: '>', greaterThanEqual: '>=', lessThan: '<', lessThanEqual: '<=', equal: '==', notEqual: '!=' }
const types = /^(?:float|int|bool)(?:[234](?:x[234])?)?$/

function rename(word: string): string {
  const vector = /^([iu]?)vec([234])$/.exec(word), matrix = /^mat([234])(?:x([234]))?$/.exec(word)
  if (vector) return `${vector[1] ? 'int' : 'float'}${vector[2]}`
  if (matrix) return `float${matrix[1]}x${matrix[2] ?? matrix[1]}`
  if (/^\d+u$/.test(word)) return word.slice(0, -1)
  return names[word] ?? word
}

function read(source: string): Node[] {
  const words = source.replace(/\/\*[\s\S]*?\*\/|\/\/[^\n]*/g, ' ').replace(/^\s*#(?:version|extension|line).*$/gm, '')
    .match(/#[^\n]*|(?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?[uf]?|\w+|[<>=!+\-*/%&|^]=|&&|\|\||\+\+|--|<<|>>|[^\s\w]/g) ?? []
  const stack: Group[] = [{ open: '', nodes: [] }]
  for (const word of words) {
    const top = stack[stack.length - 1]!
    if (word in close) {
      const group = { open: word, nodes: [] }
      top.nodes.push(group)
      stack.push(group)
    } else if (word === ')' || word === ']' || word === '}') {
      if (stack.length === 1 || close[top.open] !== word) throw new Error(`“${word}” without its pair in a shader`)
      stack.pop()
    } else {
      top.nodes.push(word)
    }
  }
  if (stack.length !== 1) throw new Error('A shader ends too early')
  return stack[0]!.nodes
}

const isOperator = (node: Node | undefined): boolean => typeof node === 'string' && /^(?:[<>=!+\-*/%&|^?:;,]|[<>=!+\-*/%&|^]=|&&|\|\||\+\+|--|<<|>>)$/.test(node)
const isGroup = (node: Node | undefined, open: string): node is Group => typeof node === 'object' && node.open === open

class Writer {
  /// The names of matrices. HLSL fills them by rows and GLSL by columns, so each one here is the other one transposed.
  private readonly matrices = new Set<string>()
  /// Those from `float2x2(_qb)` of the original. Butterchurn's converter forgot to transpose them, so its presets rotate the other way.
  private readonly forgotten = new Set<string>()
  /// The names of single numbers.
  private readonly numbers = new Set(['time', 'fps', 'frame', 'bass', 'mid', 'treb', 'vol', 'bass_att', 'mid_att', 'treb_att', 'vol_att', 'rad', 'ang', 'decay'])
  private readonly volumes = new Set(['sampler_noisevol_lq', 'sampler_noisevol_hq'])

  shader(source: string): string {
    const nodes = read(source), body = nodes.indexOf('shader_body')
    this.declare(nodes)
    if (body < 0) return `shader_body {\n${this.write(nodes)}\n}`
    const block = nodes.slice(body + 1).find(node => isGroup(node, '{')) as Group | undefined
    if (!block) throw new Error('A shader without a body')
    return `${this.head(nodes.slice(0, body))}shader_body {\n${this.write(block.nodes)}\n}`
  }

  private declare(nodes: Node[]): void {
    nodes.forEach((node, i) => {
      if (typeof node !== 'string') return this.declare(node.nodes)
      const name = nodes[i + 1]
      if (this.matrices.has(node) && isGroup(name, '[') && nodes[i + 2] === '=' && /^_q[a-h]$/.test(nodes[i + 3] as string)) this.forgotten.add(node)
      if (typeof name !== 'string') return
      if (/^mat[234]/.test(node)) this.matrices.add(name)
      if (node === 'float' || node === 'int') this.numbers.add(name)
      if (node === 'sampler3D') this.volumes.add(name)
    })
  }

  /// Variables outside of the body are constants in HLSL, unless they are static.
  private head(nodes: Node[]): string {
    let text = '', start = 0
    nodes.forEach((node, i) => {
      const ends = node === ';' || (isGroup(node, '{') && nodes[i + 1] !== ';')
      if (!ends) return
      const part = nodes.slice(start, i + 1)
      start = i + 1
      const isStatic = node === ';' && part[0] !== 'uniform' && part[0] !== 'const'
      text += `${isStatic ? 'static ' : ''}${this.write(part)}\n`
    })
    return text
  }

  // Values are read more than once: for their code and for their kind.
  private readonly codes = new WeakMap<Node[], string>()
  private readonly kinds = new WeakMap<Node[], 'matrix' | 'number' | 'other'>()

  private write(nodes: Node[]): string {
    let text = this.codes.get(nodes)
    if (text === undefined) this.codes.set(nodes, text = this.compose(nodes))
    return text
  }

  private kind(nodes: Node[]): 'matrix' | 'number' | 'other' {
    let kind = this.kinds.get(nodes)
    if (kind === undefined) this.kinds.set(nodes, kind = this.isMatrix(nodes) ? 'matrix' : this.isNumber(nodes) ? 'number' : 'other')
    return kind
  }

  private compose(nodes: Node[]): string {
    let text = ''
    for (let i = 0; i < nodes.length;) {
      const node = nodes[i]!
      if (node === 'highp' || node === 'mediump' || node === 'lowp' || node === 'uniform') { ++i; continue }
      if (isOperator(node)) {
        text += node === ';' ? ';\n' : node === ',' ? ', ' : ` ${node as string} `
        ++i
        continue
      }
      const start = i, words = this.operand(nodes, i)
      i = words.end
      let { code, matrix } = words
      while (nodes[i] === '*') {
        const minus = nodes[i + 1] === '-', from = minus ? i + 2 : i + 1, next = this.operand(nodes, from)
        if ((!matrix && !next.matrix) || this.isNumber(nodes.slice(start, i)) || this.isNumber(nodes.slice(from, next.end))) break
        const other = `${minus ? '-' : ''}${next.code}`
        code = this.forgotten.has(code) || this.forgotten.has(next.code) ? `mul(${code}, ${other})` : `mul(${other}, ${code})`
        matrix = matrix && next.matrix
        i = next.end
      }
      text += text && /\w$/.test(text) ? ` ${code}` : code
    }
    return text
  }

  /// A value with its members and places, up to the next operator.
  private operand(nodes: Node[], start: number): { code: string, end: number, matrix: boolean } {
    let i = start, code = '', matrix = false
    const first = nodes[i]!
    if (typeof first === 'object') {
      code = first.open === '{' ? `{\n${this.write(first.nodes)}}\n` : `${first.open}${this.write(first.nodes)}${close[first.open]}`
      matrix = first.open === '(' && this.kind(first.nodes) === 'matrix'
      ++i
      if (first.open === '{') return { code, end: i, matrix: false }
    } else if (isGroup(nodes[i + 1], '(') && !['if', 'for', 'while', 'return'].includes(first)) {
      code = this.call(first, (nodes[i + 1] as Group).nodes)
      matrix = /^mat[234]/.test(first)
      i += 2
    } else {
      code = rename(first)
      matrix = this.matrices.has(first)
      ++i
      if (['if', 'for', 'while'].includes(first) && isGroup(nodes[i], '(')) return { code: `${code} (${this.write((nodes[i] as Group).nodes)}) `, end: i + 1, matrix: false }
      if (types.test(code) || first === 'return' || first === 'else' || first === 'const' || first.startsWith('sampler2D') || first === 'sampler3D') return { code, end: i, matrix: false }
    }
    for (;;) {
      const node = nodes[i]
      if (node === '.') {
        code += `.${nodes[i + 1] as string}`
        i += 2
      } else if (isGroup(node, '[')) {
        code += `[${this.write(node.nodes)}]`
        ++i
      } else {
        return { code, end: i, matrix }
      }
      matrix = false
    }
  }

  /// Whether a value in parentheses is a matrix: one with single numbers, or a product of matrices.
  private isMatrix(nodes: Node[]): boolean {
    let found = false
    for (let i = 0; i < nodes.length;) {
      if (isOperator(nodes[i])) { ++i; continue }
      const next = this.operand(nodes, i)
      if (next.matrix) found = true
      else if (!this.isNumber(nodes.slice(i, next.end))) return false
      i = next.end
    }
    return found
  }

  private isNumber(nodes: Node[]): boolean {
    for (let i = 0; i < nodes.length;) {
      if (isOperator(nodes[i])) { ++i; continue }
      const next = this.operand(nodes, i), first = nodes[i]!, last = nodes[next.end - 1]!, before = nodes[next.end - 2]
      const one = before === '.' ? /^[xyzwrgba]$/.test(last as string)
        : next.end - i === 1 ? (typeof first === 'string' ? /^(?:[\d.]|q\d+$)/.test(first) || this.numbers.has(first) : this.kind(first.nodes) === 'number')
          : first === 'float' || first === 'dot' || first === 'length'
      if (!one) return false
      i = next.end
    }
    return nodes.length > 0
  }

  private call(name: string, nodes: Node[]): string {
    const values: Node[][] = [[]]
    for (const node of nodes) {
      if (node === ',') values.push([])
      else values[values.length - 1]!.push(node)
    }
    const codes = nodes.length ? values.map(value => this.write(value)) : []
    const [a = '', b = '', c = ''] = codes
    switch (name) {
      case 'texture': case 'texture2D': case 'texture3D': case 'textureLod': {
        const kind = name === 'texture3D' || this.volumes.has(a) ? 'tex3D' : 'tex2D'
        if (codes.length === 2) return `${kind}(${a}, ${b})`
        const place = kind === 'tex3D' ? `float4(${b}, ${c})` : `float4(${b}, 0.0, ${c})`
        return `${kind}${name === 'textureLod' ? 'lod' : 'bias'}(${a}, ${place})`
      }
      case 'mod': return `(${a} - ${b} * floor(${a} / ${b}))`
      case 'atan': return codes.length === 2 ? `atan2(${a}, ${b})` : `atan(${a})`
    }
    const mark = compare[name]
    if (mark) return `(${a} ${mark} ${b})`
    const type = rename(name)
    if (types.test(type) && codes.length === 1) {
      if (/^\d+$/.test(a) && type === 'int') return a
      const size = /^float([234])x\1$/.exec(type)
      if (size && this.kind(values[0]!) !== 'matrix') {
        const cells = Array.from({ length: Number(size[1]) ** 2 }, (_, i) => i % (Number(size[1]) + 1) === 0 ? a : '0.0')
        return `${type}(${cells.join(', ')})`
      }
      return `((${type})(${a}))`
    }
    return `${type}(${codes.join(', ')})`
  }
}

/// The text of a warp or composite shader.
export function toHLSL(source: string): string { return new Writer().shader(source) }
