# MilkDrop for the web

The renderer of the apps as a library for browsers. It draws `.milk` presets in a canvas and reproduces MilkDrop 2.25c. It needs WebGL 2 and WebAssembly.

The equations, the meshes and the shader translator are the Swift code of the apps, and the renderer is `Renderer/GLES.hpp`. Both are one WebAssembly module. The TypeScript around it gives WebGL to the module and has the public API.

## Use

```js
import { Renderer } from '@cofob2/milkdrop'

const renderer = await Renderer.create(canvas, { width: 1280, height: 720 })
renderer.connectAudio(source)                 // any node of the Web Audio API
await renderer.loadPreset(milkText, 2.7)      // the text of a .milk file, seconds of the transition

const draw = () => { renderer.render(); requestAnimationFrame(draw) }
draw()
```

`src/renderer.ts` describes every option and method.

| Option | What it does |
|---|---|
| `width`, `height` | The size of the picture. Without them, that of the canvas |
| `module`, `images` | Where `milkdrop.wasm` and the folder of images are. Without them, next to the script |
| `profile` | `original` (default), `exact` or `performance`, see below |
| `mode` | The program whose picture presets give: `milkdrop` (default), `projectm`, which follows projectM 4.1.8, or `butterchurn`, which follows butterchurn 2.6.7. `renderer.mode` changes it for the presets loaded next |
| `seed` | Repeats the random values |
| `effectRate` | Steps of the effects in a second. 60 looks the same on a display of any speed |
| `limitFlashes` | Dims flashes that are not safe for people with photosensitive epilepsy |

A page without modules has `<script src="milkdrop.min.js"></script>` and `window.milkdrop`.

## Presets that are ready

`PresetCache` has the 9,795 presets of the Cream of the Crop collection and those of the apps, with their shaders already translated. A page needs no preset files and no `useOriginalShaders` for them, and a preset is one request of about 9 KB.

```js
import { PresetCache, Renderer } from '@cofob2/milkdrop'

const cache = await PresetCache.open() // null when it has nothing for this version of the library
const good = cache.presets.filter(preset => !preset.defects.length && preset.isSafe)
const preset = good[Math.floor(Math.random() * good.length)]
await renderer.loadPreset(await cache.load(preset))
image.src = URL.createObjectURL(await cache.picture(preset))
```

- The pixels are the same as those of the `.milk` file: 80 of 80 random presets on the frames 1, 10 and 60. The median of a load is 12.5 ms in place of 64 ms.
- `defects` names what is wrong with the file of a preset. `isSafe` is false for presets that flashed too much with a test track, and null for those without a measurement.
- The files work in every `mode`, and none of them needs the translator there.
- `await cache.find(file)` gives the preset with the same content as a `.milk` file, whatever its name, or null. Pass the bytes of the file or a `File`, not its text, because old presets are not UTF-8. The SHA-256 of the file as text works too.
- `PresetCache.open(address)` takes a copy on your own server. `scripts/preset-cache.sh` makes the files.

## In place of butterchurn

```diff
-import butterchurn from 'butterchurn'
+import butterchurn from '@cofob2/milkdrop/butterchurn'
```

Or, without modules, `dist/butterchurn.min.js` in place of `butterchurn.min.js` and `isSupported.min.js`. The rest of the page stays as it is.

- The presets of `butterchurn-presets` and the texts of `.milk` files work.
- The pictures are those of butterchurn. Of the 1,754 presets of version 2.4.7, butterchurn itself shows 1,731, and all of those have the same pixels here on the frames 1, 2, 3, 10 and 60 (256×192, Chrome on Direct3D 11).
- Changes between presets have the same pixels as well: 214 of 214 pairs on every frame in Chrome on Direct3D 11, and 44 of 44 on OpenGL. Until the first preset the canvas shows the same gray wave as butterchurn.
- With the option `mode: 'milkdrop'` the same presets give the picture of MilkDrop. `Renderer/COMPATIBILITY.md` lists where the two differ.
- The module loads in the background. The canvas stays empty for this time, and calls wait for it. `visualizer.ready` tells when it is there.
- `meshWidth`, `meshHeight`, `pixelRatio`, `textureRatio`, `outputFXAA`, `setInternalMeshSize` and `setOutputAA` have no effect. MilkDrop has one mesh and no smoothing.

## Profiles

| Profile | Picture | Median of a frame, 1080p | Median of a load |
|---|---|---|---|
| `original` | The calculations of the original, in its order. The graphics card's own functions and filters | 0.70 ms | 32 ms |
| `exact` | Also the functions and the filters of the original's card, with whole numbers | 2.56 ms, up to 68 ms | 472 ms |
| `performance` | The compiler may change the order of the calculations | 0.69 ms | 27 ms |

Measured on 40 random presets with an RTX card and Chrome on Direct3D 11. The profile `performance` has no gain on such a card.

Presets with the same pixels as MilkDrop on the frames 1, 10 and 60 (256×192, seed 1):

| Browser | `exact` | `original` |
|---|---|---|
| Chrome, Direct3D 11 | 298 of 298 | 297 of 298 |
| Chrome, OpenGL | 98 of 98 | 297 of 298 |
| Chrome, Vulkan | 98 of 98 | 295 of 298 |
| Firefox, Direct3D 11 | 98 of 98 | 97 of 98 |

The others differ by at most two steps of 255 in at most 266 pixels. 98 presets are the control set, which has the difficult ones. 200 are random.

The tests use the images of the presets as PNG. A browser decodes JPEG files itself, so a preset with such an image can differ in the last bits.

Against butterchurn 2.6.7, on 40 of its own presets at 1080p in Chrome:

| | Frame, median | Frame, mean | Load, median |
|---|---|---|---|
| butterchurn | 0.90 ms | 1.11 ms | 7 ms |
| Here, mode `butterchurn` | 0.57 ms | 0.88 ms | 26 ms |
| Here, mode `milkdrop` | 0.54 ms | 0.78 ms | 23 ms |

A load here does not stop the page for that time. The page works for about 3 ms, and the browser compiles the shaders on the side while the last preset plays on.

## Size

`milkdrop.wasm` has 9.7 MB, 2.9 MB with gzip. The scripts have 34 KB. The images have 3.7 MB, and the browser loads one only when a preset asks for it.

`original-shaders.bin` (6.7 MB) is optional. It has the shaders of known presets as the compiler of MilkDrop made them, and the numbers of the table need it:

```js
renderer.useOriginalShaders(new Uint8Array(await (await fetch('original-shaders.bin')).arrayBuffer()))
```

## Visualizer

`visualizer/` is the site https://visualizer.cfb.wtf. It draws one preset in the whole window, from the preset cache. `?hash=<SHA-256 of the .milk file>` names the preset. If the cache does not have it, the page loads `&url=<address of the file>`, and `&pack=` and `&name=` are its labels. `&mode=projectm` or `&mode=butterchurn` changes the engine.

```bash
npm run build:visualizer   # build/visualizer, a folder of static files
```

## Build

Swift 6.3 and its SDK for WebAssembly (`scripts/build-module.sh` tells where it looks), Node.js 24.

```bash
cd Web
npm ci
npm run build:module   # dist/milkdrop.wasm
npm run build          # the scripts, the images and the presets of the demo
```

## Test

```bash
node Web/test/server.mjs 8911
```

| Page | What it does |
|---|---|
| `/demo/` | The demo, with a test beat, a sound file or the microphone |
| `/test/api.html` | Checks the API and the butterchurn adapter. The answers go to `GET /next-report` |
| `/test/script.html` | Checks the scripts for pages without modules |
| `/?workers=1` | A worker that draws what `POST /draw` asks for, for the comparison with MilkDrop |
