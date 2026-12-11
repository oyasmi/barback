import Foundation
import Testing
@testable import BarbackCore

struct StoreCorruptionTests {
    private func scratch() throws -> (db: String, backups: String) {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("barback-corrupt-\(UUID().uuidString)", isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        return (dir.appendingPathComponent("test.db").path, dir.appendingPathComponent("backups").path)
    }

    private func corrupt(_ db: String) throws {
        let fm = FileManager.default
        for suffix in ["-wal", "-shm"] {
            try? fm.removeItem(atPath: db + suffix)
        }
        try Data("not a database".utf8).write(to: URL(fileURLWithPath: db))
    }

    @Test func corruptionRestoresConfigurationDropsHistoryAndQuarantinesTheFile() throws {
        let paths = try scratch()
        func seed() throws {
            let store = try Store(dbPath: paths.db, backupsDir: paths.backups)
            var program = Program(name: "kept", kind: .service, command: "/bin/true")
            program.id = try store.insertProgram(program)
            _ = try store.insertRun(RunRecord(programId: program.id, trigger: .manual))
            let saved = try #require(try store.fetchProgram(id: program.id))
            #expect(saved.runTotal == 1)
            try store.writeConfigBackup(JSONEncoder().encode([saved]))
        }
        try seed()
        try corrupt(paths.db)
        let recovered = try Store(dbPath: paths.db, backupsDir: paths.backups)
        #expect(recovered.restoredProgramCount == 1)
        let programs = try recovered.fetchAllPrograms()
        #expect(programs.map(\.name) == ["kept"])
        #expect(programs[0].runTotal == 0)
        #expect(programs[0].id != 0)
        #expect(try recovered.fetchHistory(programId: nil, outcome: nil).runs.isEmpty)
        let parent = (paths.db as NSString).deletingLastPathComponent
        let quarantined = try FileManager.default.contentsOfDirectory(atPath: parent).filter { $0.hasPrefix("test.db.corrupt-") }
        #expect(quarantined.count == 1)
        let original = try Data(contentsOf: URL(fileURLWithPath: (parent as NSString).appendingPathComponent(quarantined[0])))
        #expect(original == Data("not a database".utf8))
    }

    @Test func anUndecodableNewestBackupFallsThroughToAnOlderOne() throws {
        let paths = try scratch()
        _ = try Store(dbPath: paths.db, backupsDir: paths.backups)
        let backupDir = URL(fileURLWithPath: paths.backups, isDirectory: true)
        let fm = FileManager.default
        // Remove the empty snapshot written by the initial schema migration.
        for backup in try fm.contentsOfDirectory(at: backupDir, includingPropertiesForKeys: nil) {
            try fm.removeItem(at: backup)
        }
        let older = try JSONEncoder().encode([Program(name: "older", kind: .service, command: "/bin/true")])
        try Data("not-json".utf8).write(to: backupDir.appendingPathComponent("config-200.json"))
        try older.write(to: backupDir.appendingPathComponent("config-100.json"))
        try corrupt(paths.db)
        let recovered = try Store(dbPath: paths.db, backupsDir: paths.backups)
        #expect(recovered.restoredProgramCount == 1)
        #expect(try recovered.fetchAllPrograms().map(\.name) == ["older"])
    }

    @Test func corruptionWithNoDecodableBackupOpensAnEmptyStore() throws {
        let paths = try scratch()
        _ = try Store(dbPath: paths.db, backupsDir: paths.backups)
        try corrupt(paths.db)
        let recovered = try Store(dbPath: paths.db, backupsDir: paths.backups)
        #expect(recovered.restoredProgramCount == 0)
        #expect(try recovered.fetchAllPrograms().isEmpty)
        let id = try recovered.insertProgram(Program(name: "fresh", kind: .oneshot, command: "/bin/true"))
        #expect(try recovered.fetchProgram(id: id)?.name == "fresh")
    }

    @Test func configBackupRetentionKeepsTheNewestSnapshots() throws {
        let paths = try scratch()
        let store = try Store(dbPath: paths.db, backupsDir: paths.backups)
        for index in 0..<12 {
            let name = String(format: "config-%04d.json", index)
            try Data("[]".utf8).write(to: URL(fileURLWithPath: (paths.backups as NSString).appendingPathComponent(name)))
        }
        try store.writeConfigBackup(Data("[]".utf8), keep: 10)
        let left = try FileManager.default.contentsOfDirectory(atPath: paths.backups).filter { $0.hasPrefix("config-") }
        #expect(left.count == 10)
        #expect(!left.contains("config-0000.json"))
        #expect(!left.contains("config-0001.json"))
        #expect(!left.contains("config-0002.json"))
        #expect(left.contains("config-0011.json"))
    }
}
