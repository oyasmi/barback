import AppKit
import SwiftUI
import BarbackCore
import UserNotifications

/// A single-page preferences sheet (design.md §6.6, APP-6). There are few enough settings
/// that three tabs hid two thirds of them behind a click for no gain, so 通用 / 通知 / 维护
/// are stacked as sections of one grouped form.
struct PreferencesWindowView: View {
    let appState: AppState
    /// 「立即重启」 after a language change; quits through the normal termination path.
    let onRelaunch: @MainActor @Sendable () -> Void
    @AppStorage(Preferences.Key.menuDensity) private var menuDensity = MenuDensity.normal.rawValue
    @AppStorage(Preferences.Key.notifyFatal) private var notifyFatal = true
    @AppStorage(Preferences.Key.notifyRestart) private var notifyRestart = true
    @AppStorage(Preferences.Key.notifyOneshot) private var notifyOneshot = true
    @AppStorage(Preferences.Key.debounceMinutes) private var debounceMinutes = 10
    @AppStorage(Preferences.Key.logFontSize) private var logFontSize = 11.0
    @State private var loginItemEnabled = LoginItemManager.isRegistered
    @State private var loginItemError: String?
    @State private var notificationAuth: UNAuthorizationStatus = .notDetermined
    @State private var isRefreshingEnv = false
    @State private var snapshotRefreshedAt: Date?
    @State private var language = AppLanguage.stored
    /// The choice resolves to a language other than the one this process launched with.
    @State private var languageRestartPending = AppLanguage.stored.resolved != AppLanguage.current
    @ObservedObject private var appearanceManager = AppearanceManager.shared

    private var notificationsOff: Bool { !notifyFatal && !notifyRestart && !notifyOneshot }

    var body: some View {
        Form {
            Section {
                LabeledContent("外观") {
                    Picker("", selection: Binding(
                        get: { appearanceManager.preference },
                        set: { appearanceManager.set($0) }
                    )) {
                        ForEach(AppAppearance.allCases) { option in
                            Text(option.title).tag(option)
                        }
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .frame(width: 210)
                }
                LabeledContent("语言") {
                    Picker("", selection: $language) {
                        ForEach(AppLanguage.allCases) { option in
                            Text(option.title).tag(option)
                        }
                    }
                    .labelsHidden()
                    .frame(width: 160)
                }
                .onChange(of: language) { _, newValue in
                    AppLanguage.store(newValue)
                    languageRestartPending = newValue.resolved != AppLanguage.current
                }
                // A bare `make run` binary has no localizations to switch to and cannot be
                // relaunched, so the hint would only mislead there.
                if languageRestartPending && AppRelauncher.isAvailable {
                    HStack(spacing: 8) {
                        Text("语言将在 Barback 重新启动后生效。")
                            .font(.caption)
                            .foregroundStyle(.secondary)
                        Spacer()
                        Button("立即重启", action: onRelaunch)
                    }
                }
                Toggle("开机自动启动 Barback", isOn: $loginItemEnabled)
                    .onChange(of: loginItemEnabled) { _, newValue in
                        if let error = LoginItemManager.setEnabled(newValue) {
                            loginItemEnabled = LoginItemManager.isRegistered
                            loginItemError = error.localizedDescription
                        }
                    }
                LabeledContent("面板密度") {
                    Picker("", selection: $menuDensity) {
                        Text("正常").tag(MenuDensity.normal.rawValue)
                        Text("紧凑").tag(MenuDensity.compact.rawValue)
                    }
                    .pickerStyle(.segmented)
                    .labelsHidden()
                    .frame(width: 160)
                }
                LabeledContent("日志字号") {
                    Stepper(value: $logFontSize, in: 9...18) {
                        Text("\(Int(logFontSize)) pt").monospacedDigit()
                    }
                    .frame(width: 110)
                }
            } header: {
                Text("通用")
            } footer: {
                Text("紧凑密度下状态栏面板每项只保留名称与状态徽标，PID、运行时长与资源占用收进展开详情；日志字号同时作用于日志窗口与执行历史的输出。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }

            Section {
                if Bundle.main.bundleIdentifier != nil && notificationAuth == .denied && !notificationsOff {
                    HStack(spacing: 8) {
                        Text("系统通知权限已关闭，请前往系统设置开启。")
                            .font(.caption)
                            .foregroundStyle(ThemePalette.transitioning)
                        Spacer()
                        Button("打开系统设置") {
                            if let url = URL(string: "x-apple.systempreferences:com.apple.Notifications-Settings.extension") {
                                NSWorkspace.shared.open(url)
                            }
                        }
                    }
                }
                Toggle("服务失败（进入 FATAL、停止超时）", isOn: $notifyFatal)
                    .onChange(of: notifyFatal) { _, on in if on { requestNotificationAuthIfNeeded() } }
                Toggle("非预期退出并自动重启", isOn: $notifyRestart)
                    .onChange(of: notifyRestart) { _, on in if on { requestNotificationAuthIfNeeded() } }
                Toggle("一次性命令执行完成", isOn: $notifyOneshot)
                    .onChange(of: notifyOneshot) { _, on in if on { requestNotificationAuthIfNeeded() } }
                LabeledContent("服务通知去抖") {
                    Stepper(value: $debounceMinutes, in: 1...60) {
                        Text("\(debounceMinutes) 分钟").monospacedDigit()
                    }
                    .frame(width: 130)
                }
                .disabled(!notifyFatal && !notifyRestart)
            } header: {
                Text("通知")
            } footer: {
                Text(notificationsOff
                     ? String(localized: "已关闭全部通知，异常仍会记录在事件日志中。")
                     : String(localized: "同一服务的同类通知在窗口内只提醒一次，避免重启风暴刷屏；一次性命令的结果不去抖。"))
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }

            Section {
                LabeledContent("登录环境快照") {
                    HStack(spacing: 8) {
                        Button(isRefreshingEnv ? String(localized: "抓取中…") : String(localized: "重新抓取")) {
                            guard !isRefreshingEnv else { return }
                            isRefreshingEnv = true
                            appState.supervisor.refreshEnvironmentSnapshot {
                                Task { @MainActor in
                                    isRefreshingEnv = false
                                    snapshotRefreshedAt = Date()
                                }
                            }
                        }
                        .disabled(isRefreshingEnv)
                        if let snapshotRefreshedAt {
                            Text("已于 \(Self.timeFormatter.string(from: snapshotRefreshedAt)) 更新")
                                .font(.caption)
                                .foregroundStyle(.secondary)
                        }
                    }
                }
                LabeledContent("数据库备份") {
                    Button("在 Finder 中显示") {
                        NSWorkspace.shared.open(URL(fileURLWithPath: AppPaths.backupsDir))
                    }
                }
            } header: {
                Text("维护")
            } footer: {
                Text("改动 shell 配置（如 PATH）后重新抓取，新启动的程序才会用上新的环境变量。")
                    .font(.caption)
                    .foregroundStyle(.secondary)
            }
        }
        .formStyle(.grouped)
        .frame(minWidth: 460)
        .onAppear {
            loginItemEnabled = LoginItemManager.isRegistered
            refreshNotificationAuth()
        }
        .alert("无法更改开机自动启动", isPresented: Binding(
            get: { loginItemError != nil }, set: { if !$0 { loginItemError = nil } }
        )) {
            Button("好", role: .cancel) { loginItemError = nil }
        } message: { Text(loginItemError ?? "") }
    }

    private func refreshNotificationAuth() {
        guard Bundle.main.bundleIdentifier != nil else { return }
        Task { @MainActor in
            notificationAuth = await Self.notificationAuthorizationStatus()
        }
    }

    private func requestNotificationAuthIfNeeded() {
        guard Bundle.main.bundleIdentifier != nil, notificationAuth == .notDetermined else { return }
        Task { @MainActor in
            _ = try? await UNUserNotificationCenter.current().requestAuthorization(options: [.alert, .sound])
            notificationAuth = await Self.notificationAuthorizationStatus()
        }
    }

    private nonisolated static func notificationAuthorizationStatus() async -> UNAuthorizationStatus {
        await withCheckedContinuation { continuation in
            UNUserNotificationCenter.current().getNotificationSettings { settings in
                continuation.resume(returning: settings.authorizationStatus)
            }
        }
    }

    private static let timeFormatter: DateFormatter = {
        let formatter = DateFormatter()
        formatter.dateFormat = "HH:mm"
        return formatter
    }()
}
