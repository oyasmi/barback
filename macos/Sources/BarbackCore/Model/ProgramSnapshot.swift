import Foundation

/// Immutable snapshot of one managed program's live status, published by `Supervisor`
/// from the core queue to the main thread (design.md §2.2). The UI only ever reads these.
public struct ProgramSnapshot: Identifiable, Equatable, Sendable {
    public let program: Program
    public let serviceState: ServiceState?
    public let oneshotState: OneshotState?
    public let pid: Int32?
    public let startedAt: Date?
    public let retryCount: Int
    public let backoffRemaining: TimeInterval?
    public let lastRun: RunRecord?
    public let runCount: Int
    public let needsRestart: Bool

    public var id: Int64 { program.id }

    public var isActive: Bool {
        serviceState?.isActive ?? (oneshotState?.isActive ?? false)
    }

    /// Completed command failures remain visible until the command runs again or history is cleared.
    public var hasOneshotProblem: Bool {
        guard program.kind == .oneshot, !isActive else { return false }
        return lastRun?.outcome == .failed || lastRun?.outcome == .timeout
    }
}

public struct SupervisorSnapshot: Equatable, Sendable {
    public var programs: [ProgramSnapshot]

    public init(programs: [ProgramSnapshot]) {
        self.programs = programs
    }

    public var runningCount: Int { programs.filter { $0.serviceState == .running }.count }
    public var oneshotRunningCount: Int { programs.filter { $0.oneshotState == .running }.count }
}
