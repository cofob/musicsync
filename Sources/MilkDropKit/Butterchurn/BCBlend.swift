#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// The order in which the corners of the mesh go over to a new preset: from one side, in spots, or from the middle or to it.
struct BCPattern {
    private var rates: [Float], starts: [Float]

    /// `random` gives the numbers in the order of `blendPattern.js`.
    init(aspect: SIMD2<Double>, random: () -> Double) {
        let columns = BCContext.mesh.x, rows = BCContext.mesh.y, width = columns + 1, count = width * (rows + 1)
        rates = [Float](repeating: 0, count: count)
        starts = rates
        /// `band`: how much of the way is between the two presets. `place`: from 0 to 1.
        func fill(_ band: Double, _ place: (Double, Double, Int) -> Double) {
            let rate = 1 / band
            for i in 0..<count {
                let at = place(Double(i % width) / Double(columns), Double(i / width) / Double(rows), i)
                (rates[i], starts[i]) = (Float(rate * (1 + band)), Float(rate * at - rate))
            }
        }
        switch 1 + Int(3 * random()) {
        case 1:
            let angle = 6.28 * random(), c = ExactMath.cosine(angle), s = ExactMath.sine(angle)
            fill(0.1 + 0.2 * random()) { x, y, _ in ((x * aspect.x - 0.5) * c + (y * aspect.y - 0.5) * s + 0.5 - 0.5) / 2.0.squareRoot() + 0.5 }
        case 2:
            let band = 0.12 + 0.13 * random()
            var plasma = starts
            for corner in [0, columns, rows * width, rows * width + columns] { plasma[corner] = Float(random()) }
            Self.spread(&plasma, 0, columns, 0, rows, 0.25, aspect, random)
            let low = Double(plasma.min()!), scale = 1 / (Double(plasma.max()!) - low)
            fill(band) { _, _, i in (Double(plasma[i]) - low) * scale }
        default:
            let narrow = 0.14 * random(), band = 0.02 + narrow + 0.34 * random(), isInward = Int(2 * random()) == 0
            fill(band) { x, y, _ in
                let dx = (x - 0.5) * aspect.x, dy = (y - 0.5) * aspect.y, radius = 1.41421 * (dx * dx + dy * dy).squareRoot()
                return isInward ? 1 - radius : radius
            }
        }
    }

    /// Fills the middle of a rectangle and of its sides from its corners, and then its quarters.
    private static func spread(_ plasma: inout [Float], _ left: Int, _ right: Int, _ top: Int, _ bottom: Int, _ change: Double, _ aspect: SIMD2<Double>,
                               _ random: () -> Double) {
        let width = BCContext.mesh.x + 1, x = (left + right) / 2, y = (top + bottom) / 2, isWide = right - left >= 2, isHigh = bottom - top >= 2
        func at(_ x: Int, _ y: Int) -> Double { Double(plasma[y * width + x]) }
        func next(_ change: Double) -> Double { (2 * random() - 1) * change }
        let corners = (at(left, top), at(right, top), at(left, bottom), at(right, bottom))
        if isHigh {
            if left == 0 { plasma[y * width + left] = Float(0.5 * (corners.0 + corners.2) + next(change) * aspect.y) }
            plasma[y * width + right] = Float(0.5 * (corners.1 + corners.3) + next(change) * aspect.y)
        }
        if isWide {
            if top == 0 { plasma[top * width + x] = Float(0.5 * (corners.0 + corners.1) + next(change) * aspect.x) }
            plasma[bottom * width + x] = Float(0.5 * (corners.2 + corners.3) + next(change) * aspect.x)
        }
        guard isWide, isHigh else { return }
        plasma[y * width + x] = Float(0.25 * (at(x, top) + at(x, bottom) + at(left, y) + at(right, y)) + next(change))
        for (from, to) in [(top, y), (y, bottom)] {
            spread(&plasma, left, x, from, to, 0.5 * change, aspect, random)
            spread(&plasma, x, right, from, to, 0.5 * change, aspect, random)
        }
    }

    /// How much the new preset covers at each corner of the mesh. `progress`: from 0 to 1.
    func parts(_ progress: Double) -> [Double] {
        zip(rates, starts).map { BCMath.clamp(Double($0) * progress + Double($1), 0, 1) }
    }
}

/// Two presets on screen: the new one draws the frame with the numbers of both.
struct BCChange {
    let old: BCPreset
    let pattern: BCPattern
    /// Above 0 and up to 1.
    var progress: Double

    private static let mixed = [
        "decay", "wave_a", "wave_r", "wave_g", "wave_b", "wave_x", "wave_y", "wave_mystery", "ob_size", "ob_r", "ob_g", "ob_b", "ob_a", "ib_size", "ib_r",
        "ib_g", "ib_b", "ib_a", "mv_x", "mv_y", "mv_dx", "mv_dy", "mv_l", "mv_r", "mv_g", "mv_b", "mv_a", "echo_zoom", "echo_alpha", "echo_orient", "b1n",
        "b2n", "b3n", "b1x", "b2x", "b3x", "b1ed",
    ]
    private static let switched = ["wave_dots", "wave_thick", "additivewave", "wave_brighten", "darken_center", "gammaadj", "wrap", "invert", "brighten", "darken"]

    /// The part of the new preset in the numbers: slow at the start and at the end.
    var share: Double { 0.5 - 0.5 * ExactMath.cosine(progress * .pi) }

    /// All other numbers are those of the new preset.
    func numbers(_ new: BCPreset) -> [String: Double] {
        let share = share, rest = 1 - share
        var result: [String: Double] = [:]
        for name in Self.mixed { result[name] = share * new[name] + rest * old[name] }
        for name in Self.switched { result[name] = share < 0.5 ? old[name] : new[name] }
        // butterchurn reads the wrong setting of the old preset.
        result["solarize"] = share < 0.5 ? old["brighten"] : new["solarize"]
        return result
    }
}
