import Foundation
import Testing
@testable import BarbackCore

struct ShellLexerTests {
    @Test func splitsSimpleWords() throws {
        #expect(try ShellLexer.tokenize("foo bar baz") == ["foo", "bar", "baz"])
    }

    @Test func handlesQuotesAndEscapes() throws {
        #expect(try ShellLexer.tokenize("foo 'bar baz' \"qux quux\"") == ["foo", "bar baz", "qux quux"])
        #expect(try ShellLexer.tokenize(#"a\ b"#) == ["a b"])
    }

    @Test func unterminatedQuoteThrows() {
        #expect(throws: ShellLexerError.unterminatedQuote) {
            try ShellLexer.tokenize("foo 'bar")
        }
    }
}

struct SupervisorImporterTests {
    @Test func parsesBasicProgramSection() {
        let ini = """
        [program:nslocal]
        command=/usr/local/bin/nslocal -c /etc/nslocal.conf
        directory=/Users/oyasmi
        autostart=true
        autorestart=unexpected
        startsecs=5
        startretries=3
        stopsignal=TERM
        stopasgroup=true
        killasgroup=true
        stdout_logfile=/var/log/nslocal.log
        redirect_stderr=true
        """
        let previews = SupervisorImporter.parse(ini)
        #expect(previews.count == 1)
        let p = previews[0].program
        #expect(p.name == "nslocal")
        #expect(p.autostart == false) // always forced off on import
        #expect(p.autorestart == .unexpected)
        #expect(p.stopAsGroup == true)
        #expect(p.logMergeStderr == true)
    }

    @Test func shCPrefixEnablesUseShell() {
        let ini = """
        [program:job]
        command=sh -c 'foo ; bar'
        """
        let previews = SupervisorImporter.parse(ini)
        #expect(previews[0].program.useShell == true)
        #expect(previews[0].program.command == "foo ; bar")
    }

    @Test func unmappedFieldsAreReported() {
        let ini = """
        [program:job]
        command=/bin/true
        user=nobody
        numprocs=2
        """
        let previews = SupervisorImporter.parse(ini)
        let keys = Set(previews[0].unmapped.map(\.key))
        #expect(keys.contains("user"))
        #expect(keys.contains("numprocs"))
    }
}

struct ProgramValidatorTests {
    @Test func validatesCronOnlyForOneshots() {
        var p = Program(name: "job", kind: .oneshot, command: "/usr/bin/true", cronExpression: "bad cron")
        #expect(ProgramValidator.validate(p, existingNames: []).contains(.invalidCronExpression))
        p.cronExpression = "0 9 * * 1-5"
        #expect(ProgramValidator.validate(p, existingNames: []).isEmpty)
        p.cronExpression = nil
        #expect(ProgramValidator.validate(p, existingNames: []).isEmpty)
        p.kind = .service
        p.cronExpression = "unused"
        #expect(ProgramValidator.validate(p, existingNames: []).isEmpty)
    }
    @Test func rejectsInvalidName() {
        let p = Program(name: "bad name!", kind: .service, command: "/bin/true")
        let errors = ProgramValidator.validate(p, existingNames: [])
        #expect(errors.contains(.invalidName))
    }

    @Test func rejectsDuplicateName() {
        let p = Program(name: "dup", kind: .service, command: "/bin/true")
        let errors = ProgramValidator.validate(p, existingNames: ["dup"])
        #expect(errors.contains(.duplicateName))
    }

    @Test func rejectsEmptyCommand() {
        let p = Program(name: "ok", kind: .service, command: "   ")
        let errors = ProgramValidator.validate(p, existingNames: [])
        #expect(errors.contains(.emptyCommand))
    }

    // ex-F33: a log path pointing at something that can never be opened as a file must be
    // caught before save, not surface as an opaque "启动失败" once the service tries to run.
    @Test func rejectsLogPathThatIsADirectory() {
        var p = Program(name: "ok", kind: .service, command: "/bin/true")
        p.logPath = NSTemporaryDirectory() // exists, and is a directory
        let errors = ProgramValidator.validate(p, existingNames: [])
        #expect(errors.contains { if case .invalidLogPath = $0 { return true }; return false })
    }

    @Test func acceptsLogPathWhoseParentDoesNotExistYet() {
        // `LogManager.openServiceLogs` creates the parent lazily — validation must not
        // require the user to have created it by hand first.
        var p = Program(name: "ok", kind: .service, command: "/bin/true")
        p.logPath = "/tmp/barback-test-\(UUID().uuidString)/does/not/exist/yet.log"
        let errors = ProgramValidator.validate(p, existingNames: [])
        #expect(!errors.contains { if case .invalidLogPath = $0 { return true }; return false })
    }

    // ex-F40: a storm window/threshold of 0 makes protection either fire on the very first
    // exit or never fire at all — both are footguns a plain `IntField` can reach.
    @Test func rejectsZeroStormWindowAndThreshold() {
        var p = Program(name: "ok", kind: .service, command: "/bin/true")
        p.stormWindowSec = 0
        p.stormMaxRestarts = 0
        let errors = ProgramValidator.validate(p, existingNames: [])
        #expect(errors.contains(.invalidNumber("stormWindowSec")))
        #expect(errors.contains(.invalidNumber("stormMaxRestarts")))
    }

    private func errors(_ mutate: (inout Program) -> Void) -> [ProgramValidationError] {
        var program = Program(name: "ok", kind: .service, command: "/bin/true")
        mutate(&program)
        return ProgramValidator.validate(program, existingNames: [])
    }

    @Test func rejectsOutOfRangeNumbers() {
        #expect(errors { $0.startSeconds = -1 }.contains(.invalidNumber("startSeconds")))
        #expect(errors { $0.startRetries = -1 }.contains(.invalidNumber("startRetries")))
        #expect(errors { $0.backoffBase = 0 }.contains(.invalidNumber("backoffBase")))
        #expect(errors { $0.backoffBase = 2; $0.backoffMax = 1 }.contains(.invalidNumber("backoffMax")))
        #expect(errors { $0.stopWaitSeconds = -1 }.contains(.invalidNumber("stopWaitSeconds")))
        #expect(errors { $0.timeoutSeconds = -1 }.contains(.invalidNumber("timeoutSeconds")))
        #expect(errors { $0.historyLimit = 0 }.contains(.invalidNumber("historyLimit")))
        #expect(errors { $0.logMaxBytes = -1 }.contains(.invalidNumber("logMaxBytes")))
        #expect(errors { $0.logBackups = -1 }.contains(.invalidNumber("logBackups")))
    }

    @Test func rejectsARelativeLogPathAndAParentThatIsAFile() throws {
        #expect(errors { $0.logPath = "relative.log" }.contains { if case .invalidLogPath = $0 { return true }; return false })
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let parent = dir.appendingPathComponent("not-a-directory")
        try Data("x".utf8).write(to: parent)
        let logPath = parent.appendingPathComponent("out.log").path
        #expect(errors { $0.logPath = logPath }.contains { if case .invalidLogPath = $0 { return true }; return false })
        #expect(errors { $0.logMergeStderr = true; $0.logStderrPath = NSTemporaryDirectory() }.allSatisfy { if case .invalidLogPath = $0 { return false }; return true })
        #expect(errors { $0.logMergeStderr = false; $0.logStderrPath = NSTemporaryDirectory() }.contains { if case .invalidLogPath = $0 { return true }; return false })
    }

    @Test func shellCommandsSkipTheExecutableCheck() {
        let missing = errors { $0.command = "no-such-barback-binary"; $0.useShell = true }
        #expect(!missing.contains { if case .executableNotFound = $0 { return true }; return false })
        let direct = errors { $0.command = "no-such-barback-binary" }
        #expect(direct.contains { if case .executableNotFound = $0 { return true }; return false })
    }

    @Test func executableLookupUsesTheSuppliedPath() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString, isDirectory: true)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        let tool = dir.appendingPathComponent("mytool")
        FileManager.default.createFile(atPath: tool.path, contents: Data())
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: tool.path)
        let found = ProgramValidator.validate(Program(name: "ok", kind: .service, command: "mytool"), existingNames: [], pathEnv: dir.path)
        #expect(!found.contains { if case .executableNotFound = $0 { return true }; return false })
        let missed = ProgramValidator.validate(Program(name: "ok", kind: .service, command: "mytool"), existingNames: [], pathEnv: "/no/such/barback/path")
        #expect(missed.contains { if case .executableNotFound = $0 { return true }; return false })
    }
}

struct ShellLexerEdgeTests {
    @Test func emptyInputAndWhitespaceProduceNoTokens() throws {
        #expect(try ShellLexer.tokenize("") == [])
        #expect(try ShellLexer.tokenize(" \t\n") == [])
    }

    @Test func trailingBackslashAndUnterminatedDoubleQuoteThrow() {
        #expect(throws: ShellLexerError.trailingBackslash) { try ShellLexer.tokenize(#"foo\"#) }
        #expect(throws: ShellLexerError.unterminatedQuote) { try ShellLexer.tokenize("\"abc") }
    }

    @Test func quotesEscapesAndAdjacentWords() throws {
        #expect(try ShellLexer.tokenize(#""a\"b\\c\$d\`e""#) == ["a\"b\\c$d`e"])
        #expect(try ShellLexer.tokenize(#""a\nb""#) == ["a\\nb"])
        #expect(try ShellLexer.tokenize("'a b\\$\"'") == ["a b\\$\""])
        #expect(try ShellLexer.tokenize("''") == [""])
        #expect(try ShellLexer.tokenize("a''b") == ["ab"])
        #expect(try ShellLexer.tokenize("'a b'c") == ["a bc"])
        #expect(try ShellLexer.tokenize("a\nb") == ["a", "b"])
    }
}

struct SupervisorImporterEdgeTests {
    @Test func commentsContinuationsAndNonProgramSections() {
        let ini = """
        ; comment
        # comment
        [group:ignored]
        programs=job
        [program:job]
        command=/bin/echo
          hello
        autostart=true
        """
        let preview = SupervisorImporter.parse(ini)
        #expect(preview.count == 1)
        #expect(preview[0].program.command == "/bin/echo\nhello")
        #expect(preview[0].program.autostart == false)
        #expect(preview[0].program.startSeconds == 1)
        #expect(preview[0].program.stopAsGroup == true)
    }

    @Test func logTargetsByteSizesAndExplicitStopFlagsKeepSupervisorMeaning() {
        let ini = """
        [program:logs]
        command=/bin/sh -c "echo hi"
        autorestart=FALSE
        stdout_logfile=NONE
        stderr_logfile=/var/log/err.log
        redirect_stderr=true
        stdout_logfile_maxbytes=5MB
        stopasgroup=false
        killasgroup=false
        environment=FOO="bar baz",BAZ=qux
        [program:auto]
        command=/bin/true
        stdout_logfile=auto
        stderr_logfile=NONE
        stdout_logfile_maxbytes=9223372036854775807GB
        """
        let logs = SupervisorImporter.parse(ini)[0].program
        #expect(logs.useShell == true)
        #expect(logs.command == "echo hi")
        #expect(logs.autorestart == .never)
        #expect(logs.logPath == "/dev/null")
        #expect(logs.logMergeStderr == true)
        #expect(logs.logStderrPath == nil)
        #expect(logs.logMaxBytes == 5 * 1024 * 1024)
        #expect(logs.stopAsGroup == false)
        #expect(logs.killAsGroup == false)
        #expect(logs.environment["FOO"]?.value == "bar baz")
        #expect(logs.environment["BAZ"]?.value == "qux")
        let auto = SupervisorImporter.parse(ini)[1].program
        #expect(auto.logPath == nil)
        #expect(auto.logStderrPath == "/dev/null")
        #expect(auto.logMaxBytes == 10_485_760)
    }

    @Test func namesAreSanitizedToTheProgramPattern() {
        #expect(SupervisorImporter.parse("[program:My App!]\ncommand=/bin/true")[0].program.name == "MyApp")
        #expect(SupervisorImporter.parse("[program:服务]\ncommand=/bin/true")[0].program.name == "imported")
        let long = String(repeating: "a", count: 70)
        #expect(SupervisorImporter.parse("[program:\(long)]\ncommand=/bin/true")[0].program.name.count == 64)
    }
}

struct EnvironmentSnapshotTests {
    @Test func parsesDoubleAndSingleQuotedExports() {
        let output = """
        export PATH='/opt/homebrew/bin:/usr/bin'
        export MSG='it'\\''s ok'
        declare -x DOUBLE="a\\"b\\\\c"
        export SHLVL="2"
        """
        let env = EnvironmentSnapshot.parseExportOutput(output)
        #expect(env["PATH"] == "/opt/homebrew/bin:/usr/bin")
        #expect(env["MSG"] == "it's ok")
        #expect(env["DOUBLE"] == "a\"b\\c")
        #expect(env["SHLVL"] == nil)
    }
}

struct PathUtilTests {
    @Test func resolveExecutableUsesExplicitDirectoryAndDefaultsNilToHome() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let script = dir.appendingPathComponent("run.sh")
        try "#!/bin/sh\nexit 0\n".write(to: script, atomically: true, encoding: .utf8)
        try FileManager.default.setAttributes([.posixPermissions: 0o755], ofItemAtPath: script.path)

        #expect(PathUtil.resolveExecutable("./run.sh", directory: dir.path) == dir.path + "/./run.sh")
        // With `directory == nil`, relative paths resolve against `~`, not the process cwd.
        let missing = "./barback-nonexistent-\(UUID().uuidString)"
        #expect(PathUtil.resolveExecutable(missing, directory: nil) == nil)
    }
}
