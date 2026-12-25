#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// How projectM goes from one preset to the next: one of six effects over the pictures of both, with two random whole numbers. The GPU has
/// `effectSource` in `Renderer/ProjectM.hpp`.
struct PMEffect {
    /// In the order of projectM.
    enum Kind: Int32, CaseIterable { case circle = 1, clouds, fade, line, fold, zoom }
    let kind: Kind
    private let first: Float, second: Float

    init(_ kind: Kind, _ first: Int32, _ second: Int32) {
        self.kind = kind
        (self.first, self.second) = (Float(first), Float(second))
    }

    /// `part`: how much of its time is over. The effects are slow at the start and at the end.
    static func progress(_ part: Double) -> Float { Float((1 - cos(part * .pi)) * 0.5) }

    /// What the shader needs for a progress.
    func numbers(_ progress: Float) -> SIMD3<Float> {
        func rest(_ x: Float, _ size: Float) -> Float { x - size * (x / size).rounded(.down) }
        switch kind {
        case .circle:
            // Whether the new picture is inside, the width of the edge, and the place of its inner side.
            let grows = rest(first * 0.01, 2) < 1, width = rest(second * 0.001, 0.1) + 0.05
            return SIMD3(grows ? 1 : 0, width, (grows ? progress : 1 - progress) * (1 + width) - width)
        case .clouds: return SIMD3(first * 0.001, rest(second * 0.01, 7) * 4 + 4, 0)
        case .fade: return SIMD3()
        case .line:
            let angle = (90 - rest(first, 360)) * .pi / 180
            let root = Float(2).squareRoot()
            return SIMD3(cosf(angle) / root, -sinf(angle) / root, rest(second * 0.001, 0.3) + 0.1)
        case .fold: return SIMD3(rest(first * 0.01, 4), 0, 0)
        case .zoom:
            // The share of the new picture changes quickly in the middle. The length of the blur grows and shrinks again.
            let half = 10 * (progress * 2 - 1)
            let share = progress <= 0 ? 0 : progress >= 1 ? 1 : half < 0 ? 0.5 * exp2f(half) : 0.5 * (2 - exp2f(-half))
            return SIMD3(share, 0.15 * (1 - cosf(2 * .pi * progress)), 0)
        }
    }
}
