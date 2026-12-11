import AppKit
import Combine
import SwiftUI
import BarbackCore

/// Owns the status item and its two click targets: a SwiftUI panel on the left, the
/// app-level `NSMenu` on the right (design.md §6.2).
///
    /// Both are built only when opened and dropped when closed — the panel's periodic
/// sampling therefore exists exactly while it is on screen, which is what keeps idle cost
/// at zero (design.md §6.2 常态零开销).
@MainActor
final class StatusItemController: NSObject, NSPopoverDelegate {
    private let statusItem: NSStatusItem
    private let appState: AppState
    weak var windowController: WindowController?

    private var popover: NSPopover?
    private var panelModel: StatusPanelModel?
    private var badgeOverlay: StatusBadgeOverlayView?
    private var appearanceCancellable: AnyCancellable?
    /// So `refreshIcon` — called on every snapshot publish — can skip rebuilding an `NSImage`
    /// (one of the pricier Foundation/AppKit objects to construct) when the icon wouldn't
    /// actually change, which is most of the time (design.md §6.2, ex-F20).
    private var lastIcon: IconState?
    /// Installed only while the panel is on screen. SwiftUI in a popover never gets a first
    /// responder of its own for anything but the search field, so arrow-key navigation has to
    /// come from AppKit (BAR-10).
    private var keyMonitor: Any?

    init(appState: AppState) {
        self.appState = appState
        self.statusItem = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        super.init()
        configureButton()
    }

    private func configureButton() {
        guard let button = statusItem.button else { return }
        button.sendAction(on: [.leftMouseUp, .rightMouseUp])
        button.action = #selector(handleClick(_:))
        button.target = self
        let overlay = StatusBadgeOverlayView()
        overlay.translatesAutoresizingMaskIntoConstraints = false
        button.addSubview(overlay)
        NSLayoutConstraint.activate([
            overlay.leadingAnchor.constraint(equalTo: button.leadingAnchor),
            overlay.trailingAnchor.constraint(equalTo: button.trailingAnchor),
            overlay.topAnchor.constraint(equalTo: button.topAnchor),
            overlay.bottomAnchor.constraint(equalTo: button.bottomAnchor)
        ])
        badgeOverlay = overlay
        appearanceCancellable = AppearanceManager.shared.$preference.sink { [weak self] pref in
            self?.popover?.appearance = pref.nsAppearance
        }
        refreshIcon()
    }

    // MARK: - Icon (design.md §6.1)

    /// What the menu-bar glyph says. The glass is always the glass — swapping it wholesale for
    /// a warning triangle or a dotted circle, as it used to, left a status item nobody could
    /// recognise as Barback at exactly the moment it wanted attention. State rides on a badge
    /// in the corner instead.
    private struct IconState: Equatable {
        enum Badge: Equatable {
            /// FATAL, or a one-shot whose last run failed or timed out. Red, and not a
            /// template, so it survives the menu bar's monochrome.
            case failure
            /// A one-shot is executing. Blue, matching the panel's execution state.
            case busy
            /// A service meant to be up (enabled + autostart) is stopped or has exited.
            /// Monochrome ring: worth noticing, not alarming.
            case stopped
        }

        var filled: Bool
        var badge: Badge?
    }

    private func iconState(for snapshot: SupervisorSnapshot) -> IconState {
        let programs = snapshot.programs
        let failing = programs.contains { snap in
            if snap.serviceState == .fatal { return true }
            return snap.hasOneshotProblem
        }
        let badge: IconState.Badge?
        if failing {
            badge = .failure
        } else if snapshot.oneshotRunningCount > 0 {
            badge = .busy
        } else if programs.contains(where: { snap in
            snap.program.kind == .service && snap.program.enabled && snap.program.autostart
                && (snap.serviceState == .stopped || snap.serviceState == .exited)
        }) {
            badge = .stopped
        } else {
            badge = nil
        }
        return IconState(filled: snapshot.runningCount > 0, badge: badge)
    }

    private func accessibilitySummary(for snapshot: SupervisorSnapshot, state: IconState) -> String {
        switch state.badge {
        case .failure:
            return String(localized: "Barback · 需要处理")
        case .busy:
            return String(localized: "Barback · 执行中")
        case .stopped:
            return String(localized: "Barback · 有服务已停止")
        case nil:
            return snapshot.runningCount > 0
                ? String(localized: "Barback · \(snapshot.runningCount) 个运行中")
                : "Barback"
        }
    }

    func refreshIcon() {
        let state = iconState(for: appState.snapshot)
        let summary = accessibilitySummary(for: appState.snapshot, state: state)
        statusItem.button?.toolTip = summary
        guard state != lastIcon else {
            statusItem.button?.image?.accessibilityDescription = summary
            return
        }
        lastIcon = state
        statusItem.button?.image = Self.makeTemplateGlass(state, accessibilityDescription: summary)
        badgeOverlay?.badge = state.badge
    }

    /// Always returns a template image so macOS inks the wineglass for the *menu bar's* own
    /// wallpaper/appearance even when the user forces Barback into Light or Dark mode.
    /// Colour badges (`.failure`, `.busy`) are drawn in `StatusBadgeOverlayView` above the
    /// knocked-out corner, keeping the glass 100% immune to `NSApp.appearance` overrides.
    private static func makeTemplateGlass(_ state: IconState, accessibilityDescription: String) -> NSImage? {
        guard let glass = NSImage(systemSymbolName: state.filled ? "wineglass.fill" : "wineglass",
                                  accessibilityDescription: accessibilityDescription) else { return nil }
        let dot: CGFloat = 6
        let size = NSSize(width: glass.size.width + 2, height: glass.size.height)
        let badgeRect = NSRect(x: size.width - dot, y: 0, width: dot, height: dot)

        let image = NSImage(size: size, flipped: false) { _ in
            let glassRect = NSRect(origin: .zero, size: glass.size)
            glass.draw(in: glassRect)
            if let badge = state.badge {
                // Knock a gap around the badge so it reads as separate from the glass's foot.
                NSGraphicsContext.current?.compositingOperation = .clear
                NSBezierPath(ovalIn: badgeRect.insetBy(dx: -1.5, dy: -1.5)).fill()
                NSGraphicsContext.current?.compositingOperation = .sourceOver

                if badge == .stopped {
                    NSColor.black.setStroke()
                    let ring = NSBezierPath(ovalIn: badgeRect.insetBy(dx: 0.75, dy: 0.75))
                    ring.lineWidth = 1.5
                    ring.stroke()
                }
            }
            return true
        }
        image.isTemplate = true
        image.accessibilityDescription = accessibilityDescription
        return image
    }

    /// Draws colour badges on top of the template status-bar image so the glass never has to
    /// drop out of template rendering when `NSApp.appearance` is explicitly overridden.
    private final class StatusBadgeOverlayView: NSView {
        var badge: IconState.Badge? {
            didSet {
                if oldValue != badge { needsDisplay = true }
            }
        }

        override func hitTest(_ point: NSPoint) -> NSView? { nil }

        override func draw(_ dirtyRect: NSRect) {
            guard let badge, badge == .failure || badge == .busy,
                  let button = superview as? NSStatusBarButton,
                  let imageSize = button.image?.size else { return }

            let dot: CGFloat = 6
            let imageOriginX = round((bounds.width - imageSize.width) / 2)
            let imageOriginY = round((bounds.height - imageSize.height) / 2)
            // NSStatusBarButton is flipped (y increases downward), so the bottom-right corner
            // of the unflipped image corresponds to maxY - dot in flipped coordinates.
            let y = isFlipped ? (imageOriginY + imageSize.height - dot) : imageOriginY
            let badgeRect = NSRect(x: imageOriginX + imageSize.width - dot, y: y, width: dot, height: dot)

            switch badge {
            case .failure:
                ThemePalette.nsMenuBarFailure.setFill()
                let triangle = NSBezierPath()
                if isFlipped {
                    triangle.move(to: NSPoint(x: badgeRect.midX, y: badgeRect.minY - 0.5))
                    triangle.line(to: NSPoint(x: badgeRect.maxX + 0.5, y: badgeRect.maxY))
                    triangle.line(to: NSPoint(x: badgeRect.minX - 0.5, y: badgeRect.maxY))
                } else {
                    triangle.move(to: NSPoint(x: badgeRect.midX, y: badgeRect.maxY + 0.5))
                    triangle.line(to: NSPoint(x: badgeRect.maxX + 0.5, y: badgeRect.minY))
                    triangle.line(to: NSPoint(x: badgeRect.minX - 0.5, y: badgeRect.minY))
                }
                triangle.close()
                triangle.fill()
            case .busy:
                ThemePalette.nsMenuBarBusy.setFill()
                NSBezierPath(ovalIn: badgeRect).fill()
            case .stopped:
                break
            }
        }
    }

    @objc private func handleClick(_ sender: NSStatusBarButton) {
        guard let event = NSApp.currentEvent else { return }
        let isRight = event.type == .rightMouseUp || (event.type == .leftMouseUp && event.modifierFlags.contains(.control))
        if isRight {
            showAppMenu()
        } else {
            togglePanel()
        }
    }

    // MARK: - Left click: the program panel

    private func togglePanel() {
        if let popover, popover.isShown {
            popover.performClose(nil)
            return
        }
        guard let button = statusItem.button else { return }

        // Tear down any previous popover/monitor before replacing them (guards rapid reopen
        // races where `popoverDidClose` has not yet fired for the outgoing popover).
        removeKeyMonitor()
        panelModel?.stopTicking()
        panelModel = nil
        popover?.contentViewController = nil
        popover = nil

        let model = StatusPanelModel(appState: appState, windowController: windowController)
        model.onRequestClose = { [weak self] in self?.closePanel() }
        let popover = NSPopover()
        popover.behavior = .transient
        popover.delegate = self
        popover.appearance = AppearanceManager.shared.currentNSAppearance
        popover.contentViewController = NSHostingController(
            rootView: StatusPanelView(appState: appState, model: model)
        )
        self.popover = popover
        self.panelModel = model

        popover.show(relativeTo: button.bounds, of: button, preferredEdge: .minY)
        // Without this the panel's buttons would need a click to focus the window first.
        popover.contentViewController?.view.window?.makeKey()
        button.highlight(true)
        installKeyMonitor()
        model.startTicking()
        // Cheap liveness re-check right when someone is about to look at the panel, per
        // design.md's own suggestion for this safety net (ex-F25).
        appState.supervisor.reconcileNow()
    }

    func closePanel() {
        popover?.performClose(nil)
    }

    private func installKeyMonitor() {
        keyMonitor = NSEvent.addLocalMonitorForEvents(matching: .keyDown) { [weak self] event in
            // Local monitors are always delivered on the main thread; `assumeIsolated` is how
            // the rest of this codebase states that to the compiler. NSEvent isn't Sendable, so
            // the isolated closure returns a Bool instead of the event itself.
            let consumed = MainActor.assumeIsolated { () -> Bool in
                // Scoped to the open panel: a monitor left armed would swallow arrow keys in
                // the config window too.
                guard let self, self.popover?.isShown == true,
                      event.window === self.popover?.contentViewController?.view.window,
                      let model = self.panelModel else { return false }
                // IME candidate navigation and confirmation belong to the field editor.
                if let editor = event.window?.firstResponder as? NSTextView, editor.hasMarkedText() { return false }
                return model.handleKeyDown(event)
            }
            return consumed ? nil : event
        }
    }

    private func removeKeyMonitor() {
        if let keyMonitor {
            NSEvent.removeMonitor(keyMonitor)
            self.keyMonitor = nil
        }
    }

    func popoverDidClose(_ notification: Notification) {
        guard let closed = notification.object as? NSPopover, closed === popover else { return }
        removeKeyMonitor()
        panelModel?.stopTicking()
        panelModel = nil
        popover?.contentViewController = nil
        popover = nil
        statusItem.button?.highlight(false)
    }

    // MARK: - Right click: the app menu

    private func showAppMenu() {
        closePanel()
        let menu = AppMenuBuilder.build(appState: appState, windowController: windowController)
        // Handing the menu to the status item (rather than popping it up directly) keeps the
        // button's highlight in sync; it is removed again so the next click still runs `action`.
        statusItem.menu = menu
        statusItem.button?.performClick(nil)
        statusItem.menu = nil
    }
}
