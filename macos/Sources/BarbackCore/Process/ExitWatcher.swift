import Foundation
#if canImport(Darwin)
import Darwin
#endif

public struct ExitStatus: Sendable, Equatable {
    public let code: Int32?
    public let signal: Int32?
}

/// Zero-polling exit detection via kqueue `EVFILT_PROC/NOTE_EXIT`
/// (`DispatchSource.makeProcessSource`), per design.md §3.2 / D-5.
public final class ExitWatcher: @unchecked Sendable {
    private let queue: DispatchQueue
    private var sources: [Int32: (token: UUID, source: DispatchSourceProcess)] = [:]
    private let lock = NSLock()

    public init(queue: DispatchQueue) {
        self.queue = queue
    }

    deinit {
        lock.lock()
        let active = sources.values
        sources.removeAll()
        lock.unlock()
        for entry in active {
            entry.source.cancel()
        }
    }

    /// Registers for exit notification of a direct child process and reaps it via `waitpid`.
    public func register(pid: Int32, onExit: @escaping @Sendable (ExitStatus) -> Void) {
        lock.lock()
        if sources[pid] != nil {
            lock.unlock()
            return
        }
        let token = UUID()
        let source = DispatchSource.makeProcessSource(identifier: pid, eventMask: .exit, queue: queue)
        source.setEventHandler { [weak self] in
            self?.handleExit(pid: pid, token: token, onExit: onExit)
        }
        sources[pid] = (token: token, source: source)
        source.resume()
        lock.unlock()
    }

    public func unregister(pid: Int32) {
        lock.lock()
        if let entry = sources.removeValue(forKey: pid) {
            entry.source.cancel()
        }
        lock.unlock()
    }

    /// Safety-net reap used by liveness reconciliation if NOTE_EXIT was missed: retires the
    /// watcher registration and performs a non-blocking `waitpid` with shared status decoding.
    public func unregisterAndReap(pid: Int32) -> ExitStatus {
        unregister(pid: pid)
        var rawStatus: Int32 = 0
        var result: pid_t
        repeat {
            result = waitpid(pid, &rawStatus, WNOHANG)
        } while result == -1 && errno == EINTR
        guard result == pid else {
            return ExitStatus(code: nil, signal: nil)
        }
        return Self.decodeWaitStatus(rawStatus)
    }

    private func removeIfMatching(pid: Int32, token: UUID) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        guard let entry = sources[pid], entry.token == token else { return false }
        sources.removeValue(forKey: pid)
        entry.source.cancel()
        return true
    }

    private static func decodeWaitStatus(_ rawStatus: Int32) -> ExitStatus {
        let termSignal = rawStatus & 0x7f
        if termSignal == 0 {
            return ExitStatus(code: (rawStatus >> 8) & 0xff, signal: nil)
        }
        return ExitStatus(code: nil, signal: termSignal)
    }

    private func handleExit(pid: Int32, token: UUID, onExit: @escaping @Sendable (ExitStatus) -> Void) {
        guard removeIfMatching(pid: pid, token: token) else { return }

        var rawStatus: Int32 = 0
        var result: pid_t
        repeat {
            result = waitpid(pid, &rawStatus, WNOHANG)
        } while result == -1 && errno == EINTR

        if result == pid {
            onExit(Self.decodeWaitStatus(rawStatus))
            return
        }

        if result == 0 {
            // NOTE_EXIT can fire slightly before the kernel finishes tearing down the child
            // into a reapable zombie. Finish reaping off the core queue so we neither drop
            // the exit code nor leave a zombie behind, then deliver back on `queue`.
            let deliveryQueue = self.queue
            DispatchQueue.global(qos: .utility).async {
                var blockingStatus: Int32 = 0
                var waitResult: pid_t
                repeat {
                    waitResult = waitpid(pid, &blockingStatus, 0)
                } while waitResult == -1 && errno == EINTR
                let decoded = waitResult == pid
                    ? Self.decodeWaitStatus(blockingStatus)
                    : ExitStatus(code: nil, signal: nil)
                deliveryQueue.async {
                    onExit(decoded)
                }
            }
            return
        }

        onExit(ExitStatus(code: nil, signal: nil))
    }
}
