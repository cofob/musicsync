#!/usr/bin/env python3
"""Fault-isolated Butterchurn/WebGL capture. Requires Playwright Chromium."""
import base64
import gzip
from html.parser import HTMLParser
import json
import mimetypes
import os
from pathlib import Path
import re
import sys
import subprocess
import tempfile
import time
import uuid

class ResultHTML(HTMLParser):
    def __init__(self):
        super().__init__()
        self.active = False
        self.parts = []

    def handle_starttag(self, tag, attrs):
        if tag == "pre" and ("id", "capture-result") in attrs:
            self.active = True

    def handle_endtag(self, tag):
        if tag == "pre":
            self.active = False

    def handle_data(self, data):
        if self.active:
            self.parts.append(data)


def chrome_host(queue, page_uri):
    """Use a persistent Windows Chrome with an isolated profile and local CDP."""
    queue = Path(queue)
    if not (queue / "ready").is_file():
        raise RuntimeError("Windows Chrome capture host is not ready")
    stem = f"{time.time_ns()}-{uuid.uuid4().hex}"
    request = queue / (stem + ".request.json")
    response = queue / (stem + ".response.json")
    pending = request.with_suffix(".tmp")
    pending.write_text(json.dumps({"uri": page_uri}), encoding="utf-8")
    pending.replace(request)
    deadline = time.monotonic() + 85
    try:
        while not response.is_file():
            if not (queue / "ready").exists():
                raise RuntimeError("Windows Chrome capture host stopped")
            if time.monotonic() > deadline:
                raise RuntimeError("Windows Chrome capture host timed out")
            time.sleep(0.1)
        message = json.loads(response.read_bytes())
        if "error" in message:
            raise RuntimeError(message["error"])
        result = message["result"]
        if "exceptionDetails" in result:
            raise RuntimeError(result["exceptionDetails"]["text"])
        values = result["result"]["value"]
        if "error" in values:
            raise RuntimeError(values["error"])
        return values
    finally:
        request.unlink(missing_ok=True)
        response.unlink(missing_ok=True)


def chrome_cli(chrome, reference, milk, out, keep, images, clip):
    """Use a separate Chrome process for a Windows host accessed from WSL."""
    def uri(path):
        if chrome.lower().endswith(".exe"):
            windows = subprocess.check_output(["wslpath", "-w", str(path.resolve())], text=True).strip()
            return "file:" + windows.replace("\\", "/") if windows.startswith("\\\\") else "file:///" + windows.replace("\\", "/")
        return path.resolve().as_uri()

    text = reference.read_text(encoding="utf-8")
    for name in ("butterchurn.min.js", "milkdrop-preset-converter.min.js"):
        text = text.replace(f'src="{name}"', f'src="{uri(reference.parent / name)}"')
    payload = json.dumps([milk, keep, images, clip]).replace("<", "\\u003c")
    host = os.environ.get("MILKDROP_CHROME_HOST")
    text += f"""<pre id='capture-result'></pre><script>
(async () => {{
  const [milk, keep, captureImages, pcm] = {payload};
  try {{
    setReferenceSeed(1);
    setPCM(pcm);
    await setImages(captureImages);
    const pack = {json.dumps(bool(host))} && typeof CompressionStream === 'function';
    const result = await renderPreset(milk,256,192,Math.max(...keep),keep,pack ? 'binary' : true);
    if (pack && result[keep[0]]) {{
      const blob = new Blob(keep.map(f => result[f]));
      const stream = blob.stream().pipeThrough(new CompressionStream('gzip'));
      result.gzip = encodeBytes(new Uint8Array(await new Response(stream).arrayBuffer()));
      for (const f of keep) delete result[f];
    }}
    document.getElementById('capture-result').textContent = JSON.stringify(result);
  }} catch (e) {{ document.getElementById('capture-result').textContent = JSON.stringify({{error:String(e)}}); }}
}})();</script>"""
    if host:
        with tempfile.TemporaryDirectory(dir=out) as folder:
            page = Path(folder) / "capture.html"
            page.write_text(text, encoding="utf-8")
            return chrome_host(host, uri(page))
    profile_root = os.environ.get("MILKDROP_CHROME_PROFILE_ROOT", str(out))
    with tempfile.TemporaryDirectory(dir=out) as folder, tempfile.TemporaryDirectory(dir=profile_root, prefix="ms-capture-", ignore_cleanup_errors=True) as profile_dir:
        folder = Path(folder)
        page = folder / "capture.html"
        page.write_text(text, encoding="utf-8")
        profile = Path(profile_dir)
        profile_arg = subprocess.check_output(["wslpath", "-w", str(profile.resolve())], text=True).strip() if chrome.lower().endswith(".exe") else str(profile)
        angle = os.environ.get("MILKDROP_CHROME_ANGLE", "swiftshader")
        command = [chrome, "--headless", "--no-first-run", "--disable-background-networking", "--allow-file-access-from-files",
                   f"--use-angle={angle}", "--enable-unsafe-swiftshader", f"--user-data-dir={profile_arg}",
                   "--virtual-time-budget=20000", "--dump-dom", uri(page)]
        completed = subprocess.run(command, stdout=subprocess.PIPE, stderr=subprocess.PIPE, timeout=85, check=True)
        result = ResultHTML()
        result.feed(completed.stdout.decode("utf-8", errors="replace"))
        if not result.parts:
            raise RuntimeError("Chrome returned no completed capture: " + completed.stderr.decode(errors="replace")[-1000:])
        values = json.loads("".join(result.parts))
        if "error" in values:
            raise RuntimeError(values["error"])
        return values


def main():
    if len(sys.argv) < 4:
        raise SystemExit("Usage: butterchurn-render.py preset outdir frame,frame,... [textures...]")
    file, out = map(Path, sys.argv[1:3])
    keep = sorted(set(map(int, sys.argv[3].split(","))))
    if not keep or keep[0] < 1 or keep[-1] > 1024:
        raise ValueError("Invalid frame list")
    # The converter loses operators unless they are in parentheses. ButterchurnTextTests writes such files.
    if folder := os.environ.get("MILKDROP_BUTTERCHURN_TEXT"):
        name = 0xCBF29CE484222325  # FNV-1a of the file
        for byte in file.read_bytes():
            name = (name ^ byte) * 0x100000001B3 & 0xFFFFFFFFFFFFFFFF
        file = Path(folder) / f"{name:016x}.milk"
    milk = file.read_text(encoding="utf-8", errors="replace")
    # Upload only textures referenced by the preset. The converter may retain
    # the sampler prefix, and missing/random textures use clouds2.
    names = {name.lower() for name in re.findall(r"\bsampler_([a-z0-9_]+)", milk, re.IGNORECASE)}
    names.update(name[3:] for name in list(names) if re.match(r"^[fp][wc]_", name))
    if names: names.add("clouds2")
    images = {}
    for folder in map(Path, sys.argv[4:]):
        for path in sorted(folder.iterdir()):
            if path.stem.lower() not in names or path.suffix.lower() not in (".png", ".jpg", ".jpeg", ".bmp"):
                continue
            images[path.stem.lower()] = "data:" + mimetypes.guess_type(path)[0] + ";base64," + base64.b64encode(path.read_bytes()).decode()
    reference = Path(__file__).resolve().parents[1] / "Tests/MilkDropParityTests/Reference/reference.html"
    out.mkdir(parents=True, exist_ok=True)
    clip_path = os.environ.get("MILKDROP_AUDIO_U8")
    clip = base64.b64encode(Path(clip_path).read_bytes()).decode() if clip_path else None
    chrome = os.environ.get("MILKDROP_CHROME_CLI")
    if chrome:
        values = chrome_cli(chrome, reference, milk, out, keep, images, clip)
    else:
        from playwright.sync_api import sync_playwright
        with sync_playwright() as playwright:
            launch = {"args": ["--use-angle=swiftshader", "--enable-unsafe-swiftshader", "--allow-file-access-from-files"]}
            if os.environ.get("MILKDROP_CHROMIUM"):
                launch["executable_path"] = os.environ["MILKDROP_CHROMIUM"]
            browser = playwright.chromium.launch(**launch)
            page = browser.new_page()
            page.goto(reference.as_uri())
            page.evaluate("setReferenceSeed(1)")
            page.evaluate("urls => setImages(urls)", images)
            if clip:
                page.evaluate("data => setPCM(data)", clip)
            values = page.evaluate("([milk, keep]) => renderPreset(milk, 256, 192, Math.max(...keep), keep, true)",
                                   [milk, keep])
            print("Butterchurn", browser.version)
            browser.close()
    notes = values.get("notes", "")
    if notes:
        (out / "notes.json").write_text(json.dumps({"warnings": notes.splitlines()}, indent=2))
    for warning in notes.splitlines():
        if warning.startswith("butterchurn cannot link"):
            raise RuntimeError(warning)
    size = 256 * 192 * 4
    packed = None
    if "gzip" in values:
        packed = gzip.decompress(base64.b64decode(values["gzip"], validate=True))
        if len(packed) != size * len(keep):
            raise ValueError("Invalid WebGL capture size")
    for i, f in enumerate(keep):
        pixels = packed[i * size:(i + 1) * size] if packed is not None else base64.b64decode(values[str(f)])
        if len(pixels) != size:
            raise ValueError("Invalid WebGL frame")
        (out / f"{f}.rgba").write_bytes(pixels)


if __name__ == "__main__":
    main()
