#!/usr/bin/env python3
"""Make a web site from a folder of compare-renderers.py: an overview, a list, and a page with a video and a description for each preset.

  renderer-site.py DATA OUT --root PRESETS [--root …] --design FOLDER --esbuild FILE [--broken BrokenPresets.json]

The roots are those of the comparison, in the same order. FOLDER is the installed package @cofob2/design-system-css.
Needs Pillow. The site is static, in English and Russian, and opens also without a server.
"""
import argparse
import collections
import concurrent.futures
import hashlib
import json
import os
from html import escape as h
from pathlib import Path
import re
import shutil
import subprocess
from urllib.parse import quote, urlencode

from PIL import Image, ImageStat

SIZE = (256, 192)
ORIGINAL = "milkdrop-original"
ENGINES = {ORIGINAL: ("MilkDrop 2.25c", "MilkDrop 2.25c"), "d3d": ("MusicSync, Direct3D 11", "MusicSync, Direct3D 11"),
           "gles": ("MusicSync, OpenGL ES", "MusicSync, OpenGL ES"), "projectm": ("projectM 4.1.8", "projectM 4.1.8"),
           "butterchurn": ("Butterchurn 2.6.7", "Butterchurn 2.6.7")}
OURS = ("d3d", "gles")
OTHERS = ("projectm", "butterchurn")
LANGUAGES = ("en", "ru")
VISUALIZER = "https://visualizer.cfb.wtf/"  # draws one preset in the browser: ?hash=<SHA-256 of the file>&pack=<collection>&name=<preset>&url=<the .milk file>
SITE = "https://milkdrop.cfb.wtf/"  # where these pages are


# ---------------------------------------------------------------------------- the preset file

FIXED = {"gamma": "fGammaAdj", "echo_zoom": "fVideoEchoZoom", "echo_alpha": "fVideoEchoAlpha", "echo_orient": "nVideoEchoOrientation",
         "brighten": "bBrighten", "darken": "bDarken", "solarize": "bSolarize", "invert": "bInvert"}
WAVE = ("wave_mode", "wave_usedots", "wave_thick", "wave_additive")
BUILT_IN = set("""zoom zoomexp rot warp cx cy dx dy sx sy time fps frame progress decay gamma echo_zoom echo_alpha echo_orient wave_mode wave_a wave_r wave_g wave_b wave_x wave_y
wave_mystery wave_usedots wave_thick wave_additive wave_brighten darken_center wrap invert brighten darken solarize ob_size ob_r ob_g ob_b ob_a ib_size ib_r ib_g ib_b ib_a mv_x mv_y mv_dx mv_dy
mv_l mv_r mv_g mv_b mv_a monitor blur1_min blur2_min blur3_min blur1_max blur2_max blur3_max blur1_edge_darken""".split()) | {f"q{i}" for i in range(1, 33)}
AUDIO = r"\b(?:bass|mid|treb)(?:_att)?\b"
OWN_SAMPLERS = re.compile(r"(?:(?:fw|fc|pw|pc)_)?(?:main|blur[123]|noise_\w+|noisevol_\w+)$", re.I)


def assigned(code, name):
    return re.search(r"\b" + name + r"\s*[-+*/%|&]?=(?!=)", code, re.I) is not None


def samplers(shader):
    """Names after `sampler_` that the code reads. A macro can stand for one, and a declaration alone reads nothing."""
    macros = dict(re.findall(r"^[ \t]*#[ \t]*define[ \t]+(\w+)[ \t]+(\w+)[ \t]*\r?$", shader, re.M))
    code = re.sub(r"^[ \t]*#[^\n]*", "", shader, flags=re.M)
    code = re.sub(r"\b(?:uniform\s+)?sampler(?:[123]D|CUBE)?\s+\w+(?:\s*,\s*\w+)*\s*;", "", code)
    found = set()
    for word in set(re.findall(r"\w+", code)):
        for _ in range(8):
            word = macros.get(word, word)
        if word.startswith("sampler_") and word != "sampler_state":
            found.add(word[len("sampler_"):])
    return found


def read_preset(path):
    """Facts from the text of a preset. The site says nothing about it that is not here or in the results."""
    values, blocks = {}, collections.defaultdict(list)
    for line in path.read_bytes().decode("latin-1").splitlines():
        key, found, value = line.partition("=")
        if not found:
            continue
        key = key.strip().lower()
        block = re.fullmatch(r"(per_frame_init_|per_frame_|per_pixel_|warp_|comp_|(?:wave|shape)_\d_(?:init|per_frame|per_point))(\d+)", key)
        if block:
            blocks[block[1].rstrip("_")].append((int(block[2]), value.lstrip("`")))
        else:
            values.setdefault(key, value.strip())
    code = {name: "\n".join(text for _, text in sorted(lines, key=lambda x: x[0])) for name, lines in blocks.items()}

    def number(key, default=0.0):
        try:
            return float(values.get(key.lower(), default))
        except ValueError:
            return default

    version = int(number("MILKDROP_PRESET_VERSION", 100))
    models = (0, 0) if version < 200 else (int(number("PSVERSION", 2)),) * 2 if version == 200 else (
        int(number("PSVERSION_WARP", 2)), int(number("PSVERSION_COMP", 2)))
    bare = lambda text: re.sub(r"//[^\n]*|/\*.*?\*/", "", text, flags=re.S)
    warp, comp = (bare(code.get(name, "")) if model >= 2 else "" for name, model in zip(("warp", "comp"), models))
    shaders = warp + "\n" + comp
    eel = "\n".join(bare(text) for name, text in code.items() if name not in ("warp", "comp"))
    frame = bare(code.get("per_frame", ""))
    waves = [i for i in range(4) if number(f"wavecode_{i}_enabled")]
    shapes = [i for i in range(4) if number(f"shapecode_{i}_enabled")]
    images = sorted({re.sub(r"^(?:fw|fc|pw|pc)_", "", name, flags=re.I) for name in samplers(warp) | samplers(comp) if not OWN_SAMPLERS.match(name)}, key=str.lower)
    has_mv = number("nMotionVectorsX") * number("nMotionVectorsY") > 0 and (number("mv_a") > 0 or assigned(frame, "mv_a"))
    fixed_changed = [name for name in FIXED if assigned(frame, name)]
    return {
        "shader2": max(models) >= 2, "model": max(models) if max(models) >= 2 else 0, "warp": bool(warp.strip()), "comp": bool(comp.strip()),
        "comp_missing": models[1] >= 2 and not comp.strip(), "warp_missing": models[0] >= 2 and not warp.strip(),
        "frame_lines": len(code.get("per_frame", "").splitlines()), "pixel": bool(bare(code.get("per_pixel", "")).strip()),
        "waves": len(waves), "shapes": len(shapes), "copies": max((int(number(f"shapecode_{i}_num_inst", 1)) for i in shapes), default=0),
        "textured": any(number(f"shapecode_{i}_textured") for i in shapes),
        "blur": bool(re.search(r"\bGetBlur[123]\b|\bsampler_blur[123]\b", shaders)),
        "images": [name for name in images if not re.fullmatch(r"rand\d\d.*", name, re.I)],
        "random_images": any(re.fullmatch(r"rand\d\d.*", name, re.I) for name in images),
        "random": bool(re.search(r"\brand\s*\(", eel, re.I)), "random_shader": bool(re.search(r"\brand_(?:preset|frame)\b", shaders)),
        "audio": bool(re.search(AUDIO, eel + shaders, re.I)),
        "echo": models[1] < 2 and number("fVideoEchoAlpha") > .001,
        "vectors": has_mv, "vectors_off": "bmotionvectorson" in values and not number("bMotionVectorsOn") and "mv_a" not in values,
        "fixed_changed": fixed_changed if models[1] < 2 else [], "hue": models[1] < 2 and number("fShader") < .99,
        "wave_changed": [name for name in WAVE if assigned(frame, name)],
        "wave_volume": bool(number("bModWaveAlphaByVolume")), "wave_mode": int(number("nWaveMode")),
        "polar": bool(re.search(r"\b(?:rad|ang)\b", warp)), "sampler_state": "sampler_state" in shaders,
        "bright": models[1] < 2 and any(number(FIXED[n]) or n in fixed_changed for n in ("brighten", "solarize")),
        "counter": any(name.lower() not in BUILT_IN and re.search(r"\b" + name + r"\b", value, re.I) for name, value in re.findall(r"\b([a-z_]\w*)\s*=(?!=)([^;]*)", frame, re.I)),
        "clamp": not number("bTexWrap", 1) and bool(re.search(r"\bGetPixel\b|\bsampler_main\b", warp)), "pixel_angle": bool(re.search(r"\bang\b", bare(code.get("per_pixel", "")), re.I)),
        "volume": bool(re.search(r"\bvol(?:_att)?\b", shaders)), "wave": number("fWaveAlpha") > .001 or assigned(frame, "wave_a"), "decay": not warp.strip() and (number("fDecay", .98) < 1 or assigned(frame, "decay")),
        "rotation": bool(re.search(r"\brot_(?:s|d|f|vf|uf|rand)\d\b|\bprogress\b", shaders)),
    }


# ---------------------------------------------------------------------------- the texts

def plural(n, one, few, many):
    return one if n % 10 == 1 and n % 100 != 11 else few if 2 <= n % 10 <= 4 and not 12 <= n % 100 <= 14 else many


def number(value, lang, digits=0):
    text = f"{value:,.{digits}f}"
    return text if lang == "en" else text.replace(",", "\u00a0").replace(".", ",")


def listing(items, lang):
    items = list(items)
    return items[0] if len(items) == 1 else ", ".join(items[:-1]) + (" and " if lang == "en" else " и ") + items[-1]


def facts(p, category, lang):
    """What the preset consists of, as sentences."""
    en, out = lang == "en", []
    if not p["shader2"]:
        out.append("This preset is from the time of MilkDrop 1 and has no shaders." if en else "Пресет времён MilkDrop 1, без шейдеров.")
    else:
        own = [n for n, has in ((("warp" if en else "искажения"), p["warp"]), (("composite" if en else "вывода"), p["comp"])) if has]
        if len(own) == 2:
            out.append(f"This preset has its own warp and composite shaders for shader model {p['model']}." if en
                       else f"У пресета свои шейдеры искажения и вывода, модель {p['model']}.")
        elif own:
            out.append(f"This preset has its own {own[0]} shader for shader model {p['model']}." if en else f"У пресета свой шейдер {own[0]}, модель {p['model']}.")
        else:
            out.append("This preset asks for shaders but has none of its own." if en else "Пресет просит шейдеры, но своих у него нет.")
    if p["pixel"]:
        out.append("Its code calculates the motion for each point of the mesh." if en else "Код считает движение для каждой точки сетки.")
    elif not p["frame_lines"]:
        out.append("It has no code for each frame." if en else "Кода для каждого кадра нет.")
    figures = []
    if p["waves"]:
        figures.append(f"{p['waves']} custom wave{'s' * (p['waves'] > 1)}" if en else f"{p['waves']} {plural(p['waves'], 'собственную волну', 'собственные волны', 'собственных волн')}")
    if p["shapes"]:
        figures.append(f"{p['shapes']} custom shape{'s' * (p['shapes'] > 1)}" if en else f"{p['shapes']} {plural(p['shapes'], 'собственную фигуру', 'собственные фигуры', 'собственных фигур')}")
    if figures:
        text = ("It draws " if en else "Рисует ") + listing(figures, lang)
        if p["copies"] > 1:
            text += f", one of them up to {number(p['copies'], lang)} times" if en else f", одну из фигур до {number(p['copies'], lang)} раз"
        out.append(text + ".")
    if p["textured"]:
        out.append("A shape shows the previous frame." if en else "На фигуре виден предыдущий кадр.")
    if p["blur"]:
        out.append("The shaders read the blurred frame." if en else "Шейдеры читают размытый кадр.")
    if p["images"]:
        out.append((f"The shaders ask for the image{'s' * (len(p['images']) > 1)} " if en else f"Шейдерам {plural(len(p['images']), 'нужна картинка', 'нужны картинки', 'нужны картинки')} ")
                   + listing(p["images"], lang) + ".")
    if p["random_images"]:
        out.append("One of its images is chosen at random." if en else "Одна из картинок выбирается случайно.")
    if p["echo"]:
        out.append("Video echo is on." if en else "Включено видеоэхо.")
    if p["random"] or p["random_shader"]:
        out.append("It uses random numbers." if en else "Использует случайные числа.")
    return " ".join(out)


HUES = (("red", "красный"), ("orange", "оранжевый"), ("yellow", "жёлтый"), ("green", "зелёный"), ("green", "зелёный"), ("green", "зелёный"),
        ("cyan", "голубой"), ("blue", "синий"), ("blue", "синий"), ("violet", "фиолетовый"), ("magenta", "пурпурный"), ("red", "красный"))


def look(image):
    """Brightness (0–255), share of black pixels, the leading hue or None, and how much of the colour it has."""
    small = image.resize((64, 48), Image.Resampling.BOX)
    brightness = sum(ImageStat.Stat(small.convert("L")).mean)
    weights, colour, black = collections.Counter(), 0.0, 0
    pixels = small.convert("HSV").tobytes()
    for i in range(0, len(pixels), 3):
        hue, saturation, value = pixels[i:i + 3]
        black += value < 24
        weight = saturation * value / 65025
        colour += weight
        weights[HUES[int(hue / 256 * 12 + .5) % 12][0]] += weight
    total = len(pixels) // 3
    name, amount = weights.most_common(1)[0]
    return {"brightness": brightness, "black": black / total, "hue": name if colour / total > .06 else None, "share": amount / colour if colour else 0}


def look_text(v, lang):
    en = lang == "en"
    if v["black"] > .995:
        return "The last frame is black." if en else "Последний кадр чёрный."
    bright = v["brightness"]
    tone = ("dark", "тёмный") if bright < 50 else ("bright", "светлый") if bright > 150 else ("of medium brightness", "средней яркости")
    if v["hue"] is None:
        colour = ("almost without colour", "почти без цвета")
    elif v["share"] > .5:
        russian = next(r for e, r in HUES if e == v["hue"])
        colour = (f"mostly {v['hue']}", f"преобладает {russian}")
    else:
        colour = ("with several colours", "с несколькими цветами")
    return f"The last frame of the original is {tone[0]}, {colour[0]}." if en else f"Последний кадр оригинала {tone[1]}, {colour[1]}."


def reasons(engine, p, lang):
    """Known differences of the engine that concern something this preset has. From Renderer/COMPATIBILITY.md."""
    en, out = lang == "en", []
    add = lambda condition, e, r: out.append(e if en else r) if condition else None
    if engine == "projectm":
        changed = ", ".join(p["fixed_changed"])
        add(p["fixed_changed"], f"The code changes {changed} during the preset. projectM keeps the value from the file.", f"Код меняет {changed} по ходу пресета, а projectM оставляет значение из файла.")
        add(p["hue"], "projectM always tints the picture with moving colours at full strength.", "projectM всегда подкрашивает картинку переливами в полную силу.")
        changed = ", ".join(p["wave_changed"])
        add(p["wave_changed"], f"The code changes {changed}. projectM draws the wave with the value from the file.", f"Код меняет {changed}, а projectM рисует волну по значению из файла.")
        add(p["comp_missing"], "The composite shader is missing. projectM then draws a plain copy, without gamma and echo.", "Шейдера вывода нет. projectM в этом случае рисует простую копию, без гаммы и эха.")
        add(p["sampler_state"], "projectM cannot read sampler_state in a shader and draws its plain shader.", "projectM не умеет читать sampler_state в шейдере и рисует простой шейдер.")
        add(p["comp"], "projectM reads the frame between four pixels in the composite shader, so the picture is softer and half a pixel off.", "В шейдере вывода projectM берёт точку между четырьмя пикселями, поэтому картинка мягче и сдвинута на полпикселя.")
        add(p["decay"], "projectM fades the trails with exact numbers. MilkDrop rounds the factor to 8 bits.", "projectM гасит следы точным числом, а MilkDrop округляет множитель до 8 бит.")
        add(p["clamp"], "The file switches the repeat at the edges off. projectM does so in the warp shader too, but MilkDrop always repeats there.", "Файл выключает повтор картинки за краем. projectM слушается и в шейдере искажения, а MilkDrop там повторяет всегда.")
        add(p["missing"], f"An image is missing ({', '.join(p['missing'])}). Each engine draws something else in its place.", f"Не хватает картинки ({', '.join(p['missing'])}). Каждый движок рисует вместо неё своё.")
        add(p["waves"], "The custom waves of projectM show another part of the sound.", "Собственные волны пресета у projectM показывают другой кусок звука.")
        add(p["volume"], "The volume in the shaders is the mean of three bands. In MilkDrop it is a third of the treble.", "Громкость в шейдерах projectM считает по трём полосам, а в MilkDrop это треть верхних частот.")
        add(p["wave_volume"], "With a wave that follows the volume, projectM loses a brightness factor.", "У волны, которая зависит от громкости, projectM теряет множитель яркости.")
        add(p["audio"], "projectM calculates bass, mid and treble from another part of the sound.", "projectM считает низкие, средние и высокие частоты по-другому обработанному звуку.")
        add(p["random"] or p["random_shader"] or p["random_images"], "projectM has its own random numbers.", "У projectM свои случайные числа.")
    else:
        add(p["blur"], "Butterchurn blurs the new frame before waves and shapes are on it. MilkDrop blurs the previous complete frame.", "Butterchurn размывает новый кадр, на котором ещё нет волн и фигур, а MilkDrop размывает прошлый готовый кадр.")
        add(p["vectors_off"], "The file switches motion vectors off in the old way. Butterchurn ignores this and draws them.", "Файл выключает векторы движения старым способом. Butterchurn этого не замечает и рисует их.")
        add(p["vectors"], "Butterchurn makes long motion vectors one pixel wide.", "Длинные векторы движения у Butterchurn всегда шириной в один пиксель.")
        add(p["polar"], "The warp shader reads the distance or the angle from the centre. Butterchurn gives it other values.", "Шейдер искажения читает расстояние или угол от центра, а Butterchurn передаёт туда другие значения.")
        add(p["bright"], "Butterchurn has other formulas for brighten and solarize.", "У Butterchurn другие формулы для brighten и solarize.")
        add(p["decay"], "Butterchurn fades the trails with exact numbers. MilkDrop rounds the factor to 8 bits.", "Butterchurn гасит следы точным числом, а MilkDrop округляет множитель до 8 бит.")
        add(p["clamp"], "The file switches the repeat at the edges off. Butterchurn does so in the shaders too, but MilkDrop always repeats there.", "Файл выключает повтор картинки за краем. Butterchurn слушается и в шейдерах, а MilkDrop там повторяет всегда.")
        add(p["missing"], f"An image is missing ({', '.join(p['missing'])}). Each engine draws something else in its place.", f"Не хватает картинки ({', '.join(p['missing'])}). Каждый движок рисует вместо неё своё.")
        add(p["pixel_angle"], "The angle in the code of the mesh goes from 0 to 2π. In MilkDrop it goes from −π to π.", "Угол в коде сетки идёт от 0 до 2π, а в MilkDrop от −π до π.")
        add(p["counter"], "The code for each frame runs once more at the start, so counters are one step ahead.", "Код кадра при загрузке выполняется лишний раз, поэтому счётчики на шаг впереди.")
        add(p["copies"] > 1, "The copies of a shape pass their variables to the next copy. MilkDrop starts each copy again.", "Копии фигуры передают переменные следующей копии, а MilkDrop каждую начинает заново.")
        add(p["wave"] or p["waves"], "The waves have 512 points from another part of the sound, and Butterchurn does not align them to the last frame.", "Волны строятся по 512 точкам из другого куска звука, и Butterchurn не подгоняет их к прошлому кадру.")
        add(p["volume"], "The volume in the shaders is the mean of three bands. In MilkDrop it is a third of the treble.", "Громкость в шейдерах Butterchurn считает по трём полосам, а в MilkDrop это треть верхних частот.")
        add(p["rotation"], "The rotation matrices and the progress value do not exist in Butterchurn.", "Матриц вращения и значения progress в Butterchurn нет.")
        add(p["random_images"], "Butterchurn has no random images.", "Случайных картинок в Butterchurn нет.")
        add(p["audio"], "Butterchurn calculates bass, mid and treble from 1,024 samples of 8 bits with other bands.", "Butterchurn считает низкие, средние и высокие частоты по 1024 отсчётам в 8 бит и с другими границами.")
        add(p["random"] or p["random_shader"], "Butterchurn has its own random numbers.", "У Butterchurn свои случайные числа.")
    return out


FAILURES = (
    (r"Parse error at line", "Its converter cannot read the code of the preset.", "Его конвертер не смог прочитать код пресета."),
    (r"Could not compile .{0,40}code", "It refuses the code of the preset.", "Код пресета движок не принял."),
    (r"parsing' undeclared|Failed to parse|syntax error", "Its converter cannot read a shader of the preset.", "Его конвертер не смог прочитать шейдер пресета."),
    (r"Repeated capture differs", "Two runs gave different pictures.", "Два запуска дали разные картинки."),
    (r"timed out|Timeout", "It did not finish in time.", "Движок не уложился во время."),
    (r"ERROR: \d+:\d+|[Ss]hader|GLSL|link", "WebGL refuses the shader that its converter made.", "WebGL не принял шейдер, который сделал конвертер."),
    (r"Unexpected identifier|SyntaxError|is not defined|Unexpected token", "Its converter made broken code.", "Конвертер сделал нерабочий код."),
)


def failure(engine, log, detail, lang):
    text = f"{detail}\n{log}"
    for pattern, e, r in FAILURES:
        if re.search(pattern, text):
            return e if lang == "en" else r
    return "It gave no picture." if lang == "en" else "Движок не дал картинки."


BROKEN = {"image": ("An image that the preset needs is missing from the collection.", "Картинки, которая нужна пресету, в наборе нет."),
          "blank": ("The picture stays one colour.", "Картинка всё время одного цвета."),
          "code": ("A part of the code is damaged.", "Часть кода повреждена."),
          "shader": ("A shader is missing or MilkDrop refuses it.", "Шейдера нет, или MilkDrop его не принимает.")}


def verdict(row, engine, lang):
    """One sentence about how close an engine is to the original."""
    en, r = lang == "en", row["results"][engine]
    name = ENGINES[engine][LANGUAGES.index(lang)]
    if not r["drawn"]:
        return f"{name} does not draw this preset." if en else f"{name} не рисует этот пресет."
    if not row["reference"]:
        return f"{name} draws this preset. There is no original picture to compare it with." if en else f"{name} рисует пресет. Сравнить его не с чем, картинки оригинала нет."
    if r["equal"] == row["frames"]:
        return f"{name} is equal to the original in each pixel of all {row['frames']} frames." if en else f"{name} совпадает с оригиналом в каждом пикселе всех {row['frames']} кадров."
    last = r["errors"][-1]
    level = (("almost the same picture", "почти та же картинка") if last <= 1 else ("a small difference", "небольшое отличие") if last <= 5
             else ("a visible difference", "заметное отличие") if last <= 15 else ("a different picture", "другая картинка"))
    first = r["first"]
    start = f" from frame {first}" if en else f" начиная с кадра {first}"
    return (f"{name} differs{start}. At the end there is {level[0]}, with an error of {number(last, lang, 1)} of 255." if en
            else f"{name} расходится с оригиналом{start}. К концу это {level[1]}, ошибка {number(last, lang, 1)} из 255.")


# ---------------------------------------------------------------------------- one preset

def prepare(entry, slug, file, data, out, broken, textures):
    """Read the results of one preset, write its media and return the facts for the pages."""
    folder = data / "presets" / entry["id"]
    result = json.loads((folder / "result.json").read_text(encoding="utf-8"))
    base = result["engines"][ORIGINAL].get("frame_sha256") or {}
    row = {"slug": slug, "path": entry["path"], "name": Path(entry["path"]).stem, "sha256": entry["sha256"], "reference": bool(base),
           "plain": result["engines"][ORIGINAL]["status"] == "warning", "preset": read_preset(file), "results": {}, "video": "video" in result,
           "frames": max((len(r.get("frame_sha256") or {}) for r in result["engines"].values()), default=0)}
    row["category"] = entry["path"].split("/")[1] if entry["path"].startswith("1-") else "MusicSync"
    row["preset"]["missing"] = [name for name in row["preset"]["images"] if name.lower() not in textures]
    row["broken"] = broken.get(entry["sha256"][:16], {}).get("reasons", [])
    for name in ENGINES:
        r = result["engines"][name]
        hashes = r.get("frame_sha256") or {}
        drawn = r["status"] in ("ok", "warning")
        item = {"drawn": drawn, "repeat": r.get("repeat_verified"), "equal": 0, "first": None, "errors": []}
        if drawn and base:
            differing = [int(k) for k, v in base.items() if hashes.get(k) != v]
            item.update(equal=len(base) - len(differing), first=min(differing, default=None))
            if name != ORIGINAL:
                series = result["differences"][f"{ORIGINAL} / {name}"]
                item["errors"] = [series[k]["block_mae"] for k in sorted(series, key=int)]
                item["error_frames"] = sorted(map(int, series))
        if not drawn:
            log = folder / name / "log.txt"
            log = log.read_text(encoding="utf-8", errors="replace") if log.is_file() else ""
            item["failure"] = [failure(name, log, r["detail"], lang) for lang in LANGUAGES]
        row["results"][name] = item
    shown = next((n for n in ENGINES if row["results"][n]["drawn"]), None)
    if shown:
        last = max((folder / shown).glob("*.rgba"), key=lambda p: int(p.stem))
        picture = Image.frombytes("RGBA", SIZE, last.read_bytes()).convert("RGB")
        row["look"] = look(picture)
        target = out / "media" / f"{slug}.webp"
        if not target.is_file() or target.stat().st_mtime < (folder / "result.json").stat().st_mtime:
            picture.save(target, quality=80)
            Image.open(folder / "comparison.png").save(out / "media" / f"{slug}-all.webp", quality=85)
    if row["video"]:
        target = out / "media" / f"{slug}.webm"
        if not target.is_file() or not os.path.samefile(target, folder / "comparison.webm"):
            target.unlink(missing_ok=True)
            try:
                os.link(folder / "comparison.webm", target)
            except OSError:
                shutil.copyfile(folder / "comparison.webm", target)
    target = out / "milk" / f"{slug}.milk"
    if not target.is_file() or target.read_bytes() != file.read_bytes():
        shutil.copyfile(file, target)
    record = {k: row[k] for k in ("slug", "path", "sha256", "category", "broken")}
    record["original_uses_plain_shader"] = row["plain"]
    record["engines"] = {n: {"drawn": row["results"][n]["drawn"], "repeat_verified": row["results"][n]["repeat"],
                             "failure": (row["results"][n].get("failure") or [None])[0], "frame_sha256": result["engines"][n].get("frame_sha256") or {}} for n in ENGINES}
    record["differences"] = result["differences"]
    write(out / "data" / f"{slug}.json", json.dumps(record, ensure_ascii=False, separators=(",", ":")))
    return row


def write(path, text):
    """Write only what changed, so that a later upload stays small."""
    data = text.encode("utf-8")
    if not path.is_file() or path.read_bytes() != data:
        path.write_bytes(data)


# ---------------------------------------------------------------------------- the pages

THEME = """(()=>{try{const e=document.documentElement,k="cf-theme";let v;try{v=localStorage.getItem(k)}catch{}const p=v==="light"||v==="dark"||v==="system"?v:"system",d=p==="system"?matchMedia("(prefers-color-scheme: dark)").matches:p==="dark",t=d?"dark":"light";e.dataset.theme=t;e.dataset.themePreference=p;e.style.colorScheme=t}catch{}})();"""
STYLE = """.compare{display:block;width:100%;height:auto;aspect-ratio:1280/212;background:#000;border-radius:var(--cf-radius-md)}
.order{display:grid;grid-template-columns:repeat(5,1fr);gap:var(--cf-space-2);text-align:center}
.item{display:flex;flex-direction:column;gap:var(--cf-space-3);color:inherit;text-decoration:none;min-width:0}
.item img{display:block;width:100%;height:auto;aspect-ratio:4/3;background:#000;border-radius:var(--cf-radius-md)}
.item .cf-heading{overflow-wrap:anywhere}.filters{display:grid;grid-template-columns:2fr 1fr 1fr;gap:var(--cf-space-4);align-items:end}
h1{overflow-wrap:anywhere}.prose-width{max-width:76ch}.cf-table{font-variant-numeric:tabular-nums}
.bars{display:grid;grid-template-columns:max-content 1fr;gap:var(--cf-space-3) var(--cf-space-4);align-items:center;margin:0;max-width:52rem}
.bars dt{color:var(--cf-color-text)}.bars dd{margin:0;display:flex;align-items:center;gap:var(--cf-space-3);font-variant-numeric:tabular-nums;color:var(--cf-color-text-strong)}
.bars dd::before{content:"";flex:0 0 calc(var(--part)*(100% - 6rem));height:20px;border-radius:0 4px 4px 0;background:var(--cf-color-text-subtle)}
.bars .own{font-weight:600}.bars dd.own::before{background:var(--cf-color-accent)}
@media(forced-colors:active){.bars dd::before{background:CanvasText}}
@media(max-width:48rem){.bars{grid-template-columns:1fr;gap:var(--cf-space-1)}.bars dd{margin-bottom:var(--cf-space-3)}.filters{grid-template-columns:1fr}.order{display:none}}"""


def page(lang, depth, title, body, here, other):
    en, up = lang == "en", "../" * depth
    home = up + ("" if en else "ru/")
    links = "".join(f'<li><a class="cf-navbar__link" href="{home}{file}"{" aria-current=page" if here == key else ""}>{text}</a></li>' for key, file, text in
                    (("overview", "index.html", "Overview" if en else "Обзор"), ("list", "presets.html", "Presets" if en else "Пресеты")))
    return f"""<!doctype html>
<html lang="{lang}"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1"><title>{h(title)}</title>
<script>{THEME}</script><link rel="stylesheet" href="{up}design/index.css"><link rel="stylesheet" href="{up}design/site.css"></head>
<body class="cf-app-shell"><a class="cf-skip-link" href="#main-content">{"Skip to content" if en else "К содержанию"}</a>
<nav class="cf-navbar" data-cf-navbar aria-label="{"Main navigation" if en else "Главное меню"}"><a class="cf-navbar__brand" href="{home}index.html">{"MilkDrop renderers" if en else "Рендереры MilkDrop"}</a>
<details class="cf-navbar__mobile" data-cf-navbar-disclosure><summary class="cf-navbar__menu-trigger" data-cf-navbar-trigger><span class="cf-navbar__menu-icon" aria-hidden="true"></span><span class="cf-visually-hidden">{"Menu" if en else "Меню"}</span></summary></details>
<div class="cf-navbar__navigation" data-cf-navbar-panel><ul class="cf-navbar__links">{links}</ul><div class="cf-navbar__actions"><a class="cf-navbar__link" href="{up}{other}" lang="{"ru" if en else "en"}">{"Русский" if en else "English"}</a>
<button class="cf-theme-toggle" type="button" data-cf-theme-toggle data-cf-theme-label-auto><span class="cf-theme-toggle__icon" aria-hidden="true" data-cf-theme-icon></span><span class="cf-theme-toggle__label" aria-hidden="true" data-cf-theme-label data-label-system="{"System theme" if en else "Как в системе"}" data-label-light="{"Light theme" if en else "Светлая тема"}" data-label-dark="{"Dark theme" if en else "Тёмная тема"}"></span></button></div></div></nav>
<main id="main-content" tabindex="-1"><div class="cf-container">{body}</div></main>
<script src="{up}design/site.js"></script></body></html>
"""


def table(label, head, rows, width="40rem"):
    cells = lambda row: "".join(f'<th scope="row">{c}</th>' if i == 0 else f"<td{' data-numeric' if isinstance(c, Number) else ''}>{c}</td>" for i, c in enumerate(row))
    return (f'<div class="cf-table-container" role="group" aria-label="{h(label)}" tabindex="0" style="--cf-table-min-width: {width}"><table class="cf-table" aria-label="{h(label)}" data-striped="true"><thead><tr>'
            + "".join(f'<th scope="col"{" data-numeric" if isinstance(c, Number) else ""}>{c}</th>' for c in head) + "</tr></thead><tbody>" + "".join(f"<tr>{cells(row)}</tr>" for row in rows) + "</tbody></table></div>")


class Number(str):
    """A table cell that is aligned as a number."""


def section(title, body):
    return f'<section class="cf-section"><div class="cf-stack"><h2 class="cf-heading" data-level="2" data-size="lg">{title}</h2>{body}</div></section>'


def text(value, tone=""):
    return f'<p class="cf-text prose-width"{tone and f" data-tone={tone}"}>{value}</p>'


def points(items):
    return '<div class="cf-prose"><ul>' + "".join(f"<li>{h(item)}</li>" for item in items) + "</ul></div>"


def badges(row, lang):
    en, out = lang == "en", []
    if all(row["results"][n]["equal"] == row["frames"] for n in OURS) and row["reference"]:
        out.append(("success", "MusicSync equal" if en else "MusicSync совпадает"))
    elif row["reference"]:
        out.append(("danger", "MusicSync differs" if en else "MusicSync расходится"))
    if row["broken"]:
        out.append(("warning", "Broken preset" if en else "Сломанный пресет"))
    if row["plain"]:
        out.append(("warning", "Refused shader" if en else "Отклонённый шейдер"))
    if not row["reference"]:
        out.append(("warning", "No original picture" if en else "Нет картинки оригинала"))
    return "".join(f'<span class="cf-badge" data-tone="{tone}">{label}</span>' for tone, label in out)


def preset_page(row, before, after, lang):
    en, slug, p = lang == "en", row["slug"], row["preset"]
    body = f'<section class="cf-section"><div class="cf-stack"><h1 class="cf-heading" data-level="1" data-size="2xl">{h(row["name"])}</h1><div class="cf-inline" data-gap="sm">{badges(row, lang)}</div>'
    body += text(h(facts(p, row["category"], lang) + (" " + look_text(row["look"], lang) if "look" in row and row["reference"] else "")))
    up = "../" if en else "../../"
    live = VISUALIZER + "?" + urlencode({"hash": row["sha256"], "pack": row["category"], "name": row["name"], "url": f"{SITE}milk/{slug}.milk"}, quote_via=quote)
    body += f'<div class="cf-inline" data-gap="sm"><a class="cf-button" href="{h(live)}">{"Open in the web visualizer" if en else "Открыть в веб-визуализаторе"}</a><a class="cf-button" data-variant="secondary" href="{up}milk/{slug}.milk" download="{h(row["path"].split("/")[-1])}">{"Download the preset (.milk)" if en else "Скачать пресет (.milk)"}</a></div>'
    order = "".join(f'<span class="cf-text" data-size="sm" data-tone="muted">{h(ENGINES[n][LANGUAGES.index(lang)])}</span>' for n in ENGINES)
    label = "The five renderers side by side" if en else "Пять рендереров рядом"
    if row["video"]:
        body += f'<video class="compare" controls loop playsinline preload="none" poster="{up}media/{slug}-all.webp" src="{up}media/{slug}.webm" aria-label="{label}"></video>'
    elif "look" in row:
        body += f'<img class="compare" src="{up}media/{slug}-all.webp" alt="{label}">'
    body += f'<div class="order" aria-hidden="true">{order}</div></div></section>'
    if row["reference"] and all(row["results"][n]["equal"] == row["frames"] for n in OURS):
        notes = [f"MusicSync is equal to the original in each pixel of all {row['frames']} compared frames, on Direct3D 11 and on OpenGL ES." if en
                 else f"MusicSync на Direct3D 11 и на OpenGL ES совпадает с оригиналом в каждом пикселе всех {row['frames']} сравнённых кадров."]
    else:
        notes = [verdict(row, n, lang) for n in OURS]
    if row["plain"]:
        notes.insert(0, "MilkDrop refuses a shader of this preset and draws its plain shader. MusicSync does the same." if en
                     else "MilkDrop не принимает один из шейдеров и рисует вместо него простой. MusicSync делает так же.")
    if not row["reference"]:
        notes.insert(0, "The original gave no picture of this preset." if en else "Оригинал не дал картинки для этого пресета.")
    notes += [BROKEN[r][not en] for r in row["broken"]]
    parts = text(h(" ".join(notes)))
    for n in OTHERS:
        r = row["results"][n]
        line = verdict(row, n, lang) + ("" if r["drawn"] else " " + r["failure"][not en])
        found = reasons(n, p, lang) if r["drawn"] and row["reference"] and r["equal"] < row["frames"] else []
        parts += f'<h3 class="cf-heading" data-level="3" data-size="sm">{h(ENGINES[n][not en])}</h3>' + text(h(line))
        if found:
            parts += text("Known differences of the engine that concern this preset:" if en else "Известные отличия движка, которые касаются этого пресета:") + points(found)
    if "<ul>" in parts:
        parts += text("The lists come from the text of the preset, not from a measurement. They do not show how much each difference matters." if en
                      else "Списки составлены по тексту пресета, а не измерены. Насколько важен каждый пункт, они не говорят.", "muted")
    body += section("Comparison" if en else "Сравнение", parts)
    frames = next((r["error_frames"] for r in row["results"].values() if r.get("error_frames")), [1, 10, 180])
    head = ["Renderer" if en else "Рендерер", Number("Equal frames" if en else "Равных кадров")] + [Number(f"Frame {f}" if en else f"Кадр {f}") for f in frames] + ["Second run" if en else "Второй запуск"]
    rows = []
    for n in ENGINES:
        r = row["results"][n]
        same = ("equal" if en else "совпал") if r["repeat"] else "–" if r["repeat"] is None else ("differs" if en else "отличается")
        if not r["drawn"]:
            rows.append([h(ENGINES[n][not en]), Number("no picture" if en else "нет картинки")] + [Number("–")] * len(frames) + ["–"])
        elif n == ORIGINAL:
            rows.append([h(ENGINES[n][not en]), Number("reference" if en else "эталон")] + [Number("–")] * len(frames) + [same])
        else:
            rows.append([h(ENGINES[n][not en]), Number(f"{r['equal']} / {row['frames']}") if row["reference"] else Number("–")]
                        + ([Number(number(e, lang, 2)) for e in r["errors"]] or [Number("–")] * len(frames)) + [same])
    body += section("Numbers" if en else "Числа", table("Difference from the original" if en else "Отличие от оригинала", head, rows)
                    + text("The columns of the frames show the mean difference from the original after averaging blocks of 4 × 4 pixels, on a scale from 0 to 255." if en
                           else "В столбцах кадров средняя разница с оригиналом после усреднения блоков 4 × 4 пикселя, по шкале от 0 до 255.", "muted")
                    + text(f'<a class="cf-link" href="{up}data/{slug}.json">{"Hashes of all frames" if en else "Хеши всех кадров"}</a>'))
    pairs = [("Collection" if en else "Набор", h(row["category"])), ("File" if en else "Файл", h(row["path"].split("/")[-1])), ("SHA-256", f'<code class="cf-code">{row["sha256"]}</code>')]
    body += section("File" if en else "Файл", '<dl class="cf-description-list" data-layout="side-by-side" style="overflow-wrap:anywhere">' + "".join(f"<div><dt>{k}</dt><dd>{v}</dd></div>" for k, v in pairs) + "</dl>")
    link = lambda r, rel, label: f'<a class="cf-page-links__link" href="{r["slug"]}.html" rel="{rel}"><span class="cf-page-links__label">{label}</span><span class="cf-page-links__title">{h(r["name"])}</span></a>' if r else ""
    body += f'<nav class="cf-page-links" aria-label="{"Previous and next preset" if en else "Предыдущий и следующий пресет"}">{link(before, "prev", "Previous" if en else "Предыдущий")}{link(after, "next", "Next" if en else "Следующий")}</nav>'
    return page(lang, 1 if en else 2, row["name"], body, None, f"{'ru/' if en else ''}presets/{slug}.html")


def share(part, whole, lang):
    if part == whole:
        return "100%"
    return number(min(100 * part / whole, 99.99) if whole else 0, lang, 2) + "%"


# Medians in milliseconds for one frame: 60 random presets, 1920×1088, RTX 5080. From "Speed against the other engines" in Renderer/PARITY.md.
# The columns: median, 90 % of the presets are not slower, the slowest preset.
SPEED = (("MusicSync", 0.49, 0.90, 1.22), ("projectM 4.1.8", 1.25, 7.89, 12.94), ("MilkDrop 2.25c", 1.32, 3.18, 6.75), ("Butterchurn 2.6.7", 1.40, 3.80, 9.20))


def details(title, body):
    return (f'<details class="cf-disclosure"><summary class="cf-disclosure__trigger">{title}<span class="cf-disclosure__icon" aria-hidden="true"></span></summary>'
            f'<div class="cf-disclosure__content"><div class="cf-stack">{body}</div></div></details>')


def overview(rows, total, config, lang):
    en = lang == "en"
    say = lambda english, russian: english if en else russian
    num = lambda value, digits=0: number(value, lang, digits)
    compared = [r for r in rows if r["reference"]]
    count, frames, plain = len(compared), sum(r["frames"] for r in compared), sum(r["plain"] for r in rows)
    equal = {n: sum(r["results"][n]["equal"] == r["frames"] for r in compared) for n in OURS + OTHERS}
    empty = {n: sum(not r["results"][n]["drawn"] for r in compared) for n in OURS + OTHERS}
    ours = sum(all(r["results"][n]["equal"] == r["frames"] for n in OURS) for r in compared)
    per_preset, seconds = max(r["frames"] for r in rows), config["frames"] // config["fps"]
    title = say("MusicSync matches the original MilkDrop", "MusicSync совпадает с оригинальным MilkDrop")
    if ours == count:
        title = say("MusicSync matches the original MilkDrop 100%", "MusicSync на 100% совпадает с оригинальным MilkDrop")
    stat = lambda label, value, meta: f'<div class="cf-stat"><div class="cf-stat__label">{label}</div><div class="cf-stat__value">{value}</div><div class="cf-stat__meta"><span>{meta}</span></div></div>'

    body = f'<section class="cf-section"><div class="cf-stack"><h1 class="cf-heading" data-level="1" data-size="2xl">{title}</h1>'
    body += text(say(f"MilkDrop is the music visualizer from Winamp. A preset is a small file that tells it what to draw. We played the same music to MilkDrop, MusicSync, projectM and Butterchurn, and compared their pictures on {num(count)} presets, pixel by pixel.",
                     f"MilkDrop – визуализатор музыки из Winamp. Пресет – небольшой файл, который говорит ему, что рисовать. Мы включили одну и ту же музыку в MilkDrop, MusicSync, projectM и Butterchurn и сравнили картинки на {num(count)} пресетах, пиксель за пикселем."))
    if len(rows) < total:
        body += '<div class="cf-alert" data-tone="warning" role="status"><div class="cf-alert__content"><p class="cf-alert__title">' + say("The work is not finished", "Работа не закончена") + '</p><div class="cf-alert__description">' + (
            say(f"{num(len(rows))} of {num(total)} presets are ready.", f"Готово {num(len(rows))} из {num(total)} пресетов.")) + "</div></div></div>"
    body += '<div class="cf-grid" data-columns="3" style="--cf-grid-min-column: 14rem">'
    body += stat(say("Same as MilkDrop", "Совпадает с MilkDrop"), share(ours, count, lang), say(f"{num(ours)} of {num(count)} presets", f"{num(ours)} из {num(count)} пресетов"))
    for name, value, *_ in SPEED[1:]:
        if name != "MilkDrop 2.25c":
            body += stat(say(f"Faster than {name.rsplit(' ', 1)[0]}", f"Быстрее, чем {name.rsplit(' ', 1)[0]}"), say(f"{num(value / SPEED[0][1], 1)} times", f"в {num(value / SPEED[0][1], 1)} раза"), say("time of a typical frame", "время обычного кадра"))
    body += f'</div><p><a class="cf-button" href="presets.html">{say("See all presets", "Посмотреть все пресеты")}</a></p></div></section>'

    # The two builds of MusicSync are one line while they agree.
    lines = [["MusicSync", ours, sum(min(r["results"][n]["equal"] for n in OURS) for r in compared), max(empty[n] for n in OURS)]]
    lines += [[ENGINES[n][not en], equal[n], sum(r["results"][n]["equal"] for r in compared), empty[n]] for n in OTHERS]
    body += section(say("Who draws the same as MilkDrop", "Кто рисует так же, как MilkDrop"),
                    text(say("A preset counts only if every pixel of every compared frame is the same as in MilkDrop. MusicSync does that for "
                             + ("all presets" if ours == count else f"{num(ours)} presets") + f". projectM does it for {num(equal['projectm'])} and Butterchurn for {num(equal['butterchurn'])}.",
                             "Пресет засчитан, только если во всех сравнённых кадрах каждый пиксель такой же, как у MilkDrop. У MusicSync так "
                             + ("во всех пресетах" if ours == count else f"в {num(ours)} пресетах") + f", у projectM – в {num(equal['projectm'])}, у Butterchurn – в {num(equal['butterchurn'])}."))
                    + table(say("Match with MilkDrop", "Совпадение с MilkDrop"), [say("Engine", "Движок"), Number(say("Presets that match", "Совпавшие пресеты")), Number(say("Frames that match", "Совпавшие кадры")), Number(say("Presets not drawn", "Не нарисовано"))],
                            [[h(name), Number(f"{num(a)} ({share(a, count, lang)})"), Number(share(b, frames, lang)), Number(num(c))] for name, a, b, c in lines])
                    + text(say("This does not make the other pictures bad. Many look similar, but they are not the same. Each preset has a video where you can see it.",
                               "Это не значит, что у других картинка плохая. Часто она похожа, но не та же самая. У каждого пресета есть видео, где это видно."), "muted"))
    body += section(say("MusicSync can also draw like projectM and Butterchurn", "MusicSync умеет рисовать и как projectM, и как Butterchurn"),
                    text(say("If you are used to one of these engines, choose its mode in the settings. We checked the modes on a part of the presets, against the engines themselves:",
                             "Если вы привыкли к одному из этих движков, выберите его режим в настройках. Режимы мы проверили на части пресетов, сравнив с самими движками:"))
                    + table(say("Modes", "Режимы"), [say("Mode", "Режим"), Number(say("Checked presets", "Проверено пресетов")), Number(say("Match", "Совпало"))],
                            [["projectM 4.1.8", Number(num(722)), Number("722 (100%)")], ["Butterchurn 2.6.7", Number(num(530)), Number("530 (100%)")]])
                    + text(say("Every pixel of frames 1, 2, 3, 10 and 60 was compared: projectM with OpenGL, Butterchurn in Chrome and on Direct3D 11. projectM itself could not load 5 more presets. On other graphics systems small differences are possible.",
                               "Сравнивали каждый пиксель кадров 1, 2, 3, 10 и 60: projectM на OpenGL, Butterchurn в Chrome и на Direct3D 11. Ещё 5 пресетов сам projectM не загрузил. На других графических системах возможны небольшие отличия."), "muted"))
    longest = max(row[1] for row in SPEED)
    bars = "".join(f'<dt{" class=own" if i == 0 else ""}>{name}</dt><dd{" class=own" if i == 0 else ""} style="--part:{value / longest:.4f}">{num(value, 2)} {say("ms", "мс")}</dd>' for i, (name, value, *_) in enumerate(SPEED))
    body += section(say("MusicSync is faster", "MusicSync быстрее"),
                    text(say("Time to draw one frame of a typical preset in Full HD. A shorter bar is better.", "Сколько времени уходит на один кадр обычного пресета в Full HD. Чем короче полоса, тем лучше."))
                    + f'<dl class="bars">{bars}</dl>'
                    + table(say("Time of one frame", "Время одного кадра"), [say("Milliseconds", "Миллисекунды"), Number(say("Typical preset", "Обычный пресет")), Number(say("90% of presets are under", "90% пресетов не дольше")), Number(say("Slowest preset", "Самый медленный"))],
                            [[name] + [Number(num(v, 2)) for v in values] for name, *values in SPEED])
                    + text(say("Medians of 60 random presets on one computer with an RTX 5080, MusicSync on Direct3D 11 with its exact picture. projectM and Butterchurn were measured in a separate run on the same day, on 57 of these presets. Results on other computers will differ.",
                               "Медианы по 60 случайным пресетам на одном компьютере с RTX 5080, MusicSync на Direct3D 11 с точной картинкой. projectM и Butterchurn измерены отдельным запуском в тот же день, на 57 из этих пресетов. На других компьютерах числа будут другими."), "muted"))

    reasons_ = "<h3>projectM</h3><ul>" + "".join(f"<li>{x}</li>" for x in ((
        "Some settings, such as brightness, echo and the shape of the wave, stay as they are in the file, even if the preset changes them while it plays.",
        "Presets without a shader for the final picture always get a colour tint.", "One mistake in the code of a preset stops the whole preset. MilkDrop skips only the bad part.",
        "The final picture is read half a pixel off.") if en else (
        "Некоторые настройки, например яркость, эхо и форма волны, остаются такими, как в файле, даже если пресет меняет их на ходу.",
        "Пресеты без шейдера итоговой картинки всегда получают цветной оттенок.", "Одна ошибка в коде останавливает весь пресет. MilkDrop пропускает только неверную часть.",
        "Итоговая картинка читается со сдвигом на полпикселя."))) + "</ul><h3>Butterchurn</h3><ul>" + "".join(f"<li>{x}</li>" for x in ((
        "It blurs the new frame before the waves and shapes are on it. MilkDrop blurs the previous, finished frame.", "Some old presets show motion lines that their file turns off.",
        "It hears the sound with less precision and splits it into other bands.", "It cannot read the code or the shaders of some presets.") if en else (
        "Он размывает новый кадр, на котором ещё нет волн и фигур. MilkDrop размывает предыдущий, готовый.", "В некоторых старых пресетах видны линии движения, которые файл выключает.",
        "Он слышит звук с меньшей точностью и иначе делит его на частоты.", "Код или шейдеры некоторых пресетов он прочитать не может."))) + "</ul>"
    fold = details(say("Why projectM and Butterchurn look different", "Почему projectM и Butterchurn рисуют иначе"),
                   text(say("Both were written anew and are not copies of MilkDrop. Each frame is built on the previous one, so a small difference grows with time.",
                            "Оба написаны заново и не являются копиями MilkDrop. Каждый кадр строится на предыдущем, поэтому маленькое отличие со временем растёт.")) + f'<div class="cf-prose">{reasons_}</div>')
    broken = collections.Counter(reason for r in rows for reason in r["broken"])
    if broken:
        amount = sum(bool(r["broken"]) for r in rows)
        fold += details(say(f"Broken presets: {num(amount)}", f"Сломанные пресеты: {num(amount)}"),
                        text(say("These presets have mistakes in their files. The MusicSync apps skip them unless you turn them on in the settings. One preset can have several reasons.",
                                 "В файлах этих пресетов есть ошибки. Приложения MusicSync пропускают их, пока вы не включите их в настройках. У пресета может быть несколько причин."))
                        + table(say("Broken presets", "Сломанные пресеты"), [say("Reason", "Причина"), Number(say("Presets", "Пресетов"))], [[h(BROKEN[k][not en]), Number(num(n))] for k, n in broken.most_common()], "24rem")
                        + (text(say(f"MilkDrop itself refuses a shader in {num(plain)} presets and draws a plain one. MusicSync does the same there.", f"Сам MilkDrop не принимает шейдер в {num(plain)} {plural(plain, 'пресете', 'пресетах', 'пресетах')} и рисует вместо него простой. MusicSync делает так же."), "muted") if plain else ""))
    pairs = [(say("Compared with", "С чем сравнивали"), "MilkDrop 2.25c, Direct3D 9"), ("MusicSync", say("Direct3D 11 and OpenGL ES, profile Exact", "Direct3D 11 и OpenGL ES, профиль Exact")),
             (say("Presets", "Пресеты"), "Cream of the Crop, MusicSync"),
             (say("Picture", "Картинка"), f"{config['size'][0]} × {config['size'][1]}, {config['fps']} " + say("frames per second", "кадров в секунду")),
             (say("Length", "Длина"), say(f"{seconds} seconds, {config['frames']} frames", f"{seconds} секунды, {config['frames']} кадров")),
             (say("Compared frames", "Сравнили кадров"), say(f"{per_preset} per preset, {num(frames)} in total for each engine", f"{per_preset} на пресет, всего {num(frames)} у каждого движка")),
             (say("Music", "Музыка"), say(f"“Never Gonna Give You Up”, from second {config['audio_offset']:g}", f"«Never Gonna Give You Up», с {config['audio_offset']:g}-й секунды")),
             (say("Random seed", "Начальное число"), str(config["seed"]))]
    fold += details(say("How we compared", "Как мы сравнивали"),
                    text(say("Every engine got the same sound, the same clock and the same random numbers, and saved its frames without a window. The speed of the computer does not change the picture. We ran each preset twice to see that the result repeats.",
                             "Каждый движок получил одинаковый звук, одинаковое время и одинаковые случайные числа и сохранял кадры без окна. Скорость компьютера на картинку не влияет. Каждый пресет запускали дважды, чтобы убедиться, что результат повторяется."))
                    + '<dl class="cf-description-list" data-layout="side-by-side">' + "".join(f"<div><dt>{k}</dt><dd>{v}</dd></div>" for k, v in pairs) + "</dl>"
                    + text(say("In the apps the profile Performance is on by default. It is faster and can differ a little. Choose Exact for the picture of this comparison. On the Mac (Metal) we checked 2,096 presets on frames 1, 10 and 60, and all matched.",
                               f"В приложениях по умолчанию включён профиль Performance: он быстрее, но может немного отличаться. Картинку из этого сравнения даёт профиль Exact. На Mac (Metal) мы проверили {num(2096)} пресетов на кадрах 1, 10 и 60, совпали все."))
                    + text(say("Other programs based on MilkDrop, such as MilkDrop3, foo_vis_milk2 and MDropDX12, were not tested.", "Другие программы на основе MilkDrop, например MilkDrop3, foo_vis_milk2 и MDropDX12, мы не проверяли."))
                    + (text(say(f"{num(again)} presets were captured again with a newer version of MusicSync, after we fixed mistakes in it or the second run gave another result.",
                                f"{num(again)} {plural(again, 'пресет снят', 'пресета сняты', 'пресетов сняты')} ещё раз с более новой версией MusicSync: мы исправили в ней ошибки, или второй запуск дал другой результат.")) if (again := config.get("recaptured", 0)) else "")
                    + text(f'<a class="cf-link" href="{"" if en else "../"}data/config.json">{say("Settings and hashes of all programs", "Настройки и хеши всех программ")}</a> · <a class="cf-link" href="https://github.com/cofob/musicsync">{say("MusicSync on GitHub", "MusicSync на GitHub")}</a>'))
    body += section(say("Details", "Подробнее"), fold)
    return page(lang, 0 if en else 1, title, body, "overview", "ru/index.html" if en else "index.html")


def list_page(rows, lang):
    en, up = lang == "en", "" if lang == "en" else "../"
    counts = collections.Counter(r["category"] for r in rows)
    options = "".join(f'<option value="{h(c)}">{h(c)} ({number(n, lang)})</option>' for c, n in sorted(counts.items()))
    states = (("", "All", "Все"), ("differs", "MusicSync differs", "MusicSync расходится"), ("projectm", "projectM draws nothing", "projectM не рисует"), ("butterchurn", "Butterchurn draws nothing", "Butterchurn не рисует"),
              ("near-projectm", "projectM is close at the end", "projectM близок в конце"), ("near-butterchurn", "Butterchurn is close at the end", "Butterchurn близок в конце"),
              ("plain", "MilkDrop refuses a shader", "MilkDrop не принял шейдер"), ("broken", "Broken presets", "Сломанные пресеты"))
    body = f'<section class="cf-section"><div class="cf-stack"><h1 class="cf-heading" data-level="1" data-size="2xl">{"Presets" if en else "Пресеты"}</h1><div class="filters">'
    body += f'<div class="cf-field"><label class="cf-field__label" for="query">{"Name or number" if en else "Название или номер"}</label><span class="cf-input cf-search-field" data-cf-search-field><span class="cf-search-field__icon" aria-hidden="true"></span><input type="search" enterkeyhint="search" placeholder=" " id="query"><button class="cf-input__action" type="button" aria-label="{"Clear search" if en else "Очистить поиск"}" data-cf-search-clear></button></span></div>'
    body += f'<div class="cf-field"><label class="cf-field__label" for="category">{"Collection" if en else "Набор"}</label><span class="cf-select"><select id="category"><option value="">{"All" if en else "Все"}</option>{options}</select></span></div>'
    body += f'<div class="cf-field"><label class="cf-field__label" for="state">{"Result" if en else "Результат"}</label><span class="cf-select"><select id="state">' + "".join(f'<option value="{v}">{e if en else r}</option>' for v, e, r in states) + "</select></span></div></div>"
    body += f'<p class="cf-text" data-tone="muted" id="count" aria-live="polite"></p><div class="cf-grid" data-columns="4" id="items"></div><div class="cf-empty-state" id="none" hidden><h2 class="cf-empty-state__title">{"No presets" if en else "Ничего не нашлось"}</h2><p class="cf-empty-state__description">{"Change the search or the filters." if en else "Измените запрос или фильтры."}</p></div><nav class="cf-pagination" id="pages" aria-label="{"Pages of presets" if en else "Страницы списка"}"></nav></div></section>'
    body += f'<script>window.LIST={{media:"{up}media/",lang:"{lang}"}}</script><script src="{up}data/presets.js"></script>'
    return page(lang, 0 if en else 1, "Presets" if en else "Пресеты", body, "list", "ru/presets.html" if en else "presets.html")


SCRIPT = """import { initDesignSystem } from "@cofob2/design-system-css";
initDesignSystem();
const media = window.LIST && window.LIST.media;
if (media !== undefined) {
  const ru = window.LIST.lang === "ru", rows = window.PRESETS, size = 48, byId = id => document.getElementById(id);
  const controls = ["query", "category", "state"].map(byId), saved = new URLSearchParams(location.hash.slice(1));
  controls.forEach(c => { c.value = saved.get(c.id) || ""; });
  let current = Math.max(1, Number(saved.get("page")) || 1);
  const words = { differs: "d", projectm: "p", butterchurn: "b", "near-projectm": "P", "near-butterchurn": "B", plain: "s", broken: "x" };
  const node = (name, attributes, ...children) => { const e = document.createElement(name); for (const k in attributes) e.setAttribute(k, attributes[k]); e.append(...children); return e; };
  const show = scroll => {
    const [query, category, state] = controls.map(c => c.value), parts = query.toLowerCase().split(/\\s+/).filter(Boolean);
    const found = rows.filter(r => (!category || r[2] === category) && (!state || r[3].includes(words[state])) && parts.every(p => (r[0] + " " + r[1]).toLowerCase().includes(p)));
    const pages = Math.max(1, Math.ceil(found.length / size)); current = Math.min(current, pages);
    const n = new Intl.NumberFormat(ru ? "ru" : "en").format(found.length);
    byId("count").textContent = ru ? `Найдено: ${n}` : `${n} found`; byId("none").hidden = found.length > 0;
    byId("items").replaceChildren(...found.slice((current - 1) * size, current * size).map(([slug, name, group, flags, e]) => {
      const badge = flags.includes("x") ? [node("span", { class: "cf-badge", "data-tone": "warning" }, ru ? "Сломанный" : "Broken")] : [];
      if (flags.includes("d")) badge.push(node("span", { class: "cf-badge", "data-tone": "danger" }, ru ? "MusicSync расходится" : "MusicSync differs"));
      return node("a", { class: "cf-card item", "data-padding": "sm", "data-interactive": "true", href: `presets/${slug}.html` },
        ...(flags.includes("n") ? [] : [node("img", { src: `${media}${slug}.webp`, alt: "", width: 256, height: 192, loading: "lazy" })]),
        node("h2", { class: "cf-heading", "data-level": 3, "data-size": "sm" }, name),
        node("span", { class: "cf-text", "data-size": "sm", "data-tone": "muted" }, group), ...badge);
    }));
    const link = (page, label, attributes = {}) => { const a = node("a", { class: "cf-pagination__link", href: "#", ...attributes }, label); a.onclick = event => { event.preventDefault(); current = page; show(true); }; return a; };
    const near = [...new Set([1, current - 1, current, current + 1, pages])].filter(p => p >= 1 && p <= pages), items = [];
    if (current > 1) items.push(link(current - 1, ru ? "Назад" : "Previous"));
    near.forEach((p, i) => { if (i && p - near[i - 1] > 1) items.push(node("span", { class: "cf-pagination__ellipsis" }, "…")); items.push(link(p, String(p), { "aria-label": (ru ? "Страница " : "Page ") + p, ...(p === current ? { "aria-current": "page" } : {}) })); });
    if (current < pages) items.push(link(current + 1, ru ? "Дальше" : "Next"));
    byId("pages").replaceChildren(...(pages > 1 ? items : []));
    const state_ = new URLSearchParams(); controls.forEach(c => { if (c.value) state_.set(c.id, c.value); }); if (current > 1) state_.set("page", current);
    history.replaceState(null, "", state_.size ? "#" + state_ : location.pathname + location.search);
    if (scroll) byId("count").scrollIntoView({ block: "start" });
  };
  controls.forEach(c => c.addEventListener("input", () => { current = 1; show(); }));
  show();
}
"""


def design(folder, esbuild, out):
    target = out / "design"
    target.mkdir(exist_ok=True)
    package = folder / "node_modules/@cofob2/design-system-css"
    for name in ("dist/index.css", "LICENSE", *(str(p.relative_to(package)) for d in ("dist/fonts", "LICENSES") for p in (package / d).iterdir())):
        file = target / name.removeprefix("dist/")
        file.parent.mkdir(exist_ok=True)
        shutil.copyfile(package / name, file)
    write(target / "site.css", STYLE)
    subprocess.run([str(esbuild.resolve()), "--bundle", "--minify", "--format=iife", "--target=es2020", "--log-level=warning", f"--outfile={(target / 'site.js').resolve()}"],
                   input=SCRIPT.encode(), cwd=folder, check=True)


def flags(row):
    r = row["results"]
    out = "d" if row["reference"] and any(r[n]["equal"] < row["frames"] for n in OURS) else ""
    for n, letter in (("projectm", "p"), ("butterchurn", "b")):
        out += letter if not r[n]["drawn"] else letter.upper() if r[n]["errors"] and r[n]["errors"][-1] <= 1 else ""
    return out + "s" * row["plain"] + "x" * bool(row["broken"]) + "n" * ("look" not in row)


def main():
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    parser.add_argument("data", type=Path)
    parser.add_argument("out", type=Path)
    parser.add_argument("--root", type=Path, action="append", required=True)
    parser.add_argument("--design", type=Path, required=True, help="Folder with node_modules/@cofob2/design-system-css")
    parser.add_argument("--esbuild", type=Path, required=True)
    parser.add_argument("--broken", type=Path)
    parser.add_argument("--jobs", type=int, default=8)
    args = parser.parse_args()
    corpus = json.loads((args.data / "corpus.json").read_text(encoding="utf-8"))
    config = json.loads((args.data / "config.json").read_text(encoding="utf-8"))
    broken = json.loads(args.broken.read_text(encoding="utf-8"))["presets"] if args.broken else {}
    for name in ("media", "milk", "data", "presets", "ru/presets"):
        (args.out / name).mkdir(parents=True, exist_ok=True)
    design(args.design, args.esbuild, args.out)
    # The packs number their files. The other presets get the letter m and their place.
    todo, own, textures = [], 0, {Path(path).stem.lower() for path in config["texture_sha256"]}
    for entry in corpus:
        index, _, rest = entry["path"].partition("/")
        found = re.match(r"(\d{5}) - ", rest.split("/")[-1])
        own += not found
        todo.append((entry, found[1] if found else f"m{own:03d}", args.root[int(index.split("-")[0])] / rest))
    if len({slug for _, slug, _ in todo}) != len(todo):
        parser.error("Two presets have the same number")
    ready = [item for item in todo if (args.data / "presets" / item[0]["id"] / "result.json").is_file()]
    with concurrent.futures.ProcessPoolExecutor(args.jobs) as pool:
        rows = list(pool.map(prepare, *zip(*ready), *([x] * len(ready) for x in (args.data, args.out, broken, textures)), chunksize=16))
        jobs = [pool.submit(write_pages, rows[max(0, i - 1):i + 65], i > 0, args.out) for i in range(0, len(rows), 64)]
        for job in jobs:
            job.result()
    public = {k: config[k] for k in ("size", "fps", "frames", "video_fps", "seed", "audio_offset", "audio_sha256", "pcm_sha256", "verify_repeat")}
    public["programs"] = {Path(path).parent.name + "/" + Path(path).name: sha for path, sha in config["dependencies"].items()}
    public["textures"] = {Path(path).name: sha for path, sha in config["texture_sha256"].items()}
    # Presets that `recaptured.json` names have results of newer builds than the rest.
    again = args.data / "recaptured.json"
    if again.is_file():
        public["recaptured"] = json.loads(again.read_text(encoding="utf-8"))
        config["recaptured"] = len(public["recaptured"]["presets"])
    write(args.out / "data/config.json", json.dumps(public, ensure_ascii=False, indent=1))
    write(args.out / "data/presets.js", "window.PRESETS=" + json.dumps([[r["slug"], r["name"], r["category"], flags(r)] for r in rows], ensure_ascii=False, separators=(",", ":")).replace("</", "<\\/"))
    for lang, folder in (("en", args.out), ("ru", args.out / "ru")):
        write(folder / "index.html", overview(rows, len(corpus), config, lang))
        write(folder / "presets.html", list_page(rows, lang))
    print(f"{len(rows)} of {len(corpus)} presets, {sum(r['video'] for r in rows)} videos")


def write_pages(rows, skip, out):
    """Pages of up to 64 presets. The first and the last of the rows can be only neighbours."""
    for i in range(int(skip), min(len(rows), 64 + int(skip))):
        for lang, folder in (("en", out / "presets"), ("ru", out / "ru/presets")):
            write(folder / f"{rows[i]['slug']}.html", preset_page(rows[i], rows[i - 1] if i else None, rows[i + 1] if i + 1 < len(rows) else None, lang))


if __name__ == "__main__":
    main()
