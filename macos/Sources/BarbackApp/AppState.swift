import Foundation
import BarbackCore
import Combine

/// Main-thread mirror of the latest `SupervisorSnapshot`, the only state SwiftUI views read.
@MainActor
public final class AppState: ObservableObject {
    @Published public var snapshot = SupervisorSnapshot(programs: [])
    public let supervisor: Supervisor

    public init(supervisor: Supervisor) {
        self.supervisor = supervisor
    }

    public func program(id: Int64) -> ProgramSnapshot? {
        snapshot.programs.first { $0.id == id }
    }
}
