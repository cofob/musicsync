#!/usr/bin/env python3
"""Renders the small presets of Renderer/Tests/Conformance with several engines and scores each against the original
MilkDrop. Needs Pillow. Adapters are those of compare-renderers.py: PRESET OUT FRAME_LIST [TEXTURE_DIR ...].

The original's frames are kept in --reference and rendered only where they are missing or the preset changed."""
import argparse
import concurrent.futures
import hashlib
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import tempfile

from PIL import Image, ImageChops, ImageStat

ROOT = Path(__file__).resolve().parent.parent
SIZE = (256, 192)


def image(path):
    return Image.frombytes("RGBA", SIZE, path.read_bytes()).convert("RGB")


def error(a, b):
    """Mean difference of 4x4 blocks, which forgives a line rasterized one pixel off, and of pixels."""
    blocks = [i.resize((64, 48), Image.Resampling.BOX) for i in (a, b)]
    return [round(sum(ImageStat.Stat(ImageChops.difference(*p)).mean) / 3, 2) for p in (blocks, (a, b))]


def render(command, preset, out, frames, env, timeout):
    shutil.rmtree(out, ignore_errors=True)
    out.mkdir(parents=True)
    try:
        done = subprocess.run([*command, str(preset), str(out), ",".join(map(str, frames)), str(ROOT / "Sources/MilkDropKit/Resources/Textures")],
                              env=env, capture_output=True, timeout=timeout)
    except subprocess.TimeoutExpired:
        return "timeout"
    if done.returncode or not all((out / f"{f}.rgba").exists() for f in frames):
        return (f"exit {done.returncode}: " + done.stderr[-200:].decode(errors="replace").strip().splitlines()[-1])[:90] if done.stderr else f"exit {done.returncode}"
    return None


def main():
    p = argparse.ArgumentParser(description=__doc__)
    p.add_argument("--original", required=True, help="Command of the original's adapter")
    p.add_argument("--engine", action="append", default=[], metavar="NAME=COMMAND")
    p.add_argument("--audio", type=Path, required=True, help="Mono unsigned 8-bit PCM, 44.1 kHz")
    p.add_argument("--presets", type=Path, default=ROOT / "Renderer/Tests/Conformance")
    p.add_argument("--reference", type=Path, required=True, help="Folder of the original's frames")
    p.add_argument("--out", type=Path, help="Keep the engines' frames here")
    p.add_argument("--json", type=Path)
    p.add_argument("--frames", default="1,2,10,60")
    p.add_argument("--only", default="", help="Part of the preset name")
    p.add_argument("--above", type=float, default=0.5, help="List presets whose worst block error is above this")
    p.add_argument("--jobs", type=int, default=6)
    p.add_argument("--timeout", type=int, default=50)
    a = p.parse_args()
    frames = [int(f) for f in a.frames.split(",")]
    engines = {n: shlex.split(c) for n, c in (e.split("=", 1) for e in a.engine)}
    presets = sorted(x for x in a.presets.glob("*.milk") if a.only in x.stem)
    env = dict(os.environ, MILKDROP_AUDIO_U8=str(a.audio.resolve()), MILKDROP_RAW_FRAMES="1", MILKDROP_REFERENCE_SEED="1")
    out = a.out or Path(tempfile.mkdtemp(prefix="conformance-"))

    # A change of the reference build makes its frames old.
    build = b"".join((ROOT / f).read_bytes() for f in ("scripts/milkdrop-original-prepare.py", "Renderer/Tests/MilkDropOriginal.cpp"))

    def job(item):
        preset, engine = item
        if engine is None:
            folder, stamp = a.reference / preset.stem, hashlib.sha256(preset.read_bytes() + a.frames.encode() + build).hexdigest()
            if (folder / "stamp").exists() and (folder / "stamp").read_text() == stamp:
                return None
            failure = render(shlex.split(a.original), preset, folder, frames, env, a.timeout)
            if failure is None:
                (folder / "stamp").write_text(stamp)
            return failure
        return render(engines[engine], preset, out / engine / preset.stem, frames, env, a.timeout)

    with concurrent.futures.ThreadPoolExecutor(a.jobs) as pool:
        items = [(x, e) for x in presets for e in (None, *engines)]
        failures = dict(zip(items, pool.map(job, items)))
    scores = {}
    for x in presets:
        if failures[x, None]:
            print(f"{x.stem}: the original failed: {failures[x, None]}")
            continue
        for e in engines:
            scores.setdefault(x.stem, {})[e] = failures[x, e] or [error(image(a.reference / x.stem / f"{f}.rgba"), image(out / e / x.stem / f"{f}.rgba")) for f in frames]
    worst = lambda s: 999 if isinstance(s, str) else max(f[0] for f in s)
    for e in engines:
        w = sorted(worst(s[e]) for s in scores.values())
        print(f"{e}: {sum(v <= a.above for v in w)} of {len(w)} presets within {a.above}, mean of worst frames {sum(min(v, 255) for v in w) / max(1, len(w)):.2f}, {sum(v == 999 for v in w)} failed")
    first = next(iter(engines), None)
    for name, s in sorted(scores.items(), key=lambda x: -worst(x[1][first])):
        if worst(s[first]) > a.above:
            print(f"{name:26}", " | ".join(f"{e} " + (v if isinstance(v, str) else " ".join(f"{f[0]:6.2f}" for f in v)) for e, v in s.items()))
    if a.json:
        a.json.write_text(json.dumps(scores, indent=1) + "\n")
    if not a.out:
        shutil.rmtree(out)


main()
