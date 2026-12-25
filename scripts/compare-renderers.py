#!/usr/bin/env python3
"""Incremental comparison of renderer adapters. Requires Pillow and FFmpeg.

Each adapter receives PRESET OUT FRAME_LIST [TEXTURE_DIR ...] and writes
256x192 top-first RGBA files named <1-based frame>.rgba. It must exit nonzero
on a fallback, compile error or failed readback. The mono unsigned-byte PCM
file in MILKDROP_AUDIO_U8 advances by 735 samples at each 60 Hz frame.
"""
import argparse
import concurrent.futures
import hashlib
import itertools
import json
import os
from pathlib import Path
import shlex
import shutil
import subprocess
import tempfile
import time

from PIL import Image, ImageChops, ImageDraw, ImageStat

SIZE = (256, 192)
RATE = 60
HOP = 735
REQUIRED = ("metal", "gles", "d3d", "butterchurn", "projectm", "milkdrop-original")


def digest(path):
    with path.open("rb") as stream:
        return hashlib.file_digest(stream, "sha256").hexdigest()


def json_write(path, data):
    temp = path.with_suffix(".tmp")
    temp.write_text(json.dumps(data, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    temp.replace(path)


def image(path):
    data = path.read_bytes()
    if len(data) != SIZE[0] * SIZE[1] * 4:
        raise ValueError(f"Invalid frame size at {path}")
    return Image.frombytes("RGBA", SIZE, data).convert("RGB")


def difference(a, b):
    diff = ImageChops.difference(a, b)
    rgb = sum(ImageStat.Stat(diff).mean) / 3
    # 4x4 box averaging makes small line/rasterization shifts less dominant.
    down = (SIZE[0] // 4, SIZE[1] // 4)
    diff = ImageChops.difference(a.resize(down, Image.Resampling.BOX), b.resize(down, Image.Resampling.BOX))
    return {"rgb_mae": rgb, "block_mae": sum(ImageStat.Stat(diff).mean) / 3}


def panel(engines, pictures):
    result = Image.new("RGB", (SIZE[0] * len(engines), SIZE[1] + 20))
    draw = ImageDraw.Draw(result)
    for i, (name, record) in enumerate(engines.items()):
        x = i * SIZE[0]
        status = record["status"]
        draw.text((x + 5, 3), name + ("  (warning)" if status == "warning" else ""), fill="white")
        if name in pictures:
            result.paste(pictures[name], (x, 20))
        else:
            draw.text((x + 5, 35), status, fill="white")
    return result


def run_adapter(name, command, file, item, frames, env, textures, timeout):
    out = item / name
    out.mkdir(exist_ok=True)
    for previous in out.glob("*.rgba"):
        previous.unlink()
    (out / "notes.json").unlink(missing_ok=True)
    start = time.monotonic()
    frame_hashes = {}
    try:
        with (out / "log.txt").open("wb") as log:
            result = subprocess.run(command + [str(file), str(out), ",".join(map(str, frames))] + textures,
                                    env=env, stdout=log, stderr=subprocess.STDOUT, timeout=timeout)
        status = "ok" if result.returncode == 0 else "failed"
        detail = f"exit {result.returncode}"
        if status == "ok":
            for f in frames:
                path = out / f"{f}.rgba"
                image(path)
                frame_hashes[str(f)] = digest(path)
            if (out / "notes.json").is_file():
                status = "warning"
                detail = json.loads((out / "notes.json").read_text(encoding="utf-8"))
    except (OSError, ValueError, subprocess.TimeoutExpired) as exc:
        status, detail = "failed", str(exc)
    return {"status": status, "detail": detail, "seconds": time.monotonic() - start, "frame_sha256": frame_hashes}


def make_video(item, engines, usable, frames, ffmpeg, pcm, video_fps):
    raw = item / "comparison.rgb"
    encoded = item / "encoding.webm"
    try:
        with raw.open("wb") as stream:
            for frame in frames:
                images = {name: image(item / name / f"{frame}.rgba") for name in usable}
                stream.write(panel(engines, images).tobytes())
        command = [ffmpeg, "-v", "error", "-y", "-f", "rawvideo", "-pix_fmt", "rgb24",
                   "-s", f"{SIZE[0] * len(engines)}x{SIZE[1] + 20}", "-r", str(video_fps), "-i", str(raw),
                   "-f", "u8", "-ar", "44100", "-ac", "1", "-i", str(pcm),
                   "-frames:v", str(len(frames)), "-shortest", "-c:v", "libvpx-vp9", "-crf", "30",
                   "-b:v", "0", "-deadline", "good", "-cpu-used", "5", "-threads", "2",
                   "-pix_fmt", "yuv420p", "-c:a", "libopus", "-fflags", "+bitexact", str(encoded)]
        subprocess.run(command, check=True, timeout=120)
        encoded.replace(item / "comparison.webm")
    finally:
        raw.unlink(missing_ok=True)
        encoded.unlink(missing_ok=True)


def compare(entry, config, args, env):
    file, item = entry["file"], args.out / "presets" / entry["id"]
    item.mkdir(parents=True, exist_ok=True)
    saved = item / "result.json"
    if saved.is_file() and not args.retry:
        return json.loads(saved.read_text(encoding="utf-8"))
    saved.unlink(missing_ok=True)
    (item / "comparison.webm").unlink(missing_ok=True)
    if digest(file) != entry["sha256"]:
        raise RuntimeError(f"Preset changed during capture: {entry['path']}")
    step = RATE // args.video_fps
    frames = list(range(step, args.frames + 1, step))
    keep = sorted({1, min(10, args.frames), args.frames})
    render_frames = sorted(set(frames).union(keep)) if args.video else keep
    row = {"id": entry["id"], "path": entry["path"], "sha256": entry["sha256"], "engines": {}, "differences": {}}
    for name in REQUIRED:
        if name not in config["commands"]:
            row["engines"][name] = {"status": "unavailable", "detail": "No adapter configured"}
            continue
        row["engines"][name] = run_adapter(name, config["commands"][name], file, item, render_frames, env,
                                             config["textures"], args.timeout)
        first = row["engines"][name]
        if args.verify_repeat and first["status"] in ("ok", "warning"):
            repeat = run_adapter(name, config["commands"][name], file, item, render_frames, env,
                                 config["textures"], args.timeout)
            repeat["repeat_verified"] = first["status"] == repeat["status"] and first["frame_sha256"] == repeat["frame_sha256"]
            if not repeat["repeat_verified"]:
                repeat["first_capture_sha256"] = first["frame_sha256"]
                repeat["status"] = "failed"
                repeat["detail"] = "Repeated capture differs or failed"
            row["engines"][name] = repeat
    usable = [name for name, result in row["engines"].items() if result["status"] in ("ok", "warning")]
    for frame in keep:
        pictures = {name: image(item / name / f"{frame}.rgba") for name in usable}
        for left, right in itertools.combinations(usable, 2):
            key = left + " / " + right
            row["differences"].setdefault(key, {})[str(frame)] = difference(pictures[left], pictures[right])
        if frame == keep[-1]:
            panel(row["engines"], pictures).save(item / "comparison.png")
    if args.video and usable:
        try:
            make_video(item, row["engines"], usable, frames, args.ffmpeg, args.out / "audio.u8", args.video_fps)
            row["video"] = "comparison.webm"
            row["video_sha256"] = digest(item / row["video"])
        except (OSError, subprocess.SubprocessError) as exc:
            row["video_error"] = str(exc)
    for name in config["commands"]:
        for file in (item / name).glob("*.rgba"):
            if file.stem.isdigit() and int(file.stem) not in keep:
                file.unlink()
    row["review"] = "pending"  # A pixel metric alone cannot identify the faulty engine.
    json_write(saved, row)
    return row


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--root", type=Path, action="append", required=True, help="Preset folder, repeatable")
    parser.add_argument("--out", type=Path, required=True)
    parser.add_argument("--audio", type=Path, required=True)
    parser.add_argument("--audio-offset", type=float, default=10, help="Start of the test clip in seconds")
    parser.add_argument("--texture", type=Path, action="append", default=[])
    parser.add_argument("--engine", action="append", default=[], metavar="NAME=COMMAND")
    parser.add_argument("--ffmpeg", default="ffmpeg")
    parser.add_argument("--frames", type=int, default=180)
    parser.add_argument("--video-fps", type=int, choices=[15, 20, 30, 60], default=30)
    parser.add_argument("--timeout", type=int, default=90)
    parser.add_argument("--jobs", type=int, default=1)
    parser.add_argument("--limit", type=int)
    parser.add_argument("--start", type=int, default=0)
    parser.add_argument("--no-video", dest="video", action="store_false")
    parser.add_argument("--retry", action="store_true", help="Rerun the selected entries")
    parser.add_argument("--verify-repeat", action="store_true", help="Render each selected preset twice and require identical raw frame hashes")
    parser.add_argument("--dependency", type=Path, action="append", default=[], help="Extra binary, script or library to fingerprint")
    args = parser.parse_args()
    if not 1 <= args.frames <= 1024 or args.jobs < 1 or args.timeout < 1 or args.start < 0 or args.audio_offset < 0 or (args.limit is not None and args.limit < 1):
        parser.error("Invalid frames, jobs, timeout, start or limit")
    if args.video and args.frames % (RATE // args.video_fps):
        parser.error("The video duration must be a whole number of video frames")
    args.out = args.out.resolve()
    args.out.mkdir(parents=True, exist_ok=True)
    commands = {}
    for text in args.engine:
        name, sep, command = text.partition("=")
        if not sep or name not in REQUIRED or name in commands or not command:
            parser.error(f"Invalid adapter {text}")
        commands[name] = shlex.split(command)
    if not commands:
        parser.error("Configure at least one renderer adapter")
    fingerprint = {name: {"argv": cmd, "sha256": digest(Path(cmd[0])) if Path(cmd[0]).is_file() else None}
                   for name, cmd in commands.items()}
    dependency_hashes = {str(path.resolve()): digest(path) for path in args.dependency}
    dependency_hashes[str(Path(__file__).resolve())] = digest(Path(__file__))
    ffmpeg = shutil.which(args.ffmpeg)
    if not ffmpeg:
        parser.error("FFmpeg not found")
    dependency_hashes[str(Path(ffmpeg).resolve())] = digest(Path(ffmpeg))
    pcm = args.out / "audio.u8"
    with tempfile.TemporaryDirectory(dir=args.out) as temp:
        decoded = Path(temp) / "audio.u8"
        subprocess.run([ffmpeg, "-v", "error", "-ss", str(args.audio_offset), "-i", str(args.audio), "-ac", "1", "-ar", "44100",
                        "-t", str(args.frames / RATE), "-f", "u8", str(decoded)], check=True, timeout=60)
        if decoded.stat().st_size != HOP * args.frames:
            parser.error("Decoded audio has an unexpected length")
        pcm_hash = digest(decoded)
        if pcm.exists():
            if digest(pcm) != pcm_hash:
                parser.error("PCM differs from the decoded fixture. Choose a new output folder.")
        else:
            decoded.replace(pcm)
    texture_hashes = {str(path.resolve()): digest(path) for directory in args.texture for path in sorted(directory.iterdir()) if path.is_file()}
    config = {"commands": commands, "adapters": fingerprint, "dependencies": dependency_hashes,
              "texture_sha256": texture_hashes, "audio_sha256": digest(args.audio), "audio_offset": args.audio_offset,
              "textures": [str(path.resolve()) for path in args.texture], "size": SIZE, "fps": RATE,
              "frames": args.frames, "video": args.video, "video_fps": args.video_fps, "seed": 1,
              "pcm_sha256": pcm_hash, "verify_repeat": args.verify_repeat}
    manifest = args.out / "config.json"
    # A new output folder after an engine change prevents mixing old and new results.
    if manifest.exists() and json.loads(manifest.read_text()) != json.loads(json.dumps(config)):
        parser.error("Configuration changed. Choose a new output folder for a clean comparison.")
    json_write(manifest, config)
    watched = set(dependency_hashes).union(texture_hashes, [str(pcm)])
    watched.update(str(Path(command[0]).resolve()) for command in commands.values() if Path(command[0]).is_file())
    versions = {path: (Path(path).stat().st_size, Path(path).stat().st_mtime_ns) for path in watched}
    env = dict(os.environ, MILKDROP_AUDIO_U8=str(pcm), MILKDROP_RAW_FRAMES="1", MILKDROP_REFERENCE_SEED="1")
    entries = []
    for index, root in enumerate(args.root):
        root = root.resolve()
        for file in sorted(root.rglob("*")):
            if not file.is_file() or file.suffix.lower() != ".milk":
                continue
            sha = digest(file)
            path = f"{index}-{root.name}/{file.relative_to(root).as_posix()}"
            entries.append({"path": path, "file": file, "sha256": sha,
                            "id": hashlib.sha256((path + "\0" + sha).encode()).hexdigest()})
    corpus = args.out / "corpus.json"
    public_entries = [{k: v for k, v in entry.items() if k != "file"} for entry in entries]
    if corpus.exists() and json.loads(corpus.read_text(encoding="utf-8")) != public_entries:
        parser.error("Corpus changed. Choose a new output folder.")
    json_write(corpus, public_entries)
    selected = entries[args.start: args.start + args.limit if args.limit else None]
    print(f"Corpus: {len(entries)} files, selected: {len(selected)}, engines: {', '.join(commands)}", flush=True)
    # Only a bounded number of pending captures, so the first results arrive before the full pack finishes.
    with concurrent.futures.ThreadPoolExecutor(max_workers=args.jobs) as pool:
        remaining = iter(selected)
        jobs = {pool.submit(compare, entry, config, args, env) for entry in itertools.islice(remaining, args.jobs)}
        while jobs:
            finished, jobs = concurrent.futures.wait(jobs, return_when=concurrent.futures.FIRST_COMPLETED)
            if any((Path(path).stat().st_size, Path(path).stat().st_mtime_ns) != version for path, version in versions.items()):
                raise RuntimeError("An adapter or texture changed during the run. Start a new comparison folder.")
            for job in finished:
                row = job.result()
                counts = {name: r["status"] for name, r in row["engines"].items()}
                print(f"{row['path']} {counts}", flush=True)
                entry = next(remaining, None)
                if entry is not None:
                    jobs.add(pool.submit(compare, entry, config, args, env))
    reports = [json.loads(p.read_text(encoding="utf-8")) for e in entries if (p := args.out / "presets" / e["id"] / "result.json").is_file()]
    complete = sum(all(status["status"] == "ok" for status in row["engines"].values()) for row in reports)
    json_write(args.out / "summary.json", {"total": len(entries), "reported": len(reports), "all_engines_ok": complete,
                                            "reports": [{"id": row["id"], "path": row["path"], "engines": row["engines"],
                                                         "review": row["review"]} for row in reports]})
    print(f"Completed {len(reports)}/{len(entries)} reports, {complete} with every engine successful", flush=True)


if __name__ == "__main__":
    main()
