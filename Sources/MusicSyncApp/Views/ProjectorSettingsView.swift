#if os(macOS)
import MilkDropKit
import Support
import SwiftUI

struct ProjectorSettingsView: View {
    @State private var address = ""
    @Environment(AppModel.self) private var model
    @AppStorage("projectorOutput", store: .app) private var output = "desktop"
    @AppStorage("projectorAwake", store: .app) private var awake = true
    @AppStorage("projectorAvoid", store: .app) private var avoid = true
    @AppStorage("projectorProfile", store: .app) private var profile = -1
    @AppStorage(VisualizerSettings.projectorRenderProfile, store: .app) private var renderProfile = RenderProfile.performance
    @AppStorage(VisualizerSettings.compatibility, store: .app) private var compatibility = Compatibility.original
    @AppStorage("projectorCompute", store: .app) private var compute = false
    @AppStorage("projectorAuto", store: .app) private var automatic = false
    @AppStorage("projectorPriority", store: .app) private var priority = 0
    private var place: Binding<Int> {
        Binding { automatic ? 0 : compute ? 2 : 1 } set: { (automatic, compute) = ($0 == 0, $0 == 2) }
    }
    @AppStorage("projectorOffset", store: .app) private var offset = 0.0
    @AppStorage("projectorTimeout", store: .app) private var timeout = 30
    @AppStorage("projectorIdle", store: .app) private var idle = 60

    var body: some View {
        @Bindable var projector = model.projector
        let server = projector.server
        let hooks = projector.hooks
        Form {
            Section {
                Toggle("Enable Android projector", isOn: $projector.enabled)
                if projector.enabled {
                    LabeledContent("Status", value: server.status)
                    if !server.connected {
                        ForEach(server.devices.keys.sorted(), id: \.self) { name in
                            Button(name) {
                                if let target = server.devices[name] { server.connect(target) }
                            }
                        }
                        HStack {
                            TextField("Projector IP", text: $address)
                            Button("Connect") { server.manual(address) }.disabled(address.isEmpty)
                        }
                        if !server.code.isEmpty {
                            LabeledContent("Comparison code") { Text(server.code).monospaced().textSelection(.enabled) }
                            Button("Codes match") { server.confirm() }.disabled(!server.canConfirm)
                            Button("Cancel") { server.disconnect() }
                        }
                    }
                    if !projector.device.isEmpty {
                        LabeledContent(projector.device) { Button("Forget") { server.forget() } }
                    }
                    if !projector.metrics.isEmpty { Text(projector.metrics) }
                    if !projector.timing.isEmpty { Text(projector.timing) }
                    if !projector.load.isEmpty { Text(projector.load) }
                    if projector.fallback { Text("No eligible presets. Showing Spectrum.") }
                }
            } footer: {
                Text("Open MusicSync on Android. Select the projector here and compare both codes. Choose Allow on Android, then confirm here. Forget a paired device before switching.")
            }
            Section("Playback") {
                Picker("Audio output", selection: $output) {
                    Text("Desktop only").tag("desktop")
                    Text("Projector only").tag("projector")
                    Text("Both").tag("both")
                }
                if !projector.audioError.isEmpty { Text(projector.audioError).foregroundStyle(.orange) }
                if output == "desktop" {
                    Stepper("Extra visualizer lead: \(Int(offset)) ms", value: $offset, in: -250...250, step: 10)
                }
                Toggle("Keep projector awake during playback", isOn: $awake)
                Stepper("Allow sleep after \(idle) seconds", value: $idle, in: 0...600, step: 15)
                Picker("Resolution", selection: $profile) {
                    Text("Automatic").tag(-1)
                    Text("Ultra Low · 240p").tag(0)
                    Text("Low · 360p").tag(1)
                    Text("Balanced · 480p").tag(2)
                    Text("High · 720p").tag(3)
                    Text("Desktop · 1080p").tag(4)
                    Text("Native display").tag(5)
                }
                Picker("Render profile", selection: $renderProfile) {
                    ForEach(RenderProfile.allCases, id: \.self) { Text($0.title).tag($0) }
                }
                .disabled(compatibility != .original)
                .help("For MilkDrop Original only. Performance looks about the same as MilkDrop. Original has its full mesh and the order of its calculations. Exact gives every pixel of MilkDrop, but it is many times slower and loads presets for seconds. With the last two the projector computes all presets itself.")
                Picker("Render presets", selection: place) {
                    Text("Automatic").tag(0)
                    Text("On the projector").tag(1)
                    Text("Compute on this Mac").tag(2)
                }
                .help("Automatic uses the projector while it is fast enough. Compute on this Mac: this Mac analyzes the sound and runs the preset, and the projector draws the result. Without the Mac's frames the projector computes them itself.")
                if automatic {
                    Picker("Priority", selection: $priority) {
                        Text("Balanced").tag(0)
                        Text("Picture quality").tag(1)
                    }
                    .help("With Automatic resolution, Picture quality keeps at least 480p on the projector. Balanced lowers the resolution first.")
                }
                if automatic || compute, !projector.sceneReport.isEmpty { Text(projector.sceneReport) }
                Toggle("Skip slow presets in automatic rotation", isOn: $avoid)
                LabeledContent("\(projector.excluded.count) excluded presets") {
                    Button("Reset history") { projector.resetHistory() }
                }
            }
            Section("Playback scripts") {
                ForEach(ProjectorEvent.allCases, id: \.rawValue) { event in
                    LabeledContent(event.title) {
                        if let path = hooks.paths[event], !path.isEmpty {
                            Button(URL(fileURLWithPath: path).lastPathComponent) { hooks.choose(event) }.help(path)
                            Button("Test") { hooks.run(event, device: projector.device) }
                            Button("Clear") { hooks.set(event, path: "") }
                        } else { Button("Choose…") { hooks.choose(event) } }
                    }
                }
                Stepper("Timeout: \(timeout) seconds", value: $timeout, in: 1...120)
                if !hooks.result.isEmpty { Text(hooks.result).font(.caption).textSelection(.enabled) }
                Text("Scripts run locally while projection is enabled, even when the projector is asleep. Choosing a start script also fills an empty resume slot.").font(.footnote)
            }
        }
        .formStyle(.grouped)
        .settingsPageSize(width: 520)
        .onDisappear { server.closePairing() }
        .task { await projector.measureLoad() }
    }
}
#endif
