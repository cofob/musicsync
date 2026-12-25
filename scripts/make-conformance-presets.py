#!/usr/bin/env python3
"""Writes Renderer/Tests/Conformance/*.milk: small presets that each show one feature of MilkDrop on its own, so that a
difference from the original points at its cause. They use no textures; the random ones need the seeded reference build."""
from pathlib import Path

OUT = Path(__file__).resolve().parent.parent / "Renderer/Tests/Conformance"
HEADER = "MILKDROP_PRESET_VERSION=201\nPSVERSION=2\nPSVERSION_WARP={}\nPSVERSION_COMP={}\n[preset00]\n"
QUIET = dict(fGammaAdj=1, fDecay=0.9, fVideoEchoAlpha=0, fWaveAlpha=0, bTexWrap=0, fShader=0, zoom=1, warp=0, ob_a=0, ib_a=0, mv_a=0)
COPY = "ret = tex2D(sampler_main, uv).xyz;"


def shape(n=0, **changes):
    v = dict(enabled=1, sides=4, x=0.37, y=0.41, rad=0.2, ang=0.5, r=1, g=0.6, b=0.2, a=1, r2=0.2, g2=0.5, b2=1, a2=1, border_a=0)
    return {f"shapecode_{n}_{k}": x for k, x in {**v, **changes}.items()}


def wave(n=0, **changes):
    v = dict(enabled=1, samples=256, sep=0, bSpectrum=0, bUseDots=0, bDrawThick=0, bAdditive=0, scaling=1, smoothing=0.5, r=1, g=0.7, b=0.3, a=1)
    return {f"wavecode_{n}_{k}": x for k, x in {**v, **changes}.items()}


def code(key, lines, shader=False):
    return "".join(f"{key}{i + 1}={'`' if shader else ''}{line}\n" for i, line in enumerate(lines))


def preset(name, values=None, frame=(), pixel=(), warp=None, comp=COPY, more="", versions=None):
    """Without `comp` the original stretches the picture by a pixel, so only the screen-* presets do that."""
    text = HEADER.format(*(versions or (2 if warp else 0, 2 if comp else 0))) + "".join(f"{k}={v}\n" for k, v in {**QUIET, **(values or {})}.items()) + more
    text += code("per_frame_", frame) + code("per_pixel_", pixel)
    if warp:
        text += code("warp_", ["shader_body", "{", warp, "}"], True)
    if comp:
        text += code("comp_", [*(["sampler sampler_pw_noise_lq;"] if "sampler_pw_noise_lq" in comp else []), "shader_body", "{", comp, "}"], True)
    (OUT / f"{name}.milk").write_text(text)


def main():
    OUT.mkdir(parents=True, exist_ok=True)
    for old in OUT.glob("*.milk"):
        old.unlink()
    full = shape(1, x=0.5, y=0.5, rad=3, ang=0, r=0.8, g=0.5, b=0.3, r2=0.8, g2=0.5, b2=0.3)
    # Images: where each stage reads the one before it.
    preset("image-fixed", shape(), comp=None)
    preset("image-comp", shape(), warp="ret = 0;", comp=COPY)
    preset("image-warp", shape(), warp="ret = tex2D(sampler_main, uv).xyz * 0.9;", comp=COPY)
    for n in 1, 2, 3:
        preset(f"blur{n}", shape(), warp="ret = 0;", comp=f"ret = GetBlur{n}(uv);")
        preset(f"blur{n}-edge", full, warp="ret = 0;", comp=f"ret = GetBlur{n}(uv);")
        preset(f"blur{n}-range", {**shape(), "b1n": 0.1, "b1x": 0.9, "b2n": 0.2, "b2x": 0.6, "b3n": 0.25, "b3x": 0.5}, warp="ret = 0;", comp=f"ret = GetBlur{n}(uv);")
        preset(f"blur{n}-warp", shape(), warp=f"ret = GetBlur{n}(uv) * 0.9;", comp=COPY)
    # Motion, without and with shaders.
    for name, v in dict(zoom=dict(zoom=1.05), zoomexp=dict(zoom=1.05, fZoomExponent=2), rot=dict(rot=0.05), stretch=dict(sx=1.03, sy=0.97),
                        shift=dict(dx=0.01, dy=-0.02), warp=dict(warp=1, fWarpScale=1.5, fWarpAnimSpeed=2), center=dict(rot=0.1, zoom=1.02, cx=0.3, cy=0.7),
                        wrap=dict(dx=0.05, dy=0.03, bTexWrap=1), decay=dict(fDecay=0.98, zoom=1.02)).items():
        preset(f"motion-{name}", {**shape(), **v})
        preset(f"motion-{name}-shader", {**shape(), **v}, warp="ret = tex2D(sampler_main, uv).xyz * 0.9;", comp=COPY)
    preset("pixel-code", shape(), pixel=["rot = rad * 0.1;", "zoom = 1 + 0.05 * sin(ang * 3);", "dx = 0.01 * x;", "dy = 0.01 * y;"])
    # The image without a composite shader.
    for name, v in dict(gamma=dict(fGammaAdj=2.3), gamma_low=dict(fGammaAdj=0.6), echo=dict(fVideoEchoAlpha=0.5, fVideoEchoZoom=1.5, nVideoEchoOrientation=1),
                        echo_flip=dict(fVideoEchoAlpha=0.4, fVideoEchoZoom=0.8, nVideoEchoOrientation=2, fGammaAdj=1.7),
                        echo_both=dict(fVideoEchoAlpha=1, fVideoEchoZoom=2, nVideoEchoOrientation=3, fGammaAdj=0.5),
                        invert=dict(bInvert=1), brighten=dict(bBrighten=1), darken=dict(bDarken=1), solarize=dict(bSolarize=1),
                        darken_center=dict(bDarkenCenter=1), hue=dict(fShader=0.6)).items():
        preset("screen-" + name.replace("_", "-"), {**full, **shape(), **v}, comp=None)
    # Shapes.
    for name, v in dict(border=dict(border_a=1, border_r=0, border_g=1), thick=dict(border_a=1, thickOutline=1), sides3=dict(sides=3), sides100=dict(sides=100),
                        additive=dict(additive=1), alpha=dict(a=0.5, a2=0), textured=dict(textured=1, tex_zoom=0.7, tex_ang=0.6)).items():
        preset(f"shape-{name}", {**full, **shape(1, x=0.6, y=0.6, rad=0.3, r=0.2, g=0.2, b=0.4), **shape(2, **{**v, "x": 0.45, "y": 0.45})})
    preset("shape-instances", shape(num_inst=5, rad=0.05), more=code("shape_0_per_frame", ["x = 0.2 + instance * 0.12;", "ang = instance;", "t1 = t1 + 0.2;", "r = t1;"]))
    # The wave of the preset, all modes.
    for mode in range(8):
        w = dict(nWaveMode=mode, fWaveAlpha=0.8, fWaveScale=1, fWaveSmoothing=0.75, wave_r=1, wave_g=0.6, wave_b=0.3, wave_x=0.45, wave_y=0.55)
        preset(f"wave-{mode}", w)
        preset(f"wave-{mode}-param", {**w, "fWaveParam": 0.4, "bAdditiveWaves": 1, "fWaveSmoothing": 0.3, "bMaximizeWaveColor": 1})
        preset(f"wave-{mode}-dots", {**w, "fWaveParam": -0.3, "bWaveDots": 1, "bWaveThick": 1})
    preset("wave-volume-alpha", dict(nWaveMode=0, fWaveAlpha=2, fWaveScale=1, bModWaveAlphaByVolume=1, fModWaveAlphaStart=0.5, fModWaveAlphaEnd=1.5))
    # Custom waves.
    line = ["x = sample;", "y = 0.5 + value1;"]
    for name, v in dict(line={}, dots=dict(bUseDots=1), thick=dict(bDrawThick=1), dots_thick=dict(bUseDots=1, bDrawThick=1), spectrum=dict(bSpectrum=1),
                        additive=dict(bAdditive=1, a=0.5), sep=dict(sep=40, samples=400), long=dict(samples=512, smoothing=0.9), scaling=dict(scaling=3, smoothing=0.1)).items():
        preset("customwave-" + name.replace("_", "-"), wave(**v), more=code("wave_0_per_point", line))
    preset("customwave-code", wave(), more=code("wave_0_per_frame", ["t1 = 0.3;", "r = 0.5;"]) + code("wave_0_per_point", ["x = 0.5 + t1 * cos(sample * 6.283);", "y = 0.5 + t1 * sin(sample * 6.283) + value2;", "g = sample;", "a = 1 - sample * 0.5;"]))
    # Borders and motion vectors.
    preset("borders", dict(ob_size=0.05, ob_r=1, ob_a=0.8, ib_size=0.03, ib_g=1, ib_a=0.6))
    preset("borders-thin", dict(ob_size=0.005, ob_r=1, ob_a=1, ib_size=0.005, ib_g=1, ib_a=1))
    for name, v in dict(plain={}, moved=dict(mv_dx=0.02, mv_dy=0.03), motion=dict(zoom=1.05, rot=0.05, mv_l=2), few=dict(nMotionVectorsX=3.4, nMotionVectorsY=2.7, mv_l=5, zoom=1.1)).items():
        preset(f"vectors-{name}", {**dict(mv_a=1, mv_r=1, mv_g=0.8, mv_b=0.4, nMotionVectorsX=12, nMotionVectorsY=9, mv_l=0.9), **v})
    # Shader inputs.
    for name, body in dict(uv="ret = float3(uv, 0);", orig="ret = float3(uv_orig, rad);", ang="ret = float3(ang / 6.2831853, rad, 0);", hue="ret = hue_shader;",
                           time="ret = float3(frac(time), frac(frame / 100), fps / 100);", sound="ret = float3(bass, mid, treb) / 3;", sound_att="ret = float3(bass_att, mid_att, treb_att) / 3;",
                           volume="ret = float3(vol, vol_att, 0) / 3;", size="ret = float3(texsize.x / 512, texsize.y / 512, texsize.z * 100);", aspect="ret = float3(aspect.xy / 2, aspect.z / 2);",
                           roam="ret = slow_roam_cos.xyz;", roam_sin="ret = roam_sin.xyz;", q="ret = float3(q1, q9, q32);", progress="ret = progress;",
                           point="ret = tex2D(sampler_pw_main, uv * 1.7 + 0.1).xyz;", clamp="ret = tex2D(sampler_fc_main, uv * 1.7 - 0.3).xyz;", pixel="ret = GetPixel(uv) + lum(GetMain(uv));").items():
        preset("shader-" + name.replace("_", "-"), shape(), frame=["q1 = 0.25;", "q9 = 0.5;", "q32 = 0.75;"], warp="ret = 0;", comp=body)
        if name in ("uv", "orig", "ang"):
            preset("shader-warp-" + name, {**shape(), "zoom": 1.1, "rot": 0.1}, warp=body, comp=COPY)
    # Random numbers, noise and the shaders MilkDrop makes itself.
    for name, body in {"preset": "ret = rand_preset.xyz;", "preset-w": "ret = rand_preset.w;", "frame": "ret = rand_frame.xyz;", "frame-w": "ret = rand_frame.w;",
                       "noise-lq": "ret = tex2D(sampler_noise_lq, uv * float2(1, 0.75)).xyz;", "noise-mq": "ret = tex2D(sampler_noise_mq, uv * float2(1, 0.75)).xyz;", "noise-hq": "ret = tex2D(sampler_noise_hq, uv * float2(1, 0.75)).xyz;",
                       "noise-lite": "ret = tex2D(sampler_noise_lq_lite, uv).xyz;", "noise-point": "ret = tex2D(sampler_pw_noise_lq, uv * 0.31).xyz;",
                       "noise-alpha": "ret = tex2D(sampler_noise_mq, uv).www;", "noise-far": "ret = tex2D(sampler_noise_hq, uv * 6).xyz;",
                       "volume-lq": "ret = tex3D(sampler_noisevol_lq, float3(uv, 0.3)).xyz;", "volume-hq": "ret = tex3D(sampler_noisevol_hq, float3(uv * 2, time)).xyz;",
                       "volume-far": "ret = tex3D(sampler_noisevol_hq, float3(uv * 20, time)).xyz;"}.items():
        preset("random-" + name, shape(), warp="ret = 0;", comp=body)
    for name in "s1", "s4", "d2", "f3", "vf1", "uf4", "rand1", "rand4":
        preset("rotation-" + name, shape(), warp="ret = 0;", comp=f"ret = mul(float4(uv - 0.5, 0.5, 0.5), rot_{name}) * 0.5 + 0.5;")
    border = dict(ob_size=1, ob_a=1)
    preset("random-code", border, frame=["ob_r = rand(1);", "ob_g = rand(100) / 100;", "ob_b = rand(1) - rand(1) * 0.5 + 0.2;"])
    preset("random-code-order", {**border, **shape(num_inst=3), **wave(bUseDots=1)}, frame=["ob_r = rand(1);", "ob_g = 0;", "ob_b = q1;"], pixel=["zoom = 1 + rand(1) * 0.1;"],
           more=code("per_frame_init_", ["q1 = rand(1);"]) + code("shape_0_init", ["t1 = rand(1);"]) + code("shape_0_per_frame", ["x = rand(1);", "r = t1;"])
           + code("wave_0_init", ["t2 = rand(1);"]) + code("wave_0_per_frame", ["g = rand(1);"]) + code("wave_0_per_point", ["x = rand(1);", "y = t2;"]))
    preset("init-disabled", {**border, "shapecode_1_enabled": 0, "wavecode_1_enabled": 0}, frame=["ob_r = reg01;", "ob_g = reg02;", "ob_b = reg03 * 0.1;"],
           more=code("per_frame_init_", ["q1 = 0.3;"]) + code("shape_1_init", ["reg01 = q1;", "reg03 = reg03 * 2 + 1;"]) + code("wave_1_init", ["reg02 = q1 * 2;", "reg03 = reg03 * 2 + 2;"]))
    preset("shape-texture-first", {**shape(), "shapecode_1_enabled": 1, "shapecode_1_sides": 40, "shapecode_1_rad": 0.4, "shapecode_1_textured": 1, "shapecode_1_a": 1, "shapecode_1_a2": 1, "shapecode_1_r": 1,
                                   "shapecode_1_g": 1, "shapecode_1_b": 1, "shapecode_1_r2": 1, "shapecode_1_g2": 1, "shapecode_1_b2": 1, "shapecode_1_x": 0.6})
    preset("shader-frame-alpha", {**shape(), "shapecode_0_a": 0.5, "shapecode_0_a2": 0.2}, warp="ret = tex2D(sampler_main, uv).xyz * 0.9;", comp="ret = tex2D(sampler_main, uv).www * 0.5;")
    preset("default-shaders", {**full, **shape(), "bTexWrap": 1, "fDecay": 0.954, "fGammaAdj": 1.336, "zoom": 1.03, "fVideoEchoAlpha": 0.3, "fVideoEchoZoom": 1.4, "nVideoEchoOrientation": 1},
           frame=["gamma = 3;", "decay = 0.5;"], comp=None, versions=(2, 2))
    preset("default-comp", {**full, **shape(), "fGammaAdj": 1.5, "bBrighten": 1, "bSolarize": 1, "fShader": 0.4}, warp="ret = tex2D(sampler_main, uv).xyz * 0.9;", comp=None, versions=(2, 2))
    # Infinities and undefined values, where the Direct3D 9 rules differ from newer ones. z and y are 0 and n is -1.
    special = {"zero-by-zero": "z / y + 0.3", "itself": "z / z", "one-by-zero": "1 / z", "by-zero-times-zero": "(1 / z) * y + 0.3", "by-zero-minus": "1 - (z / y) * (z / y)", "inf-minus-inf": "1 / z - 1 / y + 0.3",
               "inf-by-inf": "(1 / z) / (1 / y) + 0.3", "minus-by-zero": "1 + n / z", "normalize": "normalize(float3(z, z, z)).x + 0.5", "normalize2": "normalize(float2(z, z)).y + 0.5",
               "pow-zero-zero": "pow(z, y)", "pow-minus": "pow(n * 0.5, 2)", "pow-zero-minus": "pow(z, n) * 0.001", "log": "log(z) * -0.001", "log-minus": "log(n * 0.5) + 1",
               "log2": "log2(z) * -0.001", "sqrt-minus": "sqrt(n * 0.25)", "rsqrt": "rsqrt(z) * y + 0.3", "rsqrt-minus": "rsqrt(n * 4)", "atan2": "atan2(z, y) + 0.5", "atan2-minus": "atan2(z, n) / 7 + 0.5",
               "asin": "asin(n * 2) / 4 + 0.5", "acos": "acos(n * 2) / 4", "fmod": "fmod(0.7, z) + 0.2", "fmod-minus": "fmod(n * 0.7, 0.5) + 0.5", "percent": "(n * 0.7 % 0.5) + 0.5", "frac": "frac(n * 0.3)", "frac-inf": "frac(1 / z)",
               "lerp": "lerp(0.3, 1 / z, z)", "saturate": "saturate(1 / z) * 0.5", "saturate-nan": "saturate(z / y) * 0.5 + 0.25", "max-nan": "max(z / y, 0.4)", "min-nan": "min(z / y, 0.4)",
               "exp": "exp(1000 * q3) * z + 0.3", "log-times-zero": "log(z) * y + 0.3", "divide-assign": "n; ret /= y; ret = ret * z + 0.3", "sin": "sin(1e4 * q3) * 0.5 + 0.5", "tan": "tan(1.5707963 * q3) * 0.00001", "length": "length(float2(z, z)) + 0.3", "reflect": "reflect(float3(q3, z, z), normalize(float3(z, z, z))).x * 0.5",
               "smoothstep": "smoothstep(q3, q3, q3) * 0.5 + 0.25", "step": "step(z, z) * 0.5", "sign": "sign(z) * 0.5 + 0.25", "cmp-nan": "(z / y > 0 ? 0.8 : 0.2)", "big": "(1e30 * q3) * (1e30 * q3) * z", "int": "(int)(n * 1.7) * 0.3 + 0.5", "round": "round(2.5 * q3) / 4", "round-minus": "round(n * 0.5) + 0.5"}
    for name, body in special.items():
        preset("special-" + name, frame=["q1 = 0;", "q2 = -1;", "q3 = 1;"], warp="ret = 0;", comp=f"float z = q1; float y = q4; float n = q2; ret = {body};")
    # Expressions: the border shows three values of 0...1.
    for name, lines in {
        "names": ["gamma = 2;", "ob_r = 0.3;", "ob_g = blur1_max * 0.5;", "ob_b = wave_scale;"],
        "integers": ["ob_r = (sample * 0 + 983624912364) % 10000000 / 10000000;", "ob_g = (3000000000 % 1000) / 1000;", "ob_b = (3000000000.0 % 1000) / 1000;"],
        "modulo": ["ob_r = (2.6 % 10) / 10;", "ob_g = (-13 % 5.6) / 10;", "ob_b = 0.5 + 5 % 0;"],
        "bits": ["ob_r = (-1.5 & 255) / 256;", "ob_g = (-1.5 | 0) / -4;", "ob_b = (2^40 | 1) / 2^41;"],
        "infinity": ["m = 0.3;", "m /= z;", "ob_r = above(m, 1000);", "ob_g = above(1 / z, 5);", "ob_b = 1 / z + 0.5;"],
        "nan": ["ob_r = max(asin(2), 0.7);", "ob_g = above(asin(2), 5);", "ob_b = bnot(asin(2)) * 0.6;"],
        "memory": ["megabuf(2) = 0.8;", "ob_r = megabuf(1.6);", "ob_g = megabuf(2.4);", "gmegabuf(3) = 0.4;", "ob_b = gmegabuf(3);"],
        "loop": ["k = 0;", "loop(3.9, k = k + 1);", "ob_r = k / 10;", "n = 0;", "while(exec2(n = n + 1, below(n, 5)));", "ob_g = n / 10;", "ob_b = if(above(k, 2), 0.3, 0.9);"],
        "functions": ["ob_r = sigmoid(0.5, 2);", "ob_g = sqrt(-0.25);", "ob_b = abs(sign(-3)) * int(3.7) / 10;"],
        "equality": ["ob_r = equal(1, 1.000009) * 0.5;", "ob_g = equal(1, 1.00002) * 0.5 + 0.2;", "ob_b = (0.1 + 0.2 == 0.3) * 0.7;"],
    }.items():
        preset(f"eel-{name}", border, frame=lines)
    # Rules that came up in presets of the corpus.
    for name, lines in {
        "chain": ["ob_r = (3 > 2 > 1) * 0.5;", "ob_g = (1 < 2 < 0.5) * 0.5 + 0.2;", "ob_b = (5 > 4 < 3) * 0.5 + 0.4;"],
        "inverse": ["ob_r = asin(0.3);", "ob_g = acos(0.4) / 2;", "ob_b = pow(0.3, 0.7);"],
        "pow-infinity": ["ob_r = above(pow(1, 1 / z), 0) * 0.5;", "ob_g = 0.4;", "ob_b = 0.2;"],
        "color-wrap": ["ob_r = 1.3;", "ob_g = -0.2;", "ob_b = 2.6;"],
        "overflow": ["w = 3; k = 0; loop(30, w = w*w; k = k + above(w, 4));", "ob_r = k / 40;", "v = pow(10, 400);", "ob_g = above(v, 4) * 0.5 + 0.2;", "u = exp(1000);", "ob_b = above(u, 4) * 0.4 + 0.1;"],
        "overflow-escape": ["w = 3; v = 2; k = 0; loop(30, t0 = w; w = w*w - v*v + .5; v = 2*t0*v + .3; k = k + above(w*w + v*v, 4));", "ob_r = k / 40;", "ob_g = 0.4;", "ob_b = w / 0 + 0.3;"],
    }.items():
        preset(f"eel-{name}", border, frame=lines)
    preset("screen-gamma-limit", {**full, **shape()}, frame=["gamma = 12;"], comp=None)
    preset("screen-echo-zoom-zero", {**full, **shape(), "fVideoEchoAlpha": 0.5}, frame=["echo_zoom = 0;"], comp=None)
    preset("screen-echo-orientation", {**full, **shape(), "fVideoEchoAlpha": 0.5, "fVideoEchoZoom": 1.3}, frame=["echo_orient = 1.6;"], comp=None)
    preset("screen-darken-center-alpha", {**full, **shape(), "bDarkenCenter": 1}, warp=COPY, comp="ret = tex2D(sampler_main, uv).www * 0.5;")
    seam = "ret = float3(ang / 6.2831853 + 0.5, frac(ang * 2), rad);"
    preset("motion-seam", warp=seam)
    preset("motion-zoom-zero", {**shape(), "zoom": 0}, warp="ret = tex2D(sampler_main, uv).xyz * 0.9;")
    preset("motion-zoom-zero-noise", {**shape(), "zoom": 0}, warp="ret = tex2D(sampler_noise_lq, uv).xyz;")
    preset("motion-difference", {**shape(), "zoom": 1.05, "warp": 1}, warp="ret = float3((uv - uv_orig) * 20 + 0.5, 0);")
    preset("motion-wrap-own-shader", {**shape(x=0.1), "dx": 0.05, "bTexWrap": 0}, warp="ret = tex2D(sampler_main, uv + 0.1).xyz * 0.9;")
    preset("shape-wrap-off", {**full, "bTexWrap": 0, **shape(2, textured=1, tex_zoom=0.4, rad=0.4, r=1, g=1, b=1, r2=1, g2=1, b2=1)})
    preset("shape-instances-textured", {**full, **shape(2, num_inst=4, textured=1, tex_zoom=2, rad=0.1)}, more=code("shape_2_per_frame", ["x = 0.2 * (instance + 1);"]))
    for n, zoom in dict(level1=2, level2=4, level3=8, level5=32, between=3).items():
        preset(f"random-noise-{n}", shape(), warp="ret = 0;", comp=f"ret = tex2D(sampler_noise_lq, uv * float2(1, 0.75) * {zoom}).xyz;")
    preset("borders-past-center", dict(ob_size=0.6, ob_r=1, ob_a=0.5, ib_size=0.3, ib_g=1, ib_a=0.5))
    preset("vectors-thick", dict(mv_a=0.7, mv_r=1, mv_g=0.3, mv_b=0.9, nMotionVectorsX=9.5, nMotionVectorsY=6.25, mv_l=3, sx=1.05, warp=1))
    preset("customwave-max", wave(samples=512), more=code("wave_0_per_point", line))
    preset("customwave-dots-edge", wave(samples=100, bUseDots=1), more=code("wave_0_per_point", ["x = i / 64;", "y = i / 48;", "i = i + 0.5;"]))
    preset("customwave-gradient-thick", wave(bDrawThick=1, samples=64), more=code("wave_0_per_point", [*line, "r = sample;", "g = 1 - sample;", "a = sample;"]))
    preset("blur1-dead", shape(), warp="float3 unused = GetBlur3(uv); ret = GetBlur1(uv) * 0.9;", comp=COPY)
    # A wave whose channels are shifted reads past the end of the sound, into the spectrum that follows it in memory.
    preset("customwave-sep-memory", wave(samples=512, sep=256, smoothing=0), more=code("wave_0_per_point", ["x = sample;", "y = 0.5 + value2;"]))
    preset("customwave-sep-memory-left", wave(samples=512, sep=256, smoothing=0), more=code("wave_0_per_point", ["x = sample;", "y = 0.5 + value1;"]))
    preset("customwave-sep-memory-dots", wave(samples=512, sep=256, bUseDots=1, bDrawThick=1), more=code("wave_0_per_point", ["x = value1 + 0.5;", "y = value2 + 0.5;"]))
    # A very small zoom shows the last bit of `powf` and of the rotation.
    preset("motion-zoom-tiny", {**shape(), "zoom": 0.00013, "rot": 0.3, "fZoomExponent": 1.7}, warp="ret = frac(uv.xyy * 4);")
    # Half of the mesh, or all of it, without coordinates (NaN).
    for name, body in {"frac-log": "frac(log(z)) + 0.2", "frac-inf": "frac(1 / z) + 0.2", "acos-log": "abs(acos(log(z.x))) * 0.3", "sin-log": "abs(sin(log(z))) + 0.2", "cos-inf": "cos(1 / z) * 0.4 + 0.5", "tan-log": "tan(log(z.x)) * 0.1 + 0.5", "frac-coordinate": "tex2D(sampler_noise_lq, frac(uv / z.x)).xyz", "sin-coordinate": "tex2D(sampler_noise_lq, sin(uv / z.x)).xyz", "acos-inf": "0.5 - acos(1 / z.x) * 0.3", "asin-minus-inf": "0.5 - asin(-1 / z.x) * 0.3", "asin-inf": "abs(asin(1 / z.x)) * 0.3",
                       "frac-inf-times-zero": "lerp(0.2, 0.8, frac(1 / z) * z)"}.items():
        for stage in ("warp", "comp"):
            preset(f"special-{name}-{stage}", shape(), **{stage: f"float3 z = saturate(float3(uv.xy, 0.7) - 0.5); ret = {body};"})
    preset("math-atan-fine", shape(), warp="ret = frac(atan(float3(uv.xy, uv.x - uv.y) * 8 - 4) * 1024);")
    preset("special-length-inf", shape(), frame=["q1 = 0;"], warp="float l = length(uv - 0.5); float2 far = (uv - 0.2) / q1; ret = float3(l > length(far) ? 0.8 : 0.2, length(far) > l ? 0.7 : 0.1, 0.3);")
    half = ["zoom = if(above(x + y, 1), 0, 1.02);"]
    for name, body in {"copy": "tex2D(sampler_main, uv).xyz * 0.9 + 0.05", "greater": "(uv.x > 0.5 ? 0.8 : 0.2)", "less": "(uv.x < 0.5 ? 0.8 : 0.2)", "less-equal": "(uv.x <= 0.5 ? 0.8 : 0.2)",
                       "abs": "abs(uv.xyy) * 0.5 + 0.3", "frac": "frac(uv.xyy * 3)", "times-zero": "uv.xyy * q5 + 0.4", "noise": "tex2D(sampler_noise_lq, uv).xyz",
                       "blur-shifted": "GetBlur1(lerp(uv_orig, uv, -8)) + 0.1"}.items():
        preset("nowhere-" + name, shape(), pixel=half, warp=f"ret = {body};")
    preset("nowhere-negative-zoom", {**shape(), "zoom": -1, "fZoomExponent": 1.3}, warp="ret = tex2D(sampler_main, uv).xyz * 0.9 + 0.05;")
    preset("nowhere-vectors", dict(mv_a=0.7, mv_r=1, mv_g=0.3, mv_b=0.9, nMotionVectorsX=12, nMotionVectorsY=9, mv_l=1), pixel=half, warp="ret = 0;")
    for name, body in {"sin-vector": "sin(float3(uv, 0.1) * 9 * q3) * 0.5 + 0.5", "atan2-uv": "atan2(uv.x - 0.5, uv.y - 0.5) / 7 + 0.5", "asin-uv": "asin(uv.x * q3) / 2",
                       "acos-uv": "acos(uv.y * q3) / 2", "pow-constant": "pow(uv.x - 0.5, 3) * 4 + 0.5", "pow-uv": "pow(uv.x, uv.y * 3)", "normalize-uv": "normalize(float3(uv - 0.5, 0.2)) * 0.5 + 0.5",
                       "bool-arithmetic": "((uv.x > 0.3) + (uv.y > 0.6) * 2) / 3.0", "inf-greater": "(1 / z > 1 / y ? 0.8 : 0.2)", "inf-less": "(1 / z < 1 / y ? 0.8 : 0.2)",
                       "pow-inf-times-zero": "pow(z, n) * y + 0.3", "coordinate-inf": "tex2D(sampler_noise_lq, uv / z).xyz", "coordinate-nan": "tex2D(sampler_noise_lq, float2(z / y, z / y)).xyz",
                       "hue-above-one": "hue_shader * 3 - 1.5", "tan-uv": "tan(uv.x * 9) * 0.1 + 0.5"}.items():
        preset("special-" + name, frame=["q1 = 0;", "q2 = -1;", "q3 = 1;"], warp="ret = 0;", comp=f"float z = q1; float y = q4; float n = q2; ret = {body};")
    print(len(list(OUT.glob("*.milk"))), "presets in", OUT)


main()
