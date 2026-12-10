import BarbackCore
import Combine
import Foundation

@MainActor
final class HistoryWindowModel: ObservableObject {
    let appState: AppState
    @Published var selectedProgramId: Int64? { didSet { scopeChanged() } }
    @Published var outcomeFilter: RunOutcome? { didSet { scopeChanged() } }
    @Published private(set) var runs: [RunRecord] = []
    @Published private(set) var totalCount = 0
    @Published private(set) var isLoading = false
    @Published private(set) var isPreparingClear = false
    @Published private(set) var isClearing = false
    @Published var clearPlan: ClearPlan?
    @Published var failure: String?
    @Published private(set) var feedback: String?

    struct ClearPlan: Identifiable {
        let id = UUID()
        let records: [RunRecord]
        let scope: String
    }

    private struct RunSummary: Equatable {
        let runCount: Int
        let lastRunId: Int64?
        let lastOutcome: RunOutcome?
        let lastEndedAt: Date?
    }

    private var pageLimit = 500
    private var requestId = UUID()
    private var clearRequestId = UUID()
    private var isVisible = false
    private var lastRunSummary: [Int64: RunSummary] = [:]
    private var cancellables: Set<AnyCancellable> = []

    init(appState: AppState, initialProgramId: Int64?) {
        self.appState = appState
        self.selectedProgramId = initialProgramId
        self.lastRunSummary = Self.captureRunSummary(from: appState.snapshot.programs, programId: initialProgramId)
        appState.$snapshot.sink { [weak self] snapshot in
            Task { @MainActor in
                guard let self, self.isVisible else { return }
                if let id = self.selectedProgramId, !snapshot.programs.contains(where: { $0.id == id }) {
                    self.selectProgram(nil)
                } else {
                    let current = Self.captureRunSummary(from: snapshot.programs, programId: self.selectedProgramId)
                    guard current != self.lastRunSummary else { return }
                    self.lastRunSummary = current
                    self.reload()
                }
            }
        }.store(in: &cancellables)
    }

    private static func captureRunSummary(from programs: [ProgramSnapshot], programId: Int64?) -> [Int64: RunSummary] {
        var result: [Int64: RunSummary] = [:]
        for snap in programs {
            if let programId, snap.id != programId { continue }
            result[snap.id] = RunSummary(
                runCount: snap.runCount,
                lastRunId: snap.lastRun?.id,
                lastOutcome: snap.lastRun?.outcome,
                lastEndedAt: snap.lastRun?.endedAt
            )
        }
        return result
    }

    func selectProgram(_ id: Int64?) {
        outcomeFilter = nil
        selectedProgramId = id
    }

    func start() {
        isVisible = true
        lastRunSummary = Self.captureRunSummary(from: appState.snapshot.programs, programId: selectedProgramId)
        reload()
    }
    func stop() {
        isVisible = false
        requestId = UUID()
        clearRequestId = UUID()
    }

    private func scopeChanged() {
        pageLimit = 500
        runs = []
        totalCount = 0
        feedback = nil
        clearPlan = nil
        clearRequestId = UUID()
        isPreparingClear = false
        lastRunSummary = Self.captureRunSummary(from: appState.snapshot.programs, programId: selectedProgramId)
        if isVisible { reload() }
    }

    func loadMore() { pageLimit += 500; reload() }

    func reload() {
        let token = UUID()
        requestId = token
        isLoading = true
        appState.supervisor.fetchHistory(programId: selectedProgramId, outcome: outcomeFilter, limit: pageLimit) { [weak self] result in
            Task { @MainActor in
                guard let self, self.requestId == token, self.isVisible else { return }
                self.isLoading = false
                switch result {
                case .success(let page):
                    self.runs = page.runs
                    self.totalCount = page.totalCount
                case .failure(let error): self.failure = error.localizedDescription
                }
            }
        }
    }

    func prepareClear() {
        guard !isPreparingClear, !isClearing else { return }
        let token = UUID()
        clearRequestId = token
        isPreparingClear = true
        let name = selectedProgramId.flatMap { appState.program(id: $0)?.program.name } ?? String(localized: "全部程序")
        let scope = name + " · " + (outcomeFilter?.displayText ?? String(localized: "全部结果"))
        appState.supervisor.prepareHistoryClear(programId: selectedProgramId, outcome: outcomeFilter) { [weak self] result in
            Task { @MainActor in
                guard let self, self.clearRequestId == token, self.isVisible else { return }
                self.isPreparingClear = false
                switch result {
                case .success(let records):
                    if records.isEmpty { self.feedback = String(localized: "没有可清理的已结束记录") }
                    else { self.clearPlan = ClearPlan(records: records, scope: scope) }
                case .failure(let error): self.failure = error.localizedDescription
                }
            }
        }
    }

    func clear(_ plan: ClearPlan) {
        clearPlan = nil
        isClearing = true
        appState.supervisor.clearHistory(records: plan.records) { [weak self] result in
            Task { @MainActor in
                guard let self else { return }
                self.isClearing = false
                switch result {
                case .success(let count): self.feedback = String(localized: "已清理 \(count) 条记录")
                case .failure(let error): self.failure = error.localizedDescription
                }
                if self.isVisible { self.reload() }
            }
        }
    }
}
