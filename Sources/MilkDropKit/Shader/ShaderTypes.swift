/// Which MilkDrop pixel shader a source is: the warp (feedback) pass or the composite (display) pass.
public enum ShaderStage: Sendable { case warp, comp }

/// A preset texture a shader samples, as named by its `sampler_<prefix_>name` declaration.
public struct UserTexture: Codable, Sendable, Hashable {
    /// Texture name without the `sampler_` and `fw_`/`fc_`/`pw_`/`pc_` prefixes (`clouds`, `rand00_smalltiled`).
    public var name: String
    /// Repeat (true) or clamp to edge (false).
    public var wrap: Bool
    /// Bilinear (true) or nearest (false) filtering.
    public var filter: Bool

    public init(name: String, wrap: Bool, filter: Bool) {
        self.name = name
        self.wrap = wrap
        self.filter = filter
    }
}

/// Source made from one preset shader, plus what the renderer must bind for it.
public struct TranslatedShader: Sendable {
    /// Complete HLSL with the function `main`, or GLSL.
    public var source: String
    /// Bound after the built-in ones (`MSLPreamble.textures`) in this order.
    public var userTextures: [UserTexture]
    /// 0...3: highest blur texture the shader samples.
    public var blurLevel: Int
    /// The shader has variables that read what earlier passes left in the registers (`ConstantLayout`).
    var readsRegisters = false
    /// Names of images of the shader that do not exist.
    var missing: Set<String> = []

    /// Made from the code of the original's compiler (`OriginalCode`).
    var isOriginal: Bool { source.contains(OriginalCode.marker) }
}

/// A shader the translator cannot handle, with the source line when known.
public struct HLSLError: Error, CustomStringConvertible {
    public var message: String
    public var line: Int

    init(_ message: String, line: Int = 0) {
        self.message = message
        self.line = line
    }

    public var description: String { line > 0 ? "line \(line): \(message)" : message }
}
