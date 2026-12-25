import Foundation
import MilkDropKit

/// Makes the preset cache (`PresetCDN`): compiles, renders and measures every bundled and Cream of the Crop preset,
/// compiles its shaders for macOS and iOS in every mode and profile (`PresetVariant`), packs it all into chunks and uploads what R2 does not have yet.
/// `--shaders` adds what `PresetShaders.exe` made on Windows, and the lists for Windows, the projector and the web (`PresetCatalog`).
/// Results are kept by `.milk` hash in a work folder, so a second run only packs. See `scripts/preset-cache.sh`.
@main struct PresetCacheTool {
    struct Options: Sendable {
        var sample: Int?
        var dryRun = false, refresh = false
        var platforms = ["macos", "ios"]
        var variants = PresetVariant.allCases
        var prefix = "milkdrop"
        /// What `Windows/Visualizer/PresetShaders.cpp` made.
        var shaders: URL?
    }

    struct Source: Sendable {
        var pack, category, name: String
        var url: URL
    }

    /// What a pack item is.
    enum Ref { case preset(Int, String), metal(String), texture(String), gles(Int), windows(String) }

    static func main() async {
        setvbuf(stdout, nil, _IOLBF, 0)  // progress shows in a log file as it happens
        do { try await run(options()) } catch {
            report("error: \(error)")
            exit(1)
        }
    }

    static func options() throws -> Options {
        var options = Options()
        var arguments = CommandLine.arguments.dropFirst().makeIterator()
        while let argument = arguments.next() {
            switch argument {
            case "--sample": options.sample = arguments.next().flatMap { Int($0) }
            case "--dry-run": options.dryRun = true
            case "--refresh": options.refresh = true
            case "--platforms": options.platforms = (arguments.next() ?? "").split(separator: ",").map(String.init).filter { $0 != "none" }
            case "--variants": options.variants = (arguments.next() ?? "").split(separator: ",").compactMap { PresetVariant(rawValue: String($0)) }
            case "--prefix": options.prefix = arguments.next() ?? options.prefix
            case "--shaders": options.shaders = arguments.next().map { URL(fileURLWithPath: $0) }
            default: throw ToolError("unknown option \(argument); use --sample N, --dry-run, --refresh, --platforms macos,ios, --variants \(PresetVariant.allCases.map(\.rawValue).joined(separator: ",")), --prefix P, --shaders FOLDER")
            }
        }
        return options
    }

    static func run(_ options: Options) async throws {
        let fm = FileManager.default
        let root = fm.urls(for: .cachesDirectory, in: .userDomainMask)[0].appendingPathComponent("MusicSync/PresetCacheTool")
        let work = root.appendingPathComponent("r\(PresetCacheFormat.renderer)")
        let out = root.appendingPathComponent("out/\(options.prefix)")
        let chunks = out.appendingPathComponent("chunks")
        try fm.createDirectory(at: chunks, withIntermediateDirectories: true)

        if !options.platforms.isEmpty, Shell.run("/usr/bin/xcrun", ["-sdk", "macosx", "metal", "--version"]).code != 0 {
            throw ToolError("the Metal Toolchain is missing; install it with `xcodebuild -downloadComponent MetalToolchain`, or pass --platforms none")
        }
        var list = try await sources(root)
        if let n = options.sample, n < list.count {
            let step = Double(list.count) / Double(n)
            list = (0..<n).map { list[Int(Double($0) * step)] }
        }
        let files = try list.map { try Data(contentsOf: $0.url) }
        let hashes = files.map(PresetCacheManifest.sha256)
        var unique: [String: URL] = [:]
        for (source, hash) in zip(list, hashes) where unique[hash] == nil { unique[hash] = source.url }
        report("\(list.count) presets, \(unique.count) different files; platforms \(options.platforms.joined(separator: ","))")

        // Compute what the work folder does not have.
        let texts = work.appendingPathComponent("shaders")
        try fm.createDirectory(at: texts, withIntermediateDirectories: true)
        guard let baker = PresetBaker(texts: texts) else { throw ToolError("no Metal device") }
        let started = Date()
        var baked = 0, compiled = 0, finished = 0
        let width = max(ProcessInfo.processInfo.activeProcessorCount / 2, 2)
        try await withThrowingTaskGroup(of: (Int, Int).self) { group in
            var next = unique.sorted { $0.key < $1.key }.makeIterator()
            func add() -> Bool {
                guard let (hash, url) = next.next() else { return false }
                group.addTask { try await prepare(url, in: work.appendingPathComponent(hash), shaders: texts, baker: baker, options: options) }
                return true
            }
            for _ in 0..<width where add() {}
            for try await (b, c) in group {
                (baked, compiled, finished) = (baked + b, compiled + c, finished + 1)
                if finished % 100 == 0 {
                    let s = Date().timeIntervalSince(started), left = s / Double(finished) * Double(unique.count - finished)
                    let line = "  \(finished) of \(unique.count) (\(finished * 100 / unique.count)%), \(baked) computed, \(Int(s / 60)) min, about \(Int(left / 60)) min left"
                    if finished % 500 == 0 { report(line) } else { print(line) }
                }
                _ = add()
            }
        }
        let seconds = Date().timeIntervalSince(started)
        report(String(format: "Computed %d presets and %d shader libraries in %.0f s (%.2f s a preset); %d from the work folder",
                     baked, compiled, seconds, baked > 0 ? seconds / Double(baked) : 0, unique.count - baked))

        // Pack.
        var items: [PresetCachePacker.Item] = [], refs: [Ref] = []
        func add(_ ref: Ref, _ group: String, _ category: String, _ key: String, _ url: URL) {
            refs.append(ref)
            items.append(.init(group: group, category: category, key: key) { try Data(contentsOf: url) })
        }
        let results = try hashes.map { try JSONDecoder().decode(PresetBaker.Result.self, from: Data(contentsOf: work.appendingPathComponent("\($0)/status.json"))) }
        func library(_ name: String, _ platform: String) -> URL { texts.appendingPathComponent("\(name).\(platform).metallib") }
        for (i, source) in list.enumerated() {
            let dir = work.appendingPathComponent(hashes[i])
            add(.preset(i, "milk"), "milk", source.category, source.name, source.url)
            guard results[i].status.ok else { continue }
            add(.preset(i, "thumb"), "thumbs", source.category, source.name, dir.appendingPathComponent("thumb.jpg"))
        }
        // Each Metal shader once, with those of its category when no other one has it.
        var variants: [PresetVariant: [[String]]] = [:], owners: [String: Set<String>] = [:], groups: [String: PresetVariant] = [:]
        for variant in options.platforms.isEmpty ? [] : options.variants {
            let names = try hashes.map { try Self.names(work.appendingPathComponent($0), variant) }
            variants[variant] = names
            for (source, own) in zip(list, names) { for name in own { owners[name, default: []].insert(source.category); groups[name] = groups[name] ?? variant } }
        }
        for platform in options.platforms {
            for (name, categories) in owners where fm.fileExists(atPath: library(name, platform).path) {
                refs.append(.metal("\(name).\(platform)"))
                let file = library(name, platform)
                items.append(.init(group: "shaders.\(platform).\(groups[name]!.rawValue)", category: categories.count == 1 ? categories.first! : "Shared", key: name) {
                    try deflate(Data(contentsOf: file))
                })
            }
        }
        for url in try fm.contentsOfDirectory(at: MilkDropResources.textures!, includingPropertiesForKeys: nil) {
            add(.texture(url.lastPathComponent), "textures", "", url.lastPathComponent, url)
        }
        // The other platforms.
        let portable = try options.shaders.map(Portable.init)
        if let portable {
            let lost = Set(hashes).subtracting(portable.names.keys)
            guard lost.isEmpty else { throw ToolError("\(portable.folder.path) lacks \(lost.count) of the presets; run PresetShaders.exe for all") }
            var owners: [String: Set<String>] = [:]
            for (i, source) in list.enumerated() where results[i].status.ok {
                refs.append(.gles(i))
                let hash = hashes[i]
                items.append(.init(group: "gles", category: source.category, key: source.name) { try deflate(portable.gles(hash, source.url)) })
                for name in portable.names[hashes[i]] ?? [] { owners[name, default: []].insert(source.category) }
            }
            for (name, categories) in owners {
                refs.append(.windows(name))
                items.append(.init(group: "shaders.windows", category: categories.count == 1 ? categories.first! : "Shared", key: name) { try deflate(Data(contentsOf: portable.shader(name))) })
            }
        }
        let packed = try PresetCachePacker.pack(items) { id, data in
            let file = chunks.appendingPathComponent("\(id).bin")
            if !fm.fileExists(atPath: file.path) { try data.write(to: file) }
        }
        var parts = [[String: PresetCacheManifest.Part]](repeating: [:], count: list.count)
        var metal: [String: PresetCacheManifest.Part] = [:], textures: [PresetCacheManifest.Texture] = []
        var gles: [Int: PresetCacheManifest.Part] = [:], windows: [String: PresetCacheManifest.Part] = [:]
        var sizes: [String: (count: Int, bytes: Int)] = [:]
        for (ref, part) in zip(refs, packed.parts) {
            switch ref {
            case let .preset(i, kind): parts[i][kind] = part; sizes[kind, default: (0, 0)].count += 1; sizes[kind]!.bytes += part.length
            case let .metal(name): metal[name] = part; sizes["metal", default: (0, 0)].count += 1; sizes["metal"]!.bytes += part.length
            case let .texture(name): textures.append(.init(name: name, part: part)); sizes["texture", default: (0, 0)].count += 1; sizes["texture"]!.bytes += part.length
            case let .gles(i): gles[i] = part; sizes["gles", default: (0, 0)].count += 1; sizes["gles"]!.bytes += part.length
            case let .windows(name): windows[name] = part; sizes["windows", default: (0, 0)].count += 1; sizes["windows"]!.bytes += part.length
            }
        }
        let entries = list.enumerated().map { i, source in
            let mtime = ((try? fm.attributesOfItem(atPath: source.url.path))?[.modificationDate] as? Date)?.timeIntervalSince1970.rounded(.down) ?? 0
            return PresetCacheManifest.Entry(name: source.name, pack: source.pack, category: source.category, sha256: hashes[i], size: files[i].count,
                                             mtime: mtime, status: results[i].status, look: results[i].look, flash: results[i].flash, parts: parts[i])
        }
        let manifest = PresetCacheManifest(presets: entries, textures: textures, chunks: packed.chunks.filter { !$0.group.hasPrefix("gles/") && !$0.group.hasPrefix("shaders.") })
        let encoder = JSONEncoder()
        encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes]
        let json = try encoder.encode(manifest)
        func gzip(_ json: Data, _ name: String) throws -> URL {
            let file = out.appendingPathComponent(name)
            try json.write(to: file)
            guard Shell.run("/usr/bin/gzip", ["-9", "-n", "-k", "-f", file.path]).code == 0 else { throw ToolError("gzip failed") }
            return file.appendingPathExtension("gz")
        }
        let gzipped = try gzip(json, "manifest.json")
        var catalogs: [String: URL] = [:], all = json
        for platform in options.platforms {
            let own = Dictionary(uniqueKeysWithValues: metal.filter { $0.key.hasSuffix("." + platform) }.map { (String($0.key.dropLast(platform.count + 1)), $0.value) })
            let json = try encoder.encode(PresetShaderList(variants, parts: own))
            catalogs[platform] = try gzip(json, "\(platform).json")
            all.append(json)
        }
        if let portable {
            let defects = Dictionary(zip(hashes, list.map { BrokenPresets.bundled.defects($0.url) })) { a, _ in a }
            let own = Dictionary(uniqueKeysWithValues: hashes.enumerated().map { i, hash in
                (i, results[i].status.ok ? (portable.names[hash] ?? []).compactMap { name in windows[name].map { (name: name, part: $0) } } : [])
            })
            for platform in PresetCatalog.Platform.allCases {
                let catalog = PresetCatalog(platform, manifest, shaders: own, gles: gles) { defects[$0.sha256] ?? [] }
                let json = try encoder.encode(catalog)
                catalogs[platform.rawValue] = try gzip(json, "\(platform.rawValue).json")
                all.append(json)
                if platform == .windows { try measures(catalog).write(to: out.appendingPathComponent("PresetMeasures.json")) }
            }
        }
        let hash = PresetCacheManifest.sha256(all).prefix(8)
        for file in try fm.contentsOfDirectory(atPath: chunks.path) where !packed.chunks.contains(where: { "\($0.id).bin" == file }) {
            try fm.removeItem(at: chunks.appendingPathComponent(file))
        }

        let total = packed.chunks.map(\.bytes).reduce(0, +)
        print("Parts:")
        for (kind, size) in sizes.sorted(by: { $0.key < $1.key }) { print("  \(kind): \(size.count), \(size.bytes) bytes") }
        print("Chunks: \(packed.chunks.count), \(total) bytes; manifest \(json.count) bytes, \((try? Data(contentsOf: gzipped).count) ?? 0) gzipped")
        for group in Set(packed.chunks.map { $0.group.split(separator: "/").first.map(String.init) ?? "" }).sorted() {
            let mine = packed.chunks.filter { $0.group.hasPrefix(group + "/") }
            print("  \(group): \(mine.count) chunks, \(mine.map(\.bytes).reduce(0, +)) bytes")
        }
        guard !options.dryRun else { report("Dry run: nothing uploaded"); return }

        // Upload: chunks R2 lacks, then the manifest, then the index, which makes the set visible.
        guard var storage = Storage(prefix: options.prefix) else { throw ToolError("S3_BUCKET is not set; is ENV_FILE right?") }
        let keys = try storage.list()
        let missing = packed.chunks.filter { !keys.contains("chunks/\($0.id).bin") }
        if !missing.isEmpty {
            report("Uploading \(missing.count) of \(packed.chunks.count) chunks, \(missing.map(\.bytes).reduce(0, +) / 1_000_000) MB…")
            try storage.upload(chunks, files: missing.map { "\($0.id).bin" }, to: "chunks", type: "application/octet-stream", cache: "public, max-age=31536000, immutable")
        }
        let existing = keys.first { $0.hasPrefix("datasets/r\(PresetCacheFormat.renderer)-") && $0.hasSuffix("-\(hash)/manifest.json.gz") }
        let day = Date.now.formatted(.iso8601.year().month().day().dateSeparator(.omitted))
        let id = existing.map { String($0.dropFirst("datasets/".count).dropLast("/manifest.json.gz".count)) } ?? "r\(PresetCacheFormat.renderer)-\(day)-\(hash)"
        if existing == nil {
            for (name, file) in catalogs {
                try storage.upload(file, to: "datasets/\(id)/\(name).json.gz", type: "application/gzip", cache: "public, max-age=31536000, immutable")
            }
            try storage.upload(gzipped, to: "datasets/\(id)/manifest.json.gz", type: "application/gzip", cache: "public, max-age=31536000, immutable")
        }
        var index = keys.contains("index.json") ? try JSONDecoder().decode(PresetCacheIndex.self, from: storage.read("index.json")) : PresetCacheIndex()
        let renderer = String(PresetCacheFormat.renderer)
        var indexUploaded = false
        if index.latest[renderer] != id || !index.datasets.contains(where: { $0.id == id }) {
            if !index.datasets.contains(where: { $0.id == id }) {
                index.datasets.append(.init(id: id, renderer: PresetCacheFormat.renderer, created: Date.now.formatted(.iso8601),
                                            manifest: "datasets/\(id)/manifest.json.gz", presets: entries.count, bytes: total,
                                            catalogs: catalogs.isEmpty ? nil : catalogs.mapValues { "datasets/\(id)/\($0.lastPathComponent)" }))
            }
            index.latest[renderer] = id
            encoder.outputFormatting = [.sortedKeys, .withoutEscapingSlashes, .prettyPrinted]
            let file = out.appendingPathComponent("index.json")
            try encoder.encode(index).write(to: file)
            try storage.upload(file, to: "index.json", type: "application/json", cache: "max-age=300")
            indexUploaded = true
        }
        report("Uploaded \(missing.count) of \(packed.chunks.count) chunks (\(missing.map(\.bytes).reduce(0, +)) bytes), manifest \(existing == nil ? "yes" : "no"), index \(indexUploaded ? "yes" : "no"); \(storage.requests) requests")
        report("Dataset \(id)")
    }

    /// The output folder of `PresetShaders.exe`.
    struct Portable: Sendable {
        let folder: URL
        /// The files of the compiled shaders of all modes, by the hash of the preset.
        let names: [String: [String]]

        init(_ folder: URL) throws {
            self.folder = folder
            let lines = try String(contentsOf: folder.appendingPathComponent("index.tsv"), encoding: .utf8).split(whereSeparator: \.isNewline)
            names = Dictionary(lines.map { line in
                let fields = line.split(separator: "\t", omittingEmptySubsequences: false).map(String.init)
                return (fields[0], fields.count > 3 ? fields[3].split(separator: " ").map(String.init) : [])
            }) { old, new in old + new.filter { !old.contains($0) } }
        }

        func shader(_ name: String) -> URL { folder.appendingPathComponent("shaders/\(name)") }
        /// The preset at `url` for OpenGL ES, with the results of the translator for the other modes before it ("MSG2" in Scene.hpp). Its
        /// `.milk` file when the device has to translate it itself.
        func gles(_ hash: String, _ url: URL) throws -> Data {
            func read(_ kind: String) -> Data { (try? Data(contentsOf: folder.appendingPathComponent("gles/\(hash).\(kind)"))) ?? Data() }
            let own = read("msg"), preset = try own.isEmpty ? Data(contentsOf: url) : own, others = read("1") + read("2")
            return others.isEmpty ? preset : Data("MSG2\0".utf8) + others + Data(count: 12) + preset
        }
    }

    static func deflate(_ data: Data) throws -> Data { try (data as NSData).compressed(using: .zlib) as Data }

    /// `Windows/Visualizer/PresetMeasures.json`: the bundled presets, for a PC that never reached the cache.
    static func measures(_ catalog: PresetCatalog) -> Data {
        let rows = catalog.presets.filter { catalog.categories[$0.category] == PresetLibrary.builtInCategory }.compactMap { preset -> String? in
            guard let hash = preset.sha256, let measure = preset.measure else { return nil }
            let numbers = measure.map { $0 == $0.rounded() ? String(Int($0)) : String($0) }
            return "  \"\(hash)\": [\(numbers.joined(separator: ","))]"
        }
        return Data(("{\n" + rows.sorted().joined(separator: ",\n") + "\n}\n").utf8)
    }

    /// Bundled presets, then the pack's (downloaded once into `root`), by category and name.
    static func sources(_ root: URL) async throws -> [Source] {
        let fm = FileManager.default
        func milk(_ folder: URL) -> [URL] {
            ((try? fm.contentsOfDirectory(at: folder, includingPropertiesForKeys: nil)) ?? [])
                .filter { $0.pathExtension.lowercased() == "milk" }.sorted { $0.lastPathComponent < $1.lastPathComponent }
        }
        func source(_ pack: String, _ category: String) -> (URL) -> Source {
            { Source(pack: pack, category: category, name: $0.deletingPathExtension().lastPathComponent, url: $0) }
        }
        guard let builtIn = MilkDropResources.presets else { throw ToolError("no bundled presets") }
        var all = milk(builtIn).map(source("builtin", PresetLibrary.builtInCategory))
        let pack = root.appendingPathComponent("pack-\(PresetPack.commit)"), complete = pack.appendingPathComponent(".complete")
        if !fm.fileExists(atPath: complete.path) {
            print("Downloading Cream of the Crop at \(PresetPack.commit.prefix(8))…")
            try? fm.removeItem(at: pack)
            let n = try await PresetPack.download(Set(PresetPack.categories.map(\.name)), to: pack)
            print("  \(n) presets")
            fm.createFile(atPath: complete.path, contents: nil)
        }
        for category in PresetPack.categories { all += milk(pack.appendingPathComponent(category.name)).map(source("cream-of-the-crop", category.name)) }
        return all
    }

    /// The shaders of a preset in its work folder.
    static func names(_ dir: URL, _ variant: PresetVariant) throws -> [String] {
        let file = dir.appendingPathComponent("shaders.\(variant.rawValue)")
        guard FileManager.default.fileExists(atPath: file.path) else { return [] }
        return try String(contentsOf: file, encoding: .utf8).split(separator: "\n").map(String.init)
    }

    /// Makes what `dir` lacks for the preset file `url`: status, measures and picture (`status.json`, `thumb.jpg`),
    /// the names of its shaders in each variant (`shaders.<variant>`), then in `shaders` their libraries (`<name>.macos.metallib`, or
    /// `<name>.macos.failed` for one that the offline compiler rejects). Returns how many presets and libraries it made.
    static func prepare(_ url: URL, in dir: URL, shaders: URL, baker: PresetBaker, options: Options) async throws -> (Int, Int) {
        let fm = FileManager.default
        let status = dir.appendingPathComponent("status.json")
        var baked = 0, compiled = 0
        if options.refresh || !fm.fileExists(atPath: status.path) {
            try? fm.removeItem(at: dir)
            try fm.createDirectory(at: dir, withIntermediateDirectories: true)
            let result = await baker.bake(url, thumbnail: dir.appendingPathComponent("thumb.jpg"))
            try JSONEncoder().encode(result).write(to: status)
            baked = 1
        }
        let result = try JSONDecoder().decode(PresetBaker.Result.self, from: Data(contentsOf: status))
        guard result.status.ok, !options.platforms.isEmpty else { return (baked, 0) }
        var names: [String] = []
        for variant in options.variants {
            let file = dir.appendingPathComponent("shaders.\(variant.rawValue)")
            var own = try Self.names(dir, variant)
            if !fm.fileExists(atPath: file.path) {
                own = await baker.shaders(url, variant)
                try own.joined(separator: "\n").write(to: file, atomically: true, encoding: .utf8)
            }
            names += own.filter { !names.contains($0) }
        }
        for name in names {
            for platform in options.platforms {
                let lib = shaders.appendingPathComponent("\(name).\(platform).metallib"), failed = shaders.appendingPathComponent("\(name).\(platform).failed")
                guard ![lib, failed].contains(where: { fm.fileExists(atPath: $0.path) }) else { continue }
                if Shell.metallib(shaders.appendingPathComponent(name + ".metal"), platform: platform, to: lib) { compiled += 1 } else { fm.createFile(atPath: failed.path, contents: nil) }
            }
        }
        return (baked, compiled)
    }
}

/// Prints `line` and, when `PROGRESS_CMD` is set, runs it with the line (for example a chat notifier).
func report(_ line: String) {
    print(line)
    guard let command = ProcessInfo.processInfo.environment["PROGRESS_CMD"], !command.isEmpty else { return }
    let process = Process()
    process.executableURL = URL(fileURLWithPath: "/bin/sh")
    process.arguments = ["-c", command + " \"$0\"", "PresetCacheTool: " + line.trimmingCharacters(in: .whitespaces)]
    process.standardOutput = FileHandle.nullDevice
    process.standardError = FileHandle.nullDevice
    try? process.run()
    process.waitUntilExit()
}
