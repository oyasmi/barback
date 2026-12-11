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
                    AppearancePicker(
                        selection: Binding(
                            get: { appearanceManager.preference },
                            set: { appearanceManager.set($0) }
                        )
                    )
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

// MARK: - Three-state Appearance Picker

/// Miniature window-preview radio selector (System / Light / Dark), matching native macOS
/// System Settings. Pure SwiftUI vector shapes keep rendering crisp at every Retina scale.
private struct AppearancePicker: View {
    @Binding var selection: AppAppearance

    var body: some View {
        HStack(spacing: 12) {
            ForEach(AppAppearance.allCases) { option in
                AppearanceOptionCard(option: option, isSelected: selection == option) {
                    selection = option
                }
            }
        }
        .accessibilityElement(children: .contain)
        .accessibilityLabel(String(localized: "外观"))
    }
}

private struct AppearanceOptionCard: View {
    let option: AppAppearance
    let isSelected: Bool
    let action: () -> Void

    @State private var isHovering = false

    var body: some View {
        Button(action: action) {
            VStack(spacing: 5) {
                thumbnail
                    .frame(width: 74, height: 48)
                    .clipShape(RoundedRectangle(cornerRadius: 7, style: .continuous))
                    .overlay(
                        RoundedRectangle(cornerRadius: 7, style: .continuous)
                            .strokeBorder(
                                isSelected ? Color.accentColor : (isHovering ? ThemePalette.strongBorder : ThemePalette.subtleBorder),
                                lineWidth: isSelected ? 2 : 1
                            )
                    )
                    .padding(2)
                    .overlay(
                        RoundedRectangle(cornerRadius: 9, style: .continuous)
                            .strokeBorder(isSelected ? Color.accentColor.opacity(0.35) : .clear, lineWidth: 1.5)
                    )
                Text(option.title)
                    .font(.system(size: 11, weight: isSelected ? .semibold : .regular))
                    .foregroundStyle(isSelected ? .primary : .secondary)
                    .lineLimit(1)
            }
            .contentShape(Rectangle())
        }
        .buttonStyle(.plain)
        .onHover { isHovering = $0 }
        .animation(.easeOut(duration: 0.14), value: isSelected)
        .animation(.easeOut(duration: 0.14), value: isHovering)
        .accessibilityLabel(option.title)
        .accessibilityAddTraits(isSelected ? [.isButton, .isSelected] : [.isButton])
    }

    @ViewBuilder
    private var thumbnail: some View {
        switch option {
        case .light:
            MiniWindowPreview(isDark: false)
        case .dark:
            MiniWindowPreview(isDark: true)
        case .system:
            GeometryReader { geo in
                ZStack {
                    MiniWindowPreview(isDark: false)
                        .mask(
                            HStack(spacing: 0) {
                                Rectangle().frame(width: geo.size.width / 2)
                                Spacer(minLength: 0)
                            }
                        )
                    MiniWindowPreview(isDark: true)
                        .mask(
                            HStack(spacing: 0) {
                                Spacer(minLength: 0)
                                Rectangle().frame(width: geo.size.width / 2)
                            }
                        )
                    Rectangle()
                        .fill(Color.black.opacity(0.22))
                        .frame(width: 1)
                }
            }
        }
    }
}

private struct MiniWindowPreview: View {
    let isDark: Bool

    private var shellColor: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0x18191D : 0xECEEF2)) }
    private var surfaceColor: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0x1F2127 : 0xFFFFFF)) }
    private var barColor: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0x252830 : 0xF7F8FA)) }
    private var lineColor: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0x353945 : 0xE2E6EE)) }
    private var primaryPill: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0xCFD5E2 : 0x3A404D)) }
    private var secondaryPill: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0x5B6273 : 0xB5BDCB)) }
    private var statusDot: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0x4ADE97 : 0x157347)) }
    private var accentDot: Color { Color(nsColor: ThemePalette.srgb(isDark ? 0x60B5FF : 0x0B66C3)) }

    var body: some View {
        VStack(spacing: 0) {
            HStack(spacing: 2.5) {
                Circle().fill(Color(nsColor: ThemePalette.srgb(0xFF5F57))).frame(width: 4, height: 4)
                Circle().fill(Color(nsColor: ThemePalette.srgb(0xFEBC2E))).frame(width: 4, height: 4)
                Circle().fill(Color(nsColor: ThemePalette.srgb(0x28C840))).frame(width: 4, height: 4)
                Spacer(minLength: 0)
            }
            .padding(.horizontal, 5)
            .frame(height: 11)
            .background(barColor)

            Rectangle().fill(lineColor).frame(height: 0.5)

            HStack(spacing: 0) {
                VStack(alignment: .leading, spacing: 3.5) {
                    RoundedRectangle(cornerRadius: 1.5).fill(secondaryPill).frame(width: 12, height: 2.5)
                    RoundedRectangle(cornerRadius: 1.5).fill(secondaryPill.opacity(0.6)).frame(width: 10, height: 2.5)
                    Spacer(minLength: 0)
                }
                .padding(.top, 5)
                .padding(.horizontal, 4)
                .frame(width: 20)
                .background(shellColor)

                Rectangle().fill(lineColor).frame(width: 0.5)

                VStack(alignment: .leading, spacing: 5) {
                    HStack(spacing: 3) {
                        Circle().fill(statusDot).frame(width: 4, height: 4)
                        RoundedRectangle(cornerRadius: 1.5).fill(primaryPill).frame(width: 22, height: 3)
                        Spacer(minLength: 0)
                    }
                    HStack(spacing: 3) {
                        Circle().fill(accentDot).frame(width: 4, height: 4)
                        RoundedRectangle(cornerRadius: 1.5).fill(secondaryPill).frame(width: 16, height: 3)
                        Spacer(minLength: 0)
                    }
                    HStack(spacing: 3) {
                        Circle().fill(secondaryPill).frame(width: 4, height: 4)
                        RoundedRectangle(cornerRadius: 1.5).fill(secondaryPill.opacity(0.7)).frame(width: 19, height: 3)
                        Spacer(minLength: 0)
                    }
                    Spacer(minLength: 0)
                }
                .padding(5)
                .frame(maxWidth: .infinity, maxHeight: .infinity)
                .background(surfaceColor)
            }
        }
    }
}
