import AppKit
import SwiftUI
import BarbackCore
import UserNotifications

@MainActor
final class AppDelegate: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private var store: Store!
    private var supervisor: Supervisor!
    private var appState: AppState!
    private var statusItemController: StatusItemController!
    private var windowController: WindowController!
    private var onboardingWindow: NSWindow?
    private var isTerminating = false
    /// Set by `relaunch()`: the quit that follows starts the relaunch helper once shutdown
    /// completes. Cleared again if that quit is cancelled, so a later ordinary quit does not
    /// relaunch.
    private var relaunchAfterTermination = false
    /// The relaunch alert already warned that running programs will be stopped, which makes
    /// the running-one-shot confirmation redundant for that quit.
    private var stoppingProgramsConfirmed = false
    /// Last time each (program, notification kind) pair was posted, for APP-4 debouncing.
    private var lastNotified: [String: Date] = [:]

    func applicationDidFinishLaunching(_ notification: Notification) {
        Preferences.registerDefaults()
        // Apply stored Light/Dark/System appearance before any alert or onboarding window opens.
        AppearanceManager.shared.start()
        do {
            try AppPaths.ensureDirectoriesExist()
            store = try Store(dbPath: AppPaths.dbPath, backupsDir: AppPaths.backupsDir)
        } catch {
            let alert = NSAlert()
            alert.messageText = String(localized: "无法初始化数据库")
            alert.informativeText = "\(error)"
            alert.runModal()
            NSApp.terminate(nil)
            return
        }

        var autostart = true
        if let restoredCount = store.restoredProgramCount {
            let alert = NSAlert()
            alert.alertStyle = .warning
            alert.messageText = String(localized: "数据库已损坏，已从最近备份恢复")
            if restoredCount > 0 {
                // The record of which processes were running went with the old database, so
                // anything still alive from the previous session is invisible to Barback now.
                // Autostarting by default could launch every service a second time.
                alert.informativeText = String(localized: "已从最近一次配置备份恢复 \(restoredCount) 个程序的配置。运行历史与事件记录已丢失。\n\n上次运行的进程记录也已丢失，Barback 无法判断那些进程是否仍在运行；此时自动启动可能造成重复实例或端口冲突。建议先核对，再从面板手动启动。")
                alert.addButton(withTitle: String(localized: "本次不自动启动"))
                alert.addButton(withTitle: String(localized: "仍按配置自动启动"))
                autostart = alert.runModal() == .alertSecondButtonReturn
            } else {
                alert.informativeText = String(localized: "未找到可用的配置备份，程序列表已清空。运行历史与事件记录已丢失。")
                alert.runModal()
            }
        }

        supervisor = Supervisor(store: store)
        appState = AppState(supervisor: supervisor, store: store)
        windowController = WindowController(appState: appState)
        windowController.relaunchHandler = { [weak self] in self?.relaunch() }
        NSApp.mainMenu = AppMenuBuilder.buildMainMenu(appState: appState, windowController: windowController)
        statusItemController = StatusItemController(appState: appState)
        statusItemController.windowController = windowController

        supervisor.onSnapshot = { [weak self] snapshot in
            self?.appState.snapshot = snapshot
            self?.statusItemController.refreshIcon()
            self?.windowController.refreshLogWindowTitles()
        }
        // Both callbacks fire on the supervisor queue; hop to main before touching the
        // debounce table or AppKit.
        supervisor.onNotify = { [weak self] kind in
            DispatchQueue.main.async { self?.postNotification(for: kind) }
        }
        supervisor.onOneshotNotify = { [weak self] program, outcome, duration in
            DispatchQueue.main.async {
                self?.postOneshotNotification(program: program, outcome: outcome, duration: duration)
            }
        }

        // UNUserNotificationCenter requires a real .app bundle identity; guard so running
        // the raw binary during development doesn't crash (design.md §8.5 packaging step).
        if Bundle.main.bundleIdentifier != nil {
            UNUserNotificationCenter.current().delegate = self
        }

        NSWorkspace.shared.notificationCenter.addObserver(
            self, selector: #selector(handleWake), name: NSWorkspace.didWakeNotification, object: nil
        )
        NSWorkspace.shared.notificationCenter.addObserver(
            self, selector: #selector(handleSleep), name: NSWorkspace.willSleepNotification, object: nil
        )
        NSWorkspace.shared.notificationCenter.addObserver(
            self, selector: #selector(handleScreenSleep), name: NSWorkspace.screensDidSleepNotification, object: nil
        )
        NotificationCenter.default.addObserver(
            self, selector: #selector(handleClockChange), name: .NSSystemClockDidChange, object: nil
        )
        NotificationCenter.default.addObserver(
            self, selector: #selector(handleClockChange), name: .NSSystemTimeZoneDidChange, object: nil
        )

        supervisor.bootstrap(autostart: autostart)

        if !hasCompletedOnboarding {
            showOnboarding()
        }
    }

    private var hasCompletedOnboarding: Bool {
        get { UserDefaults.standard.bool(forKey: "barback.onboarded") }
        set { UserDefaults.standard.set(newValue, forKey: "barback.onboarded") }
    }

    private func showOnboarding() {
        let view = OnboardingWindowView(
            onOpenConfig: { [weak self] in self?.windowController.showConfigWindow() },
            onOpenImport: { [weak self] in self?.windowController.showImportWindow() },
            onFinish: { [weak self] in
                self?.hasCompletedOnboarding = true
                self?.onboardingWindow?.close()
            }
        )
        let hosting = NSHostingController(rootView: view)
        let window = NSWindow(contentViewController: hosting)
        window.title = String(localized: "欢迎使用 Barback")
        window.styleMask = [.titled, .closable]
        window.center()
        window.isReleasedWhenClosed = false
        // Closing with the red button counts as having seen it. Only 「完成」 wrote the flag
        // before, so anyone who dismissed the window any other way got the welcome sheet
        // again on every single launch, forever (UJ-1: "一次性欢迎窗口").
        window.delegate = self
        onboardingWindow = window
        NSApp.activate()
        window.makeKeyAndOrderFront(nil)
    }

    /// Also covers 「完成」, which closes the window itself — the flag is idempotent.
    func windowWillClose(_ notification: Notification) {
        guard (notification.object as? NSWindow) === onboardingWindow else { return }
        hasCompletedOnboarding = true
        onboardingWindow = nil
    }

    @objc private func handleWake() {
        supervisor.reconcileAfterWake()
    }

    @objc private func handleSleep() {
        statusItemController.closePanel()
        supervisor.prepareForSleep()
    }

    @objc private func handleScreenSleep() {
        statusItemController.closePanel()
    }

    @objc private func handleClockChange() {
        supervisor.recalculateCronSchedules()
    }

    // MARK: - Notifications (design.md APP-4)

    private func postNotification(for kind: NotificationKind) {
        guard Bundle.main.bundleIdentifier != nil else { return }
        let content = UNMutableNotificationContent()
        let debounceKey: String
        switch kind {
        case .enteredFatal(let name):
            guard Preferences.notifyFatal else { return }
            debounceKey = "fatal:\(name)"
            content.title = String(localized: "服务启动失败")
            content.body = String(localized: "\(name) 已进入 FATAL 状态，重试已停止。")
            content.userInfo = ["programName": name]
        case .unexpectedRestart(let name):
            guard Preferences.notifyRestart else { return }
            debounceKey = "restart:\(name)"
            content.title = String(localized: "服务已重启")
            content.body = String(localized: "\(name) 意外退出，已自动重启。")
            content.userInfo = ["programName": name]
        case .stopTimeout(let name):
            // Grouped under the FATAL switch: both are "这个服务出问题了" alerts.
            guard Preferences.notifyFatal else { return }
            debounceKey = "stopTimeout:\(name)"
            content.title = String(localized: "停止超时")
            content.body = String(localized: "\(name) 未在期限内退出，已强制终止。")
            content.userInfo = ["programName": name]
        }
        guard passesDebounce(key: debounceKey) else { return }
        let request = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
        UNUserNotificationCenter.current().add(request)
    }

    private func postOneshotNotification(program: Program, outcome: OneshotState, duration: TimeInterval) {
        guard Bundle.main.bundleIdentifier != nil, Preferences.notifyOneshot else { return }
        let content = UNMutableNotificationContent()
        content.title = program.name
        content.body = "\(outcome.displayText) · \(String(format: "%.1fs", duration))"
        content.userInfo = ["programId": NSNumber(value: program.id), "programName": program.name]
        // Deliberately not debounced: a one-shot only finishes because someone ran it, so
        // dropping the second result inside the window would just lose an answer.
        let request = UNNotificationRequest(identifier: UUID().uuidString, content: content, trigger: nil)
        UNUserNotificationCenter.current().add(request)
    }

    /// Drops a repeat of the same service notification inside the debounce window, so a
    /// restart storm produces one banner instead of one per crash (requirements.md APP-4).
    private func passesDebounce(key: String) -> Bool {
        let now = Date()
        let window = Preferences.notifyDebounce
        if let last = lastNotified[key], now.timeIntervalSince(last) < window {
            return false
        }
        lastNotified[key] = now
        if lastNotified.count > 64 {
            let retention = max(window * 2, 3600)
            lastNotified = lastNotified.filter { now.timeIntervalSince($0.value) < retention }
        }
        return true
    }

    private func openNotificationTarget(programId: Int64?, programName: String?) {
        if let programId, appState.program(id: programId) != nil {
            windowController.showLogWindow(programId: programId)
            return
        }
        if let programName,
           let match = appState.snapshot.programs.first(where: { $0.program.name == programName }) {
            windowController.showLogWindow(programId: match.id)
            return
        }
        windowController.showEventsWindow()
    }

    // MARK: - Termination (design.md §3.6)

    /// 偏好设置 「立即重启」 after a language change (design.md §6.7): an ordinary quit —
    /// every managed process is stopped, and autostart services come back with the new
    /// instance — followed by a fresh launch.
    private func relaunch() {
        guard !isTerminating, AppRelauncher.isAvailable else { return }
        let activeCount = appState.snapshot.programs.filter(\.isActive).count
        if activeCount > 0 {
            let alert = NSAlert()
            alert.messageText = String(localized: "重新启动 Barback？")
            alert.informativeText = String(localized: "重启将停止 \(activeCount) 个正在运行的程序，开启了自动启动的服务会在重启后重新拉起。")
            alert.addButton(withTitle: String(localized: "重启"))
            alert.addButton(withTitle: String(localized: "取消"))
            alert.buttons[0].keyEquivalent = ""
            alert.buttons[1].keyEquivalent = "\r"
            NSApp.activate()
            guard alert.runModal() == .alertFirstButtonReturn else { return }
        }
        relaunchAfterTermination = true
        stoppingProgramsConfirmed = activeCount > 0
        NSApp.terminate(nil)
    }

    func applicationShouldTerminate(_ sender: NSApplication) -> NSApplication.TerminateReply {
        guard !isTerminating else { return .terminateNow }

        supervisor.hasActiveOneshots { [weak self] hasActive in
            DispatchQueue.main.async {
                guard let self else { return }
                if hasActive && !self.stoppingProgramsConfirmed {
                    let alert = NSAlert()
                    alert.messageText = String(localized: "有一次性命令正在执行")
                    alert.informativeText = String(localized: "退出将终止它们。")
                    alert.addButton(withTitle: String(localized: "退出"))
                    alert.addButton(withTitle: String(localized: "取消"))
                    alert.buttons[0].keyEquivalent = ""
                    alert.buttons[1].keyEquivalent = "\r"
                    NSApp.activate()
                    guard alert.runModal() == .alertFirstButtonReturn else {
                        self.relaunchAfterTermination = false
                        NSApp.reply(toApplicationShouldTerminate: false)
                        return
                    }
                }
                self.isTerminating = true
                let progressWindow = TerminationProgressWindow.show()
                self.supervisor.stopAllForTermination {
                    progressWindow.close()
                    if self.relaunchAfterTermination { AppRelauncher.spawnHelper() }
                    NSApp.reply(toApplicationShouldTerminate: true)
                }
            }
        }
        return .terminateLater
    }
}

extension AppDelegate: UNUserNotificationCenterDelegate {
    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, willPresent notification: UNNotification, withCompletionHandler completionHandler: @escaping (UNNotificationPresentationOptions) -> Void) {
        completionHandler([.banner, .sound])
    }

    nonisolated func userNotificationCenter(_ center: UNUserNotificationCenter, didReceive response: UNNotificationResponse, withCompletionHandler completionHandler: @escaping () -> Void) {
        let userInfo = response.notification.request.content.userInfo
        let programId = (userInfo["programId"] as? NSNumber)?.int64Value
        let programName = userInfo["programName"] as? String
        DispatchQueue.main.async { [weak self] in
            MainActor.assumeIsolated {
                self?.openNotificationTarget(programId: programId, programName: programName)
            }
        }
        completionHandler()
    }
}

/// Minimal "stopping…" panel shown if shutdown takes over a second (design.md §3.6 step 3).
@MainActor
final class TerminationProgressWindow {
    private let window: NSWindow
    /// `window.isVisible` was the original guard for "don't show this if we're already done",
    /// but a *closed* window also reads `isVisible == false` — so a termination that finished
    /// in well under a second still got a one-frame flash of the panel when the delayed check
    /// fired (design.md §3.6, ex-F28). An explicit flag distinguishes "not shown yet" from
    /// "already closed".
    private var finished = false

    static func show() -> TerminationProgressWindow {
        TerminationProgressWindow()
    }

    private init() {
        let label = NSTextField(labelWithString: String(localized: "正在停止所有被管进程…"))
        label.frame = NSRect(x: 20, y: 20, width: 260, height: 24)
        let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 300, height: 64), styleMask: [.titled], backing: .buffered, defer: false)
        window.title = String(localized: "正在退出")
        window.contentView?.addSubview(label)
        window.center()
        window.isReleasedWhenClosed = false
        self.window = window
        // Only actually shown if termination takes noticeably long; ordering front now is
        // cheap and avoids a flash for the common fast-path case being visually jarring.
        DispatchQueue.main.asyncAfter(deadline: .now() + 1.0) { [weak self] in
            guard let self, !self.finished else { return }
            self.window.makeKeyAndOrderFront(nil)
        }
    }

    func close() {
        finished = true
        window.close()
    }
}
