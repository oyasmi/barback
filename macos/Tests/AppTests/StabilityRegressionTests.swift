import Foundation
import Testing
@testable import BarbackApp

@MainActor
struct ByteSizeFieldClampingTests {
    @Test func clampedBytesHandlesOverflowAndSpecialFloatsWithoutTrapping() {
        let maxExpected = Int64(ByteSizeField.maxRepresentableBytes)
        #expect(ByteSizeField.clampedBytes(Double(Int64.max)) == maxExpected)
        #expect(ByteSizeField.clampedBytes(99_999_999_999_999_999_999.0) == maxExpected)
        #expect(ByteSizeField.clampedBytes(.greatestFiniteMagnitude) == maxExpected)
        #expect(ByteSizeField.clampedBytes(.infinity) == maxExpected)
        #expect(ByteSizeField.clampedBytes(-.infinity) == 0)
        #expect(ByteSizeField.clampedBytes(.nan) == 0)
        #expect(ByteSizeField.clampedBytes(-42) == 0)
        #expect(ByteSizeField.clampedBytes(0) == 0)
        #expect(ByteSizeField.clampedBytes(10 * 1024 * 1024) == 10 * 1024 * 1024)
    }
}

struct TerminationCoordinatorTests {
    @Test func duplicateQuitRequestsDuringPromptOrShutdownAreSuppressed() {
        var coordinator = TerminationCoordinator()
        #expect(coordinator.canStartRelaunch)
        let firstQuit = coordinator.beginQuitRequest()
        #expect(firstQuit)
        #expect(coordinator.phase == .checkingOrPrompting)
        #expect(!coordinator.canStartRelaunch)
        // Re-entrant quit while checking/prompting must not start a second prompt.
        let duplicateDuringPrompt = coordinator.beginQuitRequest()
        #expect(!duplicateDuringPrompt)

        coordinator.beginShutdown()
        #expect(coordinator.phase == .shuttingDown)
        // Second ⌘Q while shutting down must keep waiting instead of bypassing cleanup.
        let duplicateDuringShutdown = coordinator.beginQuitRequest()
        #expect(!duplicateDuringShutdown)
        #expect(!coordinator.canStartRelaunch)
    }

    @Test func cancellingQuitResetsRelaunchAndConfirmationFlags() {
        var coordinator = TerminationCoordinator()
        coordinator.armRelaunch(stoppingProgramsConfirmed: true)
        #expect(coordinator.shouldRelaunchAfterShutdown)
        #expect(!coordinator.needsActiveOneshotConfirmation(hasActiveOneshots: true))

        let started = coordinator.beginQuitRequest()
        #expect(started)
        coordinator.cancelQuit()

        #expect(coordinator.phase == .idle)
        #expect(coordinator.canStartRelaunch)
        #expect(!coordinator.shouldRelaunchAfterShutdown)
        #expect(coordinator.needsActiveOneshotConfirmation(hasActiveOneshots: true))
        #expect(!coordinator.needsActiveOneshotConfirmation(hasActiveOneshots: false))
    }
}
