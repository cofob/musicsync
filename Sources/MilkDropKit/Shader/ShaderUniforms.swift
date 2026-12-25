#if os(Android)
import Android
#elseif os(WASI)
import WASILibc
#else
import Foundation
#endif
#if canImport(simd)
import simd
#else
/// The GPU constant buffer stores four contiguous column vectors per matrix.
public struct simd_float4x4: Sendable, BitwiseCopyable {
    var columns: (SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>)
    static func * (l: Self, r: Self) -> Self {
        func apply(_ v: SIMD4<Float>) -> SIMD4<Float> {
            let (x, y, z, w) = l.columns
            return (x * v.x + y * v.y) + (z * v.z + w * v.w)
        }
        let (x, y, z, w) = r.columns
        return Self(columns: (apply(x), apply(y), apply(z), apply(w)))
    }
}
private let matrix_identity_float4x4 = simd_float4x4(columns: (
    SIMD4(1,0,0,0), SIMD4(0,1,0,0), SIMD4(0,0,1,0), SIMD4(0,0,0,1)))
#endif

/// Per-frame values the renderer knows; `ShaderUniforms(frame)` derives the rest.
public struct ShaderFrame: Sendable {
    /// Render texture size in pixels.
    public var size = SIMD2<Float>(1, 1)
    /// aspectx, aspecty as butterchurn computes them.
    public var aspect = SIMD2<Float>(1, 1)
    public var time: Float = 0, fps: Float = 60, frame: Float = 0, progress: Float = 0
    /// Since the preset came on the screen, if not `time`: the `time` of its shaders. Their other clocks go on from preset to preset.
    public var presetTime: Float?
    public var bass: Float = 1, mid: Float = 1, treb: Float = 1, vol: Float = 1
    public var bassAtt: Float = 1, midAtt: Float = 1, trebAtt: Float = 1, volAtt: Float = 1
    /// q1...q32; missing values read as 0.
    public var q = [Float](repeating: 0, count: 32)
    public var randPreset = SIMD4<Float>(0, 0, 0, 0)
    /// New random values each frame.
    public var randFrame = SIMD4<Float>(0, 0, 0, 0)
    /// rot_s1 … rot_rand4; missing ones are the identity.
    public var rotations: [simd_float4x4] = []
    public var decay: Float = 0.98, gammaAdj: Float = 2, echoZoom: Float = 2, echoAlpha: Float = 0, echoOrient: Float = 0, fShader: Float = 0
    public var invert = false, brighten = false, darken = false, solarize = false
    /// Already clamped by the renderer as MilkDrop does.
    public var blurMin = SIMD3<Float>(0, 0, 0), blurMax = SIMD3<Float>(1, 1, 1)
    /// Same order as `TranslatedShader.userTextures`.
    public var userTextureSizes: [SIMD2<Float>] = []
    /// For the composite without a shader, see `SceneSimulation.fixedPasses`: how often its first color counts, and four
    /// colors of four corners.
    public var passRepeats: Float = 0, passColors: [SIMD4<Float>] = []

    public init() {}
}

/// Four rotation matrices per group: static, slow, fast, very fast, ultra fast, random each frame.
public typealias ShaderRotations = (
    simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4,
    simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4,
    simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4, simd_float4x4
)

/// `texsize_<name>` of each user texture.
public typealias ShaderUserTexsizes = (
    SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>,
    SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>, SIMD4<Float>
)

/// The fragment (and vertex) `buffer(1)` of every translated shader, laid out exactly as the MSL `ShaderUniforms`.
public struct ShaderUniforms: Sendable {
    public var texsize, aspect, timing, audio, audioAtt: SIMD4<Float>
    public var qa, qb, qc, qd, qe, qf, qg, qh: SIMD4<Float>
    public var randPreset, randFrame: SIMD4<Float>
    public var roamCos, roamSin, slowRoamCos, slowRoamSin: SIMD4<Float>
    public var blurMin, blurMax, blurScale, blurBias: SIMD4<Float>
    public var texsizeNoiseLQ, texsizeNoiseMQ, texsizeNoiseHQ, texsizeNoiseLQLite, texsizeNoiseVolLQ, texsizeNoiseVolHQ: SIMD4<Float>
    /// decay, gammaAdj, echoZoom, echoAlpha.
    public var compA: SIMD4<Float>
    /// echoOrient, fShader, mirror feedback, repeats of the first pass without a comp shader.
    public var compB: SIMD4<Float>
    /// invert, brighten, darken, solarize as 0 or 1.
    public var compFlags: SIMD4<Float>
    /// Each is the column-vector form of MilkDrop's float4x3 matrix; the shader reads the top three rows.
    public var rot: ShaderRotations
    public var texsizeUser: ShaderUserTexsizes

    public init(_ f: ShaderFrame) {
        func size(_ s: SIMD2<Float>) -> SIMD4<Float> { SIMD4(s.x, s.y, 1 / s.x, 1 / s.y) }
        func roam(_ fn: (Float) -> Float, _ speeds: SIMD4<Float>, _ phases: SIMD4<Float>) -> SIMD4<Float> {
            let a = speeds * f.time + phases
            return SIMD4(fn(a.x), fn(a.y), fn(a.z), fn(a.w)) * 0.5 + 0.5
        }
        let q = f.q + [Float](repeating: 0, count: max(0, 32 - f.q.count))
        let qv = (0..<8).map { SIMD4(q[$0 * 4], q[$0 * 4 + 1], q[$0 * 4 + 2], q[$0 * 4 + 3]) }
        let fast = SIMD4<Float>(0.329, 1.293, 5.07, 20.051), fastPhases = SIMD4<Float>(1.2, 3.9, 2.5, 5.4)
        let slow = SIMD4<Float>(0.005, 0.0085, 0.0133, 0.0217), slowPhases = SIMD4<Float>(2.7, 5.3, 4.5, 3.8)
        let noise = SIMD4<Float>(256, 256, 1.0 / 256, 1.0 / 256), noiseLite = SIMD4<Float>(32, 32, 1.0 / 32, 1.0 / 32)
        texsize = size(f.size)
        aspect = size(f.aspect)
        timing = SIMD4(f.presetTime ?? f.time, f.fps, f.frame, f.progress)
        audio = SIMD4(f.bass, f.mid, f.treb, f.vol)
        audioAtt = SIMD4(f.bassAtt, f.midAtt, f.trebAtt, f.volAtt)
        (qa, qb, qc, qd, qe, qf, qg, qh) = (qv[0], qv[1], qv[2], qv[3], qv[4], qv[5], qv[6], qv[7])
        randPreset = f.randPreset
        randFrame = f.randFrame
        roamCos = roam(roundedCos, fast, fastPhases)
        roamSin = roam(roundedSin, fast, fastPhases)
        slowRoamCos = roam(roundedCos, slow, slowPhases)
        slowRoamSin = roam(roundedSin, slow, slowPhases)
        blurMin = SIMD4(f.blurMin, 0)
        blurMax = SIMD4(f.blurMax, 0)
        blurScale = blurMax - blurMin
        blurBias = blurMin
        (texsizeNoiseLQ, texsizeNoiseMQ, texsizeNoiseHQ) = (noise, noise, noise)
        (texsizeNoiseLQLite, texsizeNoiseVolLQ, texsizeNoiseVolHQ) = (noiseLite, noiseLite, noiseLite)
        compA = SIMD4(f.decay, f.gammaAdj, f.echoZoom, f.echoAlpha)
        compB = SIMD4(f.echoOrient, f.fShader, 0, f.passRepeats)
        compFlags = SIMD4(f.invert ? 1 : 0, f.brighten ? 1 : 0, f.darken ? 1 : 0, f.solarize ? 1 : 0)
        let identity = matrix_identity_float4x4
        rot = (identity, identity, identity, identity, identity, identity, identity, identity, identity, identity, identity, identity,
               identity, identity, identity, identity, identity, identity, identity, identity, identity, identity, identity, identity)
        let zero = SIMD4<Float>(0, 0, 0, 0)
        texsizeUser = (zero, zero, zero, zero, zero, zero, zero, zero, zero, zero, zero, zero, zero, zero, zero, zero)
        withUnsafeMutableBytes(of: &rot) { raw in
            for (i, m) in f.rotations.prefix(24).enumerated() { raw.storeBytes(of: m, toByteOffset: i * MemoryLayout<simd_float4x4>.stride, as: simd_float4x4.self) }
        }
        withUnsafeMutableBytes(of: &texsizeUser) { raw in
            for (i, color) in f.passColors.prefix(16).enumerated() { raw.storeBytes(of: color, toByteOffset: i * 16, as: SIMD4<Float>.self) }
            for (i, s) in f.userTextureSizes.prefix(16).enumerated() { raw.storeBytes(of: size(s), toByteOffset: i * 16, as: SIMD4<Float>.self) }
        }
    }

    /// One of MilkDrop's rot_* matrices.
    static func rotation(angles: SIMD3<Float>, translation: SIMD3<Float>) -> simd_float4x4 {
        let (sx, cx) = (roundedSin(angles.x), roundedCos(angles.x))
        let (sy, cy) = (roundedSin(angles.y), roundedCos(angles.y))
        let (sz, cz) = (roundedSin(angles.z), roundedCos(angles.z))
        let x = [SIMD4<Float>(1, 0, 0, 0), SIMD4(0, cx, sx, 0), SIMD4(0, -sx, cx, 0), SIMD4(0, 0, 0, 1)]
        let y = [SIMD4<Float>(cy, 0, -sy, 0), SIMD4(0, 1, 0, 0), SIMD4(sy, 0, cy, 0), SIMD4(0, 0, 0, 1)]
        let z = [SIMD4<Float>(cz, sz, 0, 0), SIMD4(-sz, cz, 0, 0), SIMD4(0, 0, 1, 0), SIMD4(0, 0, 0, 1)]
        let t = [SIMD4<Float>(1, 0, 0, 0), SIMD4(0, 1, 0, 0), SIMD4(0, 0, 1, 0), SIMD4(translation, 1)]
        let m = product(product(product(x, t), z), y)
        return simd_float4x4(columns: (m[0], m[1], m[2], m[3]))
    }

    /// `D3DXMatrixMultiply`, with its order of the sums: another one gives other last bits.
    private static func product(_ a: [SIMD4<Float>], _ b: [SIMD4<Float>]) -> [SIMD4<Float>] {
        (0..<4).map { row in
            let x = b[0] * a[row].x, y = b[1] * a[row].y, z = b[2] * a[row].z, w = b[3] * a[row].w
            return row == 0 || row == 3 ? (x + y) + (z + w) : ((x + y) + z) + w
        }
    }
}
