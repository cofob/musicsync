#if os(macOS)
import CryptoKit
import Foundation
import Network
import Observation
import Remote
import Security
import Support
import Synchronization

/// The Mac initiates every connection. Only a pinned projector can receive PCM.
@MainActor @Observable final class ProjectorServer {
    private(set) var status = "Off"
    private(set) var code = ""
    private(set) var devices: [String: NWEndpoint] = [:]
    private(set) var device = UserDefaults.app.string(forKey: "displayV2Name") ?? ""
    private(set) var pin = UserDefaults.app.string(forKey: "displayV2Pin") ?? ""
    private(set) var canConfirm = false
    private(set) var connected = false
    var scheduled: Bool { connected }
    @ObservationIgnored var onChange: ((Bool) -> Void)?
    @ObservationIgnored var onMessage: (([String: Any]) -> Void)?
    @ObservationIgnored private var browser: NWBrowser?
    @ObservationIgnored private var peer: NWConnection?
    @ObservationIgnored private var generation = 0
    @ObservationIgnored private var pending = 0
    @ObservationIgnored private var candidate = ""
    @ObservationIgnored private var name = ""
    @ObservationIgnored private var lastReply = Date()
    @ObservationIgnored private var timer: Task<Void, Never>?
    private final class Leaf: Sendable { let bytes = Mutex<Data?>(nil) }

    func forget() {
        disconnect()
        pin = ""
        device = ""
        for key in ["displayV2Name", "displayV2Pin", "displayHost", "displayService"] {
            UserDefaults.app.removeObject(forKey: key)
        }
    }

    func disconnect() {
        generation += 1
        timer?.cancel()
        timer = nil
        peer?.cancel()
        peer = nil
        pending = 0
        code = ""
        canConfirm = false
        status = "Choose a projector"
        if connected {
            connected = false
            onChange?(false)
        }
    }

    func stop() {
        disconnect()
        browser?.cancel()
        browser = nil
        devices = [:]
        status = "Off"
    }

    func start() {
        stop()
        status = "Looking for projectors…"
        let browse = NWBrowser(for: .bonjour(type: "_msdisplay._tcp", domain: "local."), using: .tcp)
        browser = browse
        browse.browseResultsChangedHandler = { [weak self, weak browse] results, _ in
            Task { @MainActor in
                guard let self, let browse, self.browser === browse else { return }
                var found = [String: NWEndpoint]()
                for result in results {
                    if case .service(let name, _, _, _) = result.endpoint { found[name] = result.endpoint }
                }
                self.devices = found
                if self.peer == nil && !found.isEmpty { self.status = "Choose a projector" }
            }
        }
        browse.start(queue: .main)
        if !pin.isEmpty {
            if let service = UserDefaults.app.string(forKey: "displayService") {
                connect(.service(name: service, type: "_msdisplay._tcp", domain: "local.", interface: nil))
            } else if let address = UserDefaults.app.string(forKey: "displayHost") { manual(address) }
        }
    }

    func manual(_ address: String) {
        let host = NWEndpoint.Host(address.trimmingCharacters(in: .whitespacesAndNewlines))
        guard Self.local(host) else { status = "Enter the local IP shown on Android."; return }
        connect(.hostPort(host: host, port: 8687))
    }

    private static func local(_ host: NWEndpoint.Host) -> Bool {
        switch host {
        case .ipv4(let a): return LocalAddress.isLocal(Array(a.rawValue))
        case .ipv6(let a): return LocalAddress.isLocal(Array(a.rawValue))
        default: return false
        }
    }

    private func failed(_ message: String, retry: Bool = false) {
        let target = peer?.endpoint
        disconnect()
        status = message
        guard retry, !pin.isEmpty, let target else { return }
        let request = generation
        timer = Task { [weak self] in
            try? await Task.sleep(for: .seconds(5))
            guard let self, self.generation == request else { return }
            self.connect(target)
        }
    }

    func connect(_ target: NWEndpoint) {
        disconnect()
        let request = generation
        status = "Connecting…"
        Task {
            do {
                let p12 = try await Task.detached(priority: .utility) { try Self.certificate() }.value
                guard request == generation else { return }
                var items: CFArray?
                let options = [kSecImportExportPassphrase as String: "", kSecImportToMemoryOnly as String: true] as [String: Any]
                guard SecPKCS12Import(p12 as CFData, options as CFDictionary, &items) == errSecSuccess,
                      let item = (items as? [[String: Any]])?.first,
                      let raw = item[kSecImportItemIdentity as String] else { throw CocoaError(.fileReadCorruptFile) }
                let identity = raw as! SecIdentity
                var cert: SecCertificate?
                guard SecIdentityCopyCertificate(identity, &cert) == errSecSuccess, let cert,
                      let local = sec_identity_create(identity) else { throw CocoaError(.fileReadCorruptFile) }
                let desktop = SecCertificateCopyData(cert) as Data
                let tls = NWProtocolTLS.Options()
                sec_protocol_options_set_local_identity(tls.securityProtocolOptions, local)
                let expected = pin
                let leaf = Leaf()
                sec_protocol_options_set_verify_block(tls.securityProtocolOptions, { _, trust, complete in
                    let ref = sec_trust_copy_ref(trust).takeRetainedValue()
                    guard let chain = SecTrustCopyCertificateChain(ref) as? [SecCertificate],
                          let first = chain.first else { complete(false); return }
                    let data = SecCertificateCopyData(first) as Data
                    let hash = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
                    leaf.bytes.withLock { $0 = data }
                    complete(expected.isEmpty || expected == hash)
                }, .global())
                let tcp = NWProtocolTCP.Options()
                tcp.noDelay = true
                let c = NWConnection(to: target, using: NWParameters(tls: tls, tcp: tcp))
                peer = c
                c.stateUpdateHandler = { [weak self, weak c] state in
                    Task { @MainActor in
                        guard let self, let c, self.peer === c else { return }
                        switch state {
                        case .ready:
                            guard let receiver = leaf.bytes.withLock({ $0 }) else {
                                self.failed("Missing projector certificate."); return
                            }
                            self.open(c, desktop: desktop, receiver: receiver)
                        case .failed, .cancelled: self.failed("Projector unavailable. Check the address and pairing.", retry: true)
                        default: break
                        }
                    }
                }
                lastReply = Date()
                c.start(queue: .main)
                timer = Task { [weak self, weak c] in
                    while !Task.isCancelled {
                        try? await Task.sleep(for: .seconds(5))
                        guard let self, let c, self.peer === c else { return }
                        let limit: Double = self.connected ? 20 : (self.code.isEmpty ? 10 : 50)
                        if -self.lastReply.timeIntervalSinceNow > limit {
                            self.failed("Connection timed out.", retry: true)
                            return
                        }
                        if self.connected || self.canConfirm { self.send(["type":"ping"]) }
                    }
                }
            } catch { if request == generation { failed(error.localizedDescription) } }
        }
    }

    private func open(_ c: NWConnection, desktop: Data, receiver: Data) {
        if case .hostPort(let host, let port) = c.currentPath?.remoteEndpoint {
            guard port == 8687, Self.local(host) else { failed("Select a local projector."); return }
        }
        candidate = SHA256.hash(data: receiver).map { String(format: "%02x", $0) }.joined()
        if pin.isEmpty {
            let digits = SHA256.hash(data: desktop + receiver).prefix(6).map { String(format: "%02X", $0) }
            code = stride(from: 0, to: 6, by: 2).map { digits[$0] + digits[$0+1] }.joined(separator: "  ")
            status = "Compare the codes and select Allow on the projector."
        }
        send(["type":"hello","v":2,"sync":1,"name":ProcessInfo.processInfo.hostName])
        read(c)
    }

    func confirm() {
        guard canConfirm, let peer else { return }
        canConfirm = false
        code = ""
        pin = candidate
        device = name
        UserDefaults.app.set(pin, forKey: "displayV2Pin")
        UserDefaults.app.set(device, forKey: "displayV2Name")
        if case .service(let service, _, _, _) = peer.endpoint {
            UserDefaults.app.set(service, forKey: "displayService")
        } else { UserDefaults.app.removeObject(forKey: "displayService") }
        if case .hostPort(let host, _) = peer.currentPath?.remoteEndpoint ?? peer.endpoint {
            UserDefaults.app.set("\(host)", forKey: "displayHost")
        }
        connected = true
        status = "Connected"
        onChange?(true)
    }

    private func read(_ c: NWConnection, body: Int? = nil) {
        let size = body ?? 4
        c.receive(minimumIncompleteLength: size, maximumLength: size) { [weak self] data, _, _, error in
            Task { @MainActor in
                guard let self, self.peer === c else { return }
                guard error == nil, let data, data.count == size else {
                    self.failed("Disconnected", retry: true)
                    return
                }
                if body == nil {
                    let count = data.reduce(0) { ($0 << 8) | Int($1) }
                    guard (1...4096).contains(count) else { self.failed("Invalid frame"); return }
                    self.read(c, body: count)
                    return
                }
                guard let msg = try? JSONSerialization.jsonObject(with: data) as? [String: Any] else {
                    self.failed("Invalid control message"); return
                }
                if self.connected {
                    self.lastReply = Date()
                    self.onMessage?(msg)
                } else if !self.canConfirm {
                    guard msg["type"] as? String == "hello", msg["v"] as? Int == 2, msg["sync"] as? Int == 1 else {
                        self.failed("Connection declined. To change computers, choose Forget computer on Android.")
                        return
                    }
                    self.lastReply = Date()
                    self.name = String((msg["name"] as? String ?? "Android").prefix(64))
                    self.canConfirm = true
                    if self.pin.isEmpty { self.status = "Confirm here if both codes match." }
                    else { self.confirm() }
                }
                self.read(c)
            }
        }
    }

    func send(_ message: [String: Any]) {
        guard let data = try? JSONSerialization.data(withJSONObject: message) else { return }
        write(data, binary: false)
    }

    func audio(_ data: Data) {
        if connected && pending < 12 { write(data, binary: true) }
    }

    private func write(_ data: Data, binary: Bool) {
        guard let c = peer else { return }
        var length = Int32(binary ? -data.count : data.count).bigEndian
        var frame = withUnsafeBytes(of: &length) { Data($0) }
        frame.append(data)
        pending += 1
        c.send(content: frame, completion: .contentProcessed { [weak self] error in
            Task { @MainActor in
                guard let self, self.peer === c else { return }
                self.pending -= 1
                if error != nil { self.failed("Disconnected", retry: true) }
            }
        })
    }

    nonisolated private static func certificate() throws -> Data {
        let fm = FileManager.default
        let base = Paths.appSupport("Projector")
        let file = base.appendingPathComponent("identity.p12")
        if fm.fileExists(atPath: file.path) { return try Data(contentsOf: file) }
        let dir = base.appendingPathComponent(UUID().uuidString)
        try fm.createDirectory(at: dir, withIntermediateDirectories: false, attributes: [.posixPermissions: 0o700])
        defer { try? fm.removeItem(at: dir) }
        func run(_ args: [String]) throws {
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/usr/bin/openssl")
            process.arguments = args
            process.currentDirectoryURL = dir
            process.standardInput = FileHandle.nullDevice
            process.standardError = FileHandle.nullDevice
            try process.run()
            process.waitUntilExit()
            guard process.terminationStatus == 0 else { throw CocoaError(.fileWriteUnknown) }
        }
        try run(["req","-new","-x509","-newkey","rsa:2048","-nodes","-days","3650","-subj","/CN=MusicSync",
                 "-keyout","key.pem","-out","cert.pem"])
        try run(["pkcs12","-export","-inkey","key.pem","-in","cert.pem","-passout","pass:","-out","identity.p12"])
        let temp = dir.appendingPathComponent("identity.p12")
        try fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: temp.path)
        try fm.moveItem(at: temp, to: file)
        return try Data(contentsOf: file)
    }

}
#endif
