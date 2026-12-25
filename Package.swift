// swift-tools-version: 6.0
import PackageDescription

#if os(Windows) || os(Linux)
// The access checks cost 6% of a frame on a PC. Debug builds, which the tests use, keep them.
let fast: [SwiftSetting] = [.unsafeFlags(["-enforce-exclusivity=unchecked"], .when(configuration: .release))]
let package = Package(
    name: "MusicSync",
    products: [.library(name: "MusicSyncCore", type: .dynamic, targets: ["Bridge"]),
               .library(name: "MilkDropCore", type: .dynamic, targets: ["MilkDropKit"])],
    dependencies: [.package(url: "https://github.com/apple/swift-crypto.git", from: "4.0.0")],
    targets: [
        .target(name: "Support", sources: ["Binary.swift", "Mood.swift", "Paths.swift"]),
        .target(name: "ITunesDB", dependencies: ["Support", .product(name: "Crypto", package: "swift-crypto")]),
        .target(name: "Recommend"),
        .target(name: "MilkDropABI", path: "Renderer/ABI"),
        .target(name: "VisualizerDSP", path: "Sources/Playback/Visualizer", sources: ["Radix2.swift", "Spectrum.swift"], swiftSettings: fast),
        .target(name: "MilkDropKit", dependencies: ["MilkDropABI", "VisualizerDSP", "Support"], sources: [
            "Portable", "Library/DemoTrack.swift", "Library/FlashReport.swift", "Library/PresetLook.swift",
            "Library/PresetLibrary.swift", "Library/PresetDefects.swift", "Library/PresetMeasurer.swift", "Library/MoodMatcher.swift", "Library/PresetCycler.swift", "Library/SongPresets.swift",
            "Audio", "Butterchurn", "EEL", "Preset", "ProjectM", "Shader", "Resources.swift", "Render/BasicWave.swift",
            "Render/BlendPattern.swift", "Render/Blur.swift", "Render/Borders.swift", "Render/TranslatedPreset.swift",
            "Render/CustomShapes.swift", "Render/CustomWaves.swift", "Render/Geometry.swift", "Render/MotionVectors.swift",
            "Render/EffectClock.swift", "Render/LayerScene.swift", "Render/MeshPlaces.swift", "Render/Noise.swift", "Render/RandomStreams.swift", "Render/PresetEquations.swift", "Render/SceneFrame.swift", "Render/SceneSimulation.swift", "Render/TitleMesh.swift", "Render/WarpMesh.swift"
        ], swiftSettings: fast),
        .testTarget(name: "MilkDropKitTests", dependencies: ["MilkDropKit"], sources: [
            "AudioLevelsTests.swift", "EELTests.swift", "FixedShadersTests.swift", "HLSLTranslatorTests.swift", "NativeShaderTests.swift", "CompatibilityTests.swift", "CorpusAuditTests.swift", "PresetEquationsTests.swift", "PresetFileTests.swift",
            "PresetCyclerTests.swift", "MoodMatchingTests.swift", "PresetLookTests.swift", "FlashReportTests.swift", "GeometryTests.swift", "RandomStreamsTests.swift", "SceneCodecTests.swift", "TransitionTests.swift", "EffectClockTests.swift", "OriginalCodeTests.swift"
        ]),
        .testTarget(name: "MilkDropParityTests", dependencies: ["MilkDropKit"], exclude: ["ProjectM", "Reference"], sources: ["ButterchurnTextTests.swift"]),
        .target(name: "Playback", dependencies: ["Support", "VisualizerDSP"], sources: [
            "Visualizer/ProjectorSchedule.swift", "PlayQueue.swift", "QueueSnapshot.swift", "QueueSync.swift", "ResumePoint.swift", "Transition.swift", "AutoMix/SongAnalysis.swift", "AutoMix/AutoMix.swift",
            "AutoMix/Beat.swift", "AutoMix/Loudness.swift", "AutoMix/Sections.swift", "AutoMix/SignalMath.swift",
            "AutoMix/MoodFrames.swift", "AutoMix/MoodMeter.swift", "AutoMix/AnalysisCache.swift", "Equalizer/EqualizerPreset.swift"
        ]),
        .testTarget(name: "PlaybackTests", dependencies: ["Playback", "Support"], sources: [
            "ProjectorScheduleTests.swift", "QueueTests.swift", "ResumePointTests.swift", "AnalysisTests.swift", "SectionsTests.swift", "MoodTests.swift", "ClickTrack.swift", "Slow.swift"
        ]),
        .target(name: "Remote", dependencies: [.product(name: "Crypto", package: "swift-crypto")], exclude: ["RemoteServer.swift"]),
        .target(name: "Artwork", dependencies: ["Support"]),
        .target(name: "Transcode", dependencies: ["Support"]),
        .testTarget(name: "TranscodeTests", dependencies: ["Transcode"], sources: ["GaplessTests.swift"]),
        .target(name: "LyricsKit", path: "Sources/Subsonic", sources: ["LRC.swift", "Lyrics.swift", "LRCLIB.swift", "SubsonicError.swift"], swiftSettings: [.define("LYRICS_ONLY")]),
        .target(name: "Library", dependencies: ["Recommend"], sources: [
            "Downloads/SmartSelection.swift", "Downloads/SmartSettings.swift", "Sort.swift",
            "Smart/SmartPlaylist.swift", "Smart/SmartPlaylist+Editing.swift", "Smart/SmartQuery.swift", "Smart/SmartLimit.swift"
        ]),
        .testTarget(name: "LibraryTests", dependencies: ["Library"], sources: ["SmartSelectionTests.swift"]),
        .target(name: "Bridge", dependencies: ["Library", "ITunesDB", "Recommend", "Playback", "Remote", "Artwork", "Transcode", "LyricsKit"], path: "Windows/Bridge"),
        .testTarget(name: "ITunesDBTests", dependencies: ["ITunesDB", "Support"]),
        .testTarget(name: "RecommendTests", dependencies: ["Recommend"])
    ]
)
#else
let package = Package(
    name: "MusicSync",
    platforms: [.macOS(.v15), .iOS(.v18)],
    products: [
        // The modules of the iPad app (iPad/MusicSync.xcodeproj); the Mac app is the MusicSyncApp executable.
        .library(name: "MusicSyncKit", targets: ["Support", "Subsonic", "ITunesDB", "Artwork", "Transcode", "Device", "Sync",
                                                 "Library", "Recommend", "Integration", "Remote", "Playback", "Preferences", "MilkDropKit"]),
    ],
    targets: [
        .target(name: "Support"),
        .target(name: "Subsonic", dependencies: ["Support"]),
        .target(name: "ITunesDB", dependencies: ["Support"]),
        .target(name: "Artwork", dependencies: ["Support"]),
        .target(name: "Transcode", dependencies: ["Support"]),
        .target(name: "Device", dependencies: ["Support"]),
        .target(name: "Recommend"),
        .target(name: "Library", dependencies: ["Support", "Subsonic", "Recommend"], linkerSettings: [.linkedLibrary("sqlite3")]),
        .target(name: "Integration", dependencies: ["Subsonic"]),
        .target(name: "Remote"),
        .target(name: "Playback", dependencies: ["Support", "Subsonic"]),
        .target(name: "Preferences", dependencies: ["Support"]),
        .target(name: "MilkDropABI", path: "Renderer/ABI"),
        // The renderer of all platforms, on Metal. It calls the functions of MilkDropKit in the header of MilkDropABI.
        .target(name: "MilkDropMetal", dependencies: ["MilkDropABI"], path: "Renderer/Metal", cxxSettings: [
            .headerSearchPath(".."), .headerSearchPath("../../Web/native/include"),
        ], linkerSettings: [.linkedFramework("Metal"), .linkedFramework("ImageIO"), .linkedFramework("CoreGraphics")]),
        .target(name: "MilkDropKit", dependencies: ["Support", "MilkDropABI", "MilkDropMetal"], resources: [.copy("Resources/Presets"), .copy("Resources/Textures"), .copy("Resources/BrokenPresets.json"), .copy("Resources/OriginalShaders.bin"), .copy("Resources/LICENSE.txt")]),
        .target(name: "Sync", dependencies: ["Support", "Subsonic", "ITunesDB", "Artwork", "Transcode", "Device"]),
        .executableTarget(name: "MusicSyncApp", dependencies: ["Support", "Subsonic", "ITunesDB", "Artwork", "Transcode", "Device", "Sync", "Library", "Recommend", "Integration", "Remote", "Playback", "Preferences", "MilkDropKit"]),
        .executableTarget(name: "PresetCacheTool", dependencies: ["MilkDropKit"]),
        .testTarget(name: "SupportTests", dependencies: ["Support"]),
        .testTarget(name: "SubsonicTests", dependencies: ["Subsonic"]),
        .testTarget(name: "ITunesDBTests", dependencies: ["ITunesDB"]),
        .testTarget(name: "ArtworkTests", dependencies: ["Artwork"]),
        .testTarget(name: "TranscodeTests", dependencies: ["Transcode"]),
        .testTarget(name: "DeviceTests", dependencies: ["Device"]),
        .testTarget(name: "SyncTests", dependencies: ["Sync", "Library"]),
        .testTarget(name: "LibraryTests", dependencies: ["Library"]),
        .testTarget(name: "RecommendTests", dependencies: ["Recommend"]),
        .testTarget(name: "IntegrationTests", dependencies: ["Integration"]),
        .testTarget(name: "RemoteTests", dependencies: ["Remote"]),
        .testTarget(name: "PlaybackTests", dependencies: ["Playback"]),
        .testTarget(name: "PreferencesTests", dependencies: ["Preferences"]),
        .testTarget(name: "MilkDropKitTests", dependencies: ["MilkDropKit"]),
        .testTarget(name: "MilkDropParityTests", dependencies: ["MilkDropKit"], exclude: ["ProjectM"], resources: [.copy("Reference")]),
    ],
    cxxLanguageStandard: .cxx20
)
#endif
