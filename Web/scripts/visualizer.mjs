// The site of the visualizer: build/visualizer in the root of the repository, for any server of static files.
// Every file but index.html and the images has the hash of its content in its name, so browsers can keep it.
import { build } from 'esbuild'
import { createHash } from 'node:crypto'
import { cpSync, mkdirSync, readFileSync, rmSync, writeFileSync } from 'node:fs'
import { basename } from 'node:path'
import { fileURLToPath } from 'node:url'

const path = name => fileURLToPath(new URL(`../${name}`, import.meta.url)), out = path('../build/visualizer')
rmSync(out, { recursive: true, force: true })
mkdirSync(`${out}/assets`, { recursive: true })
const keep = (name, extension, folder = 'dist') => {
  const file = `assets/${name}-${createHash('sha256').update(readFileSync(path(`${folder}/${name}.${extension}`))).digest('hex').slice(0, 10)}.${extension}`
  cpSync(path(`${folder}/${name}.${extension}`), `${out}/${file}`)
  return `/${file}`
}
const { metafile } = await build({
  entryPoints: [path('visualizer/app.js')], outdir: `${out}/assets`, entryNames: '[name]-[hash]', assetNames: '[name]-[hash]', publicPath: '/assets',
  bundle: true, minify: true, format: 'esm', target: 'es2022', legalComments: 'linked', metafile: true, logLevel: 'warning', loader: { '.woff2': 'file' },
  define: { MODULE: JSON.stringify(keep('milkdrop', 'wasm')), SHADERS: JSON.stringify(keep('original-shaders', 'bin')) },
})
cpSync(path('dist/textures'), `${out}/textures`, { recursive: true })
const names = Object.keys(metafile.outputs).map(name => basename(name)), find = end => `/assets/${names.find(name => name.startsWith('app-') && name.endsWith(end))}`
writeFileSync(`${out}/index.html`, readFileSync(path('visualizer/index.html'), 'utf8').replace('SCRIPT', find('.js')).replace('STYLE', find('.css')).replace('PREVIEW', keep('preview', 'jpg', 'visualizer')))
