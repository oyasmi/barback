import AppKit
import Combine

/// Coordinates Barback's Light / Dark / System appearance across AppKit and SwiftUI.
///
/// Setting `NSApp.appearance` updates every standard window, sheet, alert, save panel and
/// SwiftUI view immediately. `effectiveAppearance` and display accessibility options are
/// observed via KVO and `NSWorkspace` notifications (zero polling) so custom AppKit views
/// and status-bar chrome can react immediately when the system appearance or contrast
/// settings change.
@MainActor
final class AppearanceManager: ObservableObject {
    static let shared = AppearanceManager()

    @Published private(set) var preference: AppAppearance = .system
    /// Incremented whenever the effective appearance or display accessibility flags change.
    @Published private(set) var revision: Int = 0

    private var effectiveAppearanceObservation: NSKeyValueObservation?
    private var accessibilityObserver: NSObjectProtocol?
    private var hasInstalledObservers = false

    private init() {}

    var currentNSAppearance: NSAppearance? {
        preference.nsAppearance
    }

    /// Applies the persisted appearance choice as early as possible during app launch (before
    /// any alert or onboarding window is shown) and installs zero-polling observers.
    func start(defaults: UserDefaults = .standard) {
        installObserversIfNeeded()
        apply(AppAppearance.stored(in: defaults), persist: false, defaults: defaults)
    }

    func set(_ appearance: AppAppearance, defaults: UserDefaults = .standard) {
        apply(appearance, persist: true, defaults: defaults)
    }

    private func apply(_ appearance: AppAppearance, persist: Bool, defaults: UserDefaults) {
        preference = appearance
        if persist {
            AppAppearance.store(appearance, in: defaults)
        }
        if let app = NSApp {
            app.appearance = appearance.nsAppearance
        }
        revision &+= 1
    }

    private func installObserversIfNeeded() {
        guard !hasInstalledObservers else { return }
        hasInstalledObservers = true

        if let app = NSApp {
            effectiveAppearanceObservation = app.observe(\.effectiveAppearance, options: [.new]) { [weak self] _, _ in
                Task { @MainActor in
                    self?.revision &+= 1
                }
            }
        }
        accessibilityObserver = NSWorkspace.shared.notificationCenter.addObserver(
            forName: NSWorkspace.accessibilityDisplayOptionsDidChangeNotification,
            object: nil,
            queue: .main
        ) { [weak self] _ in
            Task { @MainActor in
                self?.revision &+= 1
            }
        }
    }
}
