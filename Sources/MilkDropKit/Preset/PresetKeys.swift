/// File keys and default values of presets. The names are MilkDrop's own, so that a preset's code reaches them.
enum PresetKeys {
    /// Lowercased file key → equation name. Keys not in the table keep their lowercased name.
    static let names: [String: String] = [
        "frating": "rating", "fgammaadj": "gamma", "fdecay": "decay", "fvideoechozoom": "echo_zoom",
        "fvideoechoalpha": "echo_alpha", "nvideoechoorientation": "echo_orient", "nwavemode": "wave_mode",
        "badditivewaves": "wave_additive", "bwavedots": "wave_usedots", "bwavethick": "wave_thick",
        "bmodwavealphabyvolume": "modwavealphabyvolume", "bmaximizewavecolor": "wave_brighten", "btexwrap": "wrap",
        "bdarkencenter": "darken_center", "bredbluestereo": "red_blue", "bbrighten": "brighten", "bdarken": "darken",
        "bsolarize": "solarize", "binvert": "invert", "fwavealpha": "wave_a", "fwavescale": "wave_scale",
        "fwavesmoothing": "wave_smoothing", "fwaveparam": "wave_mystery", "fmodwavealphastart": "modwavealphastart",
        "fmodwavealphaend": "modwavealphaend", "fwarpanimspeed": "warpanimspeed", "fwarpscale": "warpscale",
        "fzoomexponent": "zoomexp", "nmotionvectorsx": "mv_x", "nmotionvectorsy": "mv_y",
        "b1n": "blur1_min", "b2n": "blur2_min", "b3n": "blur3_min", "b1x": "blur1_max", "b2x": "blur2_max",
        "b3x": "blur3_max", "b1ed": "blur1_edge_darken", "thickoutline": "thick", "instances": "num_inst", "num_instances": "num_inst",
        "badditive": "additive", "busedots": "usedots", "bspectrum": "spectrum", "bdrawthick": "thick",
    ]

    static let preset: [String: Double] = [
        "decay": 0.98, "gamma": 2, "echo_zoom": 2, "echo_alpha": 0, "echo_orient": 0, "red_blue": 0, "brighten": 0,
        "darken": 0, "wrap": 1, "darken_center": 0, "solarize": 0, "invert": 0, "fshader": 0, "blur1_min": 0,
        "blur2_min": 0, "blur3_min": 0, "blur1_max": 1, "blur2_max": 1, "blur3_max": 1, "blur1_edge_darken": 0.25,
        "wave_mode": 0, "wave_additive": 0, "wave_usedots": 0,
        "wave_thick": 0, "wave_a": 0.8, "wave_scale": 1, "wave_smoothing": 0.75, "wave_mystery": 0,
        "modwavealphabyvolume": 0, "modwavealphastart": 0.75, "modwavealphaend": 0.95, "wave_r": 1, "wave_g": 1,
        "wave_b": 1, "wave_x": 0.5, "wave_y": 0.5, "wave_brighten": 1, "mv_x": 12, "mv_y": 9, "mv_dx": 0, "mv_dy": 0,
        "mv_l": 0.9, "mv_r": 1, "mv_g": 1, "mv_b": 1, "mv_a": 1, "warpanimspeed": 1, "warpscale": 1, "zoomexp": 1,
        "zoom": 1, "rot": 0, "cx": 0.5, "cy": 0.5, "dx": 0, "dy": 0, "warp": 1, "sx": 1, "sy": 1, "ob_size": 0.01,
        "ob_r": 0, "ob_g": 0, "ob_b": 0, "ob_a": 0, "ib_size": 0.01, "ib_r": 0.25, "ib_g": 0.25, "ib_b": 0.25, "ib_a": 0,
    ]

    /// Settings a preset's code can neither read nor change; to it these names are ordinary variables.
    static let fileOnly: Set = [
        "red_blue", "fshader", "wave_scale", "wave_smoothing", "modwavealphabyvolume", "modwavealphastart", "modwavealphaend",
        "warpanimspeed", "warpscale",
    ]
    /// Per-frame variables of the preset with a value in the file.
    static let variables = Set(preset.keys).subtracting(fileOnly)

    static let shape: [String: Double] = [
        "enabled": 0, "sides": 4, "additive": 0, "thick": 0, "textured": 0, "num_inst": 1, "tex_zoom": 1,
        "tex_ang": 0, "x": 0.5, "y": 0.5, "rad": 0.1, "ang": 0, "r": 1, "g": 0, "b": 0, "a": 1, "r2": 0, "g2": 1,
        "b2": 0, "a2": 0, "border_r": 1, "border_g": 1, "border_b": 1, "border_a": 0.1,
    ]

    static let wave: [String: Double] = [
        "enabled": 0, "samples": 512, "sep": 0, "scaling": 1, "smoothing": 0.5, "r": 1, "g": 1, "b": 1, "a": 1,
        "spectrum": 0, "usedots": 0, "thick": 0, "additive": 0,
    ]
}
