#if os(Android) || os(WASI)
#if os(Android)
import Android
#else
import WASILibc
#endif

// Importing Foundation solely for this small set of string operations
// pulls the entire internationalization data set into the Android APK and the web library.
enum PresetWhitespace { case whitespaces }

extension StringProtocol {
    func trimmingCharacters(in _: PresetWhitespace) -> String {
        var part = self[...]
        while part.first?.isWhitespace == true { part = part.dropFirst() }
        while part.last?.isWhitespace == true { part = part.dropLast() }
        return String(part)
    }

    func range(of part: String) -> Range<Index>? { firstRange(of: part) }

    func replacingOccurrences(of part: String, with replacement: String) -> String {
        var remaining = self[...], result = ""
        while !part.isEmpty, let range = remaining.firstRange(of: part) {
            result += remaining[..<range.lowerBound]
            result += replacement
            remaining = remaining[range.upperBound...]
        }
        result += remaining
        return result
    }
}

#if os(WASI)
/// The web library has one thread.
final class Mutex<Value>: @unchecked Sendable {
    private var value: Value
    init(_ value: Value) { self.value = value }
    func withLock<Result>(_ body: (inout Value) -> Result) -> Result { body(&value) }
}

enum DispatchQueue {
    static func concurrentPerform(iterations: Int, execute: (Int) -> Void) { (0..<iterations).forEach(execute) }
}
#else
/// As the one of `Synchronization`, a module that is not part of the APK. For values that live as long as the program.
final class Mutex<Value>: @unchecked Sendable {
    private let lock = UnsafeMutablePointer<pthread_mutex_t>.allocate(capacity: 1)
    private var value: Value

    init(_ value: Value) {
        self.value = value
        pthread_mutex_init(lock, nil)
    }

    func withLock<Result>(_ body: (inout Value) -> Result) -> Result {
        pthread_mutex_lock(lock)
        defer { pthread_mutex_unlock(lock) }
        return body(&value)
    }
}
#endif
#endif
