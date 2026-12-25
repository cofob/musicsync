#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif

/// `rand()` of the Microsoft C library, which MilkDrop uses for everything but `rand` in preset code.
struct CRandom {
    private var state: UInt32

    init(seed: UInt32) { state = seed }

    /// 0…32767.
    mutating func next() -> Int {
        state = state &* 214_013 &+ 2_531_011
        return Int(state >> 16 & 0x7FFF)
    }

    /// MilkDrop's FRAND: 0…1, both included.
    mutating func unit() -> Float { Float(next() % 7381) / 7380 }

    mutating func unit3() -> SIMD3<Float> {
        let x = unit(), y = unit(), z = unit()
        return SIMD3(x, y, z)
    }

    mutating func unit4() -> SIMD4<Float> {
        let xyz = unit3()
        return SIMD4(xyz, unit())
    }
}

/// The renderer's random numbers. With a seed each purpose has a stream of its own, and the reference build of the
/// original (scripts/milkdrop-original-prepare.py) starts the same streams, so that both draw the same picture.
struct RandomStreams {
    /// `rand` of preset code, in 0…1.
    let code: () -> Double
    private let seed: UInt32?

    /// Without a seed; `code` also starts the other streams.
    init(_ code: @escaping () -> Double) {
        self.code = code
        seed = nil
    }

    init(seed: UInt32) {
        code = Self.mersenneTwister(seed)
        self.seed = seed
    }

    enum Purpose {
        /// Texture 0…5: lq, lq_lite, mq, hq, volume lq, volume hq.
        case noise(Int)
        case preset, blend
        /// The image of `rand00`…`rand15`.
        case image(Int)
        case frame(Int)
        /// rot_rand1…4 as 0…3.
        case rotation(frame: Int, Int)
    }

    func stream(_ purpose: Purpose) -> CRandom {
        guard let seed else { return CRandom(seed: UInt32(truncatingIfNeeded: Int64(code() * 0x1p32))) }
        let offset: Int = switch purpose {
        case .noise(let n): 100 + n
        case .preset: 300
        case .blend: 400
        case .image(let slot): 500 + slot
        case .frame(let n): 1000 + n
        case .rotation(let frame, let n): 100_000 + 4 * frame + n
        }
        return CRandom(seed: (seed &- 1) &* 1_000_003 &+ UInt32(truncatingIfNeeded: offset))
    }

    /// NS-EEL2's `genrand_int32` over its largest value.
    static func mersenneTwister(_ seed: UInt32) -> () -> Double {
        var state = [seed]
        for i in 1..<624 { state.append(1_812_433_253 &* (state[i - 1] ^ state[i - 1] >> 30) &+ UInt32(i)) }
        var next = 624
        return {
            if next == 624 {
                for k in 0..<624 {
                    let y = state[k] & 0x8000_0000 | state[(k + 1) % 624] & 0x7FFF_FFFF
                    state[k] = state[(k + 397) % 624] ^ y >> 1 ^ (y & 1 == 0 ? 0 : 0x9908_B0DF)
                }
                next = 0
            }
            var y = state[next]
            next += 1
            y ^= y >> 11
            y ^= y << 7 & 0x9D2C_5680
            y ^= y << 15 & 0xEFC6_0000
            y ^= y >> 18
            return Double(y) * (1 / 4_294_967_295)
        }
    }
}

/// The random values of one preset, as MilkDrop's RandomizePresetVars makes them.
struct PresetRandom {
    /// `rand_preset`.
    let shader: SIMD4<Float>
    /// Of rot_s1 … rot_uf4: a translation, start angles and speeds, which grow with the number.
    private let rotations: [(translation: SIMD3<Float>, base: SIMD3<Float>, speed: SIMD3<Float>)]

    init(_ streams: RandomStreams) {
        var r = streams.stream(.preset)
        shader = r.unit4()
        rotations = (0..<20).map { k in
            let translation = r.unit3() * 2 - 1, base = r.unit3() * 6.28
            return (translation, base, (r.unit3() * 2 - 1) * (0.9 * roundedPow(Float(k) / 8, 3.2)))
        }
    }

    /// Angles and translations of all 24 matrices at `time`; the last four are new in each frame.
    func matrices(time: Float, frame: Int, _ streams: RandomStreams) -> [(angles: SIMD3<Float>, translation: SIMD3<Float>)] {
        rotations.map { ($0.base + $0.speed * time, $0.translation) } + (0..<4).map { n in
            var r = streams.stream(.rotation(frame: frame, n))
            let angles = r.unit3() * 6.28
            // Arguments of one call, which the compiler of the original evaluates from the last.
            let z = r.unit(), y = r.unit(), x = r.unit()
            return (angles, SIMD3(x, y, z))
        }
    }
}
