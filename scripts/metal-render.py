#!/usr/bin/env python3
"""Capture with the prebuilt macOS MilkDropParityTests Metal adapter."""
import json
import os
import subprocess
import sys

if len(sys.argv) < 4:
    raise SystemExit("Usage: metal-render.py preset outdir frame,frame,... [textures...]")
file, out, frames, *textures = sys.argv[1:]
env = dict(os.environ, MILKDROP_CAPTURE_PRESET=file, MILKDROP_CAPTURE_OUT=out,
           MILKDROP_CAPTURE_FRAMES=frames, MILKDROP_CAPTURE_TEXTURES=json.dumps(textures))
raise SystemExit(subprocess.run(["swift", "test", "-c", "release", "--skip-build", "--filter", "CorpusMetalCaptureTests"], env=env).returncode)
