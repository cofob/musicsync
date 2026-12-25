import Foundation
import Metal
@testable import MilkDropKit
import Testing

/// Serves files of a fake preset cache by path and counts the requests.
final class PresetCacheStub: URLProtocol, @unchecked Sendable {
    nonisolated(unsafe) static var files: [String: Data] = [:]
    nonisolated(unsafe) static var requests: [String] = []

    override class func canInit(with request: URLRequest) -> Bool { true }
    override class func canonicalRequest(for request: URLRequest) -> URLRequest { request }
    override func startLoading() {
        let path = request.url!.path
        Self.requests.append(path)
        let body = Self.files[path]
        let response = HTTPURLResponse(url: request.url!, statusCode: body == nil ? 404 : 200, httpVersion: nil, headerFields: nil)!
        client?.urlProtocol(self, didReceive: response, cacheStoragePolicy: .notAllowed)
        client?.urlProtocol(self, didLoad: body ?? Data())
        client?.urlProtocolDidFinishLoading(self)
    }
    override func stopLoading() {}
}

@Suite(.serialized) struct PresetCacheTests {
    private func folder() throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    private static let measure = PresetMeasure(
        look: PresetLook(brightness: 0.4, saturation: 0.5, warmth: 0.2, contrast: 0.1, motion: 0.02, beatReaction: 0.3),
        flash: FlashReport(general: 1, red: 0, screen: 0))

    private static func item(_ group: String, _ category: String, _ key: String, _ data: Data) -> PresetCachePacker.Item {
        .init(group: group, category: category, key: key) { data }
    }

    private static func gzip(_ data: Data, in dir: URL) throws -> Data {
        let file = dir.appendingPathComponent("m.json")
        try data.write(to: file)
        let gzip = Process()
        gzip.executableURL = URL(fileURLWithPath: "/usr/bin/gzip")
        gzip.arguments = ["-9", "-n", "-f", file.path]
        try gzip.run()
        gzip.waitUntilExit()
        return try Data(contentsOf: file.appendingPathExtension("gz"))
    }

    @Test func packsTheSameWayEveryTime() throws {
        let items = (0..<10).map { i in Self.item(i % 2 == 0 ? "thumbs" : "milk", i < 5 ? "A" : "B", "p\(9 - i)", Data(repeating: UInt8(i), count: 40)) }
            + [Self.item("milk", "A", "big", Data(repeating: 99, count: 250))]
        var written: [String: Data] = [:]
        let packed = try PresetCachePacker.pack(items, limit: 100) { written[$0] = $1 }
        let again = try PresetCachePacker.pack(items.reversed(), limit: 100) { _, _ in }
        #expect(packed.chunks == again.chunks && packed.parts == Array(again.parts.reversed()))
        // A chunk holds one group and category, up to the limit; a bigger part has a chunk of its own.
        #expect(packed.chunks.map(\.group) == ["milk/A", "milk/A", "milk/B", "milk/B", "thumbs/A", "thumbs/A", "thumbs/B"])
        #expect(packed.chunks.map(\.bytes) == [250, 80, 80, 40, 80, 40, 80])
        for chunk in packed.chunks { #expect(written[chunk.id]?.count == chunk.bytes && PresetCacheManifest.sha256(written[chunk.id]!) == chunk.id) }
        for (item, part) in zip(items, packed.parts) {
            let bytes = try #require(written[part.chunk]).subdata(in: part.offset..<part.offset + part.length)
            #expect(try bytes == item.read() && PresetCacheManifest.sha256(bytes) == part.sha256)
        }
    }

    @Test func manifestRoundTrips() throws {
        let dir = try folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let part = PresetCacheManifest.Part(chunk: "c", offset: 1, length: 2, sha256: "s")
        var manifest = PresetCacheManifest(
            presets: [.init(name: "A", pack: "cream-of-the-crop", category: "Dancer", sha256: "h", size: 3, mtime: 1_700_000_000,
                            status: .init(ok: true, fallbacks: ["comp: line 1"], skipped: ["x"]), look: Self.measure.look,
                            flash: Self.measure.flash, parts: ["milk": part, "thumb": part])],
            textures: [.init(name: "t.jpg", part: part)],
            chunks: [.init(id: "c", bytes: 3, group: "milk/Dancer")])
        let encoder = JSONEncoder()
        encoder.outputFormatting = .sortedKeys
        let json = try encoder.encode(manifest)
        #expect(try JSONDecoder().decode(PresetCacheManifest.self, from: TarGzip.gunzip(Self.gzip(json, in: dir))) == manifest)
        #expect(manifest.bytes() == ["Dancer": 4])
        manifest.shaders = PresetShaderList([.performance: [["a", "b"]], .exact: [["c", "gone"]]], parts: ["a": part, "b": part, "c": .init(chunk: "b", offset: 7, length: 5, sha256: "d")])
        #expect(manifest.bytes() == ["Dancer": 8] && manifest.bytes(.exact) == ["Dancer": 9] && manifest.bytes(.projectM) == ["Dancer": 4])
    }

    @Test func listOfMetalShaders() throws {
        func part(_ chunk: String, _ offset: Int) -> PresetCacheManifest.Part { .init(chunk: chunk, offset: offset, length: 9, sha256: "s") }
        // A shader that the offline compiler rejects has no part.
        let list = PresetShaderList([.performance: [["a1", "b2"], [], ["b2"]], .butterchurn: [["c3"], ["bad"], []]], parts: ["b2": part("y", 0), "a1": part("x", 1), "c3": part("y", 9)])
        #expect(list.names == ["a1", "b2", "c3"] && list.chunks == ["x", "y"] && list.places == [[0, 1, 9], [1, 0, 9], [1, 9, 9]])
        #expect(list.presets == ["performance": [[0, 1], [], [1]], "butterchurn": [[2], [], []]] && list.isWhole)
        for change: (inout PresetShaderList) -> Void in [{ $0.presets["exact"] = [[3]] }, { $0.places[0][0] = 2 }, { $0.names[1] = "../b" }, { $0.places.removeLast() }] {
            var broken = list
            change(&broken)
            #expect(!broken.isWhole)
        }
        for variant in PresetVariant.allCases { #expect(PresetVariant(variant.compatibility, variant.profile) == variant) }
        #expect(PresetVariant(.butterchurn, .exact) == .butterchurn)
    }

    @Test func listsForOtherPlatforms() throws {
        func part(_ chunk: String, _ offset: Int) -> PresetCacheManifest.Part { .init(chunk: chunk, offset: offset, length: 9, sha256: "s") }
        func entry(_ name: String, _ category: String, ok: Bool = true) -> PresetCacheManifest.Entry {
            .init(name: name, pack: "p", category: category, sha256: "h\(name)", size: 3, mtime: 0, status: .init(ok: ok, error: ok ? nil : "no"),
                  look: ok ? Self.measure.look : nil, flash: ok ? Self.measure.flash : nil, parts: ["milk": part("m", 4), "thumb": part("t", 5)])
        }
        let manifest = PresetCacheManifest(presets: [entry("A", "Dancer"), entry("B", "Fractal", ok: false), entry("C", "Dancer")], textures: [],
                                           chunks: ["m", "t", "d", "g"].map { .init(id: $0, bytes: 9, group: $0) })
        let windows = PresetCatalog(.windows, manifest, shaders: [0: [("x.dxbc", part("d", 1)), ("y.dxbc", part("d", 2))]]) { $0.name == "C" ? [.code] : [] }
        // A chunk gets its number when a preset needs it, so those of other platforms are not in the list.
        #expect(windows.categories == ["Dancer", "Fractal"] && windows.chunks == ["t", "m", "d"])
        #expect(windows.presets.map(\.category) == [0, 1, 0] && windows.presets.map(\.error) == [nil, "no", nil])
        #expect(windows.presets[0].milk == [1, 4, 9] && windows.presets[0].picture == [0, 5, 9] && windows.presets[0].sha256 == "hA")
        #expect(windows.presets[0].shaders == [.init(name: "x.dxbc", place: [2, 1, 9]), .init(name: "y.dxbc", place: [2, 2, 9])])
        #expect(windows.presets[0].measure?.count == 7 && windows.presets[1].measure == nil && windows.presets.map(\.defects) == [nil, nil, [.code]])
        let gles = PresetCatalog(.gles, manifest, gles: [0: part("g", 0), 2: part("g", 9)])
        #expect(gles.chunks == ["t", "g"] && gles.presets.map(\.gles) == [[1, 0, 9], nil, [1, 9, 9]] && gles.presets[0].milk == nil && gles.presets[0].sha256 == nil)
        #expect(gles.presets.map(\.id) == ["hA", "hB", "hC"] && windows.presets[0].id == nil)

        // An app that does not know the lists still reads the index, and the other way round.
        let old = #"{"id":"a","renderer":2,"created":"c","manifest":"m","presets":1,"bytes":2}"#
        #expect(try JSONDecoder().decode(PresetCacheIndex.Dataset.self, from: Data(old.utf8)).catalogs == nil)
    }

    /// A client with an old number would show presets of another renderer.
    @Test func allClientsHaveOneVersion() throws {
        let root = URL(fileURLWithPath: #filePath).deletingLastPathComponent().deletingLastPathComponent().deletingLastPathComponent()
        for (path, name) in [("Windows/Core/PresetCache.cs", "Renderer"), ("Web/src/cache.ts", "renderer"),
                             ("Android/app/src/main/java/dev/cofob/projector/PresetPacks.java", "RENDERER")] {
            let text = try String(contentsOf: root.appendingPathComponent(path), encoding: .utf8)
            #expect(text.contains("\(name) = \(PresetCacheFormat.renderer);") || text.contains("\(name) = \(PresetCacheFormat.renderer)\n"), "\(path)")
        }
    }

    @Test func installsCategoriesFromTheCache() async throws {
        let dir = try folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let good = Data("[preset00]\nper_frame_1=zoom = 1.01;\n".utf8), broken = Data("[preset00]\nbroken\n".utf8)
        let (goodHash, brokenHash) = (PresetCacheManifest.sha256(good), PresetCacheManifest.sha256(broken))
        func packed(_ text: String) throws -> Data { try (Data(text.utf8) as NSData).compressed(using: .zlib) as Data }
        let items = [Self.item("milk", "Dancer", "Good", good), Self.item("milk", "Dancer", "Broken", broken),
                     Self.item("thumbs", "Dancer", "Good", Data("jpeg".utf8)), Self.item("shaders.performance", "Dancer", "a1", try packed("warp")),
                     Self.item("shaders.exact", "Dancer", "e1", try packed("exact warp")), Self.item("shaders.performance", "Shared", "c0", try packed("comp")),
                     Self.item("shaders.performance", "Fractal", "f1", try packed("other")), Self.item("milk", "Fractal", "Other", Data("[preset00]\n".utf8))]
        var chunks: [String: Data] = [:]
        let packed = try PresetCachePacker.pack(items) { chunks[$0] = $1 }
        let p = packed.parts
        let manifest = PresetCacheManifest(
            presets: [
                .init(name: "Good", pack: "cream-of-the-crop", category: "Dancer", sha256: goodHash, size: good.count, mtime: 1_700_000_000,
                      status: .init(ok: true), look: Self.measure.look, flash: Self.measure.flash,
                      parts: ["milk": p[0], "thumb": p[2]]),
                .init(name: "Broken", pack: "cream-of-the-crop", category: "Dancer", sha256: brokenHash, size: broken.count, mtime: 1_600_000_000,
                      status: .init(ok: false, error: "no"), look: nil, flash: nil, parts: ["milk": p[1]]),
                .init(name: "Other", pack: "cream-of-the-crop", category: "Fractal", sha256: "x", size: 11, mtime: 0,
                      status: .init(ok: false), look: nil, flash: nil, parts: ["milk": p[7]]),
            ],
            textures: [], chunks: packed.chunks.filter { !$0.group.hasPrefix("shaders.") })
        let list = PresetShaderList([.performance: [["a1", "c0"], [], ["f1"]], .exact: [["e1", "c0"], [], []]], parts: ["a1": p[3], "e1": p[4], "c0": p[5], "f1": p[6]])
        var index = PresetCacheIndex()
        index.datasets = [.init(id: "r1-x", renderer: PresetCacheFormat.renderer, created: "now", manifest: "datasets/r1-x/manifest.json.gz", presets: 3, bytes: 0,
                                catalogs: [PresetCDN.platform: "datasets/r1-x/shaders.json.gz"])]
        index.latest = [String(PresetCacheFormat.renderer): "r1-x"]
        PresetCacheStub.files = ["/cache/index.json": try JSONEncoder().encode(index),
                                 "/cache/datasets/r1-x/manifest.json.gz": try Self.gzip(JSONEncoder().encode(manifest), in: dir),
                                 "/cache/datasets/r1-x/shaders.json.gz": try Self.gzip(JSONEncoder().encode(list), in: dir)]
        for (id, data) in chunks { PresetCacheStub.files["/cache/chunks/\(id).bin"] = data }
        PresetCacheStub.requests = []
        let config = URLSessionConfiguration.ephemeral
        config.protocolClasses = [PresetCacheStub.self]
        let cdn = PresetCDN(base: URL(string: "https://cache.test/cache")!, session: URLSession(configuration: config))
        let places = PresetCDN.Places(downloads: dir.appendingPathComponent("Downloaded"), thumbnails: dir.appendingPathComponent("Thumbs"),
                                      index: dir.appendingPathComponent("compiled.json"), measures: dir.appendingPathComponent("measures.json"),
                                      shaders: dir.appendingPathComponent("Shaders"), builtIn: nil)

        let fetched = try #require(try await cdn.manifest())
        #expect(fetched.presets == manifest.presets && fetched.chunks == manifest.chunks && fetched.shaders == list)
        #expect(PresetCDN.categories(fetched).map { "\($0.name) \($0.count)" } == ["Dancer 2", "Fractal 1"])
        PresetCacheStub.requests = []
        #expect(try await cdn.install(["Dancer"], from: fetched, into: places) == 2)
        // Each chunk of the category once: milk, thumbs and the shaders of the variant (the shared one's too).
        func paths(_ groups: String...) -> Set<String> { Set(packed.chunks.filter { groups.contains($0.group) }.map { "/cache/chunks/\($0.id).bin" }) }
        let wanted = paths("milk/Dancer", "thumbs/Dancer", "shaders.performance/Dancer", "shaders.performance/Shared")
        #expect(PresetCacheStub.requests.count == wanted.count && Set(PresetCacheStub.requests) == wanted)

        let library = PresetLibrary(builtIn: nil, folders: [places.downloads])
        #expect(library.entries.keys.sorted() == ["Broken", "Good"])
        let entry = try #require(library.entries["Good"]), failed = try #require(library.entries["Broken"])
        #expect(try Data(contentsOf: entry.url) == good)
        #expect((try FileManager.default.attributesOfItem(atPath: entry.url.path)[.modificationDate] as? Date)?.timeIntervalSince1970 == 1_700_000_000)
        #expect(CompileIndex.at(places.index).status(entry) == true && CompileIndex.at(places.index).status(failed) == false)
        #expect(PresetMeasures(url: places.measures).measure(entry) == Self.measure)
        #expect(try Data(contentsOf: PresetThumbnails(folder: places.thumbnails).url(entry)) == Data("jpeg".utf8))
        func shaders() throws -> [String: String] {
            Dictionary(uniqueKeysWithValues: try FileManager.default.contentsOfDirectory(at: places.shaders, includingPropertiesForKeys: nil)
                .map { ($0.lastPathComponent, String(decoding: try Data(contentsOf: $0), as: UTF8.self)) })
        }
        #expect(try shaders() == ["a1.metallib": "warp", "c0.metallib": "comp"])

        // Installed presets are not fetched again.
        PresetCacheStub.requests = []
        #expect(try await cdn.install(["Dancer"], from: fetched, into: places) == 0)
        #expect(PresetCacheStub.requests.isEmpty)
        // Another mode or profile gets the shaders that are not there yet, and nothing else.
        #expect(try await cdn.install(["Dancer"], .exact, from: fetched, into: places) == 0)
        #expect(Set(PresetCacheStub.requests) == paths("shaders.exact/Dancer") && PresetCacheStub.requests.count == 1)
        #expect(try shaders() == ["a1.metallib": "warp", "c0.metallib": "comp", "e1.metallib": "exact warp"])
    }

    /// The preset cache has the texts of every variant, and they come without compiling. Each variant has its own.
    @Test func textsOfAllVariants() async throws {
        let dir = try folder(), texts = dir.appendingPathComponent("texts"), fm = FileManager.default
        defer { try? fm.removeItem(at: dir); CompiledPreset.useShaders(from: PresetCDN.shaderFolder) }
        try fm.createDirectory(at: texts, withIntermediateDirectories: true)
        guard let baker = PresetBaker(texts: texts) else { return }
        let file = dir.appendingPathComponent("A.milk")
        let code = "shader_body { ret = tex2D(sampler_main, uv).rgb * 0.9\(Int.random(in: 0..<1 << 40)); }"
        try "[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=2\nPSVERSION_COMP=2\nwarp_1=`\(code)\ncomp_1=`\(code)\n".write(to: file, atomically: true, encoding: .utf8)
        var all = Set<String>()
        for variant in PresetVariant.allCases {
            let names = await baker.shaders(file, variant)
            #expect(names.count == 2, "\(variant)")
            all.formUnion(names)
            for name in names {
                let text = try String(contentsOf: texts.appendingPathComponent(name + ".metal"), encoding: .utf8)
                #expect(text.contains("md_fragment_entry") && text.hasPrefix("#pragma METAL fp contract(off)") == (variant == .original || variant == .exact), "\(variant)")
            }
            // They are the names that the renderer looks for.
            let preset = try PresetFile.load(file, compatibility: variant.compatibility)
            if let device = MTLCreateSystemDefaultDevice() { #expect(try await CompiledPreset.compile(preset, device: device, profile: variant.profile).shaders == names, "\(variant)") }
        }
        #expect(all.count == 10)
    }

    /// A shader library from the cache replaces compiling. The text of one that is missing or does not load gets compiled.
    @Test func compiledShadersLoadFromTheCache() async throws {
        guard let device = MTLCreateSystemDefaultDevice() else { return }
        let dir = try folder(), texts = dir.appendingPathComponent("texts"), fm = FileManager.default
        defer { try? fm.removeItem(at: dir); CompiledPreset.useShaders(from: PresetCDN.shaderFolder) }
        try fm.createDirectory(at: texts, withIntermediateDirectories: true)
        // The number makes the shader one that this program did not compile before.
        func preset() -> Preset { PresetFile.parse("[preset00]\nMILKDROP_PRESET_VERSION=201\nPSVERSION_WARP=2\nwarp_1=`shader_body { ret = tex2D(sampler_main, uv).rgb * 0.9\(Int.random(in: 0..<1 << 40)); }", name: "A") }
        CompiledPreset.useShaders(from: dir, texts: texts)
        let compiled = try await CompiledPreset.compile(preset(), device: device)
        #expect(compiled.fallbacks.isEmpty && compiled.shaders.count == 2 && Set(compiled.shaders).count == 2)
        let warp = texts.appendingPathComponent(compiled.shaders[0] + ".metal")
        #expect(try String(contentsOf: warp, encoding: .utf8).contains("md_fragment_entry"))
        try Data("not a library".utf8).write(to: dir.appendingPathComponent(compiled.shaders[0] + ".metallib"))
        #expect(try await CompiledPreset.compile(compiled.preset, device: device).fallbacks.isEmpty)

        // The offline compiler needs Xcode's Metal Toolchain.
        let metal = Process()
        metal.executableURL = URL(fileURLWithPath: "/usr/bin/xcrun")
        metal.arguments = ["-sdk", "macosx", "metal", "-mmacosx-version-min=15.0", "-o", dir.appendingPathComponent(compiled.shaders[0] + ".metallib").path, warp.path]
        metal.standardError = FileHandle.nullDevice
        try metal.run()
        metal.waitUntilExit()
        guard metal.terminationStatus == 0 else { return }
        // Eight other shaders make the program forget this one.
        for _ in 0..<8 { _ = try await CompiledPreset.compile(preset(), device: device) }
        try fm.removeItem(at: warp)
        let prebuilt = try await CompiledPreset.compile(compiled.preset, device: device)
        #expect(prebuilt.fallbacks.isEmpty && !fm.fileExists(atPath: warp.path))
        try #require(Renderer(device: device)).show(prebuilt, blend: 0)
    }

    /// Against a real cache: `PRESET_CDN_TEST=https://musicsync-cache.cfb.wtf/milkdrop-test swift test --filter PresetCacheTests`.
    @Test func installsFromTheRealCache() async throws {
        guard let base = ProcessInfo.processInfo.environment["PRESET_CDN_TEST"].flatMap(URL.init(string:)),
              let device = MTLCreateSystemDefaultDevice() else { return }
        let dir = try folder()
        defer { try? FileManager.default.removeItem(at: dir) }
        let cdn = PresetCDN(base: base)
        let manifest = try #require(try await cdn.manifest())
        let places = PresetCDN.Places(downloads: dir.appendingPathComponent("Downloaded"), thumbnails: dir.appendingPathComponent("Thumbs"),
                                      index: dir.appendingPathComponent("compiled.json"), measures: dir.appendingPathComponent("measures.json"),
                                      shaders: dir.appendingPathComponent("Shaders"))
        let categories = Set(manifest.presets.map(\.category))
        let start = Date()
        let installed = try await cdn.install(categories, from: manifest, into: places)
        print("Installed \(installed) of \(manifest.presets.count) presets in \(Date().timeIntervalSince(start)) s")
        let library = PresetLibrary(builtIn: MilkDropResources.presets, folders: [places.downloads])
        let downloaded = PresetLibrary(builtIn: nil, folders: [places.downloads]).entries
        let index = CompileIndex.at(places.index), measures = PresetMeasures.at(places.measures), thumbnails = PresetThumbnails(folder: places.thumbnails)
        CompiledPreset.useShaders(from: places.shaders)
        defer { CompiledPreset.useShaders(from: PresetCDN.shaderFolder) }
        let sample = stride(from: 0, to: manifest.presets.count, by: max(manifest.presets.count / 100, 1)).map { manifest.presets[$0] }
        for variant in PresetVariant.allCases {
            // The presets are there already, so the others get only their shaders.
            if variant != .performance { _ = try await cdn.install([], variant, shadersOf: categories, from: manifest, into: places) }
            var times: [Double] = [], ready = 0, lacking: [String] = []
            for entry in sample {
                let local = try #require(entry.pack == "builtin" ? library.entries[entry.name] : downloaded[entry.name])
                #expect(index.status(local) == entry.status.ok)
                #expect(!entry.status.ok || measures.measure(local) != nil && thumbnails.cached(local) != nil)
                let preset = try PresetFile.load(local.url, compatibility: variant.compatibility), t = Date()
                guard let compiled = try? await CompiledPreset.compile(preset, device: device, profile: variant.profile) else { continue }
                times.append(Date().timeIntervalSince(t))
                for name in compiled.shaders where !name.isEmpty {
                    if FileManager.default.fileExists(atPath: places.shaders.appendingPathComponent(name + ".metallib").path) { ready += 1 } else { lacking.append("\(name) of \(entry.name)") }
                }
            }
            print("\(variant): \(times.count) presets, \(ready) shaders from the cache, not there: \(lacking), median \((times.sorted()[times.count / 2] * 1000).rounded()) ms")
            // The compiler refuses a few shaders of Butterchurn.
            #expect(lacking.count <= 3)
        }
    }
}
