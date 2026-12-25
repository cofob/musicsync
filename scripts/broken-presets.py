#!/usr/bin/env python3
"""Lists presets whose own files are broken: Sources/MilkDropKit/Resources/BrokenPresets.json.

  1. Audit the files:  MILKDROP_PACK_DIR=... MILKDROP_AUDIT_OUT=audit.jsonl swift test --filter CorpusAuditTests
  2. Watch each preset for 15 seconds on top of another preset's picture, as in the app (resumes, repeats failures):
     broken-presets.py watch --root ... --adapter d3d-capture --audio song.u8 --previous first.milk --log watch.jsonl
  3. Write the list:   broken-presets.py list --root ... --audit audit.jsonl --log watch.jsonl --report broken.md

Reasons: code, shader, image, blank (PresetDefects.swift). Needs Pillow for `watch`.
"""
import argparse, collections, hashlib, json, os, re, subprocess, tempfile
from concurrent.futures import ThreadPoolExecutor
from pathlib import Path

REPO = Path(__file__).resolve().parent.parent
RESOURCES = REPO / "Sources/MilkDropKit/Resources"
FRAMES = range(300, 1021, 48)  # The preset comes at frame 120 and blends for 2.7 s.
FLAT = 4  # Largest spread of a channel, of 255, in a picture of one color.
# Shaders that the compiler of original MilkDrop (d3dx9_36) rejects although ours reads them. Nine more are not here:
# they need 65 instructions where that version of the compiler allows 64, and are fine otherwise.
REJECTED = {
    "05708 - shifter + flexi - liquid circuitry from the fractalism hive --- Isosceles edit1": "comp: a } without its {",
    "05715 - shifter + flexi - liquid circuitry from the fractalism hive nz+ --- Isosceles edit4": "comp: a } without its {",
    "02931 - no rules, no judgement, only hate": "warp: tex2Dlod does not exist in the shader version that the file asks for",
}
# One color in the test, but it draws later: the picture depends on the music and on the preset before it.
DRAWS = {"06329 - $$$ Royal - Mashup (47)"}
BLOCK = re.compile(r"(per_frame_init|per_frame|per_pixel|warp|comp|wave_\d_(?:init|per_frame|per_point)|shape_\d_(?:init|per_frame))_?(\d+)$")


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()[:16]


def missing(path):
    """Code after a gap in the line numbers, and shaders that the file asks for but does not have."""
    values, lines = {}, collections.defaultdict(set)
    for line in re.split(r"[\r\n]+", path.read_bytes().decode("latin1")):
        key, equals, value = line.partition("=")
        key = key.strip().lower()
        if match := BLOCK.match(key):
            lines[match[1]].add(int(match[2]))
        elif equals:
            values.setdefault(key, value)
    number = lambda key, default: float((re.match(r"\s*-?\d+", values.get(key, "")) or [default])[0])
    version = number("milkdrop_preset_version", 100)
    for block, numbers in lines.items():
        if len(numbers) != max(numbers) or min(numbers) != 1:
            yield "shader" if block in ("warp", "comp") else "code", f"{block}: lines are missing, the rest is not used"
    for stage in ("warp", "comp"):
        if version >= 200 and number("psversion" if version == 200 else "psversion_" + stage, 2) > 0 and stage not in lines:
            yield "shader", f"{stage}: the file asks for a shader but has none"


def watch(files, args):
    from PIL import Image
    kept = {}
    if args.log.exists():
        for line in args.log.read_text().splitlines():
            row = json.loads(line)
            if not row["error"]:
                kept[row["sha"]] = row
    env = dict(os.environ, MILKDROP_AUDIO_U8=str(args.audio.resolve()), MILKDROP_REFERENCE_SEED="1",
               MILKDROP_PREVIOUS=str(args.previous.resolve()), WSLENV=os.environ.get("WSLENV", "") + ":MILKDROP_PREVIOUS/p")

    def run(item):
        path, sha = item
        with tempfile.TemporaryDirectory(dir=args.log.parent) as out:
            command = [args.adapter, str(path.resolve()), out, ",".join(map(str, FRAMES)), str(RESOURCES / "Textures")]
            try:
                done = subprocess.run(command, env=env, capture_output=True, timeout=200)
                error = done.stderr.decode("latin1")[-200:] if done.returncode else ""
            except subprocess.TimeoutExpired:
                error = "timeout"
            spread = []
            for frame in FRAMES if not error else ():
                picture = Image.frombytes("RGBA", (256, 192), (Path(out) / f"{frame}.rgba").read_bytes()).convert("RGB")
                spread.append(max(high - low for low, high in picture.getextrema()))
        return {"sha": sha, "error": error, "spread": spread}

    todo = {sha: path for path, sha in files if sha not in kept}
    with ThreadPoolExecutor(args.jobs) as pool, args.log.open("a") as log:
        for row in pool.map(run, [(path, sha) for sha, path in todo.items()]):
            log.write(json.dumps(row) + "\n")
            log.flush()


def make_list(files, args):
    shown = {row["sha"]: row for row in map(json.loads, args.log.read_text().splitlines()) if not row["error"]}
    audit = {row["path"]: row for row in map(json.loads, args.audit.read_text().splitlines())}
    found, unseen = {}, 0
    for path, sha in files:
        reasons = list(missing(path))
        # The audit names files "bundled/…" and "pack/…".
        row = next((audit[key] for i, root in enumerate(args.root) if path.is_relative_to(root)
                    for key in [("pack/" if i else "bundled/") + path.relative_to(root).as_posix()] if key in audit), None)
        if row is None:
            raise SystemExit(f"not in the audit: {path}")
        reasons += [("code" if issue.startswith("EEL") else "shader", issue) for issue in row["issues"]]
        reasons += [("image", f"no image named {name}") for name in dict.fromkeys(row["images"])]
        if path.stem in REJECTED:
            reasons.append(("shader", REJECTED[path.stem]))
        if sha not in shown:
            unseen += 1
        elif max(shown[sha]["spread"]) <= FLAT and path.stem not in DRAWS:
            reasons.append(("blank", "one color for 12 seconds of music"))
        if reasons:
            found[sha] = (path, reasons)
    kinds = ["code", "shader", "image", "blank"]
    presets = {sha: {"name": path.stem, "reasons": [k for k in kinds if any(r[0] == k for r in reasons)]}
               for sha, (path, reasons) in sorted(found.items(), key=lambda item: item[1][0].stem)}
    text = ",\n".join(f"{json.dumps(sha)}: {json.dumps(item, ensure_ascii=False)}" for sha, item in presets.items())
    args.out.write_text('{"version": 1, "presets": {\n' + text + "\n}}\n")
    if args.report:
        lines = ["# Broken presets", "", f"{len(found)} of {len({sha for _, sha in files})} different files.", ""]
        for kind in kinds:
            rows = [(path, [r[1] for r in reasons if r[0] == kind]) for path, reasons in found.values() if any(r[0] == kind for r in reasons)]
            lines += [f"## {kind} ({len(rows)})", ""] + [f"- {path.stem}: {'; '.join(why)}" for path, why in sorted(rows)] + [""]
        args.report.write_text("\n".join(lines))
    print(len(found), "broken;", dict(collections.Counter(k for item in presets.values() for k in item["reasons"])), "; not watched:", unseen)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("step", choices=["watch", "list"])
    parser.add_argument("--root", type=Path, action="append", required=True, help="preset folders, the bundled one first")
    parser.add_argument("--log", type=Path, required=True)
    parser.add_argument("--adapter")
    parser.add_argument("--audio", type=Path, help="17 s of unsigned 8-bit mono sound at 44100 Hz")
    parser.add_argument("--previous", type=Path)
    parser.add_argument("--jobs", type=int, default=6)
    parser.add_argument("--audit", type=Path)
    parser.add_argument("--report", type=Path)
    parser.add_argument("--out", type=Path, default=RESOURCES / "BrokenPresets.json")
    args = parser.parse_args()
    files = [(path, digest(path)) for root in args.root for path in sorted(root.rglob("*.milk"))]
    watch(files, args) if args.step == "watch" else make_list(files, args)


if __name__ == "__main__":
    main()
