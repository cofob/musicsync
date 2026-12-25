/// The native backend owns the compiled GPU programs. The shared renderer
/// retains the matching shader metadata while two presets blend.
public final class TranslatedPreset: Sendable, PresetShaders {
    public let preset: Preset
    let warp: TranslatedShader, comp: TranslatedShader

    let sizes: [[SIMD2<Float>]]
    let hasFallback: Bool
    /// The preset in projectM's mode, which uses nothing else of this.
    let layers: (any LayerPreset)?

    init(_ preset: Preset, _ warp: TranslatedShader, _ comp: TranslatedShader,
         sizes: [[SIMD2<Float>]], hasFallback: Bool, layers: (any LayerPreset)? = nil) {
        self.layers = layers
        self.sizes = sizes
        self.hasFallback = hasFallback
        self.preset = preset
        self.warp = warp
        self.comp = comp
    }
}
