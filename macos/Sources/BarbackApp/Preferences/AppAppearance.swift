import AppKit
import Foundation

/// The interface appearance chosen in 偏好设置.
///
/// Unlike `AppLanguage`, changing appearance takes effect immediately without restarting
/// Barback: `AppearanceManager` updates `NSApp.appearance` and every dynamic `ThemePalette`
/// colour resolves on the next draw pass.
enum AppAppearance: String, CaseIterable, Identifiable, Sendable {
    case system
    case light
    case dark

    var id: String { rawValue }

    var title: String {
        switch self {
        case .system: return String(localized: "appearance.system", defaultValue: "跟随系统")
        case .light: return String(localized: "浅色")
        case .dark: return String(localized: "深色")
        }
    }

    /// The AppKit appearance applied to `NSApp` (and explicit popovers). Returning `nil` for
    /// `.system` lets macOS track the user's global Light/Dark and Auto schedule natively.
    var nsAppearance: NSAppearance? {
        switch self {
        case .system: return nil
        case .light: return NSAppearance(named: .aqua)
        case .dark: return NSAppearance(named: .darkAqua)
        }
    }

    /// Reads the stored choice from the given defaults store, safely falling back to `.system`
    /// when unset or corrupted.
    static func stored(in defaults: UserDefaults = .standard) -> AppAppearance {
        guard let raw = defaults.string(forKey: Preferences.Key.appearance),
              let value = AppAppearance(rawValue: raw) else {
            return .system
        }
        return value
    }

    static func store(_ appearance: AppAppearance, in defaults: UserDefaults = .standard) {
        defaults.set(appearance.rawValue, forKey: Preferences.Key.appearance)
    }
}
