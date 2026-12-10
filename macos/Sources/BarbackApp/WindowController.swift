import AppKit
import SwiftUI
import BarbackCore
import UserNotifications

/// Owns every non-status-bar window. Windows are created lazily on first show and kept
/// around (design.md §6.6 windows are opened on demand); closing a log window tears down
/// its file-watching per §4 "关窗即停止监听".
@MainActor
final class WindowController: NSObject, NSWindowDelegate {
    private let appState: AppState
    private var configWindow: NSWindow?
    private var configModel: ConfigWindowModel?
    private var historyWindow: NSWindow?
    private var historyModel: HistoryWindowModel?
    private var eventsWindow: NSWindow?
    private var preferencesWindow: NSWindow?
    private var importWindow: NSWindow?
    private var logWindows: [Int64: NSWindow] = [:]
    /// Quits and relaunches Barback (偏好设置 「立即重启」); installed by `AppDelegate`, which
    /// owns termination.
    var relaunchHandler: (() -> Void)?

    init(appState: AppState) {
        self.appState = appState
    }

    /// `autosaveName` makes AppKit remember where the window was and how big it was, per
    /// WIN-1 — without it every window reopened dead centre at its default size, which is
    /// especially annoying for the log viewer someone has parked beside their editor.
    private func makeWindow<Content: View>(title: String, size: NSSize, autosaveName: String, content: Content) -> NSWindow {
        let hosting = NSHostingController(rootView: content)
        let window = NSWindow(contentViewController: hosting)
        window.title = title
        window.setContentSize(size)
        window.styleMask = [.titled, .closable, .resizable, .miniaturizable]
        window.isReleasedWhenClosed = false
        window.center()
        // Set after `center()`: a saved frame is applied by this call and must win over it.
        _ = window.setFrameAutosaveName(autosaveName)
        return window
    }

    func showAboutWindow() {
        NSApp.activate()
        // AppKit reads the icon, version, build and copyright from the app bundle.
        NSApp.orderFrontStandardAboutPanel(nil)
    }

    func showConfigWindow(selecting id: Int64? = nil) {
        if let window = configWindow {
            if let id { configModel?.attempt(.select(id)) }
            NSApp.activate()
            window.makeKeyAndOrderFront(nil)
            return
        }
        let model = ConfigWindowModel(appState: appState, initialSelection: id)
        let view = ConfigWindowView(
            model: model,
            appState: appState,
            onShowLog: { [weak self] in self?.showLogWindow(programId: $0) },
            onShowHistory: { [weak self] in self?.showHistoryWindow(programId: $0) },
            onShowImport: { [weak self] in self?.showImportWindow() }
        )
        let window = makeWindow(title: String(localized: "配置"), size: NSSize(width: 980, height: 680), autosaveName: "barback.config", content: view)
        window.minSize = NSSize(width: 840, height: 560)
        window.toolbarStyle = .unified
        window.delegate = self
        // The close box grows a dot while a draft is unsaved, matching document windows.
        model.onDirtyChange = { [weak window] isDirty in window?.isDocumentEdited = isDirty }
        configWindow = window
        configModel = model
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
    }

    func showLogWindow(programId: Int64) {
        guard let snap = appState.program(id: programId) else { return }
        if let existing = logWindows[programId] {
            existing.title = outputTitle(snap)
            existing.makeKeyAndOrderFront(nil)
            NSApp.activate()
            return
        }
        let view = ProgramLogViewerView(appState: appState, programId: programId)
        let window = makeWindow(title: outputTitle(snap), size: NSSize(width: 760, height: 520), autosaveName: "barback.log.\(programId)", content: view)
        window.minSize = NSSize(width: 520, height: 340)
        window.delegate = self
        logWindows[programId] = window
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
    }

    func refreshLogWindowTitles() {
        for (id, window) in logWindows {
            guard let snap = appState.program(id: id) else { continue }
            let title = outputTitle(snap)
            if window.title != title {
                window.title = title
            }
        }
    }

    private func outputTitle(_ snap: ProgramSnapshot) -> String {
        snap.program.kind == .oneshot
            ? String(localized: "本次输出 · \(snap.program.name)")
            : String(localized: "日志 · \(snap.program.name)")
    }

    func revealLog(programId: Int64) {
        guard let snap = appState.program(id: programId) else { return }
        NSWorkspace.shared.selectFile(ProgramLogPath.resolve(for: snap), inFileViewerRootedAtPath: "")
    }

    func showHistoryWindow(programId: Int64?) {
        if historyWindow == nil {
            let model = HistoryWindowModel(appState: appState, initialProgramId: programId)
            let view = HistoryWindowView(
                model: model,
                appState: appState,
                onRerun: { [weak self] run in self?.confirmRerun(run) }
            )
            let window = makeWindow(title: String(localized: "执行历史"), size: NSSize(width: 820, height: 520), autosaveName: "barback.history", content: view)
            window.minSize = NSSize(width: 640, height: 380)
            window.delegate = self
            historyWindow = window
            historyModel = model
        } else {
            historyModel?.selectProgram(programId)
        }
        NSApp.activate()
        historyWindow?.makeKeyAndOrderFront(nil)
    }

    func showEventsWindow() {
        if eventsWindow == nil {
            let view = EventsWindowView(appState: appState)
            let window = makeWindow(title: String(localized: "事件日志"), size: NSSize(width: 820, height: 520), autosaveName: "barback.events", content: view)
            window.minSize = NSSize(width: 640, height: 380)
            window.delegate = self
            eventsWindow = window
        }
        NSApp.activate()
        eventsWindow?.makeKeyAndOrderFront(nil)
    }

    func showPreferencesWindow() {
        if preferencesWindow == nil {
            let view = PreferencesWindowView(appState: appState, onRelaunch: { [weak self] in self?.relaunchHandler?() })
            let window = makeWindow(title: String(localized: "偏好设置"), size: NSSize(width: 480, height: 520), autosaveName: "barback.preferences", content: view)
            window.minSize = NSSize(width: 460, height: 420)
            window.delegate = self
            preferencesWindow = window
        }
        NSApp.activate()
        preferencesWindow?.makeKeyAndOrderFront(nil)
    }

    func showImportWindow() {
        if importWindow == nil {
            let view = ImportWindowView(appState: appState, onClose: { [weak self] in self?.importWindow?.close() })
            let window = makeWindow(title: String(localized: "从 supervisor 粘贴导入"), size: NSSize(width: 720, height: 560), autosaveName: "barback.import", content: view)
            window.minSize = NSSize(width: 560, height: 440)
            window.delegate = self
            importWindow = window
        }
        NSApp.activate()
        importWindow?.makeKeyAndOrderFront(nil)
    }

    func confirmRun(programId: Int64) {
        guard let snap = appState.program(id: programId) else { return }
        let alert = NSAlert()
        alert.messageText = String(localized: "运行「\(snap.program.name)」？")
        alert.informativeText = String(localized: "该命令已标记为需要确认。")
        alert.addButton(withTitle: String(localized: "运行"))
        alert.addButton(withTitle: String(localized: "取消"))
        NSApp.activate()
        if alert.runModal() == .alertFirstButtonReturn {
            appState.supervisor.runOneshot(id: programId)
        }
    }

    private func confirmRerun(_ run: RunRecord) {
        guard run.endedAt != nil, let snap = appState.program(id: run.programId),
              snap.program.kind == .oneshot, !snap.isActive else { return }
        let alert = NSAlert()
        alert.messageText = String(localized: "用当前配置再次运行「\(snap.program.name)」？")
        alert.informativeText = String(localized: "所选记录：\(StatusStyle.timestamp(run.startedAt))\n将按当前已保存的配置创建新的执行，不会恢复历史配置。\n当前命令：\(snap.program.command)")
        alert.addButton(withTitle: String(localized: "再次运行"))
        alert.addButton(withTitle: String(localized: "取消"))
        NSApp.activate()
        guard alert.runModal() == .alertFirstButtonReturn,
              let latest = appState.program(id: run.programId), latest.program.updatedAt == snap.program.updatedAt,
              !latest.isActive else { return }
        appState.supervisor.runOneshot(id: run.programId)
    }

    func exportDiagnostics() {
        let panel = NSSavePanel()
        panel.nameFieldStringValue = "barback-diagnostics.md"
        NSApp.activate()
        panel.begin { [weak self] response in
            guard response == .OK, let url = panel.url else { return }
            self?.writeDiagnostics(to: url)
        }
    }

    private func writeDiagnostics(to url: URL) {
        DiagnosticsExporter.export(appState: appState, to: url) { message in
            let alert = NSAlert()
            alert.alertStyle = .warning
            alert.messageText = String(localized: "导出诊断包失败")
            alert.informativeText = message
            NSApp.activate()
            alert.runModal()
        }
    }

    func quitApp() {
        NSApp.terminate(nil)
    }

    // MARK: - NSWindowDelegate — closing a log window stops its file watch (design.md §4)

    /// Closing the config window with an unsaved draft asks first (design.md §6.5), the same
    /// gate the in-window selection change goes through.
    func windowShouldClose(_ sender: NSWindow) -> Bool {
        if sender === configWindow, configModel?.isSaving == true { return false }
        guard sender === configWindow, let model = configModel, model.isDirty else { return true }
        let alert = NSAlert()
        alert.messageText = String(localized: "「\(model.draft?.name ?? "")」有未保存的更改")
        alert.informativeText = String(localized: "关闭窗口前要保存这些更改吗？")
        alert.addButton(withTitle: String(localized: "保存"))
        alert.addButton(withTitle: String(localized: "不保存"))
        alert.addButton(withTitle: String(localized: "取消"))
        switch alert.runModal() {
        case .alertFirstButtonReturn:
            model.save(restart: false) { [weak self] succeeded in
                guard succeeded else { return } // validation failed: errors are now on the form
                self?.configWindow?.close()
            }
            return false
        case .alertSecondButtonReturn:
            model.discardDraft()
            return true
        default:
            return false
        }
    }

    func windowWillClose(_ notification: Notification) {
        guard let window = notification.object as? NSWindow else { return }
        if window === configWindow {
            configWindow = nil
            configModel = nil
            window.contentViewController = nil
        }
        if window === historyWindow {
            historyModel?.stop()
            historyModel = nil
            historyWindow = nil
            window.contentViewController = nil
        }
        if window === eventsWindow {
            eventsWindow = nil
            window.contentViewController = nil
        }
        if window === preferencesWindow {
            preferencesWindow = nil
            window.contentViewController = nil
        }
        if window === importWindow {
            importWindow = nil
            window.contentViewController = nil
        }
        if let id = logWindows.first(where: { $0.value === window })?.key {
            logWindows.removeValue(forKey: id)
            window.contentViewController = nil
        }
    }
}
