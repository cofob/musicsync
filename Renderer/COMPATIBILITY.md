# Engine differences for the compatibility modes

`Compatibility` (`Sources/MilkDropKit/Preset/Compatibility.swift`) has the modes `original`, `projectM` and `butterchurn`. All of them work with OpenGL ES, Direct3D 11, Metal and in the web library. This file lists the differences.

## The projectM mode

The reference is projectM 4.1.8 built with `ENABLE_GLES=ON`, clang and libstdc++, on Mesa llvmpipe. The mode has its own path, so it changes neither the output nor the speed of `original`:

| Part | File |
|---|---|
| Preset file, code, audio, shapes and waves | `Sources/MilkDropKit/ProjectM/` |
| Text of the shaders before the translation | `Sources/MilkDropKit/ProjectM/PMShader.swift` |
| HLSL to GLSL. The sources of `hlslparser` (MIT) that projectM ships | `Renderer/HLSLParser/` |
| Drawing, and the shaders that projectM's GLSL compiler refuses | `Renderer/ProjectM.hpp`, `Renderer/GLESProjectM.hpp`, `Renderer/D3DProjectM.hpp` |
| GLSL to HLSL for Direct3D 11 | `Adapter` in `Renderer/D3DProjectM.hpp` |

Checked on 2026-12-25: 727 presets, chosen at random and by the features of their shaders, frames 1, 2, 3, 10 and 60 at 256 × 192. 722 are equal in each pixel. projectM refuses to load the other 5 because of errors in their code, and so does the mode. 200,000 random programs give the same numbers in both interpreters.

**Direct3D 11.** The mode translates the finished GLSL, not the text of the preset, so the picture keeps what projectM's translator does: `pow`, `sqrt` and `log` of absolute values, `mod` that rounds down, `(int)(a)*b` as `int(a*b)`, products with 0 that are 0 also for infinity. An index outside a vector reads its last component, as the drivers do. HLSL would read 0. Of 4,790 shader texts, Mesa refuses 38 and the mode refuses the same 38, which get the plain shader.

**Precision.** The GLES build of projectM asks for `mediump` in its vertex shaders and its own passes. Mesa and NVIDIA then calculate with 16 bits, and a border can be up to 1/32 of a pixel away at a width of 256. Desktop OpenGL ignores the word and calculates with 32 bits.

| Renderer | Precision |
|---|---|
| OpenGL ES, Android, web | `mediump`, as projectM on OpenGL ES |
| Direct3D 11 | 32 bits, as projectM on desktop OpenGL |

**Drivers.** Between two drivers projectM's own picture differs in the last bits of its functions and filters, and a preset with feedback lets such a bit grow. The Direct3D picture was therefore compared with our OpenGL picture with 32 bits on the same card. First frame of the 722 presets: 648 with no pixel more than 2 of 255 away, all with a mean error under 1. Frame 60: 600 with a mean error under 1. The web library in Chrome differs from both by about the same amount: 35 of 40 presets are within that error of the Direct3D picture on frame 60, 27 of 40 of the OpenGL one, and the two native pictures agree on 28 of 40.

**Projector and computed frames.** The packets of **Compute on this PC** have no place for the pictures of other engines. In the modes `projectM` and `butterchurn` the projector computes the preset itself or gets a video.

Behaviour that is easy to miss, and that the mode repeats:

- The first frame of a preset with blur, and the first after a change of the size, has no shapes, waves and borders. `BlurTexture::Update` allocates its pictures, which makes framebuffer 0 current.
- In a preset with blur the first textured shape of a frame clamps at the edges and the others repeat. The blur leaves its sampler bound.
- Images are multiplied by alpha as `(c * a + 128) >> 8`, so the bright colours of opaque images get one step darker.
- The release build uses `-ffast-math` for the code of presets: comparisons with NaN are false, and a division by NaN gives 0.

Differences that are left:

| Topic | projectM | Mode `projectM` |
|---|---|---|
| `shapecode_N_image` | Texture of a shape | Ignored. None of the 10,347 presets of the test has it |
| `progress` | Its own random length of a preset | The length that the application uses |
| Random images and noise | Random | Random in the applications. A reference run uses the generator of libstdc++ with a fixed seed |

**Changes between presets.** A new preset starts from the last picture of the old one, also without a blend. With a blend both presets run, each with its own feedback, and one of the six effects of projectM mixes the finished pictures: a circle, clouds, a fade, a line at any angle, a fold and a blur to the middle (`ProjectM/PMEffect.swift`, `effectSource` in `ProjectM.hpp`). Checked against projectM on Mesa on every frame from the one before a change to six after it, at 256×192:

| Change | Pairs of presets | Equal pixels on all frames | Largest difference |
|---|---|---|---|
| At once | 42 | 42 | 0 |
| Within 0.5 s, all six effects | 80 | 27 | 1 of 255 |
| A new change after 0.2 s | 14 | 0 | 1 of 255 |

projectM's shaders for the effects ask for `mediump` numbers. A phone and Mesa then calculate with 16 bits, where the random numbers of the circle, the clouds and the line overflow, so projectM itself draws them wrong there. We calculate with 32 bits, as projectM on a computer, and so does the reference build. The clouds use the sine of large numbers, so their shape depends on the graphics card, in projectM too. Direct3D 11, Chrome and Metal have the same effects as OpenGL ES.

**Metal.** The mode runs the same C++ and the same GLSL as OpenGL ES. Checked on 2026-12-25 on an M4 Pro against our web module in Chrome on the same Mac, 198 presets: 195 have the same pixels on frame 1 and 142 on frame 60, and 186 have a mean error under 0.1 of 255 on frame 60. projectM itself does not run on Metal. Of the shaders of 1,000 presets, Metal refuses the same 33 as Mesa. Presets with a random texture (`rand00`, for example 5295 and 4108) can select another image in the web library, because the list of its images has another order.

## The butterchurn mode

The reference is butterchurn 2.6.7 with the presets that its converter (`milkdrop-preset-converter`) makes. The mode has its own path, as that of projectM:

| Part | File |
|---|---|
| Preset file, code, audio, shapes and waves | `Sources/MilkDropKit/Butterchurn/` |
| HLSL to GLSL, as the converter writes it | `Sources/MilkDropKit/Butterchurn/BCShader.swift` |
| Drawing | `Renderer/Butterchurn.hpp`, `Renderer/GLESButterchurn.hpp`, `Renderer/D3DButterchurn.hpp` |
| GLSL to HLSL for Direct3D 11 | `Adapter` in `Renderer/D3DLayers.hpp` |

Checked on 2026-12-25 against butterchurn in Chrome on Direct3D 11, with the frames 1, 2, 3, 10 and 60 at 256 × 192:

| What | Equal in each pixel |
|---|---|
| Web library, `.milk` files | 530 of 530 |
| Web library, the presets of `butterchurn-presets` 2.4.7 | 1,731 of 1,731 |
| Direct3D 11, `.milk` files | 530 of 530 |

Presets that butterchurn itself cannot show are not in these numbers. What the code of the presets calculates was also compared without drawing, with butterchurn in Chrome 159: all 10,126 presets that the converter takes give the same numbers in these frames.

**Last bits.** Chrome 159 gives the nearest number for sine, cosine, tangent, their inverses, the exponent and the logarithm. The C libraries of the systems do not, and neither do other JavaScript engines: butterchurn in Node 26 calculates other numbers than in Chrome for 47 presets. A preset that puts a result into its next step many times, such as `Packs` 5959, then draws another picture. So the mode has its own functions (`ExactMath.swift`), which are the same on all systems. For 20,000 values of each function they are equal to those of Chrome. Only `pow` differs in 4 of 20,000 values: Chrome takes the second nearest number there, and the mode the nearest.

**Direct3D 11.** Chrome on Windows draws with Direct3D 11 through ANGLE, which rewrites the shaders. The mode writes the same HLSL: constants folded with 32 bits, an own register for each uniform, `atan(0, 0)` as `atan2(0, 1)`, matrix products in ANGLE's order, `pow(x, 9)` as products. Of the 4,508 different shaders of the test that Chrome accepts, 4,475 compile to the same instructions. The pictures of the others were compared where there is a reference, and they are equal.

**Drivers.** On OpenGL the picture is equal to that of butterchurn in Chrome on the same OpenGL (59 of 59). A program without ANGLE, such as the projector, gives the text to the driver as it is. The first frame then differs by one or two levels of 255 in a few pixels, and a preset with feedback can let that grow.

Behaviour that is easy to miss, and that the mode repeats:

- `rand(x)` gives whole numbers for a file without `MILKDROP_PRESET_VERSION=201` after `[preset00]`. That is nearly every file, because the line is before the section. Otherwise it gives fractions.
- Conditions without brackets do not have the levels of C. The converter takes them in pairs from the left: `a > b && c == d` is `a > ((b && c) == d)`, and `a > b && c` is `(a > b) && c`. The first `|` or `&` takes the value before it, and a later one all from there on: `a > b & c > d & e` is `a > (((b & c) > d) & e)`.
- `a * (b > c) && (d > e)` is `a * ((b > c) && (d > e))`.
- Whole numbers in the code do not end at 2³¹, unlike in MilkDrop.
- It writes constants in shaders with at most six decimals.
- An unknown image gets the picture `clouds2`.
- Motion vectors are lines of one pixel. The thick border of a shape is the same line four times, at one place.
- The shader of points does not set their size. Direct3D then draws none, and OpenGL what the driver likes.
- `texsize_<image>` does not exist. A shader that asks for it does not compile.

Differences that are left:

| Topic | Butterchurn | Mode `butterchurn` |
|---|---|---|
| A shader that does not compile | Draws nothing, or stops | Tries the text of the file without the added parentheses, then the shader of a preset without one |
| Chains of conditions with conditions in brackets between them, such as `a > (b == c) > d` | May drop the brackets, because its grammar does not need them in pairs | Keeps the brackets |

The last row matters for 3 of 100 random expressions of this kind. All 91 statements of the 10,347 presets with two or more conditions give the same results as with the converter.

A preset of `butterchurn-presets` is JavaScript and GLSL. `Web/src/convert/` writes its code back as equations, and the renderer takes its shaders as they are. The file then has the line `shader_language=glsl`.

**Metal.** The mode runs the same C++ and the same GLSL as OpenGL ES. Checked on 2026-12-25 on an M4 Pro against butterchurn 2.6.7 in Chrome on the same Mac, 258 presets for which butterchurn gives a picture:

| Frame | The same pixels | Mean error under 0.1 of 255 |
|---|---|---|
| 1 | 258 | 258 |
| 60 | 229 | 254 |

Chrome allows Metal to change the order of the operations, and so does the mode. The compiler then sees other texts, so single bits differ, and feedback adds them up. Only `Packs` preset 7243 looks different on frame 60: its shader compares numbers that are almost equal. Our web module has the same difference to butterchurn in Chrome on this Mac.

**Changes between presets.** The mode has the three patterns of butterchurn, its random numbers for them, its mixed and switched values and its wrong `solarize` (`Butterchurn/BCBlend.swift`). Checked against butterchurn on every frame from two before a change to six after it, at 256×192:

| Where | Pairs of presets | With equal pixels on all frames |
|---|---|---|
| Web module, Chrome on Direct3D 11 | 214 | 214 |
| Web module, Chrome on OpenGL | 44 | 44 |
| Windows renderer, Direct3D 11 | 24 | 24 |
| Mac renderer, Metal | 24 | 19. The other five differ in a few pixels by at most 11 of 255 |

Before the first preset butterchurn shows a gray wave from a preset of its own, and a first change with a duration starts from it. The butterchurn adapter of the web module does the same (12 of 12 first changes equal). The apps show their first preset at once.

**Shaders that butterchurn refuses.** WebGL and Mesa refuse some GLSL texts of the converter, for example those that mix whole numbers and fractions in ways GLSL ES 3.00 forbids. Of the shaders of 1,000 presets, Mesa refuses 78 and Metal 15. Direct3D 11 accepts the additional ones as well. There the mode shows the preset, where butterchurn itself shows none.

## Largest visible differences

**projectM 4.1.8 against the original**

1. The fixed composite takes gamma, echo, brighten, darken, solarize and invert from the file. Per-frame changes have no effect. [Fixed composite](#fixed-composite)
2. The fixed composite always multiplies by the hue colours at full strength. `fShader` has no effect. Seen in captures. [Fixed composite](#fixed-composite)
3. The basic wave takes mode, dots, thick and additive from the file. Per-frame changes have no effect. Seen in captures. [Basic wave](#basic-wave)
4. One EEL syntax error rejects the whole preset. The original drops only the bad block. Seen in captures. [EEL](#eel)
5. A shader that hlslparser cannot translate is replaced by a plain one. Common cause: `sampler_state { … }`. Seen in captures. [Shader translation](#shader-translation)
6. A preset with composite shaders enabled but no composite text gets a plain copy, without gamma, echo or filters. [Composite with a shader](#composite-with-a-shader)
7. Bass, mid, treb and the custom spectrum come from the low-passed, unaligned waveform. [Audio](#audio)
8. Shader `time` does not restart with the preset, `vol` is a true mean, and random values are not shared by warp and composite. [Time and random values](#time-and-random-values)
9. The shader composite samples between four texels, so the picture is softer and half a pixel off. [Composite with a shader](#composite-with-a-shader)
10. Transitions render both presets separately and mix the finished pictures with one of six effects. [Transitions](#transitions)

**Butterchurn 2.6.7 against the original**

1. Blur reads the new frame after warp, before the waves and shapes. The original reads the previous complete frame. [Blur](#blur)
2. `bMotionVectorsOn=0` is ignored when the file has no `mv_a`, so old presets show motion vectors. Seen in captures. [Motion vectors](#motion-vectors)
3. Each motion vector longer than one pixel gets a horizontal length of one pixel. Seen in captures. [Motion vectors](#motion-vectors)
4. Warp shaders get a different `rad` (about half, no aspect) and `ang` (x and y swapped). [Warp](#warp)
5. Audio is 1024 samples of 8 bits, with a mono FFT and different bands. [Audio](#audio)
6. The fixed composite is one float pass: brighten is `sqrt`, solarize is `4x(1−x)`, nothing clamps between steps. [Fixed composite](#fixed-composite)
7. `rot_*` matrices and `progress` do not exist in shaders. `randNN` images do not exist. [Textures](#noise-and-image-textures)
8. The previous frame is sampled with mipmaps and anisotropy. The original has one level. [Warp](#warp)
9. Per-frame code also runs once at load, and shape variables carry over between instances. [Variables](#variables-and-code-blocks)
10. Version gates are absent and the converter rejects `^`, `?:` and `invsqrt`. [EEL](#eel)
11. Some of its presets turn the picture the other way. The converter writes `mul(a, float2x2(_qa))` without the transposition that GLSL needs. `Web/src/convert/preset.ts` turns such matrices back, so our picture of these presets is that of MilkDrop.

## Sources and notation

| Mark | Source |
|---|---|
| O | Original MilkDrop 2.25c, folder `vis_milk2`. `fs` = `milkdropfs.cpp`, `EEL` = the folder `ns-eel2` beside it. |
| P | `build/parity-reference/libprojectM-4.1.8`, folder `src/libprojectM`. `MP` = `MilkdropPreset`, `PE` = `vendor/projectm-eval/projectm-eval`, `HP` = `vendor/hlslparser/src` (both from the repository root of projectM). |
| B | Butterchurn 2.6.7, `Tests/MilkDropParityTests/Reference/butterchurn.min.js`. The file is minified, so `B:123` is a line of `prettier --parser babel --print-width 140 butterchurn.min.js`. |
| C | `milkdrop-preset-converter` 0.1.2, same folder. It has a few very long lines, so evidence is the output of a test conversion. |

Status: **S** = read in the source. **R** = run (converter output). **V** = seen in captures (`build/parity-interim/run`, 256×192, frames 1, 10 and 180). **?** = uncertain.

"Same" means that the code was compared and does the same thing.

The reference builds contain test patches. These are not behaviour: fixed seeds and a fixed clock in O, the clock, the framebuffer, the seeds and the hue phases in P (`build/parity-reference/*.sh`), a fixed clock and a non-floored `randint` in `reference.html`. The clean original is in `build/parity-reference/milkdrop-main`.

A preset carries its mode as `Preset.compatibility`. Hooks below are in `Sources/MilkDropKit` unless they start with `Renderer/`. A mode that changes shader text or parsing must also change the cache key (`CacheVersion.swift`).

## File parsing

Hook: `Preset/PresetFile.swift` `parse`, `code`, `codeKey`, `shaderEnabled`, `setting`, `number`; defaults in `Preset/PresetKeys.swift`; `Preset/DefaultShaders.swift`.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Missing line number | Stops at the first gap (`state.cpp:1072-1110`) | Same (`MP/PresetFileParser.cpp:78-106`) | Joins all lines, gaps ignored (C) | Dead code after a gap runs in Butterchurn | S, R |
| Join of code lines | No separator. `//` and `\\` comments removed | Newline between lines. A name split over two lines breaks | No separator | projectM rejects some long presets | S, R |
| Duplicate key | First wins (`state.cpp:62-177`) | First wins (`PresetFileParser.cpp:175`) | Last wins (C: `fDecay` .98 then .5 gives .5) | Different settings | S, R |
| Bad number | `sscanf`, prefix is used, else default (`state.cpp:180-201`) | `stoi`/`stof`, prefix is used, else default. Out of range gives default (`:108-138`) | `parseFloat`, prefix is used | Rare | S, R |
| Booleans | `!= 0` | `> 0` (`:142`) | Number is kept | Only negative values | S |
| Missing `wave_r/g/b/x/y` | 0, a bug (`state.cpp:1369-1373`) | 1, 1, 1, .5, .5 (`MP/PresetState.hpp:48-125`) | 1, 1, 1, .5, .5 (`B:5344-5454`) | Black wave in the corner against white in the centre | S |
| Missing shape `border_a` | .1 (`state.cpp:516-690`) | 0 (`MP/CustomShape.hpp:83`) | .1 | Faint border | S |
| `bMotionVectorsOn` without `mv_a` | Sets `mv_a` to 0 or 1 (`state.cpp:1382`) | Same (`MP/PresetState.cpp:89-90`) | Ignored, `mv_a` = 1 (C, `B:5344ff`) | White vectors on old presets | S, R, V |
| Version gate | Below 200 no shaders, 200 uses `PSVERSION`, above uses `PSVERSION_WARP/COMP` (`state.cpp:1310-1328`) | Same (`MP/PresetState.cpp:121-138`) | None. Shader text is always used (C) | Shader appears where the original uses fixed functions | S, R |
| Shaders on, text empty | Generates a full default shader: decay, wrap, gamma, echo, hue, filters (`state.cpp:1433-1446`, `plugin.cpp:9572-9594`) | Warp: default. Composite: plain copy | Built-in default (`B:3038-3040`) | See the composite sections | S |
| Extra keys | – | `shapecode_N_image` names a shape texture (`MP/CustomShape.cpp:106`) | – | Extension | S |
| Broken file | Loads what it can | NUL byte or a file over the size limit fails (`:29,65`) | Not checked | Preset missing | S |

## EEL

Hook: `EEL/EELLexer.swift` `tokens`, `withoutStraySemicolons`; `EEL/EELParser.swift` (`levels`, `binary`, `functions`); `EEL/EELMath.swift`; `EEL/EELScope.swift` `compileOrSkip`, `joinCodeLines`, `slot`.

### Numbers and functions

| Topic | Original | projectM | Butterchurn | Status |
|---|---|---|---|---|
| Precision | x87, 24-bit mantissa (`fs:65-92`), rounds toward zero | 64-bit double | 64-bit double | S |
| `=` with inf, NaN, denormal | Stores 0 | Stores the value (`PE/TreeFunctions.c:344`) | Stores the value | S |
| Division by zero | inf, then 0 when stored. Tiny divisors work | Divisor below 1e-5 gives 0 (`:578`) | Exactly 0 gives 0 (`B:410-476`) | S |
| `%` | Absolute values as unsigned 32-bit. `-7%3=-1` as text, `(-7)%3=1`. 0 divisor gives 0 | Signed 64-bit, keeps the sign: `(-7)%3=-1` (`:599-605`) | `floor(a) % floor(b)`, keeps the sign | S |
| `pow` errors | inf or NaN, 0 when stored | NaN gives 0. Base below 1e-5 with a negative exponent gives 0 (`:985-993`) | Not finite gives 0 | S |
| `sqrt` | `sqrt(abs(x))` | Same | Same | S |
| `asin`, `acos` outside ±1, `log` of ≤ 0 | NaN, 0 when stored | 0 | `Math` result, NaN | S |
| `invsqrt` | 32-bit trick, one Newton step (`0x5F3759DF`) | 64-bit trick (`:1185`) | Converter error "No function matching" | S, R |
| `sigmoid` | `1/(1+exp(−x·c))`, 0 if the denominator is ≤ 1e-5 | Same | Same formula, no epsilon | S |
| `rand(n)` | `r·max(floor(n),1)`, not rounded | Same formula and seed (`:1164-1170`) | `random·floor(n)`, n < 1 gives `random` | S |
| Comparison epsilon | 1e-5 in `if`, `!`, `==`, `!=`, `band`, `bor` (`EEL/ns-eel-int.h:56`) | Same, except `if`, which tests `!= 0` (`:303`) | 1e-5 in `if`, `bnot`, `equal`. `&&` and `\|\|` test exact zero | S, R |
| Loop limit | 1,048,576 | Same | Not checked | S |
| `megabuf` | 128 × 65,536, one per code context | Same size | 1,048,576 | S |
| `gmegabuf`, `reg00`–`reg99` | Shared by all presets of the process | One set per preset (`MP/PresetState.hpp:129-130`) | One set per preset. `reg` values pass between the blocks of that preset (`B:910-1012`) | S |
| Name length | 16 characters count (`EEL/ns-eel.h:126`) | All | All | S |

Effect: feedback presets that integrate positions drift apart after some hundreds of frames. Names that differ only after character 16 are one variable in the original.

### Grouping

| Expression | Original | projectM (`PE/Compiler.y:56-77`) | Butterchurn (converter, run) |
|---|---|---|---|
| `-2^2` | −4 | 4 | Parse error, `^` unknown |
| `2^3^2` | 64 | 64 | Parse error |
| `4*3%5` | 12 | 12 | 2, `mod(4*3, 5)` |
| `a%b^c` | `(a%b)^c` | `a%(b^c)` | Parse error |
| `a \|\| b && c` | One level, left to right | `&&` binds tighter | `a && b \|\| c` is grouped `(a&&b)\|\|c`. The other order was not tested |
| `a & b == c` | `(a&b)==c` | `a&(b==c)` | Not tested. `1+2&3` is `(1+2)&3` in all three |
| `a < b < c` | From the right | From the left | From the left |
| `a*b=c` | `a*(b=c)` | Assigns to a temporary, no effect | Parse error |
| `c ? x : y` | Works | Works. `c ? x=1 : y=2` probably parses as `(c ? x=1 : y)=2` (?) | Parse error |
| `$pi`, `$e`, `$phi`, `$x`, `$'c'` | Works | Not checked | `$PI` is a parse error |

Original evidence: `EEL/nseel-compiler.c:1164-1330`. Status: O and P from source, B run.

### Errors

| Topic | Original | projectM | Butterchurn |
|---|---|---|---|
| Syntax error in a block | The block is dropped, the preset runs | The preset fails to load (`MP/PerFrameContext.cpp:127-138,242-253`) | The converter throws, the preset fails |
| Function name without arguments (`a=sin;`) | Drops the block | Syntax error, preset fails | Reads a variable named `sin` |
| `0.99l` | Drops the block | Preset fails | Preset fails |
| Statement without assignment (`x*0.9;`) | No effect | No effect | The converter loses the `;` and writes invalid JavaScript. Preset fails |
| Stray `;` | Tolerated (`nseel-compiler.c:1115-1146`) | `;` first in a block is an error | `;;` works |

projectM rejects 78 of the 10,347 corpus files for this reason ([PARITY.md](PARITY.md)). In the interim run it rejected `00498 martin - the Dome ps2` with "Could not compile per-frame code" (V).

## Variables and code blocks

Hook: `Render/PresetEquations.swift` `init`, `runFrame`, `refreshFrame`, `setBase`, `pixelScopes`; `Render/CustomShapes.swift` `add`; `Render/CustomWaves.swift` `add`; `Render/Geometry.swift` `beginFrame`, `setBase`.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Init code | Once at load | Once at load | Once at load, then per-frame code runs once too (`B:910-1012`) | Counters are one step ahead | S |
| Built-ins each frame | Reset from the file (`fs:461-555`) | Same (`MP/PerFrameContext.cpp:151-232`) | Same (`B:1033`) | – | S |
| `q` each frame | Reset to the values after init | Same | Same | – | S |
| User variables | Persist | Persist | Frame code: only if they exist after the first run. Waves and shapes: only if their init code sets them (`B:969-1004`) | A counter without init code in a wave or shape stays at its first step | S |
| Per-pixel scope | Own variables, only `q` and the globals pass (`fs:641-675`) | Same | A copy of the frame variables. User variables of per-frame code are visible (`B:4931`) | A preset can work only in Butterchurn | S |
| Per-pixel `aspectx/y` | Inverse aspect (`fs:655-656`) | **Not** inverse (`MP/PerPixelContext.cpp:90`) | Inverse, same (`B:4931,5074`) | Wrong shape proportions on wide screens | S |
| Per-pixel `ang` | −π..π from `atan2`, y up (`plugin.cpp:2285`) | Same, but the exact left middle row is −π, not π (`MP/PerPixelMesh.cpp:166-177`) | 0..2π (`B:824`) | Presets that use `ang` directly change in the lower half | S |
| Shape instances | `t` and built-ins reset for each instance (`fs:2298-2522`) | Same (`MP/ShapePerFrameContext.cpp:87-136`) | Only listed built-ins reset. `q`, `t`, `sides` and user variables carry over (`B:1932ff`) | Different multi-instance figures | S |
| Wave frame and point code | Separate variables, `q` and `t` pass | Same (`MP/CustomWaveform.cpp:257-286`) | Shared variables (`B:1681ff`) | A preset can work only in Butterchurn | S |
| Clamps | gamma 0..8, echo zoom .001..1000 (`fs:678-679`) | None, file value is used | None | Extreme values only | S |

## Audio

Hook: `Audio/AudioLevels.swift` `update`, `lowPassed`, `analysisWindow`, `levels`, `averages`, `adjusted`; `Audio/AudioFFT.swift` `magnitudes`.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Buffer | 576 samples, 480 used after alignment (`pluginshell.cpp:3353-3498`) | Same | 1024 samples of 8 bits. The wave is 512 values, each the mean of two (`B:595-656`) | Different wave length and grain | S |
| Alignment to the last frame | Yes | Yes | No | Waves jump sideways | S |
| bass, mid, treb source | FFT of the **aligned** left wave, no low pass (`plugin.cpp:9510-9570`) | FFT of the low-passed, **unaligned**, oldest 480 samples (`Audio/PCM.cpp:49-66,93-109`) | Mono FFT of 1024 | Different beat strength | S |
| Bands | Bins 0–84, 85–169, 170–255 | Same (`Audio/Loudness.cpp:29-58`) | 20–320, 320–2800, 2800–11025 Hz (`B:683-742`) | Bass is much narrower | S |
| Averages | .2 up, .5 down. Long .9 for 50 frames, then .992, at 30 fps | Same rates, uses the real frame time | Same rates, fps limited to 15..144 | Small | S |
| Quiet input | Ratio 1 if the long average is below .001 | Same | Same | – | S |
| Custom spectrum | Two-sample low pass, before alignment (`pluginshell.cpp:1610,2003-2032`) | Same low pass, 480 samples | 512 bins with a log equaliser | Different bar heights | S |
| Wave smoothing | IIR over 576, scale `wave_scale/128` (`fs:933-942`) | Same method | Same method over 512 (`B:1224`) | Small | S |

## Warp

Hook: `Render/WarpMesh.swift` `update`, `vertices`; `Preset.wrapsWarp`; `Render/SceneFrame.swift`; `Renderer/Direct3D.hpp` and `Renderer/GLES.hpp` `mesh`; `Shader/MSLGenerator.swift` `global` for `rad` and `ang`.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Default mesh | 48×36 (`plugin.cpp:952,1199`) | 32×24 (`ProjectM.hpp:187-189`) | 48×36 (`B:4561`) | Coarser per-pixel motion in projectM | S |
| Motion formulas | `fs:1764-1943` | Same, computed on the GPU | Same (`B:4915-5010`) | – | S |
| Texel offset | +0.5 texel for D3D9 centres | None, equivalent in GL | None, equivalent in GL | – | S |
| Decay without a shader | 8-bit vertex colour, wraps above 1 (`fs:1949-2170`) | Float, limited to 1 (`MP/PerPixelMesh.cpp:307`) | Float, no limit | Trails fade slightly differently. `decay` > 1 is black in O, bright in B | S |
| Wrap without a shader | `wrap > 0.5` | `> 0.0001` (`:344`) | `!= 0` (`B:2794`) | Only odd values | S |
| `sampler_main` in a warp shader | Always wraps | Follows `bTexWrap` because the preset sampler is bound last to unit 0. If `sampler_fc_main` or `sampler_fw_main` is used, that one is changed instead (`:344-352`) | Follows `bTexWrap` in warp and composite (`B:2794,3242`) | Smeared edges when `bTexWrap=0` | S |
| Filter of the previous frame | One level | One level | Mipmaps and anisotropy (`B:5104`) | Softer when the picture shrinks | S |
| `rad` in the warp shader | `length(p·aspect)`, 1 near the edge (`plugin.cpp:2281`) | Same | `length(uv_orig − .5)`, half the value, no aspect (`B:2659`) | Different radius effects | S |
| `ang` in the warp shader | `atan2(y, x)` | Same | `atan(x, y)`, arguments swapped (`B:2659`) | Rotated by 90° and mirrored | S |
| Compile failure | Default warp shader (`plugin.cpp:3351-3720`) | Fixed warp with decay (`:91-111`) | The preset fails | – | S |

## Blur

Hook: `Render/Blur.swift` `ranges`, `size`, `encode`; `Shader/HLSLLiveness.swift` `blurLevel`; `Render/SceneFrame.swift` (order); `Renderer/Scene.hpp` `blurSize`, `blurTable`; `blur` in both backends.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Source | Previous complete frame, with waves and shapes (`fs:1679`) | Same (`MP/MilkdropPreset.cpp:123-125`) | New frame after warp, before the waves and shapes (`B:5152`) | Glow is missing around new objects, and one frame earlier elsewhere | S |
| Weights | 4, 3.8, 3.5, 2.9, 1.9, 1.2, .7, .3 | Same | Same (`B:3587`) | – | S |
| Sizes | 1/2, 1/4, 1/8, 1/8, 1/16, 1/16 with the rounding of `plugin.cpp:1980-1998` | Same (`MP/BlurTexture.cpp:329-359`) | Same ratios, aligned to 16 and 4 | – | S |
| Mipmaps on blur | No | No | Yes | Softer when zoomed out | S |
| Edge darkening | First level only, factor 5 | Same | Same | – | S |
| Range below .1 | min = max = average − .05, a bug | Same | Same (`B:4734-4745`) | – | S |
| Which levels run | Highest level used this frame. Unused levels are skipped | Text search at load, comments removed first (`MP/MilkdropShader.cpp:578-594`) | Text search at load for `sampler_blur1..3` (`B:4663`) | None, only speed | S |
| Blur samplers | Clamp unless the name has a prefix | Always clamp | Clamp | Edges of wrapped presets | S |

## Basic wave

Hook: `Render/BasicWave.swift` `add`, `process`, `smooth`, `generate`.

| Topic | Original (`fs:2765-3380`) | projectM (`MP/Waveform.cpp`) | Butterchurn (`B:1276-1580`) | Visible effect | Status |
|---|---|---|---|---|---|
| Per-frame `wave_mode`, `wave_usedots`, `wave_thick`, `wave_additive` | Used | Ignored, file value (`:41,66,88,93`) | Used | Wrong figure. `00365 Unchained & Rovastar - Luckless` draws two lines instead of a star | S, V |
| Number of modes | 8, `mode % 8` | 16. Modes 8–15 are a spectrum line and MilkDrop 2077 shapes (`Waveforms/Factory.cpp:25-75`) | 8 | Only files with `nWaveMode` > 7 | S |
| Mode 0 | Closed | Closed | Closed, 2π in place of 6.28 | – | S |
| Mode 1 | Open, alpha × 1.25 | **Closed** (`Waveforms/XYOscillationSpiral.cpp:9`), no 1.25 | Open, × 1.25 | Extra line | S |
| Modes 2, 5 alpha | × .07, .09, .11, .13 only at width exactly 256, 512, 1024, 2048. Else × 1 | Same factors by ranges, .15 above (`:166-217`) | By ranges: .09, .11, .13 | The original is about 10 times brighter at other sizes | S |
| Mode 3 alpha | .075, .15, .22, .33 **replaces** `wave_a` at exact widths. × 1.3 × absolute treble² | Multiplies `wave_a`. Relative treble² | Multiplies `wave_a`. Relative treble² | Different brightness on treble | S |
| Mode 5 position | `(…)·aspect + position` | Same | `(…)·(aspect + position)`, a bug (`B:1400-1401`) | Scales with the position, stays in the centre | S |
| Modes 4, 6, 7 on narrow targets | At most width/3 points | Points divided by 3 when above width/3 | At most width/3 (`B:1369,1410`) | Only below about 1440 pixels wide | S |
| Alpha by volume | Multiplies | **Overwrites**, the mode factor is lost (`:139-157,219-222`) | Multiplies | Modes 1, 2, 3, 5 much brighter | S |
| Skip rule | Skips alpha < .004 | None | Skips `wave_a` ≤ .001 | None | S |
| Thick or dots | 4 passes, only when width ≥ 512 | 4 passes at every size | 4 passes at every size (`B:1553`) | Thicker on small targets | S |

For widths between the exact ones we already use the projectM ranges in every mode (`BasicWave.swift:114`).

## Custom waves

Hook: `Render/CustomWaves.swift` `add`, `smooth`; colour in `Render/Geometry.swift` `milkDropChannel`.

| Topic | Original (`fs:2579-2762`) | projectM (`MP/CustomWaveform.cpp`) | Butterchurn (`B:1681ff`) | Visible effect | Status |
|---|---|---|---|---|---|
| Sample count | `min(512, samples)` after frame code. `sep` is not subtracted | Same | 512 limit, then `sep` **is** subtracted | Shorter line with `sep` | S |
| First sample | Centred: `(480 − n)/2 ∓ sep/2`. Negative for n > 480, it then reads outside the array | Starts at 0. n > 480 is stretched (`:95-125`) | Centred in 512 | Different part of the wave | S |
| `sep` | Shifts left and right apart, shortens the spectrum | Only shortens the spectrum (`:137-151`) | Shifts | x and y are more alike in projectM | S |
| Fields that frame code can change | `samples`, `r`, `g`, `b`, `a`, `q`, `t` | Same | Also `sep`, `scaling`, `smoothing`, `spectrum`, `usedots`, `thick`, `additive` | Rare | S |
| Smoothing | `sqrt(smoothing·.98)`, both directions | Same | Same | – | S |
| Curve smoothing of lines | `SmoothWave` (`fs:2549-2577`) | Same | Same | – | S |
| Thick lines | 4 passes, step one pixel | Step half a pixel, y also uses the width (`:205-206`) | One pixel | Thinner in projectM | S |
| Dot size | 1, or 2 at width ≥ 1024, plus 1 if thick | 1, or 2 if thick (`:200`) | 1 or 2, plus 1 at ≥ 1024 | Small dots on large screens in projectM | S |
| Colour outside 0..1 | Wraps, `(int)(v·255) & 255` | Wraps (`Renderer/RenderItem.hpp:38`) | Clamps | Different colours | S |

## Custom shapes

Hook: `Render/CustomShapes.swift` `add`; `PresetGeometry.wraps` in `Render/Geometry.swift`; `geometry` in both backends.

| Topic | Original (`fs:2298-2522`) | projectM (`MP/CustomShape.cpp`) | Butterchurn (`B:1932ff`) | Visible effect | Status |
|---|---|---|---|---|---|
| Sides | 3..100 | Same | 3..100 (`B:1974ff`) | – | S |
| Instances | From the file, no limit found | No limit | 1..1024 | Rare | S |
| Texture wrap | Whatever the pass before left: clamp after blur, wrap after a warp shader, else the preset | Always repeat (`:222`) | Follows the preset (`B:2041`) | Smeared or repeated texture | S |
| `thick` | Per frame | From the file (`:290`), half-pixel step (`:293`) | Per frame | Thinner border | S |
| Fill colour outside 0..1 | Wraps | Wraps | Clamps | Different colours | S |
| Border colour outside 0..1 | Wraps | Clamps | Clamps | Different colours | S |
| Border line | One pixel, not smoothed | `GL_LINE_SMOOTH` on desktop GL (`:284`) | Not smoothed | Softer line | S |

## Borders, darken centre, motion vectors

Hook: `Render/Borders.swift` `add`, `darkenCenter`; `Render/MotionVectors.swift` `add`, `source`; `buildVectors` in `Render/Geometry.swift`; `vectors` in both backends; the order is in `Render/SceneFrame.swift`.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Border shape | `fs:3383-3488` | Same | Same (`B:2201`) | – | S |
| Border colour outside 0..1 | Wraps | Clamps | Clamps | Different colours | S |
| Darken centre | Alpha 3/32, half size .05 | Same | Same (`B:2280-2321`) | – | S |

### Motion vectors

| Topic | Original (`fs:1239-1390`) | projectM (`MP/MotionVectors.cpp`) | Butterchurn (`B:2439-2522`) | Visible effect | Status |
|---|---|---|---|---|---|
| Where they are drawn | On the previous frame, before warp (`fs:1038-1048`) | Same, not on the first frame | On the new frame, after warp and blur (`B:5157`) | Sharp vectors in Butterchurn, warped ones in the original | S |
| Direction | From the last mesh | From a 16-bit texture of the last warp | From the new mesh | Small | S |
| Length above the minimum | `mv_l` × motion | Same | dx is set to one pixel, dy is kept (`B:2489`) | All vectors look vertical | S, V |
| Minimum length | 1/width | `sqrt((1.25/W)² + (1.25/H)²)` (`:83-85`) | 1/width | Small dots | S |
| Threshold of `mv_a` | .001 | .0001 | .001 | – | S |

## Fixed composite

Used when the preset has no composite shader. Hook: `Render/SceneSimulation.swift` `fixedPasses`, `hueBase`; `Render/FixedShaders.swift`; `compose` in both backends; `Renderer/D3DShaders.hpp`.

| Topic | Original (`fs:4050-4370`) | projectM (`MP/VideoEcho.cpp`, `MP/Filters.cpp`) | Butterchurn (`B:3040`) | Visible effect | Status |
|---|---|---|---|---|---|
| Source of the values | Per-frame results | **The file.** Per-frame changes are ignored (`VideoEcho.cpp:85,110-113,211`, `Filters.cpp:39-53`, `FinalComposite.cpp:79-86`) | Per-frame results | Gamma pulses, echo moves and flashes are missing | S |
| Hue colours | Only when `fShader` > .001, mixed by its amount (`fs:4123-4143`) | Always, full strength (`VideoEcho.cpp:50-69`) | Same as the original | Coloured, darker picture. `00365`, `00393` and `00609` are tinted at `fShader` 0 to .07 | S, V |
| Hue phases | Random offsets exist but stay 0 | Random per preset (`MP/PresetState.cpp:25-32`) | Random per preset (`B:2985`) | Other colours | S |
| Precision | Additive passes, 8-bit colours, clamp after each pass | Same passes, float vertex colours | One float pass, clamp at the end | Banding, and highlights above 1 | S |
| Echo zoom, orientation | `(int) % 4`, layer drawn if alpha > .001 | Same | Same mapping | – | S |
| Echo sampler | Follows the state left before | Clamp (`VideoEcho.hpp:35`) | Follows `bTexWrap` | Edges | S, O ? |
| Brighten | Invert, square, invert: `1−(1−x)²` | Same | `sqrt(x)` | Butterchurn lifts dark areas more | S |
| Darken | `x²` | Same | `x²` | – | S |
| Solarize | Two passes, about `2x(1−x)` | Same | `4x(1−x)` | Butterchurn is twice as bright | S |
| Invert | `1−x` | Same | Same | – | S |

## Composite with a shader

Hook: `Render/SceneSimulation.swift` `CompCorners`, `shaderFrame`; `Preset/DefaultShaders.swift` `comp`; `mesh` in both backends.

| Topic | Original (`fs:4372-4470`) | projectM (`MP/FinalComposite.cpp`) | Butterchurn (`B:2946-3330`) | Visible effect | Status |
|---|---|---|---|---|---|
| Mesh | 32×24 | Same | Same | – | S |
| `ang` | 0..2π with a seam | Same | Not checked in the shader | – | S, B ? |
| `hue_shader` | Four corners, bilinear at vertices, 8-bit | Same formula, float, random phases | Same formula, float, random phase | Other colours | S |
| No composite text | Generated shader with gamma, echo, hue and filters | `ret = tex2D(sampler_main, uv).xyz` only (`:14,41-75`) | Default pass above | projectM is darker, usually by the factor `gamma` | S |
| Compile error | Generated default shader | Plain copy (`:101-113`) | Preset fails | As above | S |
| Texel centre | Positions move by half a texel for D3D9, so texels map one to one (`plugin.cpp:2048-2103`) | uv + half a texel without a position shift (`:184-185,254-255`) | One to one | projectM is softer and shifted by half a pixel | S, not measured |

## Noise and image textures

Hook: `Render/Noise.swift` `plane`, `volume`, `smooth`, `halved`; `Render/TextureLibrary.swift` `texture`, `randomSuffix`, `pick`; `Shader/MSLGenerator.swift` `textureRef`, `userTexture`; `noise` in both backends and `eachMipLevel` in `Renderer/Scene.hpp`.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Sizes | 256 lq, mq, hq, 32 lite, 32³ | Same | Same (`B:3951-4059`) | – | S |
| Values | Range 216/256, half range added, overflow goes into the next channel (`plugin.cpp:2420-2550`) | Same (`Renderer/MilkdropNoise.cpp:11-96`) | Same range, wraps inside the channel | Slight colour noise | S |
| Noise mipmaps | 2D yes, volume no | None | 2D yes | Grain when zoomed out | S |
| Volume cubic along Z | Z fraction | Same | Not checked | See [PARITY.md](PARITY.md) | S, B ? |
| Point samplers | All prefixes: `fw`, `fc`, `pw`, `pc` and reversed (`plugin.cpp:2953-2985`) | Same (`Renderer/TextureManager.cpp:305-350`) | Only `sampler_pw_noise_lq` | Smooth instead of blocky noise | S |
| Missing image | Sampler unbound (black), and the later constants of that shader are **not bound** (`plugin.cpp:3200-3210`) | 1×1 placeholder (`TextureManager.cpp:30,201`) | Built-in `clouds2` (`B:4128-4188`) | Black, flat or cloudy. We use `clouds2` in every mode (`TextureLibrary.swift:6`) | S |
| Image mipmaps | Full chain | None | Full chain and anisotropy (`B:4145-4160`) | Aliasing in projectM | S |
| Image alpha | Unchanged | Premultiplied (`TextureManager.cpp:220`) | Not checked | Images with alpha | S |
| `randNN` | Picked per shader, prefix filter (`plugin.cpp:3064-3099`) | One pick for warp and composite (`MP/MilkdropShader.cpp:104-133`) | Not supported | Other image | S |
| `texsize_<image>` | Set. For an unused texture it is 0 | Set | Never set | Division by zero in Butterchurn | S |

## Time and random values

Hook: `Render/SceneSimulation.swift` `advanceTime`, `frameGlobals`, `shaderFrame`, `presetProgress`; `RandomStreams`, `PresetRandom.shader`, `matrices`.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| `time` in equations | Since start | Since start (`ProjectM.cpp:439-457`) | Since start, adds 1/fps (`B:4892`) | – | S |
| `time` in shaders | Since the **preset** start, modulo 10,000 (`fs:3946-3969`) | Since start (`MP/MilkdropShader.cpp:154-155`) | Since start | Phase, and lost precision after hours. We use the global time in every mode | S |
| `fps` | Measured | The target setting, default 35 | Measured, starts at 30 | Speed of `fps`-based formulas | S |
| `progress` | 0..1 of the preset time | Same | In equations only | Butterchurn shaders that use it fail | S |
| `vol`, `vol_att` in shaders | `.3333·treb`, a bug (`fs:3970-3971`) | Mean of the three (`Audio/PCM.cpp:87-88`) | Mean of the three (`B:2867,2871`) | The original ignores bass | S |
| `mip_y` | From the width, a bug (`fs:3950`) | From the height | Not found | Rare | S |
| `rand_frame` | One value per frame, shared (`fs:862`) | New for each shader (`:168`) | New for each draw (`B:2876`) | Warp and composite grain no longer match | S |
| `rand_preset` | Per preset, shared | Per shader (`:26-49`) | Per preset (`B:947`) | Different variant | S |
| `rot_s/d/f/vf/uf/rand` | Per preset, shared. `rot_rand` new each frame | Per shader. Same order of rotation (`:172`) | Do not exist | Presets fail in Butterchurn | S |
| `roam_*`, `slow_roam_*` | `.5+.5·cos` and `.5+.5·sin`, speeds .329, 1.293, 5.070, 20.051 with phases (`fs:3988-3993`) | Same | Speeds .3, 1.3, 5, 20 without phases. Slow .005, .008, .013, .022 (`B:2885-2908`) | Slightly different drift | S |

## Transitions

Hook: `Render/SceneSimulation.swift` `show`, `mix`; `Render/BlendPattern.swift`; `Butterchurn/BCBlend.swift`; `ProjectM/PMEffect.swift`; `Library/PresetCycler.swift`. The rules of the original are in `PARITY.md`, "Transitions between presets". The butterchurn mode has those of butterchurn, see "Changes between presets" above. The projectM mode has the six effects of projectM, see "Changes between presets" there.

| Topic | Original | projectM | Butterchurn | Visible effect | Status |
|---|---|---|---|---|---|
| Method | One feedback image. Values, mesh and waves mix (`fs:588-749`), shaders mix by a pattern | Two full renders with own feedback, finished pictures mixed (`ProjectM.cpp:93-268`) | As the original (`B:4667-4722`) | The new preset does not eat the old picture in the same way | S |
| Patterns | Wipe, plasma, radial (`plugin.cpp:7833-7950`) | Circle, Plasma, SimpleBlend, Sweep, Warp, ZoomBlur (`Renderer/PresetTransition.cpp`) | Wipe, plasma, radial, same numbers (`B:4476-4524`) | Other look | S |
| Progress | Cosine for values | Per effect | Linear time, cosine for the wave (`B:4994,1474`) | Small | S |
| Gamma | Mixed (`fs:735`) | – | Snaps at half (`B:4667-4722`). We do the same | Jump in brightness | S |
| Solarize | Snaps to the old `solarize` | – | Takes the old **`brighten`**, a bug (`B:4713`) | Wrong flash | S |
| Default times | Settings | 30 s, soft cut 3 s | Set by the page | – | S |

## Shader translation

Hook: `Shader/HLSLPreprocessor.swift`, `HLSLParser.swift`, `HLSLTranslator.swift` `translate`, `MSLGenerator.swift` (`shaderBody`, `zero`, `infinityFunctions`), `MSLExpressions.swift` (`convert`, `binary`), `MSLCalls.swift` (`constant`, `intrinsic`, `mul`, `sample`), `ShaderMath.swift`.

| Topic | Original (D3DX, SM 2/3) | projectM (hlslparser to GLSL 330) | Butterchurn (converter to GLSL ES 300) | Status |
|---|---|---|---|---|
| `0 * inf`, `0 * NaN` | 0 in shader model 3 hardware | Emulated for scalars and vectors: 0 if a factor is 0 (`HP/GLSLGenerator.cpp:441-456,786-793`) | IEEE, gives NaN | S |
| `sqrt`, `log`, `log2`, `log10`, `rsqrt` of a negative | Uses `abs` | `abs` added (`:1006-1036`) | GLSL, undefined | S |
| `pow` of a negative | `pow(abs(x), y)`. Constant exponent 1 returns x | Same rules (`:1037-1090`) | Not checked | S |
| `acos`, `asin` outside ±1 | Polynomial result | Approximation (`:416-440`) | GLSL, undefined | S |
| Division by zero | Large value or inf | GLSL inf, driver dependent | GLSL, driver dependent | S, ? |
| Float `%` | `fmod`, sign of the left side | GLSL `mod`, sign of the right side (`:706-716`) | Not checked | S |
| `tex3Dlod` | Uses w as the level | Uses w as a **bias** (`:371`, `texture(…, w)`) | Not checked | S |
| Matrix product | D3D order | `mul(a,b)` becomes `(a)*(b)` with GLSL column constructors | Helper functions such as `matrix_row0` | S, effect ? |
| Uninitialised globals | 0 | GLSL undefined, usually 0 (?) | Same (?) | ? |
| Bool arithmetic | Converts to 0 or 1 | Casts are written for the operand types | `a+b+c` becomes a bool expression, see below | S, R |
| `float1`, implicit truncation | Accepted | Depends on the parser. Not tested | Not tested | ? |
| Code after the last `}` | Compiler sees it | Cut (`MP/MilkdropShader.cpp:430-475`) | Not checked | S |
| `sampler …;` declarations | Normal HLSL | A regular expression deletes the rest of the line. A multi-line `sampler_state { AddressU = … }` leaves broken text (`:619-632`) | Many become a non-uniform `sampler2D`, which GLSL rejects | S, V |
| Loops | Unrolled or real loops, compile can fail on ps_2 | Real loops | Real loops | S |
| After an error | Default shader. ps_2_a tries ps_2_b first | Fixed warp or plain copy | Preset fails | S |

Example: `01876 ORB - Smoke and Fire` declares its own samplers. projectM logs `Syntax error: expected ';' near 'AddressU'` and shows a nearly white frame (mean 233 of 255 at frame 10) where the original is nearly black (mean 1). (V)

`08314 undulant 03` is black in projectM and bright in the original. The cause was not found. (V, ?)

### Infinity and missing numbers, measured

The suite in `Renderer/Tests/Conformance` draws one gray level for each expression. Here `z` and `y` are 0 and `n` is −1, all from `q` values, so no compiler knows them. The numbers are levels of 255. All of these are composite shaders.

| Expression | Original | projectM | Butterchurn | Test |
|---|---|---|---|---|
| `z / y + 0.3` | 76 | 0 | 0 | `special-zero-by-zero` |
| `z / z` | 255 | 0 | 255 | `special-itself` |
| `(1/z) * y + 0.3` | 76 | 76 | 0 | `special-by-zero-times-zero` |
| `(1/z) / (1/y) + 0.3` | 76 | 0 | 0 | `special-inf-by-inf` |
| `1/z > 1/y ? 0.8 : 0.2`, also with `<` | 204 | 51 | 51 | `special-inf-greater`, `-less` |
| `lerp(0.3, 1/z, z)` | 76 | 0 | 0 | `special-lerp` |
| `min(z / y, 0.4)` | 0 | 102 | 102 | `special-min-nan` |
| `normalize(0) + 0.5` | 127 | 0 | 0 | `special-normalize`, `-reflect` |
| `log(z) * y + 0.3`, also `rsqrt`, `exp(1000) * z`, `pow(z, n) * y` | 76 | 76 | 0 | `special-log-times-zero` |
| `log(n * 0.5) + 1` | 78 | 78 | 0 | `special-log-minus` |
| `sqrt(n * 0.25)`, `rsqrt(n * 4)` | 127 | 128 | 0 | `special-sqrt-minus`, `-rsqrt-minus` |
| `pow(z, y)` | 255 | 0 | 0 | `special-pow-zero-zero` |
| `pow(z, n) * 0.001` | 255 | 0 | 255 | `special-pow-zero-minus` |
| `pow(uv.x - 0.5, 3) * 4 + 0.5` | 127, keeps the sign | 159, the absolute value | 127 | `special-pow-constant` |
| `fmod(0.7, z) + 0.2` | 51 | 0 | 0 | `special-fmod` |
| `fmod(n * 0.7, 0.5) + 0.5` | 76, the sign of x | 204, always positive | 204 | `special-fmod-minus` |
| `atan2(z, y) + 0.5` | 127 | 255 | 127 | `special-atan2` |
| `acos(n * 2) / 4` | 118, the approximation goes on | 125 | 0 | `special-acos` |
| `acos` of minus infinity | 0, no result | A number | 0 | `special-acos-log-comp` |
| `round(2.5) / 4` | 191, away from 0 | 128, to even | Does not compile | `special-round` |
| `(int)(n * 1.7) * 0.3 + 0.5` | 51 | 0 | Does not compile | `special-int` |
| `(uv.x > 0.3) + (uv.y > 0.6) * 2` | A sum of 0 and 1 | 0 | As the original | `special-bool-arithmetic` |
| Texture at an infinite coordinate | One texel | Black | A texel | `special-coordinate-inf` |

Where the warp mesh has no coordinates (`zoom = 0` for a part of it, tests `nowhere-*`):

| Case | Original | projectM | Butterchurn |
|---|---|---|---|
| A color of a coordinate, `abs(uv.x)`, `frac(uv.x)` | Black | Black | Black |
| `uv.x > 0.5 ? 0.8 : 0.2`, also with `<` | Always 0.8 | Always 0.2 | Always 0.2 |
| `uv.xyy * 0 + 0.4` | 0.4 | 0.4 | Black |
| A noise texture | Its first pixel | Black | Another pixel |

EEL numbers that are too large (tests `eel-overflow`, `eel-overflow-escape`):

| Case | Original | projectM | Butterchurn |
|---|---|---|---|
| `above(pow(10, 400), 4)` | 1 | 1 | 0 |
| `w*w - v*v` in a loop until both are too large | Stays a number, `above(w*w + v*v, 4)` stays 1 | Becomes NaN, `above` gives 0 | As projectM |

## Output format

Hook: `Render/Targets.swift` `texture`, `Renderer/Scene.hpp`.

| Topic | Original | projectM | Butterchurn | Status |
|---|---|---|---|---|
| Feedback format | X8R8G8B8 | RGBA8 | RGBA8 | S |
| Feedback size | Window rounded up to a multiple of 16 in automatic mode (`plugin.cpp:1879`) | Window size (`Renderer/TextureAttachment.cpp`) | Window size × a page setting | S |
| Output alpha | None | 1 | Canvas is opaque (`B:5343`) | S |

## Order of a frame

| Step | Original and projectM | Butterchurn |
|---|---|---|
| 1 | Per-frame code | Per-frame code, per-pixel code |
| 2 | Motion vectors on the previous frame | Warp |
| 3 | Warp | Blur of the new frame |
| 4 | Blur of the previous frame | Motion vectors on the new frame |
| 5 | Shapes, custom waves, basic wave, darken centre, borders | Same |
| 6 | Composite | Composite |

Evidence: `fs:1038-1140`, `MP/MilkdropPreset.cpp:78-170`, `B:5052-5207`.

## Butterchurn captures that fail

In the first run (`build/parity-interim/run`) only 9 of 59 presets rendered.

**Verdict: the stock converter is the cause. The harness shims are not. The harness lacked a workaround that the Mac test suite already had.**

### Converter defects

`milkdrop-preset-converter` 0.1.2 was run in plain Node, without `reference.html`.

| Defect | Test | Presets |
|---|---|---|
| The second operator of a left-to-right chain becomes `&&` | `a + b + c` gives `bool((a+b)) && bool(c)`. Also `a*b*c`, `a-b-c`, `a*b+c`. `(a+b)+c` and `a+b*c` are correct | 48 |
| A declared `sampler sampler_x` becomes a non-uniform `sampler2D` | GLSL error "sampler2D must be uniform" | 14 |
| The shader does not parse, the output is the error text | GLSL error "'parsing' undeclared" | 4 |
| An EEL statement without an assignment loses its `;` | `y*0.9 + 0.05;` before `y = …` gives "Unexpected identifier 'a'" | 2 (`01787`, `06517`) |

Presets can have more than one defect. These counts come from a static check of the converted shaders. It finds exactly 9 clean presets, the number that rendered. The result is the same with and without the shims, and with every V8 compiler setting tried, so it is not a timing or JIT problem.

The presets that ship with Butterchurn do not show this. Their shaders were made by another tool chain (names such as `tmpvar_` and `xlat_mutable` are from hlsl2glsl and glsl-optimizer).

### Harness fix

The Mac suite puts every operation of a shader in parentheses before the conversion (`HLSLPrinter.referenceMilk`). The capture script now does the same. `ButterchurnTextTests` writes the corpus in this form, and `scripts/butterchurn-render.py` takes the file from the folder in `MILKDROP_BUTTERCHURN_TEXT`:

```bash
MILKDROP_PACK_DIR=… MILKDROP_BUTTERCHURN_TEXT=<folder> swift test --filter ButterchurnTextTests
```

With this, 46 of the 59 presets render in WebGL2 (Chrome, D3D11).

The converter can move code that uses `hue_shader` out of the main function. `hue_shader` was declared only inside that function, so the shader did not compile. `reference.html` now declares it for the whole shader. In the random sample of 1,000 presets, 110 more presets render with this. The failures below without the `hue_shader` row are real failures of Butterchurn's converter:

| Cause | Presets |
|---|---|
| `hue_shader` is not declared in the shader that uses it (fixed in the test page) | 00421, 04175, 05567, 07082, 09022, 09465 |
| `int * float` stays without a conversion | 01767, 01968, 02355 |
| A global variable starts with a value that is not constant | 01678 |
| An EEL statement without an assignment loses its `;` | 01787, 06517 |
| The converter cannot parse the shader | 08314 |

`reference.html` has one wrong comment: it says that MilkDrop blurs the frame just warped. The original blurs the previous frame (`fs:1679`).

## Match with the original on the whole corpus

All 10,347 presets on 25 December 2026, seed 1, 256×192, 60 frames per second, 3 seconds of music. 91 frames of each preset are compared: the first one and each second one. An equal frame has the same value in each pixel. In the columns of the single frames a preset matches when the mean error after 4×4 averaging is not more than 1 of 255. A preset that an engine does not draw counts as no match.

| Engine | Equal presets | Equal frames | Frame 1 | Frame 10 | Frame 180 | Not drawn |
|---|---|---|---|---|---|---|
| MusicSync, Direct3D 11 | 10,347 | 100 % | 100 % | 100 % | 100 % | 0 |
| MusicSync, OpenGL ES, exact profile | 10,347 | 100 % | 100 % | 100 % | 100 % | 0 |
| projectM 4.1.8 | 25 | 1.52 % | 56.48 % | 7.78 % | 3.31 % | 78 |
| Butterchurn 2.6.7 | 31 | 1.25 % | 33.79 % | 5.43 % | 2.36 % | 1,424 |

In 12 presets the original refuses a shader. The reference there is a build of the original that draws its plain shader instead. The renderers of MusicSync ran on an RTX 5080. The first pass found 7 presets with small differences. Their causes are corrected (`PARITY.md`), and the renderer drew 10 presets again with a newer build. The newer build was then checked on 1,000 random presets on each platform, and on all presets whose shader text changed last.

projectM and Butterchurn have their own random generators, which explains only a part. On 170 presets of a random sample that use no random values, projectM matches on 4.7 % and Butterchurn on 5.9 % at frame 60.

## Not settled

- The half-pixel softness of the projectM composite is from source only. It was not measured.
- Parts marked "not checked" or "?" above, most of all: uninitialised shader globals, `float1`, implicit truncation, matrix order and division by zero in projectM and Butterchurn.
- The mean difference between the projectM and original captures is large for most presets, but one capture rarely proves one cause. Only the rows marked V were matched to a cause.
