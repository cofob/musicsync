// Copies the images and the original shaders of the apps into dist.
import { cpSync, mkdirSync, readdirSync, rmSync, writeFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'

const from = fileURLToPath(new URL('../../Sources/MilkDropKit/Resources/', import.meta.url)), to = fileURLToPath(new URL('../dist/', import.meta.url))
rmSync(`${to}textures`, { recursive: true, force: true })
mkdirSync(`${to}textures`, { recursive: true })
const names = readdirSync(`${from}Textures`).filter(name => /\.(png|jpe?g|bmp)$/i.test(name)).sort()
for (const name of names) cpSync(`${from}Textures/${name}`, `${to}textures/${name}`)
writeFileSync(`${to}textures/index.json`, JSON.stringify(names))
cpSync(`${from}OriginalShaders.bin`, `${to}original-shaders.bin`)

// The presets of the demo.
const demo = fileURLToPath(new URL('../demo/presets/', import.meta.url))
rmSync(demo, { recursive: true, force: true })
mkdirSync(demo, { recursive: true })
const presets = readdirSync(`${from}Presets`).filter(name => name.endsWith('.milk')).sort((a, b) => a.localeCompare(b, 'en', { sensitivity: 'base' }))
for (const name of presets) cpSync(`${from}Presets/${name}`, `${demo}${name}`)
writeFileSync(`${demo}index.json`, JSON.stringify(presets))
