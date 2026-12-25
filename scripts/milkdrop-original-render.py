#!/usr/bin/env python3
"""Run the separately built original MilkDrop 2.25c Win32 capture host.

Set MILKDROP_ORIGINAL_EXE and MILKDROP_ORIGINAL_DATA to the prepared executable
and FX directory. MILKDROP_ORIGINAL_WORK is a Windows-local temporary folder
(accessible from WSL). Each invocation gets its own configuration and preset.
"""
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile


def stage_file(source, dest):
    try:
        os.link(source, dest)
    except OSError:
        shutil.copyfile(source, dest)


def winpath(path):
    if os.name == "nt":
        return str(path.resolve())
    return subprocess.check_output(["wslpath", "-w", str(path.resolve())], text=True).strip()


def main():
    if len(sys.argv) < 4:
        raise SystemExit("Usage: milkdrop-original-render.py preset outdir frames [texture directories...]")
    file = Path(sys.argv[1]).resolve()
    out = Path(sys.argv[2]).resolve()
    exe = Path(os.environ["MILKDROP_ORIGINAL_EXE"])
    data = Path(os.environ["MILKDROP_ORIGINAL_DATA"])
    out.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=os.environ.get("MILKDROP_ORIGINAL_WORK"), prefix="ms-md2-") as temp:
        base = Path(temp)
        assets = base / "Milkdrop2"
        (assets / "presets").mkdir(parents=True)
        (assets / "data").mkdir()
        (assets / "textures").mkdir()
        runner = base / "milkdrop-render.exe"
        stage_file(exe, runner)
        for path in data.iterdir():
            if path.is_file(): stage_file(path, assets / "data" / path.name)
        for directory in map(Path, sys.argv[4:]):
            for path in directory.iterdir():
                if path.suffix.lower() not in (".png", ".jpg", ".jpeg", ".bmp", ".dds", ".tga"):
                    continue
                dest = assets / "textures" / path.name
                if dest.exists(): dest.unlink()
                stage_file(path, dest)
        preset = assets / "presets" / file.name
        stage_file(file, preset)
        (base / "milk2.ini").write_text("""[settings]
version=200
subversion=5
skin=0
start_fullscreen=0
start_desktop=0
minimize_winamp=0
max_fps_w=0
nTexSize=-1
nMeshSize=48
bShowPressF1ForHelp=0
bSongTitleAnims=0
""")
        env = dict(os.environ)
        if os.name != "nt":
            env["WSLENV"] = env.get("WSLENV", "") + ":MILKDROP_AUDIO_U8/p:MILKDROP_BENCH:MILKDROP_SIZE"
        result = subprocess.run([str(runner), winpath(preset), winpath(out), sys.argv[3]], env=env, timeout=60)
        return result.returncode


if __name__ == "__main__":
    raise SystemExit(main())
