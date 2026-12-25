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
| `seed` | Repeats the random values |
| `effectRate` | Steps of the effects in a second. 60 looks the same on a display of any speed |
| `limitFlashes` | Dims flashes that are not safe for people with photosensitive epilepsy |

A page without modules has `<script src="milkdrop.min.js"></script>` and `window.milkdrop`.

## In place of butterchurn

```diff
-import butterchurn from 'butterchurn'
+import butterchurn from '@cofob2/milkdrop/butterchurn'
```

Or, without modules, `dist/butterchurn.min.js` in place of `butterchurn.min.js` and `isSupported.min.js`. The rest of the page stays as it is.

- The presets of `butterchurn-presets` work: the library writes them back as `.milk`. All 1,754 of version 2.4.7 convert. The texts of `.milk` files work as well.
- The pictures are those of MilkDrop, not of butterchurn. `Renderer/COMPATIBILITY.md` lists where the two differ.
- The module loads in the background. The canvas stays empty for this time, and calls wait for it. `visualizer.ready` tells when it is there.
- `meshWidth`, `meshHeight`, `pixelRatio`, `textureRatio`, `outputFXAA`, `setInternalMeshSize` and `setOutputAA` have no effect. MilkDrop has one mesh and no smoothing.

## Profiles

| Profile | Picture | Median of a frame, 1080p | Median of a load |
|---|---|---|---|
| `original` | The calculations of the original, in its order. The graphics card's own functions and filters | 0.67 ms | 42 ms |
| `exact` | Also the functions and the filters of the original's card, with whole numbers | 2.43 ms, up to 67 ms | 408 ms |
| `performance` | The compiler may change the order of the calculations | 0.71 ms | 24 ms |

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

Against butterchurn 2.6.7, on 24 of its own presets at 1080p in Chrome: 0.60 ms for a frame against 0.84 ms, and 25 ms for a load against 7 ms.

## Size

`milkdrop.wasm` has 8.8 MB, 2.6 MB with gzip. The scripts have 34 KB. The images have 3.7 MB, and the browser loads one only when a preset asks for it.

`original-shaders.bin` (6.7 MB) is optional. It has the shaders of known presets as the compiler of MilkDrop made them, and the numbers of the table need it:

```js
renderer.useOriginalShaders(new Uint8Array(await (await fetch('original-shaders.bin')).arrayBuffer()))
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
