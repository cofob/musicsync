#if !os(Android) && !os(WASI)
import Synchronization
#endif

/// The engine whose picture a preset should give, where engines differ (`Renderer/COMPATIBILITY.md`).
/// `projectM` works with OpenGL ES. The other renderers, and `butterchurn`, still give the picture of the original.
public enum Compatibility: Int32, CaseIterable, Sendable {
    case original, projectM, butterchurn

    public var title: String {
        switch self {
        case .original: "MilkDrop Original"
        case .projectM: "projectM"
        case .butterchurn: "Butterchurn"
        }
    }

    /// For presets compiled over the C interface.
    #if os(Android) || os(WASI)
    nonisolated(unsafe) static var selected = Compatibility.original  // one byte, so a preset gets the old mode or the new one
    #else
    private static let choice = Mutex(Compatibility.original)
    static var selected: Compatibility {
        get { choice.withLock { $0 } }
        set { choice.withLock { $0 = newValue } }
    }
    #endif
}
