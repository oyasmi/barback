import Foundation
import Testing
@testable import BarbackCore

struct LogManagerRotationTests {
    private func scratch() throws -> URL {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("barback-rotate-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return dir
    }

    @Test func belowTheThresholdAndAZeroLimitLeaveTheFileAlone() throws {
        let path = try scratch().appendingPathComponent("svc.log").path
        try Data("abc".utf8).write(to: URL(fileURLWithPath: path))
        #expect(try LogManager.rotateIfNeeded(path: path, maxBytes: 100, backups: 2) == false)
        #expect(try LogManager.rotateIfNeeded(path: path, maxBytes: 0, backups: 2) == false)
        #expect(try String(contentsOfFile: path) == "abc")
        #expect(!FileManager.default.fileExists(atPath: path + ".1"))
    }

    @Test func aMissingFileIsNotAnError() throws {
        let path = try scratch().appendingPathComponent("missing.log").path
        #expect(try LogManager.rotateIfNeeded(path: path, maxBytes: 1, backups: 1) == false)
    }

    @Test func forceRotatesANonEmptyFileAndSkipsAnEmptyOne() throws {
        let dir = try scratch()
        let empty = dir.appendingPathComponent("empty.log").path
        FileManager.default.createFile(atPath: empty, contents: nil)
        #expect(try LogManager.rotateIfNeeded(path: empty, maxBytes: 1000, backups: 1, force: true) == false)

        let path = dir.appendingPathComponent("svc.log").path
        try Data("BEFORE".utf8).write(to: URL(fileURLWithPath: path))
        #expect(try LogManager.rotateIfNeeded(path: path, maxBytes: 1000, backups: 1, force: true) == true)
        #expect(try String(contentsOfFile: path + ".1") == "BEFORE")
        #expect(try String(contentsOfFile: path).contains("rotated"))
    }

    @Test func sizeRotationShiftsTheBackupChainAndDropsTheOldest() throws {
        let dir = try scratch()
        let path = dir.appendingPathComponent("svc.log").path
        try Data("LIVE".utf8).write(to: URL(fileURLWithPath: path))
        try Data("ONE".utf8).write(to: URL(fileURLWithPath: path + ".1"))
        try Data("TWO".utf8).write(to: URL(fileURLWithPath: path + ".2"))
        #expect(try LogManager.rotateIfNeeded(path: path, maxBytes: 1, backups: 2) == true)
        #expect(try String(contentsOfFile: path + ".2") == "ONE")
        #expect(try String(contentsOfFile: path + ".1") == "LIVE")
        #expect(try String(contentsOfFile: path).contains("rotated"))
        #expect(try String(contentsOfFile: path).contains("TWO") == false)
        #expect(try String(contentsOfFile: path + ".1").contains("TWO") == false)
    }

    @Test func zeroBackupsTruncatesWithoutWritingACopy() throws {
        let path = try scratch().appendingPathComponent("svc.log").path
        try Data("LIVE".utf8).write(to: URL(fileURLWithPath: path))
        #expect(try LogManager.rotateIfNeeded(path: path, maxBytes: 1, backups: 0) == true)
        #expect(!FileManager.default.fileExists(atPath: path + ".1"))
        #expect(try String(contentsOfFile: path).contains("rotated"))
        #expect(try String(contentsOfFile: path).contains("LIVE") == false)
    }

    @Test func aFailedBackupLeavesTheOriginalBytesInPlace() throws {
        let path = try scratch().appendingPathComponent("svc.log").path
        try Data("OLDDATA".utf8).write(to: URL(fileURLWithPath: path))
        try FileManager.default.createDirectory(atPath: path + ".1", withIntermediateDirectories: true)
        #expect(throws: LogManagerError.self) {
            try LogManager.rotateIfNeeded(path: path, maxBytes: 1, backups: 1)
        }
        #expect(try String(contentsOfFile: path) == "OLDDATA")
    }

    @Test func anAlreadyOpenAppendFdKeepsWritingTheSameInodeAfterTruncate() throws {
        let path = try scratch().appendingPathComponent("svc.log").path
        try Data("BEFORE\n".utf8).write(to: URL(fileURLWithPath: path))
        let fd = open(path, O_WRONLY | O_APPEND)
        #expect(fd >= 0)
        defer { close(fd) }
        #expect(try LogManager.rotateIfNeeded(path: path, maxBytes: 1, backups: 1) == true)
        let extra = "AFTER\n"
        let wrote = extra.withCString { write(fd, $0, strlen($0)) }
        #expect(wrote == extra.utf8.count)
        let live = try String(contentsOfFile: path)
        #expect(live.contains("rotated"))
        #expect(live.contains("AFTER"))
        #expect(!live.contains("BEFORE"))
        #expect(try String(contentsOfFile: path + ".1") == "BEFORE\n")
    }

    @Test func rotateByRenameMovesExistingFileWithoutCopying() throws {
        let path = try scratch().appendingPathComponent("svc.log").path
        try Data("RESTARTED".utf8).write(to: URL(fileURLWithPath: path))
        #expect(try LogManager.rotateByRename(path: path, backups: 2) == true)
        #expect(!FileManager.default.fileExists(atPath: path))
        #expect(try String(contentsOfFile: path + ".1") == "RESTARTED")
    }
}
