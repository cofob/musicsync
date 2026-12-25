#if canImport(simd)
import simd
#endif

/// Where the original's compiler (d3dx9_36) puts the uniforms of a shader.
///
/// To Direct3D 9 a global variable without `static` is a uniform, `const` or not, and the value in its declaration is
/// only a default that MilkDrop never sets. Such a variable reads what an earlier pass left in its constant register.
/// 65 shaders of the corpus have one, most of them `const float4 samples[5] = {...}`. `ConstantRegisters` follows the
/// registers from pass to pass, and the shader finds the values at the unused end of `ShaderUniforms.texsizeUser`.
///
/// A shader with an image that does not exist reads all its uniforms from the registers. MilkDrop goes through the
/// samplers in alphabetical order and stops at the first one without an image. This one and the ones after it have no
/// texture, and MilkDrop sets no uniform of the shader.
///
/// The registers go to the uniforms that the result depends on: those with more registers first, then in the order of
/// their declaration, where MilkDrop's own come first. All 16,362 shaders of the corpus that compile agree with this.
struct ConstantLayout: Equatable {
    struct Constant: Equatable {
        /// As in `include.fx` or in the preset.
        var name: String
        var first: Int, count: Int
    }

    var constants: [Constant] = []
    /// The global variables that MilkDrop does not set and whose first value matters. Their registers in this order are
    /// the last elements of `texsizeUser`, from the end.
    var unset: [Constant] = []
    /// The highest blur level the shader samples: MilkDrop's blur passes write registers too.
    var blurLevel = 0
    /// The samplers that MilkDrop does not bind, because the shader has an image that does not exist.
    var unbound: Set<String> = []

    /// Slots for the registers of `unset`. With more, the variables start with their declared values.
    static let maxUnset = 8
    /// Stands in the code of a shader that has such variables.
    static let marker = "// left in the registers"

    /// The names of `include.fx` in its order.
    static let builtins: [String] = ["rand_frame", "rand_preset"] + (0...13).map { "_c\($0)" } + "abcdefgh".map { "_q\($0)" }
        + MSLPreamble.rotationNames + ["lq", "lq_lite", "mq", "hq"].map { "texsize_noise_\($0)" } + ["lq", "hq"].map { "texsize_noisevol_\($0)" }

    /// The register name of a field of `ShaderUniforms`.
    private static let fields: [String: String] = [
        "aspect": "_c0", "timing": "_c2", "audio": "_c3", "audio_att": "_c4", "texsize": "_c7",
        "roam_cos": "_c8", "roam_sin": "_c9", "slow_roam_cos": "_c10", "slow_roam_sin": "_c11",
        "blur_scale.x": "_c5", "blur_bias.x": "_c5", "blur_scale.y": "_c5", "blur_bias.y": "_c5",
        "blur_scale.z": "_c6", "blur_bias.z": "_c6", "blur_min.x": "_c6", "blur_max.x": "_c6",
        "blur_min.y": "_c13", "blur_max.y": "_c13", "blur_min.z": "_c13", "blur_max.z": "_c13",
    ]

    /// The field of `ShaderUniforms` that is a whole register.
    static func field(_ register: String) -> String? { fields.first { $0.value == register && !$0.key.contains(".") }?.key }

    private static func builtin(_ name: String) -> String? {
        guard let (type, path) = MSLPreamble.uniforms[name] else { return nil }
        if type.isMatrix { return name }
        return fields[path] ?? fields[String(path.prefix { $0 != "." })] ?? String(path.prefix { $0 != "." })
    }

    /// The samplers that the shader uses and that MilkDrop binds.
    private mutating func bind(_ samplers: some Sequence<String>, missing: Set<String>) {
        let samplers = samplers.sorted { $0.utf8.lexicographicallyPrecedes($1.utf8) }
        let first = samplers.firstIndex { MSLGenerator.parseSampler($0).map { missing.contains($0.base.lowercased()) } ?? false } ?? samplers.count
        unbound = Set(samplers[first...])
        blurLevel = HLSLLiveness.blurLevel(samplers[..<first])
    }

    /// What the original's compiler says. `missing`: names of images that do not exist.
    init(_ code: OriginalCode, missing: Set<String> = []) {
        constants = code.constants.sorted { $0.first < $1.first }
        unset = constants.filter { !$0.name.hasPrefix("texsize_") && !Self.builtins.contains($0.name) }
        bind(code.samplers.values, missing: missing)
    }

    /// The same from the text, for shaders whose code is not known.
    init(_ program: [TopLevel] = [], missing: Set<String> = []) {
        let search = HLSLLiveness(program)
        bind(search.needed.filter { $0.hasPrefix("sampler_") }, missing: missing)
        blurLevel = missing.isEmpty ? search.blurLevel : min(search.blurLevel, blurLevel)
        var found: [(name: String, count: Int, own: Bool)] = []
        for name in Self.builtins {
            guard search.needed.contains(where: { Self.builtin($0) == name }) else { continue }
            found.append((name, name.hasPrefix("rot_") ? 3 : 1, false))
        }
        for case .variable(let decl) in program where !decl.qualifiers.contains("static") && decl.type != .texture2D && decl.type != .texture3D {
            for item in decl.declarators where MSLPreamble.uniforms[item.name] == nil {
                let own = !item.name.hasPrefix("texsize_")
                guard search.needed.contains(item.name) else { continue }
                found.append((item.name, Self.registers(decl.type) * Self.elements(item), own))
            }
        }
        var next = 0
        for (_, item) in found.enumerated().sorted(by: { ($1.element.count, $0.offset) < ($0.element.count, $1.offset) }) {
            constants.append(Constant(name: item.name, first: next, count: item.count))
            next += item.count
        }
        let own = found.filter(\.own).map(\.name)
        unset = constants.filter { own.contains($0.name) }
        if unset.reduce(0, { $0 + $1.count }) > Self.maxUnset { unset = [] }
    }

    /// Where the shader finds register `i` of all of `unset`.
    static func slot(_ i: Int) -> Int { MSLPreamble.maxUserTextures - 1 - i }

    /// The slot of the first register of the variable `name`; nil when its declared value counts.
    func slot(of name: String) -> Int? {
        guard let i = unset.firstIndex(where: { $0.name == name }) else { return nil }
        return unset[..<i].reduce(0) { $0 + $1.count }
    }

    /// A matrix has a register for each column.
    static func registers(_ type: HType) -> Int { if case .matrix(_, _, let columns) = type { columns } else { 1 } }

    private static func elements(_ item: Declarator) -> Int {
        guard let size = item.arraySize else { return 1 }
        guard case .number(let text, _) = size, let n = Int(text) else { return 1 }
        if n == 0, case .list(let items)? = item.initializer { return items.count }
        return max(n, 1)
    }
}

/// The constant registers of the pixel shaders of the original. Direct3D keeps them from pass to pass and from frame to
/// frame. MilkDrop's shaders and its blur passes write them; the passes without a pixel shader do not.
///
/// The registers start with 0. One that no pass of the preset writes still has a value of the preset before (`RegisterWrites`).
struct ConstantRegisters {
    private var values: [SIMD4<Float>] = []
    /// The highest blur level that a shader has bound since the last blur passes.
    private var blurLevel = 0
    /// What the first pass reads from the registers that nobody has set. Measured with the original on the reference GPU:
    /// the start of Direct3D leaves it there. Later passes read 0.
    private static let first: [SIMD4<Float>] = [SIMD4(0.5, 2, 4, 1 / 255), SIMD4(0, 0, 0, 1), SIMD4(1, 1, 1, 1)]
    private var isFresh = true

    private func value(_ register: Int) -> SIMD4<Float> {
        if register < values.count { return values[register] }
        return isFresh && register < Self.first.count ? Self.first[register] : SIMD4(0, 0, 0, 0)
    }

    private mutating func set(_ register: Int, _ value: SIMD4<Float>) {
        while values.count <= register { values.append(SIMD4(0, 0, 0, 0)) }
        values[register] = value
    }

    /// A warp or composite pass: writes its uniforms, or reads them if MilkDrop does not set them. Then gives the shader
    /// the registers of its own variables.
    mutating func bind(_ layout: ConstantLayout, textures: [UserTexture], _ uniforms: inout ShaderUniforms) {
        defer { isFresh = false }
        for constant in layout.constants {
            for i in 0..<constant.count {
                if !layout.unbound.isEmpty { uniforms[constant.name, i, textures] = value(constant.first + i) }
                else if let value = uniforms[constant.name, i, textures] { set(constant.first + i, value) }
            }
        }
        blurLevel = max(blurLevel, layout.blurLevel)
        var slot = 0
        for constant in layout.unset {
            for i in constant.first..<constant.first + constant.count {
                uniforms.setUser(ConstantLayout.slot(slot), value(i))
                slot += 1
            }
        }
    }

    /// The blur passes, between the warp and the composite. They run for the levels that the warp shader and the
    /// composite of the frame before sample. `size`: of the frame. `scale`, `bias`: see `Blur.scaleAndBias`.
    mutating func blur(size: SIMD2<Int>, scale: [Float], bias: [Float], edge: Float) {
        guard blurLevel > 0 else { return }
        let level = min(blurLevel, 3) - 1
        blurLevel = 0
        let w: [Float] = [4, 3.8, 3.5, 2.9, 1.9, 1.2, 0.7, 0.3]
        let w1 = w[0] + w[1] + w[2] + w[3], w2 = w[4] + w[5] + w[6] + w[7], source = Blur.horizontalSize(size, level: level)
        let (x, y) = (Float(source.x), Float(source.y))
        set(3, SIMD4(scale[level], bias[level], 0.5 / ((w[0] + w[1]) + (w[2] + w[3]) + (w[4] + w[5]) + (w[6] + w[7])), 0))
        set(0, SIMD4(x, y, 1 / x, 1 / y))
        set(1, SIMD4(w1, w2, 2 * ((w[2] + w[3]) / w1), 2 + 2 * ((w[6] + w[7]) / w2)))
        let dark = level == 0 ? edge : 0
        set(2, SIMD4(1 / ((w1 + w2) * 2), 1 - dark, dark, 5))
    }
}

/// The registers of the warp and the composite shader of a preset. Only made when needed: that parses both.
final class RegisterLayouts {
    let textures: [[UserTexture]]
    private let preset: Preset, missing: [Set<String>]
    private(set) lazy var all = [(preset.warp, ShaderStage.warp, preset.warpVersion, missing[0]),
                                 (preset.comp, .comp, preset.compVersion, missing[1])].map { source, stage, version, missing in
        if let code = OriginalCode.find(source, stage, version: version) { return ConstantLayout(code, missing: missing) }
        guard !source.isEmpty, let program = try? HLSLParser.parse(source) else { return ConstantLayout() }
        return ConstantLayout(HLSLAssignments.reachable(program), missing: missing)
    }

    init(_ preset: Preset, _ shaders: [TranslatedShader]) {
        self.preset = preset
        missing = shaders.map(\.missing)
        textures = shaders.map(\.userTextures)
    }
}

/// What the passes of the last frame of a preset write into the registers. The registers themselves are followed only while a
/// shader reads them, so the frame is remembered for the preset after it.
struct RegisterWrites {
    private var passes: [[(layouts: RegisterLayouts, uniforms: ShaderUniforms)]] = [[], []]
    private var blur: (scale: [Float], bias: [Float], edge: Float)?
    /// By stage: the next pass is the first one of a frame.
    private var starts = [true, true]

    mutating func nextFrame() { starts = [true, true] }

    mutating func pass(_ layouts: RegisterLayouts, stage: Int, _ uniforms: ShaderUniforms) {
        if starts[stage] { passes[stage].removeAll(keepingCapacity: true) }
        starts[stage] = false
        passes[stage].append((layouts, uniforms))
    }

    mutating func blurred(scale: [Float], bias: [Float], edge: Float) { blur = (scale, bias, edge) }

    /// `size`: of the frame.
    func replay(into registers: inout ConstantRegisters, size: SIMD2<Int>) {
        func bind(_ stage: Int) {
            for (layouts, uniforms) in passes[stage] {
                var uniforms = uniforms
                registers.bind(layouts.all[stage], textures: layouts.textures[stage], &uniforms)
            }
        }
        // The blur passes need to know what the composite of the frame before reads.
        for stage in [1, 0] { bind(stage) }
        if let blur { registers.blur(size: size, scale: blur.scale, bias: blur.bias, edge: blur.edge) }
        bind(1)
    }
}

extension ShaderUniforms {
    /// Where the four numbers of register `i` of the uniform `name` of `include.fx` lie in the bytes. Empty for one that
    /// MilkDrop does not set.
    private static func offsets(_ name: String, _ i: Int, _ textures: [UserTexture]) -> [Int] {
        func at(_ path: PartialKeyPath<Self>) -> Int { MemoryLayout<Self>.offset(of: path)! }
        func whole(_ start: Int) -> [Int] { (0..<4).map { start + $0 * 4 } }
        let scale = at(\.blurScale), bias = at(\.blurBias), low = at(\.blurMin), high = at(\.blurMax)
        switch name {
        case "_c5": return [scale, bias, scale + 4, bias + 4]
        case "_c6": return [scale + 8, bias + 8, low, high]
        case "_c13": return [low + 4, high + 4, low + 8, high + 8]
        default: break
        }
        if let path = paths[name] { return whole(at(path)) }
        // A register is a column of MilkDrop's matrix, whose rows are our columns.
        if let n = MSLPreamble.rotationNames.firstIndex(of: name) { return (0..<4).map { at(\.rot) + n * 64 + $0 * 16 + i * 4 } }
        guard name.hasPrefix("texsize_"), let n = textures.firstIndex(where: { $0.name == name.dropFirst(8) }) else { return [] }
        return whole(at(\.texsizeUser) + n * 16)
    }

    private static var paths: [String: PartialKeyPath<Self>] {
        ["rand_frame": \.randFrame, "rand_preset": \.randPreset, "_c0": \.aspect, "_c2": \.timing, "_c3": \.audio, "_c4": \.audioAtt,
         "_c7": \.texsize, "_c8": \.roamCos, "_c9": \.roamSin, "_c10": \.slowRoamCos, "_c11": \.slowRoamSin,
         "_qa": \.qa, "_qb": \.qb, "_qc": \.qc, "_qd": \.qd, "_qe": \.qe, "_qf": \.qf, "_qg": \.qg, "_qh": \.qh,
         "texsize_noise_lq": \.texsizeNoiseLQ, "texsize_noise_lq_lite": \.texsizeNoiseLQLite, "texsize_noise_mq": \.texsizeNoiseMQ,
         "texsize_noise_hq": \.texsizeNoiseHQ, "texsize_noisevol_lq": \.texsizeNoiseVolLQ, "texsize_noisevol_hq": \.texsizeNoiseVolHQ]
    }

    /// nil for a uniform that MilkDrop does not set. Setting such a one does nothing.
    fileprivate subscript(_ name: String, _ i: Int, _ textures: [UserTexture]) -> SIMD4<Float>? {
        get {
            if name == "_c1" { return SIMD4(0, 0, 0, 0) }
            let offsets = Self.offsets(name, i, textures)
            guard !offsets.isEmpty else { return nil }
            return withUnsafeBytes(of: self) { raw in
                let v = offsets.map { raw.load(fromByteOffset: $0, as: Float.self) }
                return SIMD4(v[0], v[1], v[2], v[3])
            }
        }
        set {
            guard let newValue else { return }
            withUnsafeMutableBytes(of: &self) { raw in
                for (n, at) in Self.offsets(name, i, textures).enumerated() { raw.storeBytes(of: newValue[n], toByteOffset: at, as: Float.self) }
            }
        }
    }

    fileprivate mutating func setUser(_ slot: Int, _ value: SIMD4<Float>) {
        withUnsafeMutableBytes(of: &texsizeUser) { $0.storeBytes(of: value, toByteOffset: slot * 16, as: SIMD4<Float>.self) }
    }
}
