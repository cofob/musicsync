#!/usr/bin/env python3
"""Generate a reviewable HTML index from an incremental comparison directory."""
from html import escape
import json
import re
from pathlib import Path
import sys


def observations(folder, row):
    """Describe evidence available now. Leave the root cause for review."""
    messages = []
    for engine, result in row["engines"].items():
        if result["status"] in ("failed", "warning"):
            notes = folder / engine / "notes.json"
            log = folder / engine / "log.txt"
            if notes.is_file():
                warnings = json.loads(notes.read_text(encoding="utf-8"))["warnings"]
                messages.extend(f"{engine} — {warning}" for warning in warnings)
            elif log.is_file():
                text = log.read_text(encoding="utf-8", errors="replace").strip()
                if "GetDeviceCaps" in text:
                    messages.append(f"{engine} could not initialize the display adapter. Retry capture.")
                elif result.get("repeat_verified") is False:
                    messages.append(f"{engine} failed repeated-frame verification.")
                elif text.startswith("Could not compile"):
                    messages.append(f"{engine} — {text.splitlines()[0][:220]}.")
                elif "Parse error at line" in text:
                    error = re.search(r"Parse error at line [0-9]+, column [0-9]+", text)
                    messages.append(f"{engine} — {error.group() if error else 'Preset parse error'}.")
                else:
                    messages.append(f"{engine} capture failed. See the adapter log.")
        if result.get("repeat_verified"):
            messages.append(f"{engine} reproduced all {len(result['frame_sha256'])} captured frames.")
    if "video_error" in row:
        messages.append("WebM encoding failed.")
    peak = max(((metric["block_mae"], pair, frame) for pair, series in row["differences"].items()
                for frame, metric in series.items()), default=None)
    if peak:
        score, pair, frame = peak
        messages.append(f"The largest block difference is {score:.2f} on frame {frame} for {pair}.")
    return messages


root = Path(sys.argv[1])
corpus = json.loads((root / "corpus.json").read_text(encoding="utf-8"))
rows = []
for entry in corpus:
    folder = root / "presets" / entry["id"]
    report = folder / "result.json"
    if report.is_file():
        data = json.loads(report.read_text(encoding="utf-8"))
        review = folder / "review.json"
        data["review_details"] = json.loads(review.read_text(encoding="utf-8")) if review.is_file() else {}
        data["observations"] = observations(folder, data)
        rows.append(data)


def worst(row):
    return max((metric["block_mae"] for series in row["differences"].values() for metric in series.values()), default=0)


rows.sort(key=worst, reverse=True)
report = root / "observations.jsonl"
with report.with_suffix(".tmp").open("w", encoding="utf-8") as stream:
    for row in rows:
        record = {key: row[key] for key in ("id", "path", "sha256", "observations", "review_details")}
        record["video"] = f'presets/{row["id"]}/{row["video"]}' if row.get("video") else None
        stream.write(json.dumps(record, ensure_ascii=False) + "\n")
report.with_suffix(".tmp").replace(report)
index = root / "index.html"
with index.with_suffix(".tmp").open("w", encoding="utf-8") as out:
    out.write("""<!doctype html><meta charset="utf-8"><title>MilkDrop corpus comparisons</title>
<style>body{font:15px system-ui;margin:2rem;color:#222}table{border-collapse:collapse;width:100%}td,th{padding:.6rem;vertical-align:top;text-align:left;border-bottom:1px solid #ccc}th{position:sticky;top:0;background:#eee}a{color:#1454a0}.ok{color:#156023}.failed{color:#9e2929}.warning{color:#925600}.unavailable{color:#707070}summary{cursor:pointer}input{font:inherit;padding:.45rem;width:30rem;max-width:95%}</style>
<h1>MilkDrop corpus comparisons</h1>""")
    out.write(f"<p>{len(rows):,} of {len(corpus):,} preset files have a report. Scores are RGB mean absolute differences after 4×4 block averaging (0–255). Classification requires reviewed evidence.</p>")
    out.write(f'<p>{sum(bool(r.get("video")) for r in rows):,} WebM clips · <a href="observations.jsonl">Descriptions (JSONL)</a></p>')
    out.write('<input id="filter" placeholder="Filter by preset, engine or review">')
    out.write('<table><thead><tr><th>Preset</th><th>Engine results</th><th>Largest differences</th><th>Review</th><th>Media</th></tr></thead><tbody id="rows">')
    for row in rows:
        folder = "presets/" + row["id"]
        statuses = []
        for name, result in row["engines"].items():
            status = escape(result["status"])
            log = f'{folder}/{escape(name)}/log.txt'
            label = f'<a href="{log}">{escape(name)}</a>' if (root / log).exists() else escape(name)
            statuses.append(f'<span>{label} <span class="{status}">{status}</span></span>')
        pairs = sorted(((max(v["block_mae"] for v in series.values()), pair) for pair, series in row["differences"].items()), reverse=True)
        details = "<br>".join(f"{escape(pair)} {score:.2f}" for score, pair in pairs)
        review = row["review_details"]
        lines = [review.get("classification", "Pending review"), review.get("description"), *row["observations"]]
        desc = "<br>".join(escape(line) for line in lines if line)
        if review:
            desc += f'<br><a href="{folder}/review.json">Review evidence</a>'
        media = [f'<a href="{folder}/comparison.png">Frame</a>', f'<a href="{folder}/result.json">JSON</a>']
        if row.get("video"): media.insert(0, f'<a href="{folder}/comparison.webm">WebM</a>')
        out.write(f'<tr><td>{escape(row["path"])}</td><td>{"<br>".join(statuses)}</td><td>{details}</td><td>{desc}</td><td>{" · ".join(media)}</td></tr>\n')
    out.write("""</tbody></table><script>
const search = document.getElementById('filter');
const entries = Array.from(document.querySelectorAll('#rows tr'), row =>
  [row, Array.from(row.querySelectorAll('td,td>span'), cell => cell.textContent).join(' ').toLowerCase()]);
search.oninput = () => {
  const query = search.value.toLowerCase();
  for (const [row, text] of entries) row.hidden = !text.includes(query);
};
</script>""")
index.with_suffix(".tmp").replace(index)
print(index)
