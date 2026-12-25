import MilkDropABI

/// A preset that is ready to show as another engine shows it: `PMPrepared` or `BCPrepared`.
protocol LayerPreset: AnyObject, Sendable {
    func scene(budget: EELBudget, random: @escaping () -> Double, referenceFPS: Double?) -> any LayerScene
}

/// What the frames of another engine get from outside.
struct LayerInput {
    var left: [Float], right: [Float]
    var size: SIMD2<Int>
    var now: Double, fps: Double, sampleRate: Double
    /// How long a preset stays, in seconds.
    var length: Double
}

/// The frames of another engine: its clock, its sound and one or two presets. `SceneSimulation` does the same for the original.
protocol LayerScene: AnyObject {
    /// false: the preset is not for this engine. Throws when the code of the preset has an error.
    func show(_ prepared: any LayerPreset, blend: Double, size: SIMD2<Int>, fps: Double, length: Double) throws -> Bool
    /// Draws a frame. nil: there is no preset, or its code used up the memory. The result tells whether two presets are on screen.
    func draw(_ output: MDFrame, _ input: LayerInput) -> Bool?
}
