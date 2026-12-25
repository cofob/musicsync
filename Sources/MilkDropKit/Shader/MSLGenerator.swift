/// A translated expression: MSL code plus the HLSL type the checker inferred for it.
struct Value {
    var code: String
    var type: HType
    /// An integer or float literal, so it can change type without a cast.
    var literal = false
    var lvalue = false
    /// Set for `sampler_xxx` names: the texture and sampler expressions to sample with.
    var texture: (texture: String, sampler: String)?
    /// To the original's compiler this is a `float1`, a vector of size 1. It cuts the vectors that meet one to their
    /// first component, and then refuses to assign the result to a vector. Such a shader works here with whole vectors,
    /// so the cut (`first`) waits until the original accepts the expression: in the arguments of an intrinsic, and to
    /// the right of a scalar.
    var isFloat1 = false

    init(code: String, type: HType, literal: Bool = false, lvalue: Bool = false, texture: (texture: String, sampler: String)? = nil, isFloat1: Bool = false) {
        (self.code, self.type, self.literal, self.lvalue, self.texture) = (code, type.plain, literal, lvalue, texture)
        self.isFloat1 = isFloat1 || type != type.plain
    }

    var first: Value {
        var v = type.size > 1 ? Value(code: "\(code).x", type: .scalar(type.kind ?? .float), lvalue: lvalue) : self
        v.isFloat1 = false
        return v
    }
}

/// Type checks the HLSL AST and writes MSL. Globals become members of a per-shader `MDContext` that also holds the
/// uniforms and textures; every user function takes it as its first parameter.
final class MSLGenerator {
    private struct Function {
        var decl: FuncDecl
        var msl: String
    }

    let allowInternal: Bool
    private var scopes: [[String: (HType, String)]] = []
    private var globals: [String: (HType, String)] = [:]
    private var declaredSamplers: [String] = []
    private var functions: [String: [Function]] = [:]
    private var returnType: HType?
    private var members: [String] = []
    private var globalInits: [String] = []
    /// The shader samples textures with mipmaps, through `md_far`.
    var samplesLevels = false
    private var functionCode: [String] = []
    private var bodyCode = ""
    private(set) var userTextures: [UserTexture] = []
    private(set) var blurLevel = 0
    private var layout = ConstantLayout()
    /// Globals that are one of q1...q32, and the locals that a division by one of these makes infinite where it is 0.
    private var parameters: Set<String> = []
    private(set) var quotients: Set<String> = []
    var readsRegisters: Bool { !layout.unset.isEmpty || !layout.unbound.isEmpty }
    /// Names of images that do not exist.
    var missing: Set<String> = []

    let language: ShaderLanguage
    let stage: ShaderStage
    var nativeSamplers: [String: Bool] = [:]
    init(allowInternal: Bool, stage: ShaderStage, language: ShaderLanguage = .metal) {
        self.allowInternal = allowInternal
        self.stage = stage
        self.language = language
    }

    /// Polar coordinates in MilkDrop's warp and composite shader spaces, interpolated between the vertices of the
    /// meshes, as the original does: the difference is small, but feedback adds it up.
    var polarDeclarations: [String] {
        language == .metal ? ["float rad = md_in.rad;", "float ang = md_in.ang;"] : ["float rad = md_in.polar.x;", "float ang = md_in.polar.y;"]
    }

    func generate(_ program: [TopLevel]) throws -> String {
        let program = HLSLAssignments.reachable(program)
        layout = ConstantLayout(program, missing: missing)
        // HLSL lets a shader write to a uniform; such uniforms become context members that start with the uniform value.
        for name in HLSLAssignments.names(program).sorted() {
            guard let uniform = try? lookup(name, line: 0), uniform.texture == nil, !uniform.type.isMatrix else { continue }
            members.append("\(uniform.type.msl) \(mslName(name));")
            globalInits.append("_c.\(mslName(name)) = \(uniform.code);")
            globals[name] = (uniform.type, "_c.\(mslName(name))")
        }
        for item in program {
            switch item {
            case .variable(let decl): try global(decl)
            case .function(let decl): try function(decl)
            case .shaderBody(let body): try shaderBody(body)
            }
        }
        blurLevel = min(blurLevel, layout.blurLevel)
        return try text()
    }

    /// The same from the code of the original's compiler. It needs nothing of the text of the shader.
    func generate(_ original: OriginalCode) throws -> String {
        layout = ConstantLayout(original, missing: missing)
        declaredSamplers = original.samplers.sorted { $0.key < $1.key }.map(\.value)
        bodyCode = try body(original, layout)
        blurLevel = layout.blurLevel
        globalInits = layout.unset.isEmpty ? [] : [ConstantLayout.marker]
        return try text()
    }

    private func text() throws -> String {
        if language != .metal {
            return nativeProgram(members: members, functions: functionCode, initializers: globalInits, body: bodyCode)
        }
        return assemble()
    }

    // MARK: Names

    func mslName(_ name: String) -> String {
        if language != .metal { return "p_" + name }
        return MSLPreamble.reserved.contains(name) || Self.mslFunctions.contains(name) || name.hasPrefix("md_") || name == "_c" ? name + "_" : name
    }

    func lookup(_ name: String, line: Int) throws -> Value {
        for scope in scopes.reversed() {
            if let (type, code) = scope[name] { return Value(code: code, type: type, lvalue: true) }
        }
        if let (type, code) = globals[name] { return Value(code: code, type: type, lvalue: true) }
        if let (type, path) = MSLPreamble.uniforms[name] ?? (allowInternal ? MSLPreamble.internalUniforms[name] : nil) {
            let code = (language == .metal ? "_c." : "") + "md_u.\(path)"
            return Value(code: type.isMatrix ? "md_rot(\(code))" : code, type: type)
        }
        if allowInternal, let part = FixedPart.allCases.first(where: { $0.name == name }) {
            return Value(code: language == .gles ? "md_\(name)" : part.test(language == .metal ? "_c.md_u" : "md_u"), type: .scalar(.bool))
        }
        if let texture = try textureRef(name) { return Value(code: name, type: .texture2D, texture: texture) }
        if name.hasPrefix("texsize_") {
            let base = String(name.dropFirst(8))
            let declared = declaredSamplers.compactMap(Self.parseSampler).first { $0.base == base }
            let index = try userTexture(UserTexture(name: base, wrap: declared?.wrap ?? true, filter: declared?.filter ?? true), anyFlags: true)
            return Value(code: (language == .metal ? "_c." : "") + "md_u.texsize_user[\(index)]", type: .vector(.float, 4))
        }
        throw HLSLError("unknown name '\(name)'", line: line)
    }

    // MARK: Textures

    static func parseSampler(_ name: String) -> (base: String, wrap: Bool, filter: Bool, mode: String?)? {
        guard name.hasPrefix("sampler_") else { return nil }
        var base = String(name.dropFirst(8))
        var mode: String?
        if let p = ["fw_", "fc_", "pw_", "pc_"].first(where: base.hasPrefix) {
            mode = String(p.prefix(2))
            base = String(base.dropFirst(3))
        }
        return (base, mode.map { $0.hasSuffix("w") } ?? true, mode.map { $0.hasPrefix("f") } ?? true, mode)
    }

    /// Texture and sampler expressions for `sampler_xxx`, registering user textures and blur use.
    func textureRef(_ name: String) throws -> (texture: String, sampler: String)? {
        guard let (base, wrap, filter, mode) = Self.parseSampler(name) else { return nil }
        let builtin = base == "noise_lq_lite" ? "noise_lq" : base
        if let t = MSLPreamble.textures.first(where: { $0.name == builtin }) {
            if builtin.hasPrefix("blur") { blurLevel = max(blurLevel, Int(builtin.suffix(1)) ?? 0) }
            if layout.unbound.contains(name) { return ("_c.md_\(builtin)", "md_unbound") }
            return ("_c.md_\(builtin)", mode.map { "md_\($0)" } ?? t.sampler)
        }
        let index = try userTexture(UserTexture(name: base, wrap: wrap, filter: filter), anyFlags: false)
        if layout.unbound.contains(name) { return ("_c.md_user\(index)", "md_unbound") }
        return ("_c.md_user\(index)", "md_\(filter ? "f" : "p")\(wrap ? "w" : "c")")
    }

    private func userTexture(_ texture: UserTexture, anyFlags: Bool) throws -> Int {
        if let i = userTextures.firstIndex(where: { $0 == texture || (anyFlags && $0.name == texture.name) }) { return i }
        guard userTextures.count < MSLPreamble.maxUserTextures - layout.unset.reduce(0, { $0 + $1.count }) else { throw HLSLError("too many textures") }
        userTextures.append(texture)
        return userTextures.count - 1
    }

    func is3D(_ texture: String) -> Bool { texture.hasPrefix("_c.md_noisevol") }

    // MARK: Declarations

    private func global(_ decl: VarDecl) throws {
        for d in decl.declarators {
            if decl.type == .texture2D || decl.type == .texture3D {
                if d.name.hasPrefix("sampler_") { declaredSamplers.append(d.name) }
                continue
            }
            // Declarations of the built-in uniforms and texture sizes are already in the preamble.
            if MSLPreamble.uniforms[d.name] != nil || d.name.hasPrefix("texsize_") { continue }
            let type = try arrayType(decl.type, d)
            let name = mslName(d.name)
            members.append("\(type.msl) \(name)\(arraySuffix(type));")
            scopes = [[:]]
            if !decl.qualifiers.contains("static"), let slot = layout.slot(of: d.name) {
                globalInits.append(ConstantLayout.marker)
                if case .array(let elem, let count) = type {
                    let size = ConstantLayout.registers(elem)
                    for i in 0..<count { globalInits.append("_c.\(name)[\(i)] = \(fromRegisters(elem, slot + i * size));") }
                } else { globalInits.append("_c.\(name) = \(fromRegisters(type, slot));") }
            }
            else if let initial = d.initializer {
                if case .array(let elem, _) = type {
                    for (i, code) in try arrayElements(initial, type, elem).enumerated() { globalInits.append("_c.\(name)[\(i)] = \(code);") }
                } else {
                    let code = try initializer(initial, type)
                    globalInits.append("_c.\(name) = \(code);")
                    if code.hasPrefix("md_u._q"), code.count == 10 { parameters.insert(d.name) }
                }
            }
            else if language == .gles {
                if case .array(let elem, let count) = type {
                    guard count <= 4096 else { throw HLSLError("global array is too large") }
                    globalInits.append("for(int i = 0; i < \(count); i++) _c.\(name)[i] = \(zero(elem));")
                } else { globalInits.append("_c.\(name) = \(zero(type));") }
            }
            scopes = []
            globals[d.name] = (type, "_c.\(name)")
        }
    }

    /// A value of `type` from the registers that the passes before left, see `ConstantLayout`.
    private func fromRegisters(_ type: HType, _ slot: Int) -> String {
        func part(_ register: Int, _ parts: Substring) -> String {
            "\(language == .metal ? "_c." : "")md_u.texsize_user[\(ConstantLayout.slot(slot + register))].\(parts)"
        }
        switch type {
        case .matrix(_, let rows, let columns):
            let values = (0..<rows).flatMap { r in (0..<columns).map { part($0, "xyzw".dropFirst(r).prefix(1)) } }
            return "\(type.msl)(\(values.joined(separator: ", ")))"
        case .scalar(.bool): return "(\(part(0, "x")) != 0.0)"
        case .scalar(.float): return part(0, "x")
        default: return "\(type.msl)(\(part(0, "xyzw".prefix(max(1, type.size)))))"
        }
    }

    private func arrayType(_ type: HType, _ d: Declarator) throws -> HType {
        guard let size = d.arraySize else { return type }
        guard case .number(let text, _) = size, var n = Int(text) else { throw HLSLError("array size must be a number", line: d.line) }
        if n == 0, case .list(let items)? = d.initializer { n = items.count }
        if language != .metal && !(1...4096).contains(n) { throw HLSLError("array size out of range") }
        return .array(type, n)
    }

    private func arraySuffix(_ type: HType) -> String {
        if case .array(_, let n) = type { "[\(n)]" } else { "" }
    }

    /// Code of an initializer for `type`; `{ ... }` lists may be flat or nested.
    func initializer(_ e: Expr, _ type: HType) throws -> String {
        if case .array(let elem, let count) = type {
            let code = try arrayElements(e, type, elem).joined(separator: ", ")
            return language == .gles ? "\(elem.msl)[\(count)](\(code))" : "{\(code)}"
        }
        guard case .list(let items) = e else { return try convert(try expr(e), to: type).code }
        var scalars = try items.flatMap(flatten)[...]
        return try build(type, from: &scalars)
    }

    private func arrayElements(_ e: Expr, _ type: HType, _ elem: HType) throws -> [String] {
        guard case .list(let items) = e, case .array(_, let n) = type else { throw HLSLError("array needs a { } initializer") }
        if items.count == n { return try items.map { try initializer($0, elem) } }
        var scalars = try items.flatMap(flatten)[...]
        return try (0..<n).map { _ in try build(elem, from: &scalars) }
    }

    private func flatten(_ e: Expr) throws -> [Value] {
        if case .list(let items) = e { return try items.flatMap(flatten) }
        return components(try expr(e))
    }

    private func build(_ type: HType, from scalars: inout ArraySlice<Value>) throws -> String {
        let count = type.isMatrix ? matrixCount(type) : type.size
        guard count > 0, scalars.count >= count else { throw HLSLError("initializer has too few values") }
        let parts = try scalars.prefix(count).map { try convert($0, to: .scalar(type.kind ?? .float)).code }
        scalars = scalars.dropFirst(count)
        return count == 1 ? parts[0] : "\(type.msl)(\(parts.joined(separator: ", ")))"
    }

    func matrixCount(_ type: HType) -> Int {
        if case .matrix(_, let r, let c) = type { r * c } else { 0 }
    }

    // MARK: Functions

    private func function(_ decl: FuncDecl) throws {
        let msl = "fn_" + decl.name
        functions[decl.name, default: []].append(Function(decl: decl, msl: msl))
        let params = [language == .metal ? "thread MDContext& _c" : "inout MDContext _c"] + decl.params.map { p in
            let ref = p.qualifiers.contains("out") || p.qualifiers.contains("inout")
            if language != .metal {
                return "\(ref ? "inout " : "")\(p.type.msl) \(mslName(p.name))\(arraySuffix(p.type))"
            }
            return "\(ref ? "thread " : "")\(p.type.msl)\(ref ? "&" : "") \(mslName(p.name))\(arraySuffix(p.type))"
        }
        let header = "\(decl.returnType.msl) \(msl)(\(params.joined(separator: ", ")))"
        guard let body = decl.body else {
            functionCode.append(header + ";")
            return
        }
        scopes = [Dictionary(decl.params.map { ($0.name, ($0.type, mslName($0.name))) }, uniquingKeysWith: { a, _ in a })]
        returnType = decl.returnType
        let code = try body.map { try stmt($0, "    ") }.joined()
        scopes = []
        returnType = nil
        functionCode.append("\(header) {\n\(code)}\n")
    }

    private func shaderBody(_ body: [Stmt]) throws {
        var inputs: [(String, HType)] = [("uv", .vector(.float, 2)), ("uv_orig", .vector(.float, 2)), ("rad", .float), ("ang", .float),
                                         ("hue_shader", .vector(.float, 3)), ("ret", .vector(.float, 3))]
        if hasHue { inputs += "abcd".map { ("hue_\($0)", .vector(.float, 3)) } }
        scopes = [Dictionary(uniqueKeysWithValues: inputs.map { ($0.0, ($0.1, $0.0)) })]
        // In MilkDrop's composite shaders `uv_orig` is another name of `uv`, so it follows what the preset does to `uv`.
        // The default composite finds the place of the video echo there.
        if stage == .comp, !allowInternal { scopes[0]["uv_orig"] = (.vector(.float, 2), "uv") }
        bodyCode = try body.map { try stmt($0, "    ") }.joined()
        scopes = []
    }

    // MARK: Statements

    private func stmt(_ s: Stmt, _ indent: String) throws -> String {
        switch s {
        case .block(let items):
            scopes.append([:])
            defer { scopes.removeLast() }
            return "\(indent){\n" + (try items.map { try stmt($0, indent + "    ") }.joined()) + "\(indent)}\n"
        case .decl, .expr:
            return indent + (try inline(s)) + ";\n"
        case .ifElse(let cond, let then, let other):
            var code = "\(indent)if (\(try condition(expr(cond))))\n" + (try nested(then, indent))
            if let other { code += "\(indent)else\n" + (try nested(other, indent)) }
            return code
        case .forLoop(let initial, let cond, let step, let body):
            scopes.append([:])
            defer { scopes.removeLast() }
            let parts = [try initial.map(inline) ?? "", try cond.map { try condition(expr($0)) } ?? "", try step.map { try expr($0, statement: true).code } ?? ""]
            return "\(indent)for (\(parts.joined(separator: "; ")))\n" + (try nested(body, indent))
        case .whileLoop(let cond, let body):
            return "\(indent)while (\(try condition(expr(cond))))\n" + (try nested(body, indent))
        case .doWhile(let body, let cond):
            return "\(indent)do\n" + (try nested(body, indent)) + "\(indent)while (\(try condition(expr(cond))));\n"
        case .ret(let value):
            guard let returnType else { return "\(indent)return float4(ret, md_in.color.a);\n" }
            guard let value else { return "\(indent)return;\n" }
            return "\(indent)return \(try convert(try expr(value), to: returnType).code);\n"
        case .breakLoop: return "\(indent)break;\n"
        case .continueLoop: return "\(indent)continue;\n"
        case .discard: return indent + (language == .metal ? "discard_fragment();\n" : "discard;\n")
        case .empty: return ""
        }
    }

    /// A statement in its own scope, always in braces.
    private func nested(_ s: Stmt, _ indent: String) throws -> String {
        if case .block = s { return try stmt(s, indent) }
        return try stmt(.block([s]), indent)
    }

    /// A declaration or expression statement without the `;`.
    private func inline(_ s: Stmt) throws -> String {
        switch s {
        case .expr(let e): return try expr(e, statement: true).code
        case .decl(let decl):
            var parts: [String] = []
            for d in decl.declarators {
                let type = try arrayType(decl.type, d)
                let name = mslName(d.name)
                let initial = try d.initializer.map { try initializer($0, type) } ?? zero(type)
                parts.append("\(name)\(arraySuffix(type)) = \(initial)")
                scopes[scopes.count - 1][d.name] = (type, name)
                if let e = d.initializer, dividesByParameter(e) { quotients.insert(name) }
            }
            return "\(language != .gles && decl.qualifiers.contains("const") ? "const " : "")\(decl.type.msl) " + parts.joined(separator: ", ")
        default: throw HLSLError("unexpected statement")
        }
    }

    private func dividesByParameter(_ e: Expr) -> Bool {
        switch e {
        case .binary("/", _, .ident(let name, _)) where parameters.contains(name) || MSLPreamble.uniforms[name]?.1.hasPrefix("md_u._q") == true: true
        case .binary(_, let a, let b): dividesByParameter(a) || dividesByParameter(b)
        case .unary(_, let a), .cast(_, let a), .member(let a, _): dividesByParameter(a)
        case .call(_, let arguments, _): arguments.contains { dividesByParameter($0) }
        default: false
        }
    }

    private func zero(_ type: HType) -> String {
        if case .array(let element, let count) = type {
            if language == .gles {
                return "\(element.msl)[\(count)](" + Array(repeating: zero(element), count: count).joined(separator: ",") + ")"
            }
            return language == .d3d ? "(\(element.msl)[\(count)])0" : "{}"
        }
        if language == .d3d { return "((\(type.msl))0)" }
        return "\(type.msl)(0)"
    }

    // MARK: Output

    /// `md_far` and `md_greater`, which do nothing special in a shader without a function that gives infinities.
    /// `names`: `ShaderMath.names` of the code.
    func infinityFunctions(_ names: Set<String>) -> String {
        let divides = !names.isDisjoint(with: ["md_div", "md_inverseRoot", "md_tan", "md_tanOrNone", "md_rcp", "md_rsq", "md_inverseLength"])
        let hasInfinity = stage == .warp || divides || names.contains { $0.hasPrefix("md_log") }
        let missing = Self.canMiss(names)
        let inline = language == .metal ? "inline " : ""
        let functions = [
            hasInfinity
                ? "\(inline)float2 md_near(float2 uv) { return uv * step(abs(uv), float2(1e32, 1e32)); }"
                : "#define md_near(uv) (uv)",
            samplesLevels && divides
                ? "\(inline)float2 md_far(float2 uv, float2 pixel) { float2 p = md_near(uv); return abs(p.x) + abs(p.y) < 1e15 ? p : pixel * 4096.0; }"
                : samplesLevels && stage == .warp
                ? "\(inline)float2 md_far(float2 uv, float2 pixel) { return uv * step(abs(uv), float2(1e15, 1e15)); }"
                : "#define md_far(uv, pixel) (uv)",
            // The last test is for a missing coordinate, about 1e34. `length` of a quotient by 0 is a real infinity.
            // Clamping one number up and the other down makes two infinities of one sign greater than each other.
            language == .gles && divides && stage == .comp && !missing
                ? "bool md_greater(float a, float b) { return max(a, -1e20) > min(b, 1e20); }"
                : language == .gles && (divides || stage == .warp)
                ? "bool md_greater(float a, float b) { float m = max(abs(a), abs(b)); return max(a, -1e20) > min(b, 1e20) || (m > 1e32 && m < 1e38); }"
                : divides || stage == .warp
                ? "\(inline)bool md_greater(float a, float b) { float m = max(abs(a), abs(b)); return a > b || min(a, b) > 1e20 || max(a, b) < -1e20 || (m > 1e32 && m < 1e38); }"
                : "#define md_greater(a, b) ((a) > (b))",
            "\(inline)float md_seen(float x) { float a = abs(x); return a > 1e32 && a < 1e38 ? 0.0 : x; }",
            "#define md_fraction \(hasInfinity ? "md_frac" : "fract")",
        ]
        return (stage == .warp ? [placeFunction] + functions : functions).joined(separator: "\n")
    }

    /// The pixel for `md_far`, 0 where the warp mesh has no place for it (`WarpMesh.move`): it reads the first pixel then.
    func farPixel(_ position: String) -> String {
        samplesLevels && stage == .warp ? "\(position) * step(abs(md_place.x) + abs(md_place.y), 1e15)" : position
    }

    /// The warp mesh has NaN where it has no coordinates. Shader compilers may do anything with NaN, so shaders calculate
    /// with -1e34 instead. That does what NaN does in Direct3D 9: times 0 it is 0, a color of it is 0, a texture gives
    /// its first pixel, and it is both greater and less than anything (`infinityFunctions`). It is larger than the 1e30 that stands
    /// for infinity, so that the two can be told apart. The mesh itself cannot have this number: on the edge of a
    /// triangle a corner counts 0 times, and 0 times NaN is still NaN.
    var placeFunction: String {
        let (bits, inline) = switch language {
        case .metal: ("as_type<uint>", "inline ")
        case .d3d: ("asuint", "")
        case .gles: ("floatBitsToUint", "")
        }
        return "\(inline)float md_placed(float x) { return (\(bits)(x) & 0x7fffffffu) > 0x7f800000u ? -1e34 : x; }"
    }
    var place: String {
        "float2 md_place = " + (stage == .warp ? "float2(md_placed(md_in.uv.x), md_placed(md_in.uv.y));" : "md_in.uv;")
    }

    /// Whether a function of the shader has no result for infinity.
    static func canMiss(_ names: Set<String>) -> Bool {
        names.contains { $0 == "md_fraction" || $0 == "md_acos" || $0 == "md_asin" || $0.hasSuffix("OrNone") }
    }

    /// A color made of a missing number is 0, also after `abs`: where the warp mesh has no coordinates, and in shaders
    /// with a function that has no result for infinity.
    func nowhereResult(_ names: Set<String>) -> String {
        let missing = Self.canMiss(names)
            ? "    \(["x", "y", "z"].map { "ret.\($0) = md_seen(ret.\($0));" }.joined(separator: " "))\n" : ""
        guard stage == .warp else { return missing }
        let parts = ["x", "y", "z"].map { "ret.\($0) = abs(ret.\($0)) < 1e6 ? ret.\($0) : 0.0;" }
        return missing + "    if (abs(md_place.x) + abs(md_place.y) > 1e15) { \(parts.joined(separator: " ")) }\n"
    }

    private func assemble() -> String {
        let builtinTextures = MSLPreamble.textures.map { "texture\($0.is3D ? "3d" : "2d")<float> md_\($0.name);" }
        let userTextureMembers = userTextures.indices.map { "texture2d<float> md_user\($0);" }
        let contextMembers = ["constant ShaderUniforms& md_u;", "sampler md_smain;"] + builtinTextures + userTextureMembers + ["float2 md_pixel;"] + members
        let textureParams = MSLPreamble.textures.enumerated().map { i, t in "texture\(t.is3D ? "3d" : "2d")<float> md_\(t.name) [[texture(\(i))]]" }
            + userTextures.indices.map { "texture2d<float> md_user\($0) [[texture(\(MSLPreamble.textures.count + $0))]]" }
        let params = ["MDVaryings md_in [[stage_in]]", "constant ShaderUniforms& md_u [[buffer(1)]]"] + textureParams + ["sampler md_smain [[sampler(0)]]"]
        let contextValues = ["md_u", "md_smain"] + MSLPreamble.textures.map { "md_\($0.name)" } + userTextures.indices.map { "md_user\($0)" }
        let lines = [
            "MDContext _c = {\(contextValues.joined(separator: ", "))};",
            place,
            "_c.md_pixel = \(farPixel("md_in.position.xy"));",
        ] + globalInits + [
            "float2 uv = md_place;",
            "float2 uv_orig = md_in.uv_orig;",
        ] + polarDeclarations + [
            "float3 hue_shader = md_in.color.rgb;",
            "float3 ret = float3(0);",
        ]
        return MSLPreamble.source + infinityFunctions(ShaderMath.names(functionCode + globalInits + [bodyCode])) + "\n"
            + "struct MDContext {\n" + contextMembers.map { "    \($0)\n" }.joined() + "};\n\n"
            + functionCode.joined(separator: "\n") + "\n"
            + "fragment float4 md_fragment(\(params.joined(separator: ",\n    "))) {\n"
            + lines.map { "    \($0)\n" }.joined()
            + bodyCode + nowhereResult(ShaderMath.names(functionCode + globalInits + [bodyCode]))
            + "    return float4(ret, md_in.color.a);\n}\n"
    }

    // MARK: Function lookup

    /// The user function `name` that takes `count` arguments.
    func userFunction(_ name: String, count: Int) -> (FuncDecl, String)? {
        guard let f = functions[name]?.last(where: { $0.decl.params.count == count }) else { return nil }
        return (f.decl, f.msl)
    }
}
