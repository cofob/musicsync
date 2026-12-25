#!/usr/bin/env python3
"""Compare the speed of renderers on a random part of the presets.

Each engine is a program with the arguments of a capture adapter (see Renderer/PARITY.md): preset, output folder, frames, texture
folders. With MILKDROP_BENCH=<width>x<height>x<frames> it draws 60 frames to warm up, then <frames> more, waits for the GPU after
each one, and prints one line `bench {...}` with milliseconds:

  load    the preset is read and its shaders are compiled
  first   the first frame, where drivers often finish the shaders
  median, p95, mean   the other frames
  submit  the part of a frame before the wait

One program runs at a time. The first start of each fills the shader cache of the driver, the second one is measured. Results are
appended to the output, and a later run continues there. Use a machine that does nothing else.

  scripts/renderer-speed.py --root Sources/MilkDropKit/Resources/Presets --audio audio.u8 \\
      --engine original=/path/to/wrapper --engine d3d11=/path/to/wrapper --out build/speed.jsonl
"""
import argparse
import json
import math
import os
from pathlib import Path
import random
import statistics
import subprocess
import tempfile


def measure(command, preset, textures, size, frames, env, timeout):
    env = dict(env, MILKDROP_BENCH=f"{size}x{frames}")
    with tempfile.TemporaryDirectory() as out:
        try:
            run = subprocess.run([command, str(preset), out, "1", *textures], env=env, capture_output=True, text=True, errors="replace", timeout=timeout)
        except subprocess.TimeoutExpired:
            return {"error": "timeout"}
    for line in run.stdout.splitlines():
        if line.startswith("bench "):
            return json.loads(line[6:])
    return {"error": (run.stdout + run.stderr).strip()[-200:] or f"exit {run.returncode}"}


def report(rows, engines):
    """The presets that all engines draw, and each engine against the first one."""
    def value(engine, preset, key="median"):
        return rows.get((engine, preset), {}).get(key)
    presets = sorted({preset for _, preset in rows})
    common = [p for p in presets if all(value(e, p) for e in engines)]
    print(f"{len(presets)} presets, {len(common)} drawn by all\n")
    print(f"{'engine':16}{'median':>9}{'p90':>9}{'worst':>9}{'submit':>9}{'load':>9}{'first':>9}  against {engines[0]}")
    for engine in engines:
        if not common:
            break
        column = {key: sorted(value(engine, p, key) for p in common) for key in ("median", "submit", "load", "first")}
        ratio = [value(engines[0], p) / value(engine, p) for p in common]
        cells = [statistics.median(column["median"]), column["median"][int(len(common) * .9)], column["median"][-1],
                 *(statistics.median(column[key]) for key in ("submit", "load", "first"))]
        print(f"{engine:16}" + "".join(f"{x:9.2f}" for x in cells)
              + f"  x{math.exp(statistics.mean(map(math.log, ratio))):.2f}, faster on {sum(x > 1 for x in ratio)}")
    for engine in engines:
        if failed := [p for p in presets if (engine, p) in rows and not value(engine, p)]:
            print(f"{engine} does not draw {len(failed)}: " + ", ".join(Path(p).stem[:40] for p in failed[:5]))


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("--root", action="append", type=Path, required=True, help="folder with presets")
    parser.add_argument("--texture", action="append", default=[], help="folder with images")
    parser.add_argument("--audio", type=Path, required=True, help="8-bit mono PCM, 44,100 Hz. It is repeated.")
    parser.add_argument("--engine", action="append", required=True, metavar="NAME=PROGRAM")
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--count", type=int, default=60, help="number of presets")
    parser.add_argument("--seed", type=int, default=1)
    parser.add_argument("--size", default="1920x1088", help="The original rounds the size to 16 pixels.")
    parser.add_argument("--frames", type=int, default=200)
    parser.add_argument("--timeout", type=float, default=80)
    args = parser.parse_args()
    engines = dict(item.split("=", 1) for item in args.engine)
    presets = [p for root in args.root for p in sorted(root.rglob("*.milk"))]
    presets = random.Random(args.seed).sample(presets, min(args.count, len(presets)))
    args.out.parent.mkdir(parents=True, exist_ok=True)
    rows = {}
    if args.out.exists():
        rows = {(r["engine"], r["preset"]): r for r in map(json.loads, args.out.read_text().splitlines()) if r["size"] == args.size}
    env = dict(os.environ, MILKDROP_AUDIO_U8=str(args.audio.resolve()), MILKDROP_REFERENCE_SEED="1")
    names = list(engines)
    with args.out.open("a") as file:
        for n, preset in enumerate(presets):
            for k in range(len(names)):  # another engine starts for each preset
                name = names[(n + k) % len(names)]
                if (name, str(preset)) in rows:
                    continue
                cold = measure(engines[name], preset.resolve(), args.texture, args.size, 1, env, args.timeout)
                row = measure(engines[name], preset.resolve(), args.texture, args.size, args.frames, env, args.timeout)
                row = {"preset": str(preset), "engine": name, "size": args.size, "cold_load": cold.get("load"), "cold_first": cold.get("first"), **row}
                rows[name, str(preset)] = row
                file.write(json.dumps(row) + "\n")
                file.flush()
                print(n + 1, name, row.get("median", row.get("error")), preset.stem[:60], flush=True)
    report(rows, names)


if __name__ == "__main__":
    main()
