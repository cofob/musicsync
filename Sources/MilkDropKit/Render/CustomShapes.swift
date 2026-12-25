#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// One custom shape of a preset (`shapecode_N`), as MilkDrop's DrawCustomShapes: per-frame code runs once per
/// instance, each instance starts again from the file's values, the preset's q and the t of the init code, and the
/// other variables carry over from instance to instance and frame to frame. Drawn as a triangle fan with an optional border line.
final class CustomShape: GeometryElement {
    /// Variables read after per-frame code.
    private enum Key: Int, CaseIterable {
        case sides, x, y, rad, ang, r, g, b, a, r2, g2, b2, a2, border_r, border_g, border_b, border_a
        case thick, textured, tex_zoom, tex_ang, additive
    }

    let eq: ElementEquations
    let programs: [EELProgram], isIndependent: Bool
    var scope: EELScope { eq.scope }
    /// The code, and about what the vertices need.
    var cost: Int { frameCode.code.count + 40 }
    private let frameCode: EELProgram
    private let slots: [Int]
    private let instanceSlot: Int, numInstSlot: Int

    init(_ shape: Preset.Shape, globals: EELGlobals, q: [Double] = [], frame: FrameGlobals, random: @escaping () -> Double) throws {
        let eq = try ElementEquations(values: shape.values.filter { $0.key != "enabled" && PresetKeys.shape[$0.key] != nil }, initCode: shape.initCode, globals: globals, q: q, frame: frame, random: random)
        self.eq = eq
        let scope = eq.scope
        frameCode = scope.compileOrSkip(shape.frameCode)
        programs = [frameCode]
        slots = Key.allCases.map { scope.slot("\($0)") }
        instanceSlot = scope.slot("instance")
        numInstSlot = scope.slot("num_inst")
        eq.changed = frameCode.stored
        isIndependent = frameCode.isIndependent(fresh: eq.fresh.union([instanceSlot]), results: slots)
    }

    /// Adds all instances. `q`: the main preset's; `wrap`: its `wrap` (textured shapes); `alpha`: the preset's share.
    func add(to batch: GeometryBatch, q: [Double], wrap: Bool, frame: FrameGlobals, alpha: Double) {
        add(to: batch, ElementFrame(q: q, wrap: wrap, frame: frame, alpha: alpha))
    }

    func begin(_ now: ElementFrame) -> Int {
        eq.beginFrame(q: now.q, frame: now.frame)
        return scope[numInstSlot].clamped(1, 1024).truncatedInt ?? 0
    }

    func run(_ instances: Range<Int>, _ scope: EELScope, _ now: ElementFrame, to batch: GeometryBatch) {
        let aspect = Float(now.frame.aspect.y), pi: Float = 3.1415927, alpha = now.alpha
        let pixel = SIMD2(2 / Float(now.frame.pixels.x), 2 / Float(now.frame.pixels.y))
        /// Cosine and sine for each side. Often all instances have the same.
        struct Circle {
            var sides = 0, angle: Float = 0
            var points = [SIMD2<Float>](repeating: .zero, count: 100)
        }
        // 32-bit steps in MilkDrop's order: many edges lie on pixel centers, and rounding decides what they cover.
        func turn(_ circle: inout Circle, _ sides: Int, _ angle: Float) {
            guard sides != circle.sides || angle.bitPattern != circle.angle.bitPattern else { return }
            (circle.sides, circle.angle) = (sides, angle)
            for k in 0..<sides {
                let p = Float(k) / Float(sides) * pi * 2 + angle + pi * 0.25
                circle.points[k] = SIMD2(roundedCos(p), roundedSin(p))
            }
        }
        var outline = Circle(), texture = Circle()
        var ring = [GeometryVertex](repeating: GeometryVertex(position: .zero, color: .zero), count: 101)
        for n in instances {
            if n > instances.lowerBound { eq.reset(scope) }
            scope[instanceSlot] = Double(n)
            scope.run(frameCode)
            let v = { (key: Key) in scope[self.slots[key.rawValue]] }
            let outer = milkDropColor(v(.r2), v(.g2), v(.b2), v(.a2) * alpha), inner = milkDropColor(v(.r), v(.g), v(.b), v(.a) * alpha)
            let border = milkDropColor(v(.border_r), v(.border_g), v(.border_b), v(.border_a) * alpha)
            let isFilled = inner.w > 0 || outer.w > 0, hasBorder = v(.border_a) > 0 && border.w > 0
            guard isFilled || hasBorder else { continue }
            let sides = v(.sides).clamped(3, 100).truncatedInt ?? 3
            let rad = Float(v(.rad)), cx = Float(v(.x) * 2 - 1), cy = Float(v(.y) * -2 + 1)
            let textured = abs(v(.textured)) >= 1, thick = abs(v(.thick)) >= 1, additive = abs(v(.additive)) >= 1
            turn(&outline, sides, Float(v(.ang)))
            for k in 0..<sides {
                let c = outline.points[k]
                ring[k] = GeometryVertex(position: SIMD2(cx + rad * c.x * aspect, cy + rad * c.y), uv: SIMD2(0.5, 0.5), color: outer)
            }
            if textured, isFilled {
                let zoom = Float(v(.tex_zoom))
                turn(&texture, sides, Float(v(.tex_ang)))
                for k in 0..<sides {
                    let c = texture.points[k]
                    ring[k].uv = SIMD2(0.5 + 0.5 * c.x / zoom * aspect, 0.5 + 0.5 * c.y / zoom)
                }
            }
            ring[sides] = ring[0]
            if isFilled {
                batch.drawFan(GeometryVertex(position: SIMD2(cx, cy), uv: SIMD2(0.5, 0.5), color: inner), ring[...sides], additive: additive,
                              sampling: textured ? (now.wrap ? .wrap : .clamp) : .none)
            }
            #if !canImport(Metal)
            if hasBorder, batch.joins {
                batch.drawOutline(ring[...sides], color: border, additive: additive, thick: thick ? pixel : nil)
                continue
            }
            #endif
            if hasBorder {
                let start = batch.vertices.count
                for k in 0...sides { batch.append(GeometryVertex(position: ring[k].position, color: border)) }
                batch.draw(.lineStrip, from: start, additive: additive, thick: thick ? pixel : nil)
            }
        }
    }

    func end(_ now: ElementFrame, to batch: GeometryBatch) {}
}
