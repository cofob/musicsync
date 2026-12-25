// Turns the JavaScript of a butterchurn preset back into the language of MilkDrop's equations (EEL). The converter of butterchurn
// and the Closure compiler wrote that JavaScript, so it has only assignments, arithmetic, calls, `?:` and loops.

type Token = { kind: 'number' | 'name' | 'string' | 'mark' | 'end', text: string, at: number }

/// `code`: the value in EEL. `name`: what it assigns to, if it can. `value`: a number.
interface Expression { code: string, name?: boolean, value?: number, parts?: string[] }

const marks = ['>>>=', '===', '!==', '**=', '<<=', '>>=', '&&', '||', '==', '!=', '<=', '>=', '++', '--', '+=', '-=', '*=', '/=', '%=', '|=', '&=', '**', '<<', '>>']
const functions: Record<string, string> = { randint: 'rand', 'Math.floor': 'int', 'Math.random': 'rand' }
const operators: Record<string, string> = { div: '/', mod: '%', bitand: '&', bitor: '|' }
const plain = new Set(['above', 'below', 'equal', 'band', 'bor', 'bnot', 'sigmoid', 'sqr', 'sqrt', 'sign', 'rand', 'pow', 'invsqrt', 'log10', 'log', 'exp', 'min', 'max',
  'abs', 'int', 'floor', 'ceil', 'sin', 'cos', 'tan', 'asin', 'acos', 'atan', 'atan2'])

function tokens(source: string): Token[] {
  const list: Token[] = [], pattern = /\s+|\/\/[^\n]*|\/\*[\s\S]*?\*\/|((?:\d+\.?\d*|\.\d+)(?:[eE][+-]?\d+)?|0[xX][\da-fA-F]+)|([A-Za-z_$][\w$]*)|("(?:[^"\\]|\\.)*"|'(?:[^'\\]|\\.)*')/y
  let at = 0
  while (at < source.length) {
    pattern.lastIndex = at
    const match = pattern.exec(source)
    if (match) {
      const text = match[0]
      if (match[1]) list.push({ kind: 'number', text, at })
      else if (match[2]) list.push({ kind: 'name', text, at })
      else if (match[3]) list.push({ kind: 'string', text: text.slice(1, -1), at })
      at += text.length
    } else {
      const text = marks.find(mark => source.startsWith(mark, at)) ?? source[at]!
      list.push({ kind: 'mark', text, at })
      at += text.length
    }
  }
  list.push({ kind: 'end', text: '', at })
  return list
}

const hasEffect = (code: string): boolean => /\brand\(|[^=]=[^=]/.test(code)

/// EEL has no exponents.
function number(value: number): string {
  if (!Number.isFinite(value)) throw new Error(`EEL has no number ${value}`)
  const text = String(value), match = /^(-?)(\d)(?:\.(\d+))?e([+-]\d+)$/.exec(text)
  if (!match) return text
  const [, sign = '', first = '', rest = '', power = '0'] = match, digits = first + rest, point = Number(power) + 1
  return sign + (point <= 0 ? `0.${'0'.repeat(-point)}${digits}` : digits.padEnd(point, '0'))
}

/// Runs code in order and gives the value of the last part.
function sequence(parts: string[]): string {
  if (parts.length <= 1) return parts[0] ?? '0'
  return parts.length === 3 ? `exec3(${parts.join(',')})` : `exec2(${parts[0]},${sequence(parts.slice(1))})`
}

class Reader {
  private readonly list: Token[]
  private at = 0
  private readonly variables: string

  constructor(source: string, variables: string) {
    this.list = tokens(source)
    this.variables = variables
  }

  private get next(): Token { return this.list[this.at]! }
  private is(text: string): boolean { return this.next.text === text && this.next.kind !== 'string' }
  private take(text: string): boolean {
    if (!this.is(text)) return false
    ++this.at
    return true
  }
  private want(text: string): void { if (!this.take(text)) this.fail(`“${text}” expected`) }
  private fail(why: string): never { throw new Error(`${why} at ${this.next.at}, before “${this.next.text}”`) }

  /// All statements up to `}` or the end.
  statements(): string[] {
    const list: string[] = []
    while (this.next.kind !== 'end' && !this.is('}')) list.push(...this.statement())
    return list
  }
  finished(): boolean { return this.next.kind === 'end' }

  private statement(): string[] {
    if (this.take(';')) return []
    if (this.take('{')) {
      const list = this.statements()
      this.want('}')
      return list
    }
    if (this.take('return')) {
      while (!this.is('}') && this.next.kind !== 'end' && !this.is(';')) ++this.at
      this.take(';')
      return []
    }
    if (this.is('var') || this.is('let') || this.is('const')) {
      const list = this.declaration()
      this.take(';')
      return list
    }
    if (this.take('if')) {
      this.want('(')
      const test = this.sequence()
      this.want(')')
      const yes = sequence(this.statement()), no = this.take('else') ? sequence(this.statement()) : '0'
      return [`if(${test.code},${yes},${no})`]
    }
    if (this.take('do')) {
      const body = this.statement()
      this.want('while')
      this.want('(')
      const test = this.sequence()
      this.want(')')
      this.take(';')
      return [`while(${sequence([...body, test.code])})`]
    }
    if (this.take('while')) {
      this.want('(')
      const test = this.sequence()
      this.want(')')
      return this.loop(test.code, this.statement())
    }
    if (this.take('for')) {
      this.want('(')
      const first = this.is('var') || this.is('let') ? this.declaration() : this.is(';') ? [] : this.parts(this.sequence())
      this.want(';')
      const test = this.is(';') ? '1' : this.sequence().code
      this.want(';')
      const step = this.is(')') ? [] : this.parts(this.sequence())
      this.want(')')
      return [...first, ...this.loop(test, [...this.statement(), ...step])]
    }
    const value = this.sequence()
    if (!this.take(';') && !this.is('}') && this.next.kind !== 'end') this.fail('“;” expected')
    return this.parts(value)
  }

  /// `while` of EEL has its test at the end.
  private loop(test: string, body: string[]): string[] { return [`if(${test},while(${sequence([...body, test])}),0)`] }
  private parts(value: Expression): string[] { return value.parts ?? [value.code] }

  private declaration(): string[] {
    ++this.at
    const list: string[] = []
    do {
      const name = this.next
      if (name.kind !== 'name') this.fail('A name expected')
      ++this.at
      if (this.take('=')) {
        // `var m = {}` starts the presets that are functions.
        if (this.take('{')) this.want('}')
        else list.push(`${this.local(name.text)}=${this.assignment().code}`)
      }
    } while (this.take(','))
    return list
  }
  private local(name: string): string { return `js_${name}` }

  private sequence(): Expression {
    const first = this.assignment()
    if (!this.is(',')) return first
    const parts = this.parts(first)
    while (this.take(',')) parts.push(...this.parts(this.assignment()))
    return { code: sequence(parts), parts }
  }

  private assignment(): Expression {
    const target = this.conditional()
    const mark = this.next.text
    if (this.next.kind !== 'mark' || !/^(?:[+\-*/%|&]|)=$/.test(mark)) return target
    if (!target.name) this.fail('This is not a variable')
    ++this.at
    const value = this.assignment().code
    return { code: `(${target.code}=${mark === '=' ? value : `${target.code}${mark[0]}(${value})`})`, parts: [`${target.code}=${mark === '=' ? value : `${target.code}${mark[0]}(${value})`}`] }
  }

  private conditional(): Expression {
    const test = this.binary(0)
    if (!this.take('?')) return test
    const yes = this.assignment()
    this.want(':')
    const no = this.assignment()
    // The converter wrote comparisons as `a<b?1:0`.
    if (yes.value === 1 && no.value === 0 && /^(?:above|below|equal|bnot|band|bor)\(/.test(test.code)) return { code: test.code }
    return { code: `if(${test.code},${yes.code},${no.code})` }
  }

  private static readonly levels: string[][] = [['||'], ['&&'], ['|'], ['&'], ['==', '!=', '===', '!=='], ['<', '>', '<=', '>='], ['+', '-'], ['*', '/', '%']]

  private binary(level: number): Expression {
    const marks = Reader.levels[level]
    if (!marks) return this.unary()
    let left = this.binary(level + 1)
    while (this.next.kind === 'mark' && marks.includes(this.next.text)) {
      const mark = this.next.text
      ++this.at
      const a = left.code, b = this.binary(level + 1).code
      switch (mark) {
        // JavaScript does not calculate the second side when the first one decides. That matters for random numbers.
        case '||': left = { code: hasEffect(b) ? `if(${a},1,bnot(bnot(${b})))` : `bor(${a},${b})` }; break
        case '&&': left = { code: hasEffect(b) ? `if(${a},bnot(bnot(${b})),0)` : `band(${a},${b})` }; break
        case '==': case '===': left = { code: `equal(${a},${b})` }; break
        case '!=': case '!==': left = { code: `bnot(equal(${a},${b}))` }; break
        case '<': left = { code: `below(${a},${b})` }; break
        case '>': left = { code: `above(${a},${b})` }; break
        case '<=': left = { code: `bnot(above(${a},${b}))` }; break
        case '>=': left = { code: `bnot(below(${a},${b}))` }; break
        default: left = { code: `(${a}${mark}${b})` }
      }
    }
    return left
  }

  private unary(): Expression {
    if (this.take('-')) {
      const { code, value } = this.unary()
      return value === undefined ? { code: `(-${code})` } : { code: `(-${code})`, value: -value }
    }
    if (this.take('+')) return this.unary()
    if (this.take('!')) return { code: `bnot(${this.unary().code})` }
    for (const mark of ['++', '--']) {
      if (!this.take(mark)) continue
      const { code } = this.unary()
      return { code: `(${code}=${code}${mark[0]}1)`, parts: [`${code}=${code}${mark[0]}1`] }
    }
    const value = this.postfix()
    for (const mark of ['++', '--']) {
      // The value before the change is not in use anywhere.
      if (this.take(mark)) return { code: `(${value.code}=${value.code}${mark[0]}1)`, parts: [`${value.code}=${value.code}${mark[0]}1`] }
    }
    return value
  }

  private postfix(): Expression {
    const token = this.next
    ++this.at
    if (token.kind === 'number') return { code: number(Number(token.text)), value: Number(token.text) }
    if (token.text === '(' && token.kind === 'mark') {
      const value = this.sequence()
      this.want(')')
      return value.parts ? { code: value.code, parts: value.parts } : { code: value.code }
    }
    if (token.kind !== 'name') {
      --this.at
      this.fail('A value expected')
    }
    let path = token.text
    if (path === 'Math' && this.take('.')) path += `.${this.name()}`
    if (this.is('(')) return this.call(path)
    if (path !== this.variables) return { code: this.local(path), name: true }
    const name = this.take('.') ? this.name() : this.key()
    if (name === 'megabuf' || name === 'gmegabuf') {
      this.want('[')
      const place = this.sequence().code
      this.want(']')
      return { code: `${name}(${place})`, name: true }
    }
    return { code: this.variable(name), name: true }
  }

  /// Some variables have the name of a function, for example “int”.
  private variable(name: string): string { return plain.has(name) ? `${name}_` : name }

  private name(): string {
    const { kind, text } = this.next
    if (kind !== 'name') this.fail('A name expected')
    ++this.at
    return text
  }
  private key(): string {
    this.want('[')
    const { kind, text } = this.next
    if (kind !== 'string' || !/^\w+$/.test(text)) this.fail('The name of a variable expected')
    ++this.at
    this.want(']')
    return text
  }

  private call(path: string): Expression {
    const values: string[] = []
    this.want('(')
    if (!this.is(')')) do values.push(this.assignment().code); while (this.take(','))
    this.want(')')
    const mark = operators[path]
    if (mark) return { code: `(${values.join(mark)})` }
    const name = functions[path] ?? path.replace(/^Math\./, '')
    if (!plain.has(name)) this.fail(`EEL has no function “${path}”`)
    return { code: `${name}(${values.length ? values.join(',') : '1'})` }
  }
}

/// The statements of a text or of a function with one parameter.
export function toEEL(source: string | ((...values: never[]) => unknown) | undefined | null): string[] {
  if (!source) return []
  let text = String(source), variables = 'a'
  if (typeof source === 'function') {
    const start = /^\s*(?:function\b[^(]*)?\(?\s*(\w*)\s*\)?\s*(?:=>)?\s*\{/.exec(text)
    if (!start) throw new Error('This function has no body')
    variables = start[1] || 'm'
    text = text.slice(start[0].length, text.lastIndexOf('}'))
  }
  // Lists of names for the converter itself.
  text = text.replace(new RegExp(`\\b${variables}\\.rkeys\\s*=\\s*(?:\\[[^\\]]*\\]|"[^"]*"\\.split\\("[^"]*"\\))\\s*;?`, 'g'), '')
  const reader = new Reader(text, variables), list = reader.statements()
  if (!reader.finished()) throw new Error('A “}” without its “{”')
  return list
}
