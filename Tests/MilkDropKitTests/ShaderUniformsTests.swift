@testable import MilkDropKit
import simd
import Testing

@Suite struct ShaderUniformsTests {
    @Test func derivedValues() {
        var frame = ShaderFrame()
        frame.size = SIMD2(800, 400)
        frame.aspect = SIMD2(0.5, 1)
        frame.q = (1...32).map(Float.init)
        frame.blurMin = SIMD3(0.1, 0.2, 0.3)
        frame.blurMax = SIMD3(0.9, 0.8, 0.7)
        frame.userTextureSizes = [SIMD2(256, 128)]
        frame.invert = true
        let u = ShaderUniforms(frame)
        #expect(u.texsize == SIMD4(800, 400, 1.0 / 800, 1.0 / 400))
        #expect(u.aspect == SIMD4(0.5, 1, 2, 1))
        #expect(u.qa == SIMD4(1, 2, 3, 4) && u.qh == SIMD4(29, 30, 31, 32))
        #expect(abs(u.blurScale.x - 0.8) < 1e-6 && u.blurBias.z == 0.3)
        // MilkDrop's roam values have a phase each.
        #expect(abs(u.roamCos.x - (0.5 + 0.5 * cosf(1.2))) < 1e-6 && abs(u.slowRoamSin.w - (0.5 + 0.5 * sinf(3.8))) < 1e-6)
        #expect(u.texsizeNoiseLQ == SIMD4(256, 256, 1.0 / 256, 1.0 / 256) && u.texsizeNoiseVolHQ.x == 32)
        #expect(u.compA == SIMD4(0.98, 2, 2, 0) && u.compFlags == SIMD4(1, 0, 0, 0))
        #expect(u.texsizeUser.0 == SIMD4(256, 128, 1.0 / 256, 1.0 / 128) && u.texsizeUser.1 == .zero)
        #expect(u.randFrame == frame.randFrame)
    }

    @Test func rotationsAreRigid() {
        let m = ShaderUniforms.rotation(angles: SIMD3(0.3, 1.2, 2.5), translation: SIMD3(0.1, 0.2, 0.3))
        func xyz(_ v: SIMD4<Float>) -> SIMD3<Float> { SIMD3(v.x, v.y, v.z) }
        let r = simd_float3x3(columns: (xyz(m.columns.0), xyz(m.columns.1), xyz(m.columns.2)))
        #expect(abs(r.determinant - 1) < 1e-4)
    }
}
