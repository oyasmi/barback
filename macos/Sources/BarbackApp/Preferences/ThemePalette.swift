import AppKit
import SwiftUI

/// Barback Palette v2 — semantic dynamic colours for macOS.
///
/// Built on `NSColor(name:dynamicProvider:)` instead of an Asset Catalog so the SwiftPM
/// target stays zero-dependency, works identically inside `swift test` without an `.app`
/// bundle, and resolves cleanly across Light, Dark, and Increase Contrast modes.
///
/// Design rules (docs/appearance-theme-spec.md):
/// - Neutral cool-slate light surfaces & graphite-obsidian dark surfaces (never pure `#000000`).
/// - Elevation = Lighter in Dark mode (LogCanvas < Shell < Surface < Detail < Hover/Elevated).
/// - Independent Light & Dark status hues tuned for >= 4.5:1 WCAG 2.1 AA text contrast.
/// - Accent honours the user's macOS system accent colour (`controlAccentColor`).
enum ThemePalette {

    // MARK: - Core dynamic builder

    static func srgb(_ hex: UInt32, alpha: CGFloat = 1.0) -> NSColor {
        let r = CGFloat((hex >> 16) & 0xFF) / 255.0
        let g = CGFloat((hex >> 8) & 0xFF) / 255.0
        let b = CGFloat(hex & 0xFF) / 255.0
        return NSColor(srgbRed: r, green: g, blue: b, alpha: alpha)
    }

    /// Hook for tests to verify Increase Contrast resolution without mutating system settings.
    nonisolated(unsafe) static var highContrastOverrideForTesting: Bool?

    static func isDark(_ appearance: NSAppearance) -> Bool {
        let match = appearance.bestMatch(from: [
            .accessibilityHighContrastDarkAqua,
            .accessibilityHighContrastAqua,
            .darkAqua,
            .aqua
        ])
        return match == .darkAqua || match == .accessibilityHighContrastDarkAqua
    }

    static func isHighContrast(_ appearance: NSAppearance) -> Bool {
        if let override = highContrastOverrideForTesting { return override }
        if NSWorkspace.shared.accessibilityDisplayShouldIncreaseContrast { return true }
        let match = appearance.bestMatch(from: [
            .accessibilityHighContrastDarkAqua,
            .accessibilityHighContrastAqua,
            .darkAqua,
            .aqua
        ])
        return match == .accessibilityHighContrastDarkAqua || match == .accessibilityHighContrastAqua
    }

    static func dynamicNSColor(
        light: NSColor,
        dark: NSColor,
        highContrastLight: NSColor? = nil,
        highContrastDark: NSColor? = nil
    ) -> NSColor {
        NSColor(name: nil) { appearance in
            let darkMode = isDark(appearance)
            let hc = isHighContrast(appearance)
            if darkMode {
                return (hc ? highContrastDark : nil) ?? dark
            }
            return (hc ? highContrastLight : nil) ?? light
        }
    }

    static func dynamicHex(
        light: UInt32,
        lightAlpha: CGFloat = 1.0,
        dark: UInt32,
        darkAlpha: CGFloat = 1.0,
        hcLight: UInt32? = nil,
        hcLightAlpha: CGFloat = 1.0,
        hcDark: UInt32? = nil,
        hcDarkAlpha: CGFloat = 1.0
    ) -> NSColor {
        dynamicNSColor(
            light: srgb(light, alpha: lightAlpha),
            dark: srgb(dark, alpha: darkAlpha),
            highContrastLight: hcLight.map { srgb($0, alpha: hcLightAlpha) },
            highContrastDark: hcDark.map { srgb($0, alpha: hcDarkAlpha) }
        )
    }

    // MARK: - Surfaces

    static let nsShell = dynamicHex(light: 0xF3F4F6, dark: 0x18191D)
    static let nsSurface = dynamicHex(light: 0xFFFFFF, dark: 0x1F2127)
    static let nsDetail = dynamicHex(light: 0xF8F9FB, dark: 0x252830)
    static let nsElevated = dynamicHex(light: 0xFFFFFF, dark: 0x2B2E37)
    static let nsLogBackground = dynamicHex(
        light: 0xFAFBFD, dark: 0x16181D,
        hcLight: 0xFFFFFF, hcDark: 0x0E1014
    )

    static let shell = Color(nsColor: nsShell)
    static let surface = Color(nsColor: nsSurface)
    static let detail = Color(nsColor: nsDetail)
    static let elevated = Color(nsColor: nsElevated)
    static let logBackground = Color(nsColor: nsLogBackground)

    // MARK: - Interactive fills

    static let nsRowHover = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.045,
        dark: 0xFFFFFF, darkAlpha: 0.065,
        hcLight: 0x1C1F24, hcLightAlpha: 0.09,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.12
    )
    static let nsRowActive = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.065,
        dark: 0xFFFFFF, darkAlpha: 0.095,
        hcLight: 0x1C1F24, hcLightAlpha: 0.11,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.16
    )
    static let nsControlFill = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.05,
        dark: 0xFFFFFF, darkAlpha: 0.07,
        hcLight: 0x1C1F24, hcLightAlpha: 0.09,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.13
    )
    static let nsControlHover = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.095,
        dark: 0xFFFFFF, darkAlpha: 0.125,
        hcLight: 0x1C1F24, hcLightAlpha: 0.15,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.20
    )
    static let nsInputFill = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.055,
        dark: 0x0B0C0F, darkAlpha: 0.45,
        hcLight: 0xFFFFFF, hcLightAlpha: 1.0,
        hcDark: 0x121419, hcDarkAlpha: 1.0
    )
    static let nsSubtleTagFill = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.06,
        dark: 0xFFFFFF, darkAlpha: 0.09,
        hcLight: 0x1C1F24, hcLightAlpha: 0.10,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.15
    )

    static let rowHover = Color(nsColor: nsRowHover)
    static let rowActive = Color(nsColor: nsRowActive)
    static let controlFill = Color(nsColor: nsControlFill)
    static let controlHover = Color(nsColor: nsControlHover)
    static let inputFill = Color(nsColor: nsInputFill)
    static let subtleTagFill = Color(nsColor: nsSubtleTagFill)

    // MARK: - Borders & separators

    static let nsHairline = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.09,
        dark: 0xFFFFFF, darkAlpha: 0.10,
        hcLight: 0x1C1F24, hcLightAlpha: 0.35,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.35
    )
    static let nsSubtleBorder = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.11,
        dark: 0xFFFFFF, darkAlpha: 0.13,
        hcLight: 0x1C1F24, hcLightAlpha: 0.45,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.48
    )
    static let nsStrongBorder = dynamicHex(
        light: 0x1C1F24, lightAlpha: 0.22,
        dark: 0xFFFFFF, darkAlpha: 0.24,
        hcLight: 0x1C1F24, hcLightAlpha: 0.65,
        hcDark: 0xFFFFFF, hcDarkAlpha: 0.70
    )

    static let hairline = Color(nsColor: nsHairline)
    static let subtleBorder = Color(nsColor: nsSubtleBorder)
    static let strongBorder = Color(nsColor: nsStrongBorder)

    // MARK: - Typography ink

    static let nsLogText = dynamicHex(
        light: 0x1C1F24, dark: 0xECEEF2,
        hcLight: 0x000000, hcDark: 0xFFFFFF
    )
    static let nsSecondaryText = dynamicHex(
        light: 0x575E6B, dark: 0xA4ABB8,
        hcLight: 0x2F3540, hcDark: 0xD2D7E2
    )
    static let nsTertiaryText = dynamicHex(
        light: 0x69707E, dark: 0x868E9E,
        hcLight: 0x454C59, hcDark: 0xB8C0D0
    )

    static let logText = Color(nsColor: nsLogText)
    static let secondaryText = Color(nsColor: nsSecondaryText)
    static let tertiaryText = Color(nsColor: nsTertiaryText)

    // MARK: - Accent (honours macOS system accent colour)

    static let accent = Color(nsColor: .controlAccentColor)
    static let accentSoftFill = Color(nsColor: dynamicNSColor(
        light: NSColor.controlAccentColor.withAlphaComponent(0.10),
        dark: NSColor.controlAccentColor.withAlphaComponent(0.18),
        highContrastLight: NSColor.controlAccentColor.withAlphaComponent(0.16),
        highContrastDark: NSColor.controlAccentColor.withAlphaComponent(0.28)
    ))
    static let accentSelectionStroke = Color(nsColor: dynamicNSColor(
        light: NSColor.controlAccentColor.withAlphaComponent(0.60),
        dark: NSColor.controlAccentColor.withAlphaComponent(0.75),
        highContrastLight: NSColor.controlAccentColor,
        highContrastDark: NSColor.controlAccentColor
    ))

    // MARK: - Status semantics (WCAG 2.1 AA calibrated)

    /// Running / Succeeded (Emerald)
    static let nsRunning = dynamicHex(
        light: 0x157347, dark: 0x4ADE97,
        hcLight: 0x0E5A36, hcDark: 0x72F0B0
    )
    static let nsRunningSoftBg = dynamicHex(
        light: 0xECFDF3, dark: 0x183026,
        hcLight: 0xE2FAE9, hcDark: 0x163829
    )
    static let nsRunningSoftBorder = dynamicHex(
        light: 0xB7E8CE, dark: 0x26533E,
        hcLight: 0x157347, hcDark: 0x4ADE97
    )

    /// Executing one-shot (Cobalt Sky)
    static let nsExecuting = dynamicHex(
        light: 0x0B66C3, dark: 0x60B5FF,
        hcLight: 0x074D96, hcDark: 0x8CCAFF
    )
    static let nsExecutingSoftBg = dynamicHex(
        light: 0xEFF6FF, dark: 0x1B2A3D,
        hcLight: 0xE2EFFF, hcDark: 0x19314D
    )
    static let nsExecutingSoftBorder = dynamicHex(
        light: 0xBFDBFE, dark: 0x29466B,
        hcLight: 0x0B66C3, hcDark: 0x60B5FF
    )

    /// Transitioning / Backoff / Warning / Pending restart (Warm Amber)
    static let nsTransitioning = dynamicHex(
        light: 0x9A5B04, dark: 0xF5BA54,
        hcLight: 0x7A4600, hcDark: 0xFFD07A
    )
    static let nsTransitioningSoftBg = dynamicHex(
        light: 0xFEF7E6, dark: 0x33291A,
        hcLight: 0xFDF0D5, hcDark: 0x3D301C
    )
    static let nsTransitioningSoftBorder = dynamicHex(
        light: 0xF5D693, dark: 0x5E4826,
        hcLight: 0x9A5B04, hcDark: 0xF5BA54
    )

    /// Failure / Fatal / Destructive / Error (Crimson & Coral Rose)
    static let nsFailure = dynamicHex(
        light: 0xC22E2A, dark: 0xFF7B78,
        hcLight: 0x9E1F1B, hcDark: 0xFFA29F
    )
    static let nsFailureSoftBg = dynamicHex(
        light: 0xFDF2F2, dark: 0x382124,
        hcLight: 0xFCE5E5, hcDark: 0x452429
    )
    static let nsFailureSoftBorder = dynamicHex(
        light: 0xF3C2C0, dark: 0x66363B,
        hcLight: 0xC22E2A, hcDark: 0xFF7B78
    )

    /// Neutral / Stopped / Disabled (Cool Slate)
    static let nsNeutral = dynamicHex(
        light: 0x69707E, dark: 0x8E96A6,
        hcLight: 0x454C59, hcDark: 0xB8C0D0
    )
    static let nsNeutralSoftBg = dynamicHex(
        light: 0xECEFF4, dark: 0x2A2E38,
        hcLight: 0xE2E6EE, hcDark: 0x323745
    )
    static let nsNeutralSoftBorder = dynamicHex(
        light: 0xD9DEE7, dark: 0x3B404E,
        hcLight: 0x69707E, hcDark: 0x8E96A6
    )

    /// Status-bar badge fills (high visibility on both light and dark macOS menu bars)
    static let nsMenuBarFailure = srgb(0xE03E3A)
    static let nsMenuBarBusy = srgb(0x2B8CF0)

    static let running = Color(nsColor: nsRunning)
    static let runningSoftBg = Color(nsColor: nsRunningSoftBg)
    static let runningSoftBorder = Color(nsColor: nsRunningSoftBorder)

    static let executing = Color(nsColor: nsExecuting)
    static let executingSoftBg = Color(nsColor: nsExecutingSoftBg)
    static let executingSoftBorder = Color(nsColor: nsExecutingSoftBorder)

    static let transitioning = Color(nsColor: nsTransitioning)
    static let transitioningSoftBg = Color(nsColor: nsTransitioningSoftBg)
    static let transitioningSoftBorder = Color(nsColor: nsTransitioningSoftBorder)

    static let failure = Color(nsColor: nsFailure)
    static let failureSoftBg = Color(nsColor: nsFailureSoftBg)
    static let failureSoftBorder = Color(nsColor: nsFailureSoftBorder)

    static let neutral = Color(nsColor: nsNeutral)
    static let neutralSoftBg = Color(nsColor: nsNeutralSoftBg)
    static let neutralSoftBorder = Color(nsColor: nsNeutralSoftBorder)

    // MARK: - Helpers for soft semantic containers

    /// Returns a tinted soft background tuned for both Light and Dark modes.
    static func softBackground(for color: Color, prominent: Bool = false) -> Color {
        switch color {
        case running: return runningSoftBg
        case executing: return executingSoftBg
        case transitioning: return transitioningSoftBg
        case failure: return failureSoftBg
        case neutral: return neutralSoftBg
        default: return color.opacity(prominent ? 0.22 : 0.14)
        }
    }

    static func softBorder(for color: Color) -> Color {
        switch color {
        case running: return runningSoftBorder
        case executing: return executingSoftBorder
        case transitioning: return transitioningSoftBorder
        case failure: return failureSoftBorder
        case neutral: return neutralSoftBorder
        default: return color.opacity(0.32)
        }
    }
}
