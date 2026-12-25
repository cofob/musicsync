#!/usr/bin/env python3
"""Compiles the shaders of presets with MilkDrop's own compiler: Sources/MilkDropKit/Resources/OriginalShaders.bin.

MilkDrop 2 compiles its shaders with d3dx9_36.dll. The order of the operations in the result decides the last bits of a color,
and feedback makes them visible. The renderer translates this code instead of the text of the shader (OriginalCode.swift).

    scripts/original-shaders.py --compiler COMPILER FOLDER...

COMPILER runs on Windows as `COMPILER in.bin out.bin`. scripts/original-shaders.cs is its source.

The file: "MDOS", the number of texts, then for each text its key (8 bytes), and the offset and length of its code in words, sorted
by key. All numbers are little-endian. The code of a shader: the number of its uniforms, and for each one a word with its kind (2: numbers,
3: a sampler) and its first register, 16 bits each from the low end, a word with the length of its name in words and the number of its
registers, and the name. Then the instructions of Direct3D 9 without the version, the comments and the end.
"""
import argparse, re, struct, subprocess, sys, tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "Sources/MilkDropKit/Resources/OriginalShaders.bin"
PROFILES = {2: "ps_2_0", 3: "ps_2_a", 4: "ps_3_0"}
# As CShaderParams and CPlugin::LoadShaderFromMemory write them.
DEFINES = {
    "warp": b"#define rad _rad_ang.x\n#define ang _rad_ang.y\n#define uv _uv.xy\n#define uv_orig _uv.zw\n",
    "comp": b"#define rad _rad_ang.x\n#define ang _rad_ang.y\n#define uv _uv.xy\n#define uv_orig _uv.xy\n#define hue_shader _vDiffuse.xyz\n",
}


def parameters(stage):
    return b"void PS( float4 _vDiffuse : COLOR, " + (b"float4" if stage == "warp" else b"float2") \
        + b" _uv : TEXCOORD0, float2 _rad_ang : TEXCOORD1, out float4 _return_value : COLOR0 )\n"


def text(raw, stage):
    """The lines warp_1=, warp_2=, ... up to the first absent one, as PresetFile.parse joins them."""
    lines = {}
    for line in raw.replace(b"\r\n", b"\n").replace(b"\r", b"\n").split(b"\n"):
        m = re.match(rb"(?i)\s*" + stage.encode() + rb"_(\d+)\s*=(.*)$", line, re.S)
        if m:
            lines.setdefault(int(m[1]), m[2])
    out = []
    while len(out) + 1 in lines:
        out.append(lines[len(out) + 1])
    return out


def version(raw, stage):
    def value(key):
        m = re.search(rb"(?im)^" + key + rb"=(\d+)", raw)
        return int(m[1]) if m else None
    own = value(b"PSVERSION_" + stage.upper().encode())
    v = own if own is not None else value(b"PSVERSION")
    return 2 if v is None else v


def source(body, stage, include):
    b = re.sub(rb"/\*.*?\*/|//[^\n]*", b"", body, flags=re.S)
    i = b.find(b"shader_body")
    j, k = b.find(b"{", i), b.rfind(b"}")
    if i < 0 or j < 0 or k < j:
        return None
    return include + DEFINES[stage] + b[:i] + b" " * 11 + parameters(stage) + b[i + 11:j + 1] + b"    float3 ret = 0;\n" \
        + b[j + 1:k] + b"     _return_value = float4(ret.xyz, _vDiffuse.w);\n}\n"


def key(stage, version, body):
    """OriginalCode.key"""
    h = 0xcbf29ce484222325
    for byte in bytes([1 if stage == "comp" else 0, version]) + body.decode("utf-8", "replace").encode():
        h = (h ^ byte) * 0x100000001b3 & 0xffffffffffffffff
    return h


def pack(code):
    words = struct.unpack(f"<{len(code) // 4}I", code[:len(code) // 4 * 4])
    at = code.find(b"CTAB") + 4
    count, info = struct.unpack_from("<2I", code, at + 12)
    uniforms = []
    for n in range(count):
        name, kind, register, registers = struct.unpack_from("<I3H", code, at + info + 20 * n)
        uniforms.append((kind, register, registers, code[at + name:code.index(b"\0", at + name)]))
    out = [struct.pack("<I", len(uniforms))]
    for kind, register, registers, name in sorted(uniforms):
        name += b"\0" * (-len(name) % 4)
        out.append(struct.pack("<4H", kind, register, len(name) // 4, registers) + name)
    i = 1
    while words[i] != 0xffff:
        if words[i] & 0xffff == 0xfffe:
            i += 1 + (words[i] >> 16 & 0x7fff)
            continue
        n = 1 + (words[i] >> 24 & 15)
        out.append(struct.pack(f"<{n}I", *words[i:i + n]))
        i += n
    return b"".join(out)


def write(codes, out):
    """codes: key -> packed code"""
    offsets, blob, table = {}, [], []
    at = 0
    for k in sorted(codes):
        c = codes[k]
        if c not in offsets:
            offsets[c] = at
            blob.append(c)
            at += len(c) // 4
        table.append(struct.pack("<Q2I", k, offsets[c], len(c) // 4))
    out.write_bytes(b"MDOS" + struct.pack("<I", len(table)) + b"".join(table) + b"".join(blob))


def main():
    p = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument("folders", nargs="*", type=Path)
    p.add_argument("--compiler", type=Path)
    p.add_argument("--include", type=Path, default=ROOT / "build/parity-reference/milkdrop-data/data/include.fx", help="MilkDrop's include.fx")
    p.add_argument("--out", type=Path, default=OUT)
    a = p.parse_args()
    include = a.include.read_bytes().replace(b"\r\n", b"\n")
    jobs = {}
    for folder in a.folders:
        for path in sorted(folder.rglob("*.milk")):
            raw = path.read_bytes()
            for stage in ("warp", "comp"):
                lines, v = text(raw, stage), version(raw, stage)
                if not lines or v not in PROFILES:
                    continue
                own = b"\n".join(x.lstrip(b"`") for x in lines)
                code = source(b"\n".join(x[1:] if x[:1] == b"`" else x for x in lines), stage, include)
                if code:
                    jobs[key(stage, v, own)] = (PROFILES[v], code)
    print(len(jobs), "texts")
    codes, failed = {}, 0
    with tempfile.TemporaryDirectory(dir=a.compiler.parent) as folder:
        source_file, result = Path(folder) / "in.bin", Path(folder) / "out.bin"
        source_file.write_bytes(b"".join(struct.pack("<Q8sI", k, prof.encode(), len(c)) + c for k, (prof, c) in jobs.items()))
        subprocess.run([str(a.compiler), f"{Path(folder).name}\\in.bin", f"{Path(folder).name}\\out.bin"], cwd=a.compiler.parent, check=True)
        data, i = result.read_bytes(), 0
        while i < len(data):
            k, n = struct.unpack_from("<QI", data, i)
            if n:
                codes[k] = pack(data[i + 12:i + 12 + n])
            else:
                failed += 1
            i += 12 + n
    write(codes, a.out)
    print(f"{len(codes)} compiled, {failed} rejected, {a.out.stat().st_size} bytes")


if __name__ == "__main__":
    main()
