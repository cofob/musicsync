#if os(macOS)
import Foundation
import MilkDropKit
import Network
import Observation
import Remote
import Support

/// The Mac initiates every connection. The link is plain TCP without encryption. The saved identifier only tells the
/// paired projector from others, so use it on a trusted network.
@MainActor @Observable final class ProjectorServer {
    private(set) var status = "Off"
    private(set) var code = ""
    private(set) var devices: [String: NWEndpoint] = [:]
    private(set) var device = UserDefaults.app.string(forKey: "displayV3Name") ?? ""
    private(set) var pin = UserDefaults.app.string(forKey: "displayV3Receiver") ?? ""
    private(set) var canConfirm = false
    private(set) var connected = false
    var scheduled: Bool { connected }
    /// The projector can draw frames computed here.
    private(set) var drawsScenes = false
    /// It keeps playing without sound packets and reports missing frames at once.
    private(set) var drawsSilently = false
    @ObservationIgnored var onChange: ((Bool) -> Void)?
    @ObservationIgnored var onMessage: (([String: Any]) -> Void)?
    @ObservationIgnored private var browser: NWBrowser?
    @ObservationIgnored private var peer: NWConnection?
    @ObservationIgnored private var generation = 0
    @ObservationIgnored private var pending = 0
    @ObservationIgnored private var pendingScenes = 0
    @ObservationIgnored private var candidate = ""
    @ObservationIgnored private var name = ""
    /// Bytes since the start, without the TCP and IP headers.
    @ObservationIgnored private(set) var traffic = (sent: 0, received: 0)
    @ObservationIgnored private var lastReply = Date()
    @ObservationIgnored private var timer: Task<Void, Never>?
    /// 3: plain TCP and random identifiers. 2 used TLS certificates.
    private static let version = 3

    func forget() {
        disconnect()
        pin = ""
        device = ""
        for key in ["displayV3Name", "displayV3Receiver", "displayHost", "displayService"] {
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
        pendingScenes = 0
        drawsScenes = false
        drawsSilently = false
        code = ""
        canConfirm = false
        status = "Choose a projector"
        if connected {
            connected = false
            onChange?(false)
        }
    }

    /// Ends a pairing that nobody finished.
    func closePairing() {
        if !connected && !code.isEmpty { disconnect() }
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
            try? await Task.sleep(for: .seconds(1))
            guard let self, self.generation == request else { return }
            self.connect(target)
        }
    }

    func connect(_ target: NWEndpoint) {
        disconnect()
        status = "Connecting…"
        let tcp = NWProtocolTCP.Options()
        tcp.noDelay = true
        tcp.connectionTimeout = 2
        let c = NWConnection(to: target, using: NWParameters(tls: nil, tcp: tcp))
        peer = c
        c.stateUpdateHandler = { [weak self, weak c] state in
            Task { @MainActor in
                guard let self, let c, self.peer === c else { return }
                switch state {
                case .ready: self.open(c)
                case .failed, .cancelled: self.failed("Projector unavailable. Check the address.", retry: true)
                // A sleeping projector refuses the port. Network would wait for another network. The first connection can
                // instead wait for the permission to use the local network.
                case .waiting where !self.pin.isEmpty: self.failed("Projector unavailable. Retrying…", retry: true)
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
    }

    private func open(_ c: NWConnection) {
        if case .hostPort(let host, let port) = c.currentPath?.remoteEndpoint {
            guard port == 8687, Self.local(host) else { failed("Select a local projector."); return }
        }
        let digits = String(format: "%06d", Int.random(in: 0..<1_000_000))
        if pin.isEmpty {
            code = "\(digits.prefix(3)) \(digits.suffix(3))"
            status = "Compare the codes and select Allow on the projector."
        }
        send(["type":"hello","v":Self.version,"sync":1,"id":Self.identity(),"code":digits,"name":ProcessInfo.processInfo.hostName])
        read(c)
    }

    func confirm() {
        guard canConfirm, let peer else { return }
        canConfirm = false
        code = ""
        pin = candidate
        device = name
        UserDefaults.app.set(pin, forKey: "displayV3Receiver")
        UserDefaults.app.set(device, forKey: "displayV3Name")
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
                self.traffic.received += size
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
                    guard msg["type"] as? String == "hello", msg["v"] as? Int == Self.version, msg["sync"] as? Int == 1,
                          let id = msg["id"] as? String, id.count == 64 else {
                        self.failed("Connection declined. To change computers, choose Forget computer on Android.")
                        return
                    }
                    guard self.pin.isEmpty || self.pin == id else {
                        self.failed("Another projector answers at this address. Forget the saved projector to pair it.")
                        return
                    }
                    self.candidate = id
                    self.lastReply = Date()
                    self.name = String((msg["name"] as? String ?? "Android").prefix(64))
                    self.drawsScenes = msg["scene"] as? Int == SceneSender.version
                    self.drawsSilently = msg["overlap"] as? Int == 1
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

    /// Each frame is complete, so that a slow network costs only some of them.
    func scene(_ data: Data, at presentation: Int64) {
        guard connected, drawsScenes, pendingScenes < 8 else { return }
        var frame = Data(capacity: data.count + 20)
        func append<T: FixedWidthInteger>(_ value: T) { withUnsafeBytes(of: value.bigEndian) { frame.append(contentsOf: $0) } }
        append(Int32(-4_194_304 - data.count))
        append(Int64(DispatchTime.now().uptimeNanoseconds / 1_000_000))
        append(presentation)
        frame.append(data)
        guard let c = peer else { return }
        traffic.sent += frame.count
        pendingScenes += 1
        c.send(content: frame, completion: .contentProcessed { [weak self] error in
            Task { @MainActor in
                guard let self, self.peer === c else { return }
                self.pendingScenes -= 1
                if error != nil { self.failed("Disconnected", retry: true) }
            }
        })
    }

    private func write(_ data: Data, binary: Bool) {
        guard let c = peer else { return }
        var length = Int32(binary ? -data.count : data.count).bigEndian
        var frame = withUnsafeBytes(of: &length) { Data($0) }
        frame.append(data)
        traffic.sent += frame.count
        pending += 1
        c.send(content: frame, completion: .contentProcessed { [weak self] error in
            Task { @MainActor in
                guard let self, self.peer === c else { return }
                self.pending -= 1
                if error != nil { self.failed("Disconnected", retry: true) }
            }
        })
    }

    /// Tells paired devices apart. Not a secret, because the link has no encryption.
    private static func identity() -> String {
        if let id = UserDefaults.app.string(forKey: "displayV3Id") { return id }
        let id = (0..<32).map { _ in String(format: "%02x", UInt8.random(in: .min ... .max)) }.joined()
        UserDefaults.app.set(id, forKey: "displayV3Id")
        return id
    }
}
#endif
