import Library
import LyricsKit
import Transcode
import Artwork
import Playback
import Foundation
import ITunesDB
import Recommend
import Remote
import Synchronization

private let access = Mutex(RemoteAccess())

private struct WebRequest: Decodable {
    let method: String
    let path: [String]
    let headers, query: [String: String]
    let body, peer: Data
}

private struct Song: Decodable {
    let id, title, artist, album, albumId, genre: String
    let albumArtist: String?
    let disc: Int?
    let duration, track, year, rating, plays: Int
    let favorite: Bool
    let location: String?
    let cover: String
    let gain: Double
    let size: Int64?
    let bitRate: Int?
}

private struct Listen: Decodable {
    let id: String
    let time, seconds, duration: Double
    let source: String?
}

private struct Handoff: Decodable {
    let current, changedBy, local, lastSong: String?
    let changed, handled: Double?
    let position, elapsed, lastPosition: Double

    var offer: Bool {
        let remote = RemoteQueueState(current: current, position: position,
                                      changed: changed.map(Date.init(timeIntervalSince1970:)), changedBy: changedBy)
        let saved = lastSong.map { RemoteQueueState(current: $0, position: lastPosition, changed: nil, changedBy: nil) }
        return QueueHandoff.offers(remote, client: "MusicSync", saved: saved,
                                   handled: handled.map(Date.init(timeIntervalSince1970:)), local: (local, elapsed))
    }
}

private struct OfflinePlan: Decodable {
    let settings: SmartSettings
    let candidates: [String: [String]]
    let costs: [String: Int64]
    let last: [String: Double]
    let freeDisk: Int64?
    let onDisk: Int64

    func select() -> [String: [String]] {
        let rules = Dictionary(uniqueKeysWithValues: SmartRule.allCases.map { ($0, candidates[$0.rawValue] ?? []) })
        let plan = SmartSelection.choose(rules, settings: settings,
            lastPlayed: last.mapValues(Date.init(timeIntervalSince1970:)), freeDisk: freeDisk, onDisk: onDisk,
            id: { $0 }, cost: { costs[$0] ?? .max })
        return Dictionary(uniqueKeysWithValues: plan.songs.map { ($0.key.rawValue, $0.value) })
    }
}

private struct SmartRow: Decodable {
    let id: String
    let duration: Int
    let size: Int64
}

private struct SmartStatement: Encodable {
    struct Value: Encodable {
        let text: String?
        let number: Double?
    }
    let sql: String
    let params: [Value]
    let history, downloaded: Bool

    init(_ playlist: SmartPlaylist) {
        let query = SmartQuery(playlist, now: Date())
        sql = query.sql
        history = query.usesHistory
        downloaded = query.usesDownloads
        params = query.params.map {
            switch $0 {
            case .text(let s): Value(text: s, number: nil)
            case .real(let n): Value(text: nil, number: n)
            }
        }
    }
}

private struct Request: Decodable {
    let suggestions: Suggestions?
    let smart: SmartPlaylist?
    let matches: [SmartRow]?
    let offline: OfflinePlan?
    let handoff: Handoff?
    let action: String
    let songs: [Song]
    let history: [Listen]?
    let period: String?
    let web: WebRequest?
    let artwork: String?
    let artSizes: [String: UInt64]?
    let covers: [String: String]?
    let files: [String: String]?
    let playlistKeys: [String]?
    let devicePlaylists: [String: [String]]?
    let lyricKeys: Set<String>?
    let day, seed, guid, playlist: String?
    let database: Data?
    let counts: Data?
}

private struct DevicePlay: Encodable {
    let key: String
    let count: UInt32
    let last: Double?
}

private struct DeviceTrack: Encodable {
    let id: UInt32
    let title, artist, album: String
    let duration, track, disc: UInt32
    let albumArtist, genre, location: String
    let year, rating, plays, bitrate, size, cover: UInt32
}
private struct DevicePicture: Encodable {
    let id: UInt32
    let file: String
    let offset: UInt32
    let width, height: Int
}
private struct DeviceList: Encodable {
    let name: String
    let ids: [UInt32]
}
private struct Statistics: Encodable {
    struct Entry: Encodable {
        let key: String
        let plays: Int
        init(_ value: ListeningStats.Entry) { key = value.key; plays = value.plays }
    }
    struct Bar: Encodable {
        let start: Int64
        let seconds: Double
    }
    let fromServer: Bool
    let plays: Int
    let seconds: Double
    let songs, artists, albums: [Entry]
    let bars: [Bar]

    init(_ stats: ListeningStats) {
        fromServer = stats.fromServer
        plays = stats.plays
        seconds = stats.seconds
        songs = stats.songs.map(Entry.init)
        artists = stats.artists.map(Entry.init)
        albums = stats.albums.map(Entry.init)
        bars = stats.bars.map { Bar(start: Int64($0.start.timeIntervalSince1970), seconds: $0.seconds) }
    }
}

private struct Result: Encodable {
    var error: String?
    var status: Int?
    var cookie, code: String?
    var parameters: [String: String]?
    var groups: [String: [String]]?
    var database: Data?
    var titles: [String]?
    var plays: [DevicePlay]?
    var lyrics: StructuredLyrics?
    var made, because, picks, discover: [String]?
    var dayPart: String?
    var deviceName: String?
    var deviceTracks: [DeviceTrack]?
    var deviceLists: [DeviceList]?
    var devicePictures: [DevicePicture]?
    var equalizer: [EqualizerPreset]?
    var statistics: Statistics?
    var query: SmartStatement?
    var mixInfo: [MixInfo]?
    var note: String?
}

private struct MixInfo: Encodable {
    let key, id, kind, title, subtitle, reason: String
}

private struct Suggestions: Decodable {
    let playlists: [[String]]
    let similar: [String: [String]]
    let dislikes: Set<String>
    let salt: String
}

private func recommendations(_ request: Request, _ index: TrackIndex) -> Result {
    let history = (request.history ?? []).map {
        PlayEvent(songId: $0.id, startedAt: Date(timeIntervalSince1970: $0.time), played: $0.seconds, duration: $0.duration,
                  source: $0.source.flatMap(PlaySource.init(rawValue:)) ?? .other)
    }
    let stats = Dictionary(grouping: history, by: \.songId).mapValues { events in
        let plays = events.filter(\.completed).count
        let lengths = events.filter { $0.duration > 0 }.map { min(1.0, $0.played / $0.duration) }
        return SongStats(plays: plays, skips: events.count - plays, lastPlayed: events.map(\.startedAt).max(),
                         completion: lengths.isEmpty ? 1 : lengths.reduce(0, +) / Double(lengths.count))
    }
    let context = request.suggestions
    let catalog = Catalog(index: index, playlists: context?.playlists ?? [], history: history, stats: stats,
                          similar: context?.similar ?? [:], dislikes: context?.dislikes ?? [])
    if request.action == "stats" {
        let stats = history.isEmpty ? ListeningStats(serverPlays: Array(catalog.tracks.values)) :
            ListeningStats(events: history, tracks: catalog.tracks, period: request.period.flatMap(StatsPeriod.init(rawValue:)) ?? .allTime)
        return Result(groups: ["\(stats.plays) plays · \(Int(stats.seconds / 60)) minutes": stats.songs.map(\.key)], statistics: Statistics(stats))
    }
    if request.action == "continue" {
        let queue = request.playlistKeys ?? []
        let ids = catalog.continuation(of: queue, seed: UInt64.random(in: 1...UInt64.max))
        return Result(groups: ["AutoPlay": ids], note: catalog.reason(seeds: Array(queue.suffix(5)), picks: ids, timeOfDay: true))
    }
    if request.action == "radio" {
        let seeds = request.seed.map { [$0] } ?? catalog.seeds(request.playlistKeys ?? [])
        let ids = catalog.radio(seeds: seeds, count: 50, seed: UInt64.random(in: 1...UInt64.max))
        return Result(groups: ["Radio": ids], note: catalog.reason(seeds: seeds, picks: ids))
    }
    let day = (request.day ?? "") + (context?.salt ?? "")
    var groups = [String: [String]]()
    var info = [MixInfo]()
    func add(_ mix: Mix) -> String {
        let label = mix.title + " · " + mix.subtitle
        // Two recordings may share the same title and artist.
        var key = label
        var n = 1
        while groups[key] != nil { n += 1; key = "\(label) (\(n))" }
        groups[key] = mix.trackIds
        info.append(MixInfo(key: key, id: mix.id, kind: mix.kind.rawValue, title: mix.title, subtitle: mix.subtitle, reason: mix.reason))
        return key
    }
    let made = catalog.madeForYou(day: day).map(add)
    let because = catalog.becauseYouListened(day: day).map(add)
    return Result(groups: groups, made: made, because: because, picks: catalog.topPicks(day: day),
                  discover: catalog.discover(day: day), dayPart: catalog.dayPart.phrase, mixInfo: info)
}

private func execute(_ request: Request) throws -> Result {
    switch request.action {
    case "smart":
        guard let smart = request.smart else { return Result(error: "Missing playlist rules.") }
        guard let rows = request.matches else { return Result(query: SmartStatement(smart)) }
        let result = SmartPlaylist.limited(rows.map { ($0.id, $0.duration, $0.size) }, smart)
        return Result(titles: result.ids)
    case "downloads": return Result(groups: request.offline?.select())
    case "handoff": return Result(status: request.handoff?.offer == true ? 1 : 0)
    case "equalizer": return Result(equalizer: EqualizerPreset.builtIn)
    case "lrc":
        let text = request.seed ?? ""
        return Result(lyrics: LRC.parse(text) ?? LRC.plain(text))
    case "lrclib": return Result(lyrics: try LRCLIBClient.decode(request.database ?? Data()))
    case "pairing":
        return access.withLock {
            $0.gate.open()
            return Result(code: $0.gate.code)
        }
    case "disconnect":
        access.withLock { $0 = RemoteAccess() }
        return Result()
    case "authorize":
        guard let web = request.web, LocalAddress.isLocal(Array(web.peer)) else { return Result(status: 403) }
        let http = HTTPRequest(method: web.method, path: web.path, query: web.query,
                               headers: web.headers, body: web.body)
        return access.withLock {
            switch $0.decide(http) {
            case .serve: return Result(parameters: http.parameters)
            case .respond(let response):
                return Result(status: response.status.code, cookie: response.headers.first { $0.0 == "Set-Cookie" }?.1,
                              database: response.body)
            }
        }
    case "page": return Result(database: Data(RemotePage.html.utf8))
    case "manifest": return Result(database: Data(RemotePage.manifest.utf8))
    case "silence": return Result(database: RemoteAudio.silence)
    case "deviceArtwork":
        guard let data = request.database else { return Result(error: "Missing artwork database") }
        let formats = ArtworkFormat.classic.sorted { $0.width > $1.width }
        return Result(devicePictures: try ArtworkDB.imageIndex(data).compactMap { image in
            for format in formats {
                if let loc = image.locations.first(where: { $0.formatId == format.id && Int($0.size) == format.byteSize }) {
                    return DevicePicture(id: image.id, file: loc.file, offset: loc.offset, width: format.width, height: format.height)
                }
            }
            return nil
        })
    case "browseDevice", "inspect", "append", "fixture", "plays":
        if request.action == "fixture" {
            return Result(database: try ITunesDB.empty(name: "MusicSync").serialize())
        }
        guard let data = request.database else { throw ITunesDBError.notITunesDB }
        if let raw = request.guid {
            let guid = try Hash58.parseGuid(raw)
            guard data.count >= 0x6C, guid.count == 8, data[0x30] <= 1, data[0x31] == 0,
                  data[0x30] == 0 || Hash58.verify(data, guid: guid) else {
                return Result(error: "Unsupported database or FireWire GUID mismatch")
            }
        }
        var db = try ITunesDB.parse(data)
        if request.action == "browseDevice" {
            return Result(deviceName: db.name, deviceTracks: db.tracks.map {
                DeviceTrack(id: $0.id, title: $0.title, artist: $0.artist, album: $0.album,
                            duration: $0.lengthMs / 1000, track: $0.trackNumber, disc: $0.discNumber,
                            albumArtist: $0.albumArtist, genre: $0.genre, location: ITunesDB.relativePath(ipodLocation: $0.location),
                            year: $0.year, rating: UInt32($0.rating) / 20, plays: $0.playCount, bitrate: $0.bitrate,
                            size: $0.size, cover: $0.mhiiLink)
            }, deviceLists: db.playlists.filter { !$0.isMaster }.map { DeviceList(name: $0.name, ids: $0.trackIDs) })
        }
        let titles = db.tracks.map { $0.artist + "\u{1f}" + $0.title + "\u{1f}" + $0.album }
        if request.action == "inspect" { return Result(titles: titles) }
        if request.action == "plays", let counts = request.counts {
            let entries = try PlayCounts.parse(counts).entries
            guard entries.count <= titles.count else { throw ITunesDBError.corrupt("Play Counts length") }
            return Result(plays: entries.enumerated().compactMap { index, entry in
                guard entry.playCount > 0 else { return nil }
                return DevicePlay(key: titles[index], count: entry.playCount, last: entry.lastPlayed?.timeIntervalSince1970)
            })
        }
        let guid = try Hash58.parseGuid(request.guid ?? "")
        guard guid.count == 8 else { return Result(error: "Expected an 8-byte device GUID") }
        var ids = [UInt32]()
        let art = try request.artwork.map { try ArtworkDB.load(artworkDirectory: URL(fileURLWithPath: $0)) }
        if let sizes = request.artSizes { try art?.stageAppends(after: sizes) }
        var images = [String: (UInt32, UInt32)]()
        for song in request.songs {
            guard let path = song.location, let value = song.size, let size = UInt32(exactly: value), size > 0 else {
                return Result(error: "Missing audio file metadata")
            }
            var t = Track()
            t.title = song.title
            t.artist = song.artist
            t.album = song.album
            t.albumArtist = song.albumArtist ?? ""
            t.discNumber = UInt32(clamping: song.disc ?? 0)
            t.genre = song.genre
            t.year = UInt32(clamping: song.year)
            t.trackNumber = UInt32(clamping: song.track)
            t.rating = UInt8(clamping: min(5, max(0, song.rating)) * 20)
            t.lengthMs = UInt32(clamping: song.duration) &* 1000
            t.location = ITunesDB.ipodLocation(relativePath: path)
            t.size = size
            if let file = request.files?[path], let info = try? Gapless.read(from: URL(fileURLWithPath: file)) {
                t.pregap = UInt32(clamping: info.pregap)
                t.postgap = UInt32(clamping: info.postgap)
                t.sampleCount = UInt64(clamping: info.sampleCount)
                t.gaplessTrackFlag = true
                t.gaplessAlbumFlag = true
                t.lengthMs = UInt32(clamping: info.sampleCount * 1000 / 44100)
            }
            t.timeAdded = Date()
            t.timeModified = t.timeAdded
            t.soundcheck = song.gain == 0 ? 0 : soundcheck(fromReplayGainDB: song.gain)
            t.playCount = UInt32(clamping: song.plays)
            t.bitrate = UInt32([128, 192, 256, 320].contains(song.bitRate ?? 0) ? (song.bitRate ?? 256) : 256)
            t.lyricsFlag = request.lyricKeys?.contains(song.id) == true
            t.dbid = UInt64.random(in: 1...UInt64.max)
            if let art, let source = request.covers?[song.cover] {
                if images[song.cover] == nil {
                    let pixels = try Data(contentsOf: URL(fileURLWithPath: source))
                    let size = UInt32(pixels.count)
                    let id = try art.addImage(ArtworkSource(rgba: pixels), sourceSize: size, songDbid: t.dbid)
                    images[song.cover] = (id, size)
                }
                if let (id, size) = images[song.cover] { t.setArtwork(imageID: id, sourceSize: size) }
            }
            ids.append(db.addTrack(t))
        }
        if let lists = request.devicePlaylists {
            let pairs = db.tracks.map { (($0.artist + "\u{1f}" + $0.title + "\u{1f}" + $0.album).lowercased(), $0.id) }
            let index = Dictionary(pairs, uniquingKeysWith: { first, _ in first })
            var changed = false
            for name in lists.keys.sorted() where !name.isEmpty {
                let order = (lists[name] ?? []).compactMap { index[$0.lowercased()] }
                if !order.isEmpty && !db.playlists.contains(where: { $0.name == name && $0.trackIDs == order }) {
                    db.playlists.append(Playlist(name: name, trackIDs: order))
                    changed = true
                }
            }
            if !changed && request.songs.isEmpty { return Result(database: data) }
        } else if let name = request.playlist, !name.isEmpty {
            if let keys = request.playlistKeys {
                let pairs = db.tracks.map { (($0.artist + "\u{1f}" + $0.title + "\u{1f}" + $0.album).lowercased(), $0.id) }
                let index = Dictionary(pairs, uniquingKeysWith: { first, _ in first })
                ids = keys.compactMap { index[$0.lowercased()] }
            }
            if !ids.isEmpty && !db.playlists.contains(where: { $0.name == name && $0.trackIDs == ids }) {
                db.playlists.append(Playlist(name: name, trackIDs: ids))
            } else if request.songs.isEmpty { return Result(database: data) }
        }
        let output = try db.serialize(firewireGuid: guid)
        guard Hash58.verify(output, guid: guid), try ITunesDB.parse(output).tracks.map({ $0.id }) == db.tracks.map({ $0.id }) else {
            return Result(error: "Invalid database output")
        }
        if !images.isEmpty { try art?.save(compactingAbove: nil) }
        return Result(database: output)
    default: return Result(error: "Unknown operation")
    }
}

// UTF-8 JSON. Only the matching release function may free the returned buffer.
@c(ms_request_v1)
public func requestV1(_ input: UnsafePointer<CChar>) -> UnsafeMutablePointer<CChar>? {
    let result: Result
    do {
        result = try execute(JSONDecoder().decode(Request.self, from: Data(bytes: input, count: strlen(input))))
    } catch {
        result = Result(error: String(describing: error))
    }
    return encode(result)
}

private final class OpenLibrary: Sendable {
    let index: TrackIndex
    init(_ index: TrackIndex) { self.index = index }
}

// The library comes as a table (`TrackTable`), because JSON takes seconds for a large one. It stays
// indexed for any number of recommendation requests, until the caller closes it.
@c(ms_library_open_v1)
public func openLibraryV1(_ table: UnsafePointer<UInt8>, _ count: Int32) -> UnsafeMutableRawPointer? {
    let index = TrackIndex(TrackTable.read(UnsafeBufferPointer(start: table, count: Int(count))))
    return Unmanaged.passRetained(OpenLibrary(index)).toOpaque()
}

@c(ms_library_close_v1)
public func closeLibraryV1(_ library: UnsafeMutableRawPointer) {
    Unmanaged<OpenLibrary>.fromOpaque(library).release()
}

@c(ms_recommend_v1)
public func recommendV1(_ library: UnsafeMutableRawPointer, _ input: UnsafePointer<CChar>) -> UnsafeMutablePointer<CChar>? {
    let index = Unmanaged<OpenLibrary>.fromOpaque(library).takeUnretainedValue().index
    let result: Result
    do {
        let request = try JSONDecoder().decode(Request.self, from: Data(bytes: input, count: strlen(input)))
        result = recommendations(request, index)
    } catch {
        result = Result(error: String(describing: error))
    }
    return encode(result)
}

// Mono 11,025 Hz input. Use the same length budget and analyzer as the
// Apple PCM reader. The returned JSON belongs to ms_free_v1.
// Positive milliseconds save a bookmark, zero removes it, -1 leaves it unchanged.
@c(ms_bookmark_v1)
public func bookmarkV1(_ elapsed: Double, _ duration: Int32) -> Int64 {
    switch ResumePoint.action(elapsed: elapsed, duration: Double(duration)) {
    case let .save(ms): Int64(ms)
    case .delete: 0
    case .none: -1
    }
}

@c(ms_resume_v1)
public func resumeV1(_ position: Int64, _ duration: Int32) -> Double {
    ResumePoint.resume(position: Int(clamping: position), duration: Double(duration)) ?? 0
}

@c(ms_analysis_v1)
public func analysisV1(_ samples: UnsafePointer<Float>, _ count: Int32) -> UnsafeMutablePointer<CChar>? {
    guard count > 0, count <= 20 * 60 * 11025 else { return nil }
    let mono = UnsafeBufferPointer(start: samples, count: Int(count)).map {
        $0.isFinite ? max(-1, min(1, $0)) : 0
    }
    return encode(SongAnalysis(samples: mono))
}

private func encode<T: Encodable>(_ result: T) -> UnsafeMutablePointer<CChar>? {
    guard let bytes = try? JSONEncoder().encode(result) else { return nil }
    let output = UnsafeMutablePointer<CChar>.allocate(capacity: bytes.count + 1)
    bytes.copyBytes(to: UnsafeMutableRawBufferPointer(start: output, count: bytes.count))
    output[bytes.count] = 0
    return output
}

@c(ms_free_v1)
public func freeV1(_ output: UnsafeMutablePointer<CChar>) {
    output.deallocate()
}

// The managed queue owns all Song objects. Return a permutation of the
// existing positions followed by the new ones, so identical tracks do not
// collapse and metadata never needs to be marshalled for a queue edit.
@c(ms_queue_v1)
public func editQueue(_ action: Int32, _ count: Int32, _ added: Int32, _ target: Int32,
                      _ current: UnsafeMutablePointer<Int32>, _ origins: UnsafeMutablePointer<UInt8>,
                      _ offsets: UnsafePointer<Int32>?, _ size: Int32,
                      _ order: UnsafeMutablePointer<Int32>) -> Int32 {
    guard count >= 0, added >= 0, count <= Int32.max - added,
          size >= 0, size <= count, size == 0 || offsets != nil else { return -1 }
    let kinds: [QueueOrigin] = [.source, .user, .autoPlay]
    let existing = Array(0..<Int(count))
    let incoming = Array(Int(count)..<Int(count + added))
    let groups = existing.map { i in origins[i] < 3 ? kinds[Int(origins[i])] : .source }
    let changes = (0..<Int(size)).map { Int(offsets![$0]) }
    guard changes.allSatisfy(existing.indices.contains) else { return -1 }
    var line = PlayQueue(items: existing, origins: groups, index: Int(current.pointee),
                         sourceOrder: action == 4 ? changes : nil)
    switch action {
    case 0...2:
        let start = line.replace(incoming, startAt: Int(target), shuffle: action != 0, randomStart: action == 2)
        line.index = incoming.isEmpty ? nil : start
    case 3: line.setShuffle(true)
    case 4: line.setShuffle(false)
    case 5: line.insertNext(incoming)
    case 6: line.insertLast(incoming)
    case 7: line.appendAutoPlay(incoming)
    case 8: line.remove(at: IndexSet(changes))
    case 9: line.move(from: IndexSet(changes), to: Int(target))
    case 10: line.clearUpcoming()
    default: return -1
    }
    guard line.items.count <= Int(count + added) else { return -1 }
    for i in line.items.indices {
        order[i] = Int32(line.items[i])
        origins[i] = line.origins[i] == .source ? 0 : line.origins[i] == .user ? 1 : 2
    }
    current.pointee = Int32(line.index ?? -1)
    return Int32(line.items.count)
}

// Two rows of duration, start, end, intro, outro, bpm, downbeat, strength.
// Buffer lengths are fixed in the managed wrapper. The caller owns both.
@c(ms_transition_v1)
public func transitionV1(_ input: UnsafePointer<Double>, _ rate: Double,
                         _ output: UnsafeMutablePointer<Double>) -> Int32 {
    func analysis(_ i: Int) -> SongAnalysis {
        SongAnalysis(duration: input[i], soundStart: input[i+1], soundEnd: input[i+2],
                     introEnd: input[i+3], outroStart: input[i+4], bpm: input[i+5],
                     downbeat: input[i+6], beatStrength: input[i+7])
    }
    guard let t = AutoMix.plan(from: analysis(0), to: analysis(8), outgoingRate: rate) else { return 0 }
    output[0] = t.at
    output[1] = t.offset
    output[2] = t.duration
    output[3] = Double(t.rate)
    return 1
}
