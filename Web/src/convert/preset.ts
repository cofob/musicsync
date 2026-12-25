import { toEEL } from './eel.ts'
import { toHLSL } from './hlsl.ts'

type Values = Record<string, number>
type Code = string | ((...values: never[]) => unknown)
interface Equations {
  init_eqs_str?: string, frame_eqs_str?: string, init_eqs?: Code, frame_eqs?: Code
  /// Butterchurn 3 keeps the equations of MilkDrop.
  init_eqs_eel?: string, frame_eqs_eel?: string
}
interface Part extends Equations { baseVals: Values, point_eqs_str?: string, point_eqs?: Code, point_eqs_eel?: string }

/// A preset of `butterchurn-presets`.
export interface ButterchurnPreset extends Equations {
  baseVals: Values
  shapes?: Part[]
  waves?: Part[]
  pixel_eqs_str?: string
  pixel_eqs?: Code
  pixel_eqs_eel?: string
  warp?: string
  comp?: string
}

/// The names in the files of MilkDrop that are not those of the equations.
const keys: Record<string, string> = {
  rating: 'fRating', gammaadj: 'fGammaAdj', decay: 'fDecay', echo_zoom: 'fVideoEchoZoom', echo_alpha: 'fVideoEchoAlpha',
  echo_orient: 'nVideoEchoOrientation', wave_mode: 'nWaveMode', additivewave: 'bAdditiveWaves', wave_dots: 'bWaveDots',
  wave_thick: 'bWaveThick', modwavealphabyvolume: 'bModWaveAlphaByVolume', wave_brighten: 'bMaximizeWaveColor', wrap: 'bTexWrap',
  darken_center: 'bDarkenCenter', red_blue: 'bRedBlueStereo', brighten: 'bBrighten', darken: 'bDarken', solarize: 'bSolarize',
  invert: 'bInvert', wave_a: 'fWaveAlpha', wave_scale: 'fWaveScale', wave_smoothing: 'fWaveSmoothing', wave_mystery: 'fWaveParam',
  modwavealphastart: 'fModWaveAlphaStart', modwavealphaend: 'fModWaveAlphaEnd', warpanimspeed: 'fWarpAnimSpeed', warpscale: 'fWarpScale',
  zoomexp: 'fZoomExponent', fshader: 'fShader', mv_x: 'nMotionVectorsX', mv_y: 'nMotionVectorsY',
}
const shapeKeys: Record<string, string> = { thickoutline: 'thickOutline' }
const waveKeys: Record<string, string> = { spectrum: 'bSpectrum', usedots: 'bUseDots', thick: 'bDrawThick', additive: 'bAdditive' }

/// The values that butterchurn gives to a preset without them. Those of a file of MilkDrop differ.
const baseDefaults: Values = {
  decay: 0.98, gammaadj: 2, echo_zoom: 2, echo_alpha: 0, echo_orient: 0, red_blue: 0, brighten: 0, darken: 0, wrap: 1, darken_center: 0,
  solarize: 0, invert: 0, fshader: 0, b1n: 0, b2n: 0, b3n: 0, b1x: 1, b2x: 1, b3x: 1, b1ed: 0.25, wave_mode: 0, additivewave: 0, wave_dots: 0,
  wave_thick: 0, wave_a: 0.8, wave_scale: 1, wave_smoothing: 0.75, wave_mystery: 0, modwavealphabyvolume: 0, modwavealphastart: 0.75,
  modwavealphaend: 0.95, wave_r: 1, wave_g: 1, wave_b: 1, wave_x: 0.5, wave_y: 0.5, wave_brighten: 1, mv_x: 12, mv_y: 9, mv_dx: 0, mv_dy: 0,
  mv_l: 0.9, mv_r: 1, mv_g: 1, mv_b: 1, mv_a: 1, warpanimspeed: 1, warpscale: 1, zoomexp: 1, zoom: 1, rot: 0, cx: 0.5, cy: 0.5, dx: 0, dy: 0,
  warp: 1, sx: 1, sy: 1, ob_size: 0.01, ob_r: 0, ob_g: 0, ob_b: 0, ob_a: 0, ib_size: 0.01, ib_r: 0.25, ib_g: 0.25, ib_b: 0.25, ib_a: 0,
}
const shapeDefaults: Values = {
  enabled: 0, sides: 4, additive: 0, thickoutline: 0, textured: 0, num_inst: 1, tex_zoom: 1, tex_ang: 0, x: 0.5, y: 0.5, rad: 0.1, ang: 0,
  r: 1, g: 0, b: 0, a: 1, r2: 0, g2: 1, b2: 0, a2: 0, border_r: 1, border_g: 1, border_b: 1, border_a: 0.1,
}
const waveDefaults: Values = {
  enabled: 0, samples: 512, sep: 0, scaling: 1, smoothing: 0.5, r: 1, g: 1, b: 1, a: 1, spectrum: 0, usedots: 0, thick: 0, additive: 0,
}

/// Whether a value is a preset of butterchurn, and not the text of a .milk file.
export const isButterchurnPreset = (preset: unknown): preset is ButterchurnPreset => typeof preset === 'object' && preset !== null && 'baseVals' in preset

/// Butterchurn takes a text without `shader_body` as its body.
const withBody = (shader: string): string => shader.includes('shader_body') ? shader : `shader_body {\n${shader}\n}`

/// The text of a .milk file with the same equations, values and shaders. Both kinds of presets have the same default values.
/// `asButterchurn`: for the mode `butterchurn`. The text then has the shaders without changes, and nothing that butterchurn would not do.
export function toMilk(preset: ButterchurnPreset, asButterchurn = false): string {
  const warp = preset.warp?.trim() ?? '', comp = preset.comp?.trim() ?? ''
  // Version 0: the preset has no such shader, and MilkDrop 1 draws it.
  const versions = [warp ? 3 : 0, comp ? 3 : 0]
  const lines = ['MILKDROP_PRESET_VERSION=201', `PSVERSION=${Math.max(...versions)}`, `PSVERSION_WARP=${versions[0]}`, `PSVERSION_COMP=${versions[1]}`, '[preset00]']
  if (asButterchurn) {
    lines.push('shader_language=glsl')
    // `randint` gives whole numbers and `rand` others. In a file the version decides it, at the only place where butterchurn's converter looks.
    if (!JSON.stringify(preset, (_, value: unknown) => typeof value === 'function' ? String(value) : value).includes('randint(')) lines.push('MILKDROP_PRESET_VERSION=201')
  }
  const values = (list: Values, name: (key: string) => string): void => {
    for (const [key, value] of Object.entries(list)) if (key !== 'old_wave_mode') lines.push(`${name(key)}=${Number(value)}`)
  }
  const code = (name: string, eel: string | undefined, source: Code | undefined): void => {
    const statements = eel !== undefined ? eel.split('\n') : toEEL(source).map(statement => `${statement};`)
    statements.forEach((line, i) => lines.push(`${name}${i + 1}=${line}`))
  }
  const enabled = (part: Part): boolean => Number(part.baseVals?.enabled ?? 0) !== 0

  // The switch of older presets. Butterchurn does not know it, and shows motion vectors that nobody asked for.
  const { bmotionvectorson: vectors, ...base } = preset.baseVals
  values({ ...baseDefaults, ...(vectors === undefined || asButterchurn ? {} : { mv_a: vectors }), ...base }, key => keys[key] ?? key)
  preset.waves?.forEach((wave, i) => {
    values({ ...waveDefaults, ...wave.baseVals }, key => `wavecode_${i}_${waveKeys[key] ?? key}`)
    if (!enabled(wave)) return
    code(`wave_${i}_init`, wave.init_eqs_eel, wave.init_eqs_str ?? wave.init_eqs)
    code(`wave_${i}_per_frame`, wave.frame_eqs_eel, wave.frame_eqs_str ?? wave.frame_eqs)
    code(`wave_${i}_per_point`, wave.point_eqs_eel, wave.point_eqs_str ?? wave.point_eqs)
  })
  preset.shapes?.forEach((shape, i) => {
    values({ ...shapeDefaults, ...shape.baseVals }, key => `shapecode_${i}_${shapeKeys[key] ?? key}`)
    if (!enabled(shape)) return
    code(`shape_${i}_init`, shape.init_eqs_eel, shape.init_eqs_str ?? shape.init_eqs)
    code(`shape_${i}_per_frame`, shape.frame_eqs_eel, shape.frame_eqs_str ?? shape.frame_eqs)
  })
  code('per_frame_init_', preset.init_eqs_eel, preset.init_eqs_str ?? preset.init_eqs)
  code('per_frame_', preset.frame_eqs_eel, preset.frame_eqs_str ?? preset.frame_eqs)
  code('per_pixel_', preset.pixel_eqs_eel, preset.pixel_eqs_str ?? preset.pixel_eqs)
  for (const [name, shader] of [['warp', warp], ['comp', comp]] as const) {
    if (shader) (asButterchurn ? withBody(shader) : toHLSL(shader)).split('\n').forEach((line, i) => lines.push(`${name}_${i + 1}=\`${line}`))
  }
  return `${lines.join('\n')}\n`
}
