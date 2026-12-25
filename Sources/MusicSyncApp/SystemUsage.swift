#if os(macOS)
import Darwin
import Foundation
import IOKit

/// Percent of the whole processor, and of the graphics time of the whole Mac.
struct SystemUsage {
    private var app = 0.0, busy = 0.0, all = 0.0, time = 0.0

    init() { _ = sample() }

    /// The use since the last call. `graphics` is nil when the driver does not report it.
    mutating func sample() -> (app: Double, total: Double, graphics: Int?) {
        var usage = rusage()
        getrusage(RUSAGE_SELF, &usage)
        func seconds(_ t: timeval) -> Double { Double(t.tv_sec) + Double(t.tv_usec) / 1e6 }
        let app = seconds(usage.ru_utime) + seconds(usage.ru_stime), time = ProcessInfo.processInfo.systemUptime
        var load = host_cpu_load_info()
        var count = mach_msg_type_number_t(MemoryLayout<host_cpu_load_info>.size / MemoryLayout<integer_t>.size)
        let host = mach_host_self()
        defer { mach_port_deallocate(mach_task_self_, host) }
        let status = withUnsafeMutablePointer(to: &load) {
            $0.withMemoryRebound(to: integer_t.self, capacity: Int(count)) { host_statistics(host, HOST_CPU_LOAD_INFO, $0, &count) }
        }
        let (user, system, idle, nice) = load.cpu_ticks
        let busy = status == KERN_SUCCESS ? Double(user) + Double(system) + Double(nice) : 0, all = busy + Double(idle)
        defer { (self.app, self.busy, self.all, self.time) = (app, busy, all, time) }
        func percent(_ part: Double, _ whole: Double) -> Double { whole > 0 ? min(100, max(0, 100 * part / whole)) : 0 }
        return (percent(app - self.app, (time - self.time) * Double(ProcessInfo.processInfo.activeProcessorCount)),
                percent(busy - self.busy, all - self.all), Self.graphics())
    }

    private static func graphics() -> Int? {
        var services = io_iterator_t()
        guard IOServiceGetMatchingServices(kIOMainPortDefault, IOServiceMatching("IOAccelerator"), &services) == KERN_SUCCESS else { return nil }
        defer { IOObjectRelease(services) }
        var result: Int?
        while case let service = IOIteratorNext(services), service != 0 {
            defer { IOObjectRelease(service) }
            let values = IORegistryEntryCreateCFProperty(service, "PerformanceStatistics" as CFString, kCFAllocatorDefault, 0)?
                .takeRetainedValue() as? [String: Any]
            if let use = values?["Device Utilization %"] as? Int { result = max(result ?? 0, use) }
        }
        return result
    }
}
#endif
