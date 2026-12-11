import AppKit
import SwiftUI
import BarbackCore

/// Event log table: time / level / object / type / detail, filterable and exportable
/// (design.md §6.6, APP-3).
struct EventsWindowView: View {
    private struct EventRow: Identifiable, Sendable {
        let event: EventRecord
        let formattedTime: String
        let detail: String
        var id: Int64 { event.id }
    }

    @ObservedObject var appState: AppState
    @State private var rows: [EventRow] = []
    @State private var levelFilter: EventLevel?
    @State private var programFilter: Int64?
    @State private var loaded = false
    @State private var requestId = UUID()
    @State private var exportFailure: String?

    var body: some View {
        VStack(spacing: 0) {
            HStack {
                Picker("对象", selection: $programFilter) {
                    Text("全部").tag(Int64?.none)
                    ForEach(appState.snapshot.programs) { p in
                        Text(p.program.name).tag(Int64?.some(p.id))
                    }
                }.frame(maxWidth: 220)
                Picker("级别", selection: $levelFilter) {
                    Text("全部").tag(EventLevel?.none)
                    Text("信息").tag(EventLevel?.some(.info))
                    Text("警告").tag(EventLevel?.some(.warn))
                    Text("错误").tag(EventLevel?.some(.error))
                }.frame(maxWidth: 160)
                Spacer()
                Button("刷新") { reload() }
                Button("导出…") { exportEvents() }
                    .disabled(rows.isEmpty)
            }
            .padding(8)
            Divider()
            Table(rows) {
                TableColumn("时间") { row in Text(row.formattedTime) }
                TableColumn("级别") { row in Text(levelLabel(row.event.level)).foregroundStyle(color(for: row.event.level)) }
                TableColumn("对象") { row in Text(programName(row.event.programId)) }
                TableColumn("类型") { row in Text(row.event.type.displayText) }
                TableColumn("详情") { row in
                    Text(row.detail)
                        .lineLimit(1)
                        .help(row.event.detailJSON)
                }
            }
            .overlay {
                if loaded && rows.isEmpty {
                    if levelFilter == nil && programFilter == nil {
                        ContentUnavailableView("暂无事件", systemImage: "list.bullet.rectangle",
                                               description: Text("启动、停止、崩溃和重试等事件会记录在这里。"))
                    } else {
                        ContentUnavailableView("没有符合条件的事件", systemImage: "line.3.horizontal.decrease.circle",
                                               description: Text("调整上方的筛选条件，或选择「全部」。"))
                    }
                }
            }
        }
        .onAppear { reload() }
        .onChange(of: levelFilter) { reload() }
        .onChange(of: programFilter) { reload() }
        .alert("导出失败", isPresented: Binding(
            get: { exportFailure != nil }, set: { if !$0 { exportFailure = nil } }
        )) {
            Button("好", role: .cancel) { exportFailure = nil }
        } message: { Text(exportFailure ?? "") }
    }

    private func programName(_ id: Int64?) -> String {
        guard let id else { return "—" }
        return appState.program(id: id)?.program.name ?? String(localized: "已删除的程序")
    }

    private func levelLabel(_ level: EventLevel) -> String {
        switch level {
        case .info: return String(localized: "信息")
        case .warn: return String(localized: "警告")
        case .error: return String(localized: "错误")
        }
    }

    private func color(for level: EventLevel) -> Color {
        switch level {
        case .info: return .primary
        case .warn: return ThemePalette.transitioning
        case .error: return ThemePalette.failure
        }
    }

    private func reload() {
        let token = UUID()
        requestId = token
        appState.supervisor.fetchEvents(limit: 1000, programId: programFilter, level: levelFilter) { fetched in
            Task { @MainActor in
                guard self.requestId == token else { return }
                self.rows = fetched.map { event in
                    EventRow(
                        event: event,
                        formattedTime: Self.timeFormatter.string(from: event.ts),
                        detail: EventPresentation.detail(for: event)
                    )
                }
                self.loaded = true
            }
        }
    }

    private func exportEvents() {
        // Rendered before the panel opens, so the completion handler carries nothing but a
        // string — and so the exported rows say the same thing the table on screen does.
        // A leading BOM makes Excel read the file as UTF-8 instead of mojibake, and the time
        // column is an ISO timestamp rather than the raw epoch double the rows carry.
        var csv = "\u{FEFF}time,level,program,type,detail\n"
        for row in rows {
            let fields = [
                row.event.ts.formatted(.iso8601),
                row.event.level.rawValue,
                programName(row.event.programId),
                row.event.type.displayText,
                row.detail
            ]
            csv += fields.map { "\"\($0.replacingOccurrences(of: "\"", with: "\"\""))\"" }.joined(separator: ",") + "\n"
        }
        let document = csv
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "barback-events.csv"
        NSApp.activate()
        panel.begin { response in
            guard response == .OK, let url = panel.url else { return }
            do {
                try document.write(to: url, atomically: true, encoding: .utf8)
            } catch {
                exportFailure = error.localizedDescription
            }
        }
    }

    // `DateFormatter` is one of the more expensive Foundation objects to construct — building
    // a fresh one per table cell added up fast on an event log with hundreds of rows
    // (design.md §6.6, ex-F20).
    private static let timeFormatter: DateFormatter = {
        let f = DateFormatter()
        f.dateFormat = "MM-dd HH:mm:ss"
        return f
    }()
}
