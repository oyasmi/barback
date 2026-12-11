import AppKit
import Foundation
import Testing
@testable import BarbackApp

@MainActor
struct AppearanceThemeTests {

    private func resolve(_ color: NSColor, in appearanceName: NSAppearance.Name) -> (r: CGFloat, g: CGFloat, b: CGFloat, a: CGFloat) {
        let appearance = NSAppearance(named: appearanceName)!
        var rgba: (CGFloat, CGFloat, CGFloat, CGFloat) = (0, 0, 0, 0)
        appearance.performAsCurrentDrawingAppearance {
            let srgb = color.usingColorSpace(.sRGB)!
            rgba = (srgb.redComponent, srgb.greenComponent, srgb.blueComponent, srgb.alphaComponent)
        }
        return rgba
    }

    private func relativeLuminance(_ color: NSColor, in appearanceName: NSAppearance.Name) -> Double {
        let (r, g, b, _) = resolve(color, in: appearanceName)
        func linear(_ c: CGFloat) -> Double {
            let v = Double(c)
            return v <= 0.03928 ? v / 12.92 : pow((v + 0.055) / 1.055, 2.4)
        }
        return 0.2126 * linear(r) + 0.7152 * linear(g) + 0.0722 * linear(b)
    }

    private func contrastRatio(_ fg: NSColor, on bg: NSColor, in appearanceName: NSAppearance.Name) -> Double {
        let l1 = relativeLuminance(fg, in: appearanceName)
        let l2 = relativeLuminance(bg, in: appearanceName)
        return (max(l1, l2) + 0.05) / (min(l1, l2) + 0.05)
    }

    @Test func appearancePersistenceAndFallback() {
        let suiteName = "com.barback.tests.appearance.\(UUID().uuidString)"
        let defaults = UserDefaults(suiteName: suiteName)!
        defer { defaults.removePersistentDomain(forName: suiteName) }

        #expect(AppAppearance.stored(in: defaults) == .system)
        #expect(AppAppearance.system.nsAppearance == nil)
        #expect(AppAppearance.light.nsAppearance?.name == .aqua)
        #expect(AppAppearance.dark.nsAppearance?.name == .darkAqua)

        AppAppearance.store(.dark, in: defaults)
        #expect(AppAppearance.stored(in: defaults) == .dark)

        AppAppearance.store(.light, in: defaults)
        #expect(AppAppearance.stored(in: defaults) == .light)

        defaults.set("corrupted-value", forKey: Preferences.Key.appearance)
        #expect(AppAppearance.stored(in: defaults) == .system)
    }

    @Test func darkSurfacesFollowElevationIsLighterAndAvoidPureBlack() {
        let logLum = relativeLuminance(ThemePalette.nsLogBackground, in: .darkAqua)
        let shellLum = relativeLuminance(ThemePalette.nsShell, in: .darkAqua)
        let surfaceLum = relativeLuminance(ThemePalette.nsSurface, in: .darkAqua)
        let detailLum = relativeLuminance(ThemePalette.nsDetail, in: .darkAqua)
        let elevatedLum = relativeLuminance(ThemePalette.nsElevated, in: .darkAqua)

        #expect(logLum > 0)
        #expect(logLum < shellLum)
        #expect(shellLum < surfaceLum)
        #expect(surfaceLum < detailLum)
        #expect(detailLum < elevatedLum)
    }

    @Test func lightSurfacesStepFromShellToPaper() {
        let shellLum = relativeLuminance(ThemePalette.nsShell, in: .aqua)
        let detailLum = relativeLuminance(ThemePalette.nsDetail, in: .aqua)
        let logLum = relativeLuminance(ThemePalette.nsLogBackground, in: .aqua)
        let surfaceLum = relativeLuminance(ThemePalette.nsSurface, in: .aqua)

        #expect(shellLum < detailLum)
        #expect(detailLum < logLum)
        #expect(logLum < surfaceLum)
    }

    @Test func coreTypographyAndStatusColoursMeetWCAGAA() {
        for mode: NSAppearance.Name in [.aqua, .darkAqua] {
            #expect(contrastRatio(ThemePalette.nsLogText, on: ThemePalette.nsSurface, in: mode) >= 12.0)
            #expect(contrastRatio(ThemePalette.nsLogText, on: ThemePalette.nsLogBackground, in: mode) >= 12.0)
            #expect(contrastRatio(ThemePalette.nsSecondaryText, on: ThemePalette.nsSurface, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsSecondaryText, on: ThemePalette.nsDetail, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsTertiaryText, on: ThemePalette.nsSurface, in: mode) >= 4.5)

            #expect(contrastRatio(ThemePalette.nsRunning, on: ThemePalette.nsSurface, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsRunning, on: ThemePalette.nsRunningSoftBg, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsExecuting, on: ThemePalette.nsSurface, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsExecuting, on: ThemePalette.nsExecutingSoftBg, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsTransitioning, on: ThemePalette.nsSurface, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsTransitioning, on: ThemePalette.nsTransitioningSoftBg, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsFailure, on: ThemePalette.nsSurface, in: mode) >= 4.5)
            #expect(contrastRatio(ThemePalette.nsFailure, on: ThemePalette.nsFailureSoftBg, in: mode) >= 4.5)
        }
    }

    @Test func highContrastVariantsStrengthenBordersAndText() {
        defer { ThemePalette.highContrastOverrideForTesting = nil }

        ThemePalette.highContrastOverrideForTesting = false
        let normalLightBorder = resolve(ThemePalette.nsSubtleBorder, in: .aqua)
        let normalDarkBorder = resolve(ThemePalette.nsSubtleBorder, in: .darkAqua)
        let normalLightFailureContrast = contrastRatio(ThemePalette.nsFailure, on: ThemePalette.nsSurface, in: .aqua)
        let normalDarkFailureContrast = contrastRatio(ThemePalette.nsFailure, on: ThemePalette.nsSurface, in: .darkAqua)

        ThemePalette.highContrastOverrideForTesting = true
        let hcLightBorder = resolve(ThemePalette.nsSubtleBorder, in: .aqua)
        let hcDarkBorder = resolve(ThemePalette.nsSubtleBorder, in: .darkAqua)
        let hcLightFailureContrast = contrastRatio(ThemePalette.nsFailure, on: ThemePalette.nsSurface, in: .aqua)
        let hcDarkFailureContrast = contrastRatio(ThemePalette.nsFailure, on: ThemePalette.nsSurface, in: .darkAqua)

        #expect(hcLightBorder.a > normalLightBorder.a)
        #expect(hcDarkBorder.a > normalDarkBorder.a)
        #expect(hcLightFailureContrast > normalLightFailureContrast)
        #expect(hcDarkFailureContrast > normalDarkFailureContrast)
    }
}
