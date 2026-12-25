import Foundation
@testable import MilkDropKit
import Testing

@Suite struct PresetFileTests {
    static let sample = """
    [preset00]
    fRating=3.000000
    fDecay=0.950000
    nWaveMode=5
    bTexWrap=0
    nMotionVectorsX=12.000000
    MILKDROP_PRESET_VERSION=201
    wavecode_1_enabled=1
    wavecode_1_bSpectrum=1
    shapecode_3_num_inst=4
    per_frame_2=b = 2;
    per_frame_1=a = 1;
    per_frame_init_1=q1 = 3;
    per_pixel_1=zoom = zoom + rad*0.1;
    wave_1_per_point1=x = sample;
    shape_3_per_frame1=ang = instance;
    warp_1=`shader_body {
    warp_2=`  ret = tex2D(sampler_main, uv).xyz;
    warp_3=`}
    """

    @Test func readsValuesAndCode() {
        let p = PresetFile.parse(Self.sample, name: "Test")
        #expect(p.version == 2)
        #expect(p.values["decay"] == Double(Float(0.95)))  // MilkDrop keeps settings in 32 bits
        #expect(p.values["wave_mode"] == 5)
        #expect(p.values["wrap"] == 0)
        #expect(p.values["mv_x"] == 12)
        #expect(p.values["zoom"] == 1)  // default
        #expect(p.frameCode == "a = 1;b = 2;")
        #expect(p.initCode == "q1 = 3;")
        #expect(p.pixelCode == "zoom = zoom + rad*0.1;")
        #expect(p.waves[1].isEnabled && p.waves[1].values["spectrum"] == 1 && p.waves[1].values["samples"] == 512)
        #expect(p.waves[1].pointCode == "x = sample;")
        #expect(!p.waves[0].isEnabled)
        #expect(p.shapes[3].values["num_inst"] == 4)
        #expect(p.shapes[3].frameCode == "ang = instance;")
        #expect(p.warp == "shader_body {\n  ret = tex2D(sampler_main, uv).xyz;\n}")
        #expect(p.comp.contains("ret = tex2D(sampler_main, uv).xyz;"))  // MilkDrop's default for a preset with shaders
    }

    /// As MilkDrop: `mv_a` comes from `bMotionVectorsOn` (off when missing) unless the file has `mv_a`.
    @Test func motionVectorAlpha() {
        #expect(PresetFile.parse("[preset00]", name: "T").values["mv_a"] == 0)
        #expect(PresetFile.parse("bMotionVectorsOn=1", name: "T").values["mv_a"] == 1)
        #expect(PresetFile.parse("bMotionVectorsOn=0\nmv_a=0.5", name: "T").values["mv_a"] == 0.5)
    }

    @Test func numbersLikeParseFloat() {
        #expect(PresetFile.number("1.5f") == 1.5)
        #expect(PresetFile.number(" -2 ") == -2)
        #expect(PresetFile.number("x") == nil)
    }

    @Test func numberedBlocksUseFirstEntryAndStopAtMissingLine() {
        let preset = PresetFile.parse("""
        per_frame_2=b=2;
        per_frame_1=a=1;
        per_frame_1=a=9;
        per_frame_4=b=9;
        wave_0_per_point1=x=sample;
        wave_0_per_point3=x=0;
        shape_0_per_frame2=ang=1;
        """, name: "Numbered")
        #expect(preset.frameCode == "a=1;b=2;")
        #expect(preset.waves[0].pointCode == "x=sample;")
        #expect(preset.shapes[0].frameCode.isEmpty)
    }

    @Test func shaderVersionControlsEachPass() {
        let shaders = "\nwarp_1=`shader_body { ret=1; }\ncomp_1=`shader_body { ret=0; }"
        let legacy = PresetFile.parse(shaders, name: "Legacy")
        #expect(legacy.warp.isEmpty && legacy.comp.isEmpty)
        let v200 = PresetFile.parse("MILKDROP_PRESET_VERSION=200\nPSVERSION=0" + shaders, name: "2.0")
        #expect(v200.warp.isEmpty && v200.comp.isEmpty)
        let v201 = PresetFile.parse("MILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=0\nPSVERSION_COMP=2" + shaders, name: "2.1")
        #expect(v201.warp.isEmpty && !v201.comp.isEmpty)
    }

    @Test func bundledPresetsParse() throws {
        let folder = try #require(MilkDropResources.presets)
        let files = try FileManager.default.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil).filter { $0.pathExtension == "milk" }
        var shaders = 0, code = 0
        for file in files {
            let p = try PresetFile.load(file)
            if !p.warp.isEmpty || !p.comp.isEmpty { shaders += 1 }
            if !p.frameCode.isEmpty || !p.pixelCode.isEmpty { code += 1 }
            #expect(p.waves.count == 4 && p.shapes.count == 4)
            if !p.warp.isEmpty { #expect(p.warp.contains("shader_body"), "\(p.name)") }
        }
        #expect(shaders > 200 && code > 400)
    }
}
