# MilkDrop corpus parity

## Fixture and workflow

The comparison uses 256×192 top-first RGBA8 captures, a fresh preset instance per engine, seed 1 and a 60 Hz simulation clock. The supplied audio file is decoded to unsigned mono PCM at 44,100 Hz. Each step advances the input by 735 samples. The default clip starts 10 seconds into the audio and lasts three seconds. WebM panels display every second simulated frame at 30 Hz, with the same decoded PCM encoded as Opus. The MusicSync brightness limiter, overlays and preset transitions are excluded.

The seed fixes each engine's random stream. It does not impose an identical RNG implementation, draw sequence, audio analysis window or texture noise across engines. Record differences in these stages alongside the visual results. GPU readback, compiler diagnostics and frame timing must accompany any claim of backend parity or performance.

1. Run the portable audit to identify unsupported or malformed EEL and shader source. The corpus roots are the bundled `Presets` and a frozen copy of the user's `Packs` directory. The audit streams one JSON line per file and reuses translations of identical shader stages.
2. Run an incremental one-frame comparison (`--frames 1 --no-video`) for driver compilation and readback triage. Run a longer comparison for motion, recurrence and audio-dependent behavior. The default 180 simulated frames produce a three-second clip.
3. Review reports as they arrive. Use original MilkDrop's semantics when they can be verified, or shared behavior when original behavior is unavailable. Reproduce a suspected defect with a single entry (`--start N --limit 1`). After a code change select a fresh output directory and rerun from entry zero. The manifest prevents the accidental reuse of captures from a different configuration.

```sh
MILKDROP_PACK_DIR="$PWD/build/parity-corpus/Packs" \
MILKDROP_AUDIT_OUT="$PWD/build/corpus-audit.jsonl" \
  swift test --filter CorpusAuditTests

python3 scripts/compare-renderers.py \
  --root Sources/MilkDropKit/Resources/Presets \
  --root build/parity-corpus/Packs \
  --texture Sources/MilkDropKit/Resources/Textures \
  --audio '/mnt/c/Users/cofob/Downloads/Rick Astley - Never Gonna Give You Up.mp3' \
  --engine gles=/path/to/gles-capture \
  --engine projectm=/path/to/projectm-render \
  --engine d3d=/path/to/d3d-capture-wrapper \
  --engine butterchurn=/path/to/butterchurn-render-wrapper \
  --engine milkdrop-original=/path/to/original-render-wrapper \
  --dependency /path/to/renderer-library \
  --out build/comparison --jobs 3 --limit 20
python3 scripts/renderer-report.py build/comparison
```

Remove `--limit` to process the entire corpus. Use the same command and output directory to resume completed entries. `--retry` selects entries for recapture. Supply all executable libraries, browser bundles and FX assets that affect the render as `--dependency` arguments. The runner records their hashes, adapter paths, texture hashes, FFmpeg binary hash, audio and decoded PCM hashes, clock, seed and corpus hashes. It verifies the PCM on every resume. A free worker immediately takes the next preset. The report can run while other presets are in flight.

Use `--verify-repeat` to start each configured adapter twice. The default clip compares 91 raw RGBA frames per engine (frame 1 and every even frame through 180). The report records both sets of hashes on a mismatch. Compare raw hashes on the same adapter, driver, runtime, browser and hardware. Keep a separate manifest for each configuration. The WebM is a lossy preview. Its file hash identifies the encoded artifact.

Each adapter receives a preset path, an output directory, comma-separated frame numbers and optional texture directories. It writes one `<frame>.rgba` file per requested frame, returns nonzero on rendering failure and can produce `notes.json` for known warnings. `MILKDROP_AUDIO_U8` identifies the PCM fixture. `MILKDROP_REFERENCE_SEED=1` enables seeded reference mode.

- Metal uses `scripts/metal-render.py` with the macOS `MilkDropParityTests` test bundle prebuilt in release mode. It draws with the `Renderer` of the app. `MILKDROP_PROFILE` selects the profile: 0 `performance`, 1 `original`, 2 `exact` (default).
- GLES uses `Renderer/Tests/CorpusGLES.cpp` against `MilkDropCore`, EGL, GLES3 and `stb_image.h`. The harness uses the production GLES scene, including shader compilation and GPU readback. A software GPU pass can establish shader execution, and physical Android testing is required for device-specific behavior and frame rates.
- Direct3D uses the Windows `RendererTests.exe --capture` entry point, built by the normal Windows renderer-test target. An adapter adds `--capture` and translates paths and the PCM path when invoked from WSL.
- Butterchurn uses `scripts/butterchurn-render.py` with the committed JS distribution and converter. Install Playwright and Chromium, or specify `MILKDROP_CHROME_CLI` for standalone Chrome. For Chrome on Windows from WSL, set `MILKDROP_CHROME_PROFILE_ROOT` to a Windows-local temporary directory and `MILKDROP_CHROME_ANGLE=d3d11` to use hardware ANGLE. Use one browser capture at a time when the software WebGL context is unstable. Profile and ANGLE settings should be pinned in the adapter wrapper.
- projectM uses `scripts/projectm-reference.sh` to build 4.1.8 and the standalone C host. The fixture patches the clock, target framebuffer and RNG; `MILKDROP_REFERENCE_SEED=1` selects the seeded stream instead of the legacy constant-random test.
- Original MilkDrop uses the 2.25c Direct3D 9 source mirror at `clandrew/milkdrop` commit `f708bff057d9581ee49c0f8709664544cfaa5625`. Run `scripts/milkdrop-original-prepare.py` on a disposable extracted copy, build Release Win32 with MSVC v143 and Microsoft.DXSDK.D3DX 9.29.952.8. The runtime FX assets were taken from `clangen/milkdrop2-musikcube` commit `c9a433306d8d4d24c0a0b091324ec2e4492d1828`. The fixture changes the clock, random seeding, initial preset, window and readback; FX file provenance is distinct from the source mirror. `scripts/milkdrop-original-render.py` stages an isolated instance using `MILKDROP_ORIGINAL_EXE`, `MILKDROP_ORIGINAL_DATA`, and `MILKDROP_ORIGINAL_WORK`.

### Persistent Windows Chrome

Start one PowerShell host per empty queue folder. Use a folder accessible from both WSL and Windows. Each host uses a new private profile and opens a new document for every preset.

```powershell
./scripts/butterchurn-windows-host.ps1 -Queue C:\Temp\milkdrop-queue -Chrome 'C:\Program Files\Google\Chrome\Application\chrome.exe' -Angle d3d11
```

In the WSL adapter set `MILKDROP_CHROME_HOST=/mnt/c/Temp/milkdrop-queue` and `MILKDROP_CHROME_CLI='/mnt/c/Program Files/Google/Chrome/Application/chrome.exe'`. Wait for the queue's `ready` file. Assign one active capture to each queue. The page returns compressed lossless RGBA through Chrome DevTools. Put a file named `stop` in the queue to shut down that host. Include the host script, Chrome executable, reference HTML and both JS bundles in the dependency list.

## Results and review

`corpus.json` contains exact file paths and content hashes. Each directory under `presets/` contains `result.json`, logs by engine, raw keyframes, `comparison.png` and, with video enabled, `comparison.webm`. The status can be `ok`, `warning`, `failed` or `unavailable`. RGB and 4×4 block mean absolute differences are measured on a scale of 0–255. A high score is a review candidate, and a successful render only establishes valid capture. The HTML report sorts by the largest block difference and can filter by preset, engine or review.

The report writes `observations.jsonl` with per-preset text, capture errors, available media, and the strongest measured difference. The review remains pending until evidence identifies a cause. Record a review beside `result.json` as `review.json`.

```json
{
  "classification": "needs investigation",
  "description": "Frame 180 differs in the feedback pattern; inspect audio and equation telemetry.",
  "reference": "MilkDrop 2.25c",
  "evidence": ["comparison.png", "gles/telemetry.tsv", "milkdrop-original/telemetry.tsv"]
}
```

Use the evidence to distinguish invalid source, a capture problem, a renderer defect, and a verified implementation difference. Preserve both the before/after results when changing the engine. A corpus with any unreviewed difference, failed capture or missing platform is incomplete.

## Verified semantic differences and decisions

| Area | Evidence and MusicSync behavior |
|---|---|
| Numbered `.milk` keys and shader versions | MilkDrop and projectM stop at a missing numbered equation line. Original MilkDrop gates shaders by the file version and shader model. Read the first duplicate key, stop at gaps, apply the version gate, and invalidate cached shader bundles when the relevant block changes. |
| Equation lifecycle | MilkDrop initializes the preset once and then executes the per-frame program on each drawn frame. Its per-vertex program has its own persistent variable scope and memory. MusicSync now follows this behavior and supplies the frame globals and q values to the vertex scope. |
| Audio bands | The input window contains 576 samples. The aligned 480-sample region drives the basic wave. The left-channel FFT for the original loudness calculation uses bins 0–84, 85–169 and 170–255. Custom spectrum waves use the shell's separate two-sample low pass before alignment. On Dragon Science the maximum absolute audio-level discrepancy over 180 frames was below 0.000036. |
| Custom waves | The original uses distinct EEL VMs for frame and point code. Transfer q and t after frame execution and retain private point memory. The frame program supplies the final sample count. Separation shifts the sampling offsets. With many samples or a large separation the original reads past both ends of a channel. Its memory holds five loudness averages, the left channel, the right channel and the two spectra, in this order. MusicSync reads the same values. Memory before the averages counts as 0. |
| Shader output | MilkDrop inserts an output assignment before the last closing brace. A trailing comma can join the preset expression to that assignment. Treat the comma as an expression terminator. Skip unreachable helpers with incomplete return paths, as the original D3D9 compiler does. |
| Polar coordinates | The vertex program and the warp shader use signed angles, the composite angle runs from 0 to 2π. `rad` and `ang` are interpolated over the mesh, as in the original. The original draws the warp mesh in two halves. On the middle row, left of the center, the angle is −π for the lower half and +π for the upper half, so the mesh holds that row twice. This is visible in presets with `ang` in the warp shader (1,079 files use the name). |
| EEL operators | Original D3D9 telemetry gives `-7%3 = -1`, `(-7)%3 = 1`, `4*3%5 = 12`, `-2^2 = -4`, `2^3^2 = 64`. Parse % and ^ left to right before a leading sign. Use absolute truncated operands for integer remainder. |
| Volume noise | Original MilkDrop and projectM use the fractional Z coordinate for cubic interpolation along Z. The previous renderer used Y. The regression fixture alternates constant anchor planes and checks every pixel on the middle plane. |
| Boolean shader arithmetic | HLSL comparisons can feed arithmetic and casts. GLSL and Metal need explicit conversions. MusicSync emits compatible arithmetic for unary operations on booleans. |
| Butterchurn conversion | The fixture reports chained arithmetic mistranslation, unsupported random textures, and texture sampler naming. Legacy fixture shims initialize missing q/register values, expose shader globals and regenerate mipmaps before reads. These captures represent Butterchurn with the listed test compatibility shims; they are not byte-for-byte stock Butterchurn output. |
| Fixed-function composite | Original MilkDrop uses fixed-function blends for brighten and solarize when a composite shader is absent. Butterchurn's default formulas differ. Use original behavior in MusicSync and document affected presets. |
| Randomness and GPU | Equal seeds do not make D3D9, projectM, Butterchurn and MusicSync's noise generators equivalent. Each engine's repeated-run hashes must be checked independently. Feedback accumulation, filtering and waveform rasterization can amplify small differences. |

## Numeric rules of the original

These rules were measured on original MilkDrop 2.25c (Direct3D 9, RTX 5080, 256×192) by replacing a preset's shader with one expression and comparing the pixels. The engine follows them unless the row says otherwise.

| Area | Rule |
|---|---|
| Products and powers | `0 × ∞ = 0` and `0 × NaN = 0`. There is no negative zero. Shaders made from text use 1e30 in place of infinity, which gives the same result until two infinities meet in a sum (`∞ − ∞` is NaN). Shaders made from the original's code calculate with infinity itself there. The compiler folds constant exponents of `pow` into products, which keeps the sign of the base. |
| Trigonometry | Scalar `sin` and `cos` run after a range reduction. Vector `sin` and `cos`, `atan`, `atan2`, `asin` and `acos` are polynomials of the compiler. `round` rounds a half up. See `ShaderMath.swift`. |
| Comparisons | Infinity against infinity is true for both `<` and `>`. A boolean in arithmetic is 0 or 1. EEL groups chained comparisons from the right. |
| EEL memory | The index of `megabuf` and `gmegabuf` is `trunc(x + 0.00001)`, so -1 is cell 0. `megabuf` has 2^23 cells and reads 0 outside of them. `gmegabuf` has 2^20 cells and an index outside of them wraps. |
| `pow` with NaN | The C library then leaves the x87 with rounding to the nearest until the block of code ends (`EELNearest`). |
| EEL numbers | The x87 cuts results to 24 bits, toward 0. So a result that is too large stops at the largest number and is not infinite. Only a division by 0 gives infinity, and `=` stores that as 0. `pow` rounds twice. `asin` and `acos` go through `atan2`. Gamma is limited to 0…8 and echo zoom to 0.001…1000 after the per-frame code. |
| Forms of a number in EEL | `12`, `1.5`, `1.5e3` and hexadecimal `1fh`. The exponent needs a point before it and has no sign: `1.5e-3` is 1.5 minus 3. `1e3` is a number and a name, which is an error in the block. No preset of the corpus has these forms. The rule comes from the lexer table of NS-EEL2, and one preset with `6.1e-05` confirmed it. |
| Basic wave | `wave_mode` is cut like `(int)` in C, so -0.36 is mode 0 (preset 396, frame 155). Then comes `% 8`. A mode below 0 puts all points in the center. During a transition, the circle of mode 0 stays open, the break between the two lines of mode 7 also breaks the new wave, and the old mode is used without `% 8`. See [Transitions between presets](#transitions-between-presets). |
| Lines at the edge of the picture | Direct3D 9 cuts lines at the edge after it adds the half pixel. A place counts as inside when its 1/256 pixel is on the edge. Triangles are not cut there. |
| Colors | Vertex colors are 32-bit integers and wrap around when out of range. The conversion runs in 32-bit floats. The alpha of a frame is always 1. |
| Frame buffer | A color is cut to 1/4096 and then rounded to 8 bits. The fixed composite draws gamma and echo as separate additive passes, and each pass is rounded. |
| Pixel position | Direct3D 9 has pixel centers on whole coordinates, so geometry is shifted by half a pixel. |
| Texture coordinates | An infinite coordinate reads the smallest mip level. A coordinate that is not a number reads texel 0 at level 0. Zoom 0, a negative zoom and a negative zoom exponent give such coordinates. |
| Functions of infinity | `log(0)` is minus infinity and `1 / 0` is infinity. `frac`, `sin`, `cos` and `tan` of both give NaN, `acos` and `asin` of minus infinity too. `acos` of plus infinity is minus infinity and `asin` is plus infinity. A NaN color is black, and a NaN texture coordinate reads the first texel (`special-frac-*`, `special-sin-log-*`, `special-acos-*`). |
| Missing coordinates (NaN) | Between two mesh points one NaN makes the whole cell NaN. A NaN is less than and greater than every number, and `<=`, `>=` and `==` are false. `0 × NaN = 0`. A color of NaN is 0, also after `abs`, `pow` and `sqrt`. `frac(NaN)` stays NaN. The warp shader calculates with −1e34 in place of NaN (`MSLGenerator.placeFunction`), because compilers do not keep NaN reliably. A real infinity, for example the `length` of a quotient by 0, is not a missing value: comparisons with it stay normal (`special-length-inf`). |
| Motion vectors | 32-bit numbers with rounding to the nearest. Where the mesh has a NaN, a vector goes one pixel right and up. An infinite length is kept, and the GPU then draws no line, so the mesh keeps infinity and NaN apart until its vertices are made. |
| Float functions on the CPU | The original is a 32-bit program. There `powf`, `sinf`, `cosf` and `atan2f` are the 64-bit functions with a rounded result (`roundedPow` and the others in `Geometry.swift`). The platform's own 32-bit functions differ in the last bit. A small zoom makes that visible. The basic waves use 32-bit numbers in the order of the original. |
| Image mip levels | D3DX box filter, also for odd sizes. |
| Noise mip levels | Made by the driver. The mean of four texels, a half is rounded down, except when the sum is below 508 and `sum % 64 == 62`. |
| Blur | It reads the previous frame. The geometry and the edge strip follow the original. A blur level that no shader reads is not drawn. |
| Wrap mode | The preset's wrap setting applies to the warp pass. It is set back to WRAP after a warp shader. |
| Shader variables without `static` | The original's compiler makes them constants of the shader and drops their values. MilkDrop never sets them, so they read what the passes before left in their register: the warp shader, the blur passes or the composite. `ConstantRegisters` calculates the same values (66 files). Registers that no pass of the preset sets keep the value of the preset before. The last frame of each preset is remembered for that (`RegisterWrites`). |
| Rejected shaders | When Direct3D 9 rejects a shader, the original uses its files `warp_ps.fx` (`ret = main - 0.004`) and `comp_ps.fx` (`ret = main`), not the shaders for presets without one (`DefaultShaders.fallback`). Three rules decide this for the corpus. Shader model 2.0 (`PSVERSION=2`) takes 64 instructions: nine shaders have 65 (indices 2600, 2964–2970, 3201), known by their text because only the compiler of Direct3D 9 can count them. `tex2Dlod` needs `PSVERSION=4` (3478). The output assignment goes before the last brace, so a shader body that ends earlier does not compile (6255, 6262). |

### Transitions between presets

The rules of `Render/SceneSimulation.swift` and `Render/BlendPattern.swift`, from the source of the original and from comparisons with it.

| Topic | Rule |
|---|---|
| Pattern | One of three patterns with random numbers in the order of the original: a wipe, plasma or a radial. It gives each point of the mesh its share of the new preset. The share goes to the GPU as `Int(share * 255) / 255`. |
| Passes | A preset without a shader takes part by its numbers only, so two presets without shaders need one pass. With a shader in one or both, there are two passes: the first covers all, the second is mixed over it. If only the old preset has a composite shader, the fixed composite is first and the GPU uses `1 - alpha` for the old one (`PassCover.old`). |
| Numbers | First, the file values of the new preset move in a straight line from the values on screen, before its per-frame code runs. Then the results of both presets are mixed with a cosine. |
| Switches | They change at half of the time. With one composite shader, `brighten`, `darken`, `solarize` and `invert` are those of the preset without the shader. |
| Motion vectors | If the new preset has none, the vectors keep the place, the number and the color of the old one. That stays so after the blend, and it also changes the old preset. |
| Init code | In a blend, the init code of the new preset finds 0 in every variable of the preset, because the original loads the values into the preset still on screen. With a hard cut, it finds the values of the file. |
| Order of drawing | The shapes of the new preset, the shapes of the old one, the waves of the new one, the waves of the old one. |
| Blur | The number of blur passes comes from the shaders of the frame. The composite of a new preset counts one frame later. |
| New change in a blend | The preset that was coming in becomes the old one. The one before it is dropped at once. |

Checked with 458 changes of random and difficult presets, with 256×192 pixels and with every frame from 2 before the change to 6 after the blend. All frames are the same on Direct3D 11 and on OpenGL ES in the exact profile. 150 of the changes start a second one in the middle of the blend, 95 are hard cuts. The test programs take `MILKDROP_PREVIOUS`, `MILKDROP_LEAD`, `MILKDROP_BLEND`, `MILKDROP_NEXT`, `MILKDROP_GAP` and `MILKDROP_SEED`.

### Shaders of known presets

`OriginalShaders.bin` has the Direct3D 9 code that the original's own compiler made of the shaders of all presets in the corpus. `scripts/original-shaders.py` makes the file. The key is the stage, the shader version and the text. `OriginalCode.swift` translates this code to HLSL, GLSL or MSL. A shader that is not in the table is translated from its text, as before.

The reason is the order of the operations. It decides the last bits of a color, and feedback makes them visible after some frames. No newer compiler keeps the order.

The driver of Direct3D 9 changes the code once more. These rules were found with test shaders on the RTX 5080, and the translation writes them out:

| Area | Rule |
|---|---|
| Sum of two products | `a*s + b*s` is `(a + b)*s`. This also applies in `dp3` and `dp2add`, and to numbers in the code: `(x*0.03)*0.49 + (x*0.03)*0.32` is `x*0.0243`. One factor of the joined product must be a product itself, so `dp3(x, numbers)` stays a chain of joined operations. The result is a product for the next sum. The driver sees this also where `0 × ∞` must be 0, but the driver of Direct3D 11 does not see it behind the test, so the translation writes it in both (6012). Else the first product is joined with the sum (one rounding) if nothing else reads that product. If not, the second product is joined. Direct3D 11 prefers the second one. |
| Short forms | `x*(x + 1)` is one joined operation. `1/(1/x)` is x, and `x*((1/x)*w)` is w (500). `1/exp2(x)` is `exp2(-x)`, and `1/pow(x, y)` is `pow(x, -y)`, if nothing else reads the power. `(x*c1)*c2` is `x*(c1*c2)` for two constants in the code, but not for a uniform. `mad(a, b, 0)` with the number 0 is a product, and the next sum can join it. So `x + 0`, `0*y + x` and a dot product with zeros are copies, and `x*0 + 0.6` is the number 0.6 (7546). The driver of Direct3D 11 does the ones with 0 by itself. |
| Interpolation | `lrp(s, a, b)` is `d = a - b` and `d*s + b` with one rounding. The rules for sums apply to `d`: a product in `a` joins it, also if something else reads it after (6515), and `(b + a) - b` is a. |
| Sums | `1 - (1 - x)` is x, and `(a + b) - (c + b)` is `a - c`. `(x - 1) + 0.996` is `x - 0.004` for two constants in the code if nothing else reads the first sum. The driver of Direct3D 11 does not do this by itself. The error is about 2^-25, so it showed as 1 or 2 pixels in some frames of 1920×1088, and never in the frames of 256×192. |
| Sums with a fraction | The driver of Direct3D 11 makes `(x + 1) - frac(x)` a `floor(x) + 1`, also with `precise`, and so it skips the rounding of `x + 1`. That of Direct3D 9 calculates the sum. `int(1 + treb_att)` in 9 presets has this form (05517 and others of its family): one pixel in 2 of 180 frames was one step off. The code for Direct3D 11 hides the fraction from the driver. |
| Copies | The driver looks through `mov`, also with a minus. A product that is copied and then added is still one joined operation. |
| Several readers | A product that only sums read joins each of them. `mad(a, 1, b)` and `mad(a, -1, b)` count as sums (236). |
| Roots | `rsq(x)` is `min(1/sqrt(abs(x)), 1e19)`. Its inverse is 0 for x = 0. |
| Infinity | `1/0`, `log2(0)`, a large `exp2` and `pow(0, -1)` are infinite. `frac` of infinity is NaN, but `x - frac(x)` is a floor and keeps infinity. The inverse of a number that is made of constants of the code only is finite. The translation uses 1e30 for infinity, and the product of two such numbers is the true infinity, so a later product with it has the test for `0 × NaN`. Where a sum can have one infinity with both signs, the translation calculates with infinity itself and tests each product for `0 × NaN`. `x*(c ? 0 : 1)` has the sign of x there (3583). The test for the product of two infinities is different on the two platforms, because in Direct3D 11 it changes which operations the driver joins. The OpenGL text has it for all that is made of such a product. The Direct3D 11 text has it only for what is infinite itself. A root or an inverse of it is 0 and has no test (4400 was wrong with one). Without any test, `(1 - i*i) * 0` with i = 1e30 was NaN and not 0, so 18 pixels of 09435 were black and not blue. |
| NaN | `0 × NaN = 0`. `min` and `max` give the other number. A `_sat` result is 0. `cmp` takes the third operand. |
| Coordinates | The texture unit gets the coordinate as it is, also a huge one. A mesh can give finite places of 1e35. |

One shader needs a trick. For `(c ? -x : y) >= 0` the compiler of Direct3D 11 makes code that it then refuses (error X8000). The translation hides the minus from it (`md_minus`). A refused shader is silent, because the engine then uses the text. A check compiled all 6403 different texts, and none is refused.

More rules of the CPU and of the fixed parts:

| Area | Rule |
|---|---|
| Corners of shapes on the screen | The vertex goes to pixels in three rounded steps: the product with half the size, the sum with half the size, the half pixel. Direct3D 11 adds the last two at once, so the vertex shader moves the corner (`edgeShift`). Points are rounded to 1/256 pixel as well. |
| Ends of lines far outside the picture | With half a size like 960, the products of the viewport leave some 32-bit numbers out, and the division has an error in the last bit. The line then has a slightly different slope. The Direct3D 11 engine draws lines with an end more than 4096 pixels away through a viewport with its center at 0 and half a size of 2048 or another power of two (`centered`). Each place is then exact. |
| Rotation matrices | As D3DX: rounded 64-bit sines, and the order X, translation, Z, Y. In a product of matrices the rows 1 and 4 sum as `(x + y) + (z + w)` and the rows 2 and 3 as `((x + y) + z) + w`. |
| `roam_*` and `slow_roam_*` | The rounded 64-bit cosine and sine. |
| Colors of `hue_shader` | Calculated at the four corners and interpolated, not calculated in each pixel. The coordinates of the echo come from the vertices as well. |
| EEL functions | `sin`, `cos`, `log10` and `sigmoid` are rounded as the x87 does it. |
| Images of one row or column | D3DX calculates their mip levels in 32-bit floats, and the errors turn some halves down. |
| Large images | An image of more than 2048 pixels keeps its size. |
| Order of the passes | The composite of frame n shows the warped picture of frame n − 1. |

GLES has two more rules:

- Mobile GPUs do not have to round a color to the nearest of 256 steps. The Mali-G31 drops the fraction, and each pass made the picture darker. The shader computes the 8-bit value itself (`md_stored`) and adds a quarter of a step. 127.5 becomes 127, as on the reference GPU.
- Geometry has no offset. An offset of 1/256 pixel was there for software Mesa. On a real GPU it moved edge pixels, and feedback spread the error over the picture.

Mesa's software renderer is not a good reference for GLES. Use the d3d12 driver of Mesa in WSL (`GALLIUM_DRIVER=d3d12`, `/usr/lib/wsl/lib` in the library path), which draws on the same GPU as the original. Decode JPEG images with the Windows decoder for this test, because `stb_image` gives other pixels.

The reference build starts with 60 frames per second (`scripts/milkdrop-original-prepare.py`). The original source starts with 30 and corrects this after the first preset is loaded, so 52 presets that read `fps` in their start code got another value than in a running player.

Known limits that stay different:

- `noise_lq_lite` is a 32×32 image of its own in the original. MusicSync uses `noise_lq`. No preset of the corpus reads it.

- `min(NaN, x)` gives x and `sign(NaN)` gives 0 in the original, and `sin`, `cos` and `tan` have no result for NaN and infinity. The engine copies this for `sin`, `cos` and `tan` only when the argument itself has a `log`, a division or an `rsqrt`. A test at every `sin` makes compilers round other terms in another way: of 147 presets it made five worse and two better. `abs(acos(x))` for x = infinity is 0 in the original, because its compiler removes the `abs`.
- A preset that is not in `OriginalShaders.bin` goes through the generator, which does not have all rules of the original's compiler: joined constants as in `cos(0.4*time)`, `a*(1/a)`, the sine of a missing number, `c/sqrt(0)`. Its last bits can differ, and feedback makes that visible after some frames.
- The Direct3D 11 engine has no known difference in the corpus. All 10,347 presets were equal to the original in each pixel of the frames 1, 10 and 60 (256×192, seed 1, RTX 5080, 24 December 2026). Later changes were checked with the presets that they change and with random samples, all equal, and not with the whole corpus. At 1920×1088, 300 random presets were equal in 8 frames each.
- The GLES engine with `MILKDROP_EXACT=1` has no known difference in the corpus on the RTX 5080 either. The same frames of all presets were compared in parts while the last errors were fixed. After the last fix, the presets that had been different and 500 random ones were equal. Without this setting the next points apply.
- GLES through Mesa's d3d12 driver gives slightly different coordinates in the first row and the first column of mesh cells, about 2e-8 for each pixel. These triangles reach half a pixel over the edge of the picture. The Direct3D 11 engine is exact there on the same GPU. A drawing area of twice the size, in which no triangle needs a cut, gave the same values, so the cause is below the engine. 18 of 30 examined presets that differ only on GLES start to differ in these cells. Other GPUs were not measured.
- GLES compilers may change the order of factors and round a product and a sum twice. For scalars the original calculates in the written order, and with `precise` the GLES picture of such an expression is equal in every pixel. Without it, `x * a * b` differs in the last bit in a third of the pixels. Mesa changes `vector * a * b` also with `precise`. Of 118 presets that differ early only on GLES, 68 start in the edge cells (the point above). For the others `precise` gave no gain: 15 started to differ earlier and 6 later. So the shaders do not use it, because it can also cost speed on mobile GPUs (not measured). `fma` had no effect on this driver.
- On Android the motion mesh is coarser, for speed. `rand` in per-vertex code then runs a different number of times, and `ang` and `rad` are interpolated over larger cells.
- On GLES the app averages the two halves of a picture that a preset mirrors on every frame (`mobileWarp`), against flicker on projectors. The original does not do this. Comparisons turn it off.

The differences of projectM and Butterchurn are in [COMPATIBILITY.md](COMPATIBILITY.md).

### Fixed functions of the GPU

The original was measured on an NVIDIA RTX 5080. Its shader text alone does not decide the picture. Four parts of the hardware also round, and each GPU rounds in its own way. These rules were found with test pictures on 24 December 2026. They give the NVIDIA result with integers, so a shader on another GPU can calculate the same bits. `T(x)` cuts `x` to 24 bits, toward zero.

**Write to 8 bits.** `stored(c) = floor(floor(clamp(c, 0, 1) * 4096) * (255 / 4096) + 0.4999)`. The Mali-G31 rounds the exact product to nearest.

**Blending.** `s` and `a` are the stored color and the stored alpha, and `D` is the target. All divisions are integer divisions.

- Alpha: `(s * a + D * (255 - a) + 127) / 255`.
- Additive: `min(255, (s * a + D * 255 + 127) / 255)`.
- The Mali-G31 differs by 1 on about 40 % of the blended pixels.

**Bilinear filter** of a texture with `n` texels, for each axis:

- `X = floor(uv * 2^21)`, and `K = (X * n - 1044480) >> 13`. The texel is `K >> 8` and the fraction is `f = K & 255`.
- `w11 = (fx * fy + 128) >> 8`, `w10 = fx - w11`, `w01 = fy - w11`, `w00 = 256 - fx - fy + w11`.
- With the sum `s` of weight times texel, the value is `((s * 257 + 128) >> 8) / 65535`.
- There were no errors on 18 sizes, also for negative and for large coordinates.
- The Mali-G31 takes the exact position, rounds it to 1/256 texel with halves to even, and keeps the full sum.

**Interpolation** of a vertex value over a triangle. The order of the vertices has no effect. Places are in pixels, y goes down, and all vertices lie on 1/256 pixel. `ex(x)` is the binary exponent of `x`.

1. *Vertex of the differences.* It is opposite the longest side. The length of a side is `max(|dx|, |dy|)`. If two sides are equally long, the vertex with the smaller x is used, then the one with the smaller y. If all three are equally long, the start vertex is used.
2. *Differences.* `d = T(trunc(a / g) * g - trunc(b / g) * g)`, with `g = 2^(max(ex(a), ex(b)) - 24)`. That is a subtraction with one guard bit.
3. *Inverse.* The determinant is an integer in 1/65536 pixel and is cut to 24 bits. `1 / determinant` comes from a table of 128 segments: with the mantissa bits `k` (upper 7) and `x` (lower 16), the mantissa is `(C0 * 2^16 + C1 * x + 2 * C2 * (x^2 >> 16)) >> 18`. Each side times the inverse is cut to 24 bits. The table is in `Renderer/GPUTables.hpp`.
4. *Slopes.* Each slope is the sum of two products. The multiplier leaves out the low columns. For each bit `j` of the second factor, the first factor `d` is cut at the place `p = 17 - j`, and one is added when most of three bits are set: `d[p-1], d[p-2], d[p-3]` for an odd `p`, and `not d[p], d[p-1], d[p-2]` for an even `p`. (For `p` = 1 it is `d[0]`, for 2 `not d[2] and d[1]`, and for 3 `d[2] and d[1]`.) The sum of all rows plus 8 is cut to 2^-25 of the product. Then the two products are cut to `2^(max exponent - 25)`, added, and cut to 24 bits.
5. *Start vertex.* It is the first one in an order that compares the bits of the coordinates, like a Morton order:
   - If the exponents differ on both axes, the axis with the larger exponent decides. If these are equal, the axis with the higher different bit of the exponents decides, and y wins a draw.
   - If they differ on one axis, that axis decides.
   - If all exponents are equal, compare the sign and the mantissa as one number of 24 bits. The axis with the higher different bit decides, and y wins a draw.
   - The vertex with the smaller number on this axis is first. A comparison of exponents ignores the sign.
6. *Start value.* It is moved to a block of 4 x 4 pixels. The block is the one of the highest vertex (then the left one), limited to the picture: `C = v + A * dx + B * dy`. Each row of these two products is cut to 2^-27 of the product. Then `v` and the products are cut to `2^(max exponent - 28)`, added, and cut to 24 bits.
7. *Pixel.* The last place is `k = 2^max(max(ex(A), ex(B)) - 29, ex(C) - 41)`. A slope below `2^-13 k` (its exponent is less than `log2(k) - 13`) counts as 0, and a larger one keeps all its 24 bits. `X` and `Y` are the center of the quad of 2 x 2 pixels, counted from the block. `A * X` and `B * Y` are each rounded down to `k`, and `C` is cut to `k` toward zero. Each pixel then adds or subtracts half a slope, and that is half of the slope cut to `16 k` toward zero. A negative sum of `n` last places becomes `~n`, with a minus. The result is cut to 24 bits. If both slopes are 0, the value is `C`.

There were no errors on about 31 million values: meshes of four sizes, random triangles, triangles that go over the edges of the screen, very small slopes, start values up to 2^40 times larger than the slope, and the pixels outside a triangle that its quads need. The same is true for about 46 million values on meshes where one vertex is up to 10^12 times larger than the others. Preset 06907 makes such a mesh in frame 177, and an older version of rule 7 gave 2 wrong pixels there. The values of the Mali-G31 have errors up to 2^-16, and they depend on the order of the vertices.

**Mip levels and volumes.** The fraction `f` between two levels (or between two slices of a volume) splits the weight first: `T = 256 - f` for the first level, and `f` for the second.

- For each level, `gx = (T * fx + 128) >> 8`, `w11 = (gx * fy + 128) >> 8`, `w00 = ((T - gx) * (256 - fy) + 128) >> 8`, `w10 = gx - w11`, `w01 = T - gx - w00`. With the sum `s` of weight times texel over both levels, the value is `(s + ((s + 128) >> 8)) / 65535`.
- `ten(x)` cuts `x` to 10 bits. The slopes of the coordinate come from the first row and the first column of the quad. The difference of two places has its own rule: with the same sign, the smaller one is first rounded to the last place of the larger one, but exactly half a place stays. So the difference is exact when a place crosses a power of 2 (7367). With different signs, the sum of the two sizes is cut there. The error is one last place, and it decides the level when the difference is near a number of 10 bits (presets 7135, 7138 and 9310). Each slope and the size are cut with `ten`. Their product is the sum of the rows `((J << i) >> 6)` for each bit `i` of the slope, plus 7, `>> 3`, and `ten` of that. `J` is the size.
- The length of one slope is `ten(max) + ((J * 11 + 4) >> 3) * 2^e / 2048`, with the 10 bits `J` and the exponent `e` of the smaller part (11/32 of it).
- The length of the sum and of the difference of the two slopes is `ten(((J * 11 + 4) >> 3) * 2^e / 1024)` of the larger part (11/16 of it) plus `((J * 121 + 32) >> 6) * 2^e / 4096` of the smaller one. The largest of the four lengths is used.
- The level in 1/256 is `256 * exponent + levelSteps[the 8 upper mantissa bits]`. The table is in `Renderer/GPUTables.hpp`.
- The nearest level is `(level + 128) >> 8`. A bias adds `trunc(bias * 256)`. An explicit level is `floor(level * 256)`.
- Special places: what is not a number is 0, and infinity repeats as 0. A place of 2^97 or more takes the last level. The three pixels of the quad that give the slopes decide this, so the fourth pixel has no effect.
- There were no errors on 5 sizes with all filters and edges, and on volumes of 32³ and 5³, also with special places.

**Lines** are one pixel wide. Places are in 1/256 pixel.

1. *Pixels.* The longer axis is the main one, and x is it for two equal sides. A line draws a pixel in each column (or row) where it leaves the diamond `|dx| + |dy| < 1/2` around the center. If the line ends in the diamond, there is no pixel. A line that starts behind the center but in the diamond draws the pixel. A place on the edge of the diamond counts as moved a little to smaller y, and much less to smaller x. A line on the border of two rows belongs to the one before.
2. *Equation.* The GPU does not cut long lines at any length up to 2^124 pixels. The row comes from `A * x + B * y + C`. `C` is exact. `A` and `B` are the two sides from the subtraction with one guard bit, and both are cut to the last place of the larger one, which has 24 bits. This makes a difference for lines longer than 65536 pixels. The line is then off by about 2^-25 of its place in the picture. Without this rule, 1 of 740 random presets had wrong pixels. There were no errors on 786 lines of up to 2^28 pixels that pass a border as near as possible.
3. *Values.* They change along the main axis only. The slope is the difference of the two values times the inverse of the length. The inverse has the same table as that of a triangle. The start vertex and the start value follow the rules of a triangle. A line with an end at infinity is not drawn. The block is the one of the first pixel at the higher end. The order of the ends compares y in 1/16 pixel.

There were no wrong pixels and no wrong values on about 4000 lines.

**Points** cover the pixels with a center in the square around the place. The Mali-G31 does the same.

**Known limits.** Two rules are not complete. These cases are rare:

- The color of a line of more than 2^50 pixels with two different ends can be one last place of a 32-bit float off. Its pixels are right.
- Values on triangles with sides of more than about 30000 pixels can differ, because the precision of their determinant is not known.

**Use in the GLES renderer.** With `MILKDROP_EXACT=1`, `Renderer/GLESFixed.hpp` calculates all these rules in the shaders, and `Renderer/GPUModel.hpp` calculates the planes of triangles and lines on the CPU. The driver only selects the pixels of triangles. Lines are drawn as points on the calculated pixels. Every GPU then gives the picture of the original. This costs 45 to 135 ms for a frame of 256×192 on the Mali-G31 and is not made faster yet. `Renderer/Tests/GLESFixed.cpp` compares the shaders with the GPU. On the RTX 5080 all 236 tests give the same results, and the Mali-G31 gives the same hashes. `Renderer/Tests/GLESFixed.cpp` prints a hash of each result: they are the same on NVIDIA and on the Mali-G31. Mesa in software (llvmpipe) has other hashes for textures, because it reads an 8-bit color with an error in the last bit.

A compiler of NVIDIA (driver 621.47) mixes `floatBitsToInt(-x)` up with `-floatBitsToInt(x)` in some large shaders. `md_bits` reads the bits of `abs(x)` and adds the sign.

The same compiler makes a product and a sum of some `fma`, even with `precise`: 1 pixel in 3 of 8 frames of 3511 at 1920×1088. `#pragma optionNV(fastmath off)` stops that. With the option, it takes `clamp(x, 0., 1.)` for x where a shader reads both (2148, 2167), so `saturate` is written with comparisons. Both changes are only for GPUs of NVIDIA. Do not write such an `fma` of vectors as one for each component. The compiler then mixes up registers in some shaders, and the picture is lost (1982, 3277, 7007, 7211).

**Functions.** The mantissa selects a segment, and the rest `x` (17 bits) goes into a parabola with integer coefficients: `total = C0 + C1 * x + 4 * C2 * sq(x)`. `sq(x)` is the square without its lowest columns: only the products of two bits with a place of 2^19 or more are added, in units of 2^19. The result is `total >> 17`, cut and not rounded.

| Function | Segments | Notes |
| --- | --- | --- |
| `1 / x` | 128 | The rest has 16 bits, `x` = 2 * rest. A power of two is exact. |
| `inversesqrt(x)` | 64 for even and 64 for odd exponents | 1, 4, 16 … are exact. |
| `exp2(x)` | 64 | `x` is cut to 23 bits after the point. A negative number `-t` uses the complement: `-t - 1` in these units, but `-t` if `t` is an integer. |
| `log2(x)` | 64 | The sum of the exponent and the total is cut to 2^-36, then to 24 bits. |
| `sin(x)`, `cos(x)` | 64 for a quarter of a turn | The turn is `T(x * 10680707 * 2^-26)`, cut to 2^-25. The second quarter uses the complement of the bits, and `cos` is one quarter ahead. The result is cut to 2^-37 and then to 24 bits. |

There were no errors on 2 million random numbers for each function, and none on all 8.4 million mantissas of `1 / x`. `sqrt(x)` is `1 / inversesqrt(x)` or `x * inversesqrt(x)` in the text of the original, so it needs no rule.

### Browsers

`Web/` compiles the same renderer to WebAssembly. WebGL 2 (GLSL ES 3.00) has no `precise` and no `fma`, so compilers may join a product with a sum, move the parts of a sum and drop what a number "cannot be". `gles::fixed::keepsOrder()` and the exact profile replace both:

- `MD_KEEP(x)` hides a result: `intBitsToFloat(floatBitsToInt(x) ^ md_zero)`, where the uniform `md_zero` is always 0. No compiler looks through that. `fixed::keep` puts it around each line of the original's code. It costs nothing that can be measured. A line has one operation, except the whole part `a * b - fract(a * b)`, whose product has a `MD_KEEP` of its own: without it, 19 of the 490 presets with that formula differed (542).
- `MD_JOIN(a, b, c)` is `a * b + c` with both parts hidden. The GPU then rounds once by itself. `joinsItself()` draws one pixel to check that. Where it fails, whole numbers do the work (`joining`, 0 errors on 1,048,576 numbers). A driver for Vulkan can calculate one line twice, once with one rounding and once with two (1405), so Vulkan always takes the whole numbers.

Mistakes of the layers below WebGL, found on an RTX 5080:

| Where | Mistake | Way around |
|---|---|---|
| ANGLE on Direct3D 11 | After triangles, lines and points lose their colors in a program with a `flat` varying (175) | Only the exact program for shapes has one (`MD_PLANES`) |
| FXC, as ANGLE calls it | `ivec2(sign(a))` loses the sign (7367) | `md_less` takes the sign from the bits |
| FXC | Minutes for a shader with many joins in whole numbers | Only where `joinsItself()` fails |
| NVIDIA, OpenGL | `floatBitsToInt(-x)` mixed up with `-floatBitsToInt(x)`, also in `MD_KEEP` (340) | `MD_RAW` reads the bits of `abs(x)` and adds the sign |
| NVIDIA, OpenGL | The joins in whole numbers fail in some shaders (3511, 3583) | `joinsItself()` is true there, so they are not used |
| NVIDIA, Vulkan | `log2(0.) * 1.5` is 0 and not minus infinity where it sees both (6012) | `MD_KEEP` also around functions |

`textureGather` is also missing, so `md_four` reads four texels and wraps only the images that repeat. `Web/README.md` has the results. The profile without the exact functions differs from the original only through the functions and filters of the graphics card: 9762 differs by 2 in 266 pixels, the same on every backend.

### Metal

Checked on 2026-12-25 on an M4 Pro with macOS 27, in the exact profile: 2,096 of 2,096 presets have the same pixels as the original on the frames 1, 10 and 60, and 458 of 458 transitions have them on every frame. The `Renderer` of the app gives the same pictures as the capture program: 101 of 101 presets and 40 of 40 transitions equal to the original, and 40 of 40 presets equal to the capture program in each of the profile `performance`, the mode `projectm` and the mode `butterchurn`.

The Mac and the iPad draw with `GLES.hpp`. `Renderer/Metal/GL.mm` gives it the OpenGL ES functions. These rules keep the pixels:

- **`MTLMathModeSafe` still joins a product and a sum** of one expression into one rounding. The exact texts start with `#pragma METAL fp contract(off)`. The C++ on the Mac needs `#pragma clang fp contract(off)` too, because clang joins them on ARM and does not on x86.
- **`fract` of Metal stays below 1**, and that of GLSL and HLSL can be 1 for a small negative number. The translator has its own.
- **`pow`** becomes `powr`. `pow` tests whether the exponent is whole and gives other last bits.
- **The GPU merges groups of 2×2 pixels at the common side of two triangles of an indexed draw.** The derivative of a texture coordinate then comes from both triangles, and the mip level differs in single pixels along the lines of the mesh. A fragment shader that writes `[[sample_mask]]` keeps the triangles apart. Every fragment shader here does.
- **A clipped triangle has other edges.** The exact profile uses a viewport of 4,096 pixels, so that few triangles reach its border.
- **Points** of a variable size are quads with four corners. Metal's own points have another rule for the pixels at the edge.
- **The first row** of a window's texture is the top one, and that of a frame buffer in OpenGL is the bottom one. `present` turns the picture.

### Blur ranges

`GetSafeBlurMinMax` of the original computes the ranges of the blurs with `float`, not `double`. When a range is narrower than 0.1, both ends become the same number: the middle minus 0.05. (The original means plus for the upper end.) `Blur.ranges(_:)` computes the same numbers in `Float`, in the same order. Six of the 10,347 presets show it: 2325, 3395, 6163, 6164, 7608 and 8820.

## Speed on a mobile GPU

Measured on the projector (Mali-G31, 640×360) with the fast profile, on 24 December 2026. 43 presets, one of every 240 of the corpus.

| | Before | After |
|---|---|---|
| Our code for one frame, without the GPU | 10.96 ms | 6.71 ms |
| A whole frame with a wait after each, mean | 34.4 ms | 31.0 ms |
| Preset 4556, 1025 outlines | 98 ms | 45 ms |
| `md_compile`, without the driver | 162 ms | 52 ms |
| Load of a preset that the device compiled before | 354 ms | 112 ms |

The first line is from before all changes, the next two already had the first of them (the register machine). In batches of 20 frames with one wait, where the CPU and the GPU work at the same time as in the app, the mean is 21.3 ms.

What made it faster. All of this except the joined draws gives the renderers the same data, bit for bit, on all 10 347 presets (40 frames, both meshes):

- The code of a preset runs on a register machine (`EELProgram`), with joined operations and constants that are calculated once.
- Shapes, waves and the mesh run on several threads when no item needs what another one left (`EELProgram.isIndependent`).
- Places of the mesh, circles and the composite stay from the last frame (`MeshPlaces`).
- The triangles of a shape share their corners through indices.
- Linked programs stay on the disk (`GLESPrograms.hpp`). A program is 4 to 16 kB, or 37 kB in the exact profile, and loads in 2 ms. The driver needs 0.3 s for the two programs of a preset, and seconds in the exact profile.
- The blur passes come after the shapes, and a pass that covers its whole target says so. A mobile GPU otherwise stores the picture and reads it again.

**The fast profile is the performance profile.** On Android it is the default, and the setting "Render profile" can select `exact`. It differs from the original in these points:

- a mesh of 32×24 cells,
- the mean of both sides in presets with a mirror (`mobileWarp`),
- the functions, filters and blending of the GPU itself,
- joined draws when a frame has more than 64 shapes (`GeometryBatch.joins`). An outline is then a row of thin triangles. In 13 presets the brightness stayed the same, and only pixels at the edges of lines changed.

What did not help, so do not try it again:

- `precise` and `fma` cost nothing on this GPU.
- Medium precision in the preset shaders gains 10 % on average, makes 7916 slower, and is too coarse for places.
- All blur passes together take 1 to 2 ms. The rest is the work of the preset itself.
- The Mali compiler calculates both sides of a branch, also when the condition is a uniform. A test in the shader saves nothing. The default composite is compiled without the parts that a preset does not need (`FixedPart`).
- `glDrawRangeElements` fails with `GL_OUT_OF_MEMORY` and leaves the draw out. `glDrawElements` works.

How to measure: another app that draws makes single frames wait for the display, and many times are then near 33 ms. Use batches (`MILKDROP_BENCH=640x360x60x20`), and look at the error output. A draw that the driver leaves out looks like a fast one. The same preset differs by up to 6 ms between runs.

## Speed on a Mac

Measured on 25 December 2026 on an M4 Pro at 1920×1080 with the `Renderer` of the app, 300 frames after 60 frames of warm-up, with a wait for the GPU after each. Medians in ms. "Before" is the Swift renderer for Metal that the app had until then.

| Preset | Before | `performance` | `exact` |
|---|---|---|---|
| Airhandler (Last Breath) | 1.13 | 1.14 | 4.16 |
| Trippy rotation v2 | 0.60 | 0.69 | 1.76 |
| Daydreamer | 0.99 | 1.02 | 4.29 |
| 00453, glowsticks v2 | 1.00 | 0.98 | 14.93 |
| 01778, Scanazoic | 1.51 | 1.50 | 7.54 |
| 03913, nicklepenultim | 1.98 | 2.36 | 12.23 |
| 06453, Funny Madness | 0.65 | 0.69 | 3.12 |
| 08453, betelguese | 0.72 | 0.67 | 3.03 |

- A preset that the Mac did not see before loads in 200 to 270 ms on other threads (350 to 490 ms in the exact profile), and one that it knows in 3 to 6 ms. macOS keeps the compiled shaders.
- The first renderer after an update of the app needs 1 s for the shaders of the engine, and each other one 5 ms.
- A new pipeline in the middle of a frame costs 6 to 30 ms. The Metal layer remembers which pipelines its programs needed (`Shapes`), so the next program has its own before the first draw.

**The variant for corners without a place.** A few presets have a warp mesh with NaN, and only they need another variant of the warp shader. Its compiler needs 0.3 s, and the frame waited for it on every platform. Now the profiles for playback draw with the usual shader until the variant is there. The exact profile and the captures for a comparison still wait. The first frame of 03913 went from 306 to 7 ms.

## Speed against the other engines

`scripts/renderer-speed.py` measures the time of one frame, with a wait for the GPU after each frame. 60 random presets (seed 1), 200 frames after 60 to warm up, 1920×1088, RTX 5080, 24 December 2026. Medians in milliseconds:

| Engine | Frame | 90 % of the presets | Worst preset | Load and first frame | Against the original |
|---|---|---|---|---|---|
| MilkDrop 2.25c, Direct3D 9 | 1.32 | 3.18 | 6.75 | 19 | 1 |
| MusicSync, Direct3D 11, exact | 0.49 | 0.90 | 1.22 | 26 | 2.71 times faster, on all presets |
| the same before the speed work | 0.71 | 1.59 | 3.30 | 34 | 1.89 times faster |
| MusicSync, GLES of NVIDIA, fast profile | 0.47 | 1.10 | 1.79 | 17 | 2.45 times faster, on all presets |
| projectM 4.1.8, OpenGL on Windows | 1.25 | 7.89 | 12.94 | 9 | 0.88 |
| Butterchurn, WebGL 2 in Chrome | 1.40 | 3.80 | 9.20 | 11, and 148 to convert the text | 0.79 |

The last two lines are from an earlier run on the same day. They leave out three presets: Butterchurn does not draw one, and projectM does not draw two. On this GPU most of a frame is work of the CPU. In 3840×2176 on 18 presets, before the speed work, the medians were 1.04 for Direct3D 11, 1.75 for Butterchurn and 1.93 for projectM. The window of the original does not get that large, so it has no value there. The shader cache of the driver was filled before each measurement.

## Broken presets

`scripts/broken-presets.py` finds presets with a code block that does not compile, a shader that the original rejects, a missing image, or a picture that stays one color. The apps do not load them unless the option is on. The list is `Sources/MilkDropKit/Resources/BrokenPresets.json`, keyed by the hash of the file.

## Initial corpus findings

The frozen corpus contains 10,347 files (552 bundled and 9,795 packs). The first GLES pass failed on eight files. Skipping unused helpers fixed seven. The output-assignment change fixed `05160 - $$$ Royal - Mashup (287).milk`. The fourth one-frame pass captured all 10,347 on Mesa GLES. The projectM host captured 10,269 and reported 78 EEL failures. These are capture counts. Visual differences remain under review.

The portable audit covers 5,131 distinct shader stages. Four EEL diagnostics remain. Three Dancer presets contain `0.99l` in shape 0 and `03555 - Hexcollie - Ultra daze.milk` has an incomplete initialization expression. Original MilkDrop and MusicSync still draw these four files. The MusicSync compiler skips the rejected block. projectM and the Butterchurn converter reject the captures. Original MilkDrop and projectM draw Royal. Butterchurn reports shader link errors on the converted boolean expressions. The Android GLES and Windows D3D11 probes also draw Royal after the parser change.
