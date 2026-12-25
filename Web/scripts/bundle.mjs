// The library for pages without modules, as `butterchurn.min.js` and `isSupported.min.js` of butterchurn: one script in place of both.
//
//   dist/milkdrop.min.js       window.milkdrop: what `index.ts` exports
//   dist/butterchurn.min.js    window.butterchurn and window.isSupported
//
// They look for `milkdrop.wasm` and `textures/` next to themselves.
import { build } from 'esbuild'
import { fileURLToPath } from 'node:url'

const path = name => fileURLToPath(new URL(`../${name}`, import.meta.url))
const shared = {
  bundle: true, minify: true, format: 'iife', target: 'es2022', legalComments: 'none', logLevel: 'warning',
  define: { 'import.meta.url': 'milkdropScript' },
  banner: { js: '(()=>{var milkdropScript=document.currentScript?.src||location.href;' },
  footer: { js: '})();' },
}
await build({
  ...shared, outfile: path('dist/milkdrop.min.js'),
  stdin: { contents: "import * as milkdrop from './index.ts'; window.milkdrop = { ...milkdrop }", resolveDir: path('src'), loader: 'ts' },
})
await build({
  ...shared, outfile: path('dist/butterchurn.min.js'),
  // Some pages use `butterchurn.default`, as with a module.
  stdin: {
    contents: "import butterchurn, { isSupported } from './butterchurn.ts'; window.butterchurn = Object.assign(butterchurn, { default: butterchurn }); window.isSupported = isSupported",
    resolveDir: path('src'), loader: 'ts',
  },
})
