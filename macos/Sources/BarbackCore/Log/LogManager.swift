import Foundation
#if canImport(Darwin)
import Darwin
#endif

public struct LogFDs {
    public let outFD: Int32
    public let errFD: Int32
    public let outPath: String
    public let errPath: String
}

public enum LogManagerError: Error, LocalizedError {
    case openFailed(String)
    case rotationFailed(String)
    public var errorDescription: String? {
        switch self {
        case .openFailed(let p): return String(localized: "无法打开日志文件：\(p)")
        case .rotationFailed(let detail): return String(localized: "日志轮转失败：\(detail)")
        }
    }
}

/// Opens fds for child stdout/stderr and rotates service logs by copytruncate
/// (design.md §4, D-6/D-7). Barback never reads the data stream — it only opens the fd
/// and hands it to `posix_spawn`, so log throughput costs ~0 CPU in the parent.
public enum LogManager {
    /// Where a service's stdout/stderr land, shared between `openServiceLogs` and the
    /// rotation call sites in `Supervisor` so both agree on the same paths without a running
    /// process (design.md §4).
    /// Explicit paths are expanded here — and only here plus `ProgramLogPath.resolve`, the
    /// two other places a `logPath`/`logStderrPath` string turns into an actual filesystem
    /// path — so a form value like `~/logs/app.log` means the same thing everywhere instead
    /// of `open()` seeing a literal `~` and failing (ex-F33).
    public static func serviceLogPaths(name: String, logsDir: String, mergeStderr: Bool, explicitOutPath: String?, explicitErrPath: String?) -> (out: String, err: String) {
        let dir = (logsDir as NSString).appendingPathComponent("programs")
        let outPath = explicitOutPath.map(PathUtil.expandTilde) ?? (dir as NSString).appendingPathComponent("\(name).out.log")
        let errPath = mergeStderr ? outPath : (explicitErrPath.map(PathUtil.expandTilde) ?? (dir as NSString).appendingPathComponent("\(name).err.log"))
        return (outPath, errPath)
    }

    public static func openServiceLogs(name: String, logsDir: String, mergeStderr: Bool, explicitOutPath: String?, explicitErrPath: String?) throws -> LogFDs {
        let paths = serviceLogPaths(name: name, logsDir: logsDir, mergeStderr: mergeStderr, explicitOutPath: explicitOutPath, explicitErrPath: explicitErrPath)
        let outPath = paths.out
        let errPath = paths.err
        // Creates the parent of whatever path is actually in play — the default
        // `programs/` dir when no explicit path was given, or an explicit path's own parent
        // otherwise, which used to only ever exist if the user had created it by hand first
        // (ex-F33).
        try FileManager.default.createDirectory(atPath: (outPath as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
        if errPath != outPath {
            try FileManager.default.createDirectory(atPath: (errPath as NSString).deletingLastPathComponent, withIntermediateDirectories: true)
        }

        // design.md §8.1 promises 0600 on files under Barback's own data directories — a
        // managed process's stdout/stderr can carry secrets logged by mistake, and 0644 left
        // every other local account able to read it (R-UX "默认日志权限与文档一致").
        let outFD = open(outPath, O_WRONLY | O_CREAT | O_APPEND | O_CLOEXEC, 0o600)
        guard outFD >= 0 else { throw LogManagerError.openFailed(outPath) }

        let errFD: Int32
        if mergeStderr {
            // Reuse the O_CLOEXEC descriptor directly; posix_spawn dup2s it onto both fd 1
            // and fd 2, and `closeFDs` skips closing twice when `errFD == outFD`.
            errFD = outFD
        } else {
            errFD = open(errPath, O_WRONLY | O_CREAT | O_APPEND | O_CLOEXEC, 0o600)
        }
        guard errFD >= 0 else { close(outFD); throw LogManagerError.openFailed(errPath) }

        writeSeparatorLine(fd: outFD, name: name)
        return LogFDs(outFD: outFD, errFD: errFD, outPath: outPath, errPath: errPath)
    }

    public static func openRunLog(name: String, runId: Int64, logsDir: String) throws -> LogFDs {
        let dir = (logsDir as NSString).appendingPathComponent("runs")
        try FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        let path = (dir as NSString).appendingPathComponent("\(name)-\(runId).log")
        let fd = open(path, O_WRONLY | O_CREAT | O_APPEND | O_CLOEXEC, 0o600)
        guard fd >= 0 else { throw LogManagerError.openFailed(path) }
        writeSeparatorLine(fd: fd, name: name)
        return LogFDs(outFD: fd, errFD: fd, outPath: path, errPath: path)
    }

    /// Follows a program's default log files when it is renamed.
    ///
    /// The default path is derived from the program's name, so a rename used to orphan
    /// `programs/<old>.out.log` (plus its rotated backups) and point 「查看日志」 at a brand
    /// new empty file — from the user's side, the history simply vanished. `rename(2)` keeps
    /// the inode, so a service that is running right now keeps writing through its open fd
    /// and its output lands in the new file without interruption.
    ///
    /// Only default paths move: an explicit `logPath` is the user's own choice of location
    /// and has nothing to do with the name.
    public static func renameServiceLogs(oldName: String, newName: String, logsDir: String) {
        guard oldName != newName else { return }
        let dir = (logsDir as NSString).appendingPathComponent("programs")
        let fm = FileManager.default
        for found in defaultLogEntries(name: oldName, dir: dir) {
            let src = (dir as NSString).appendingPathComponent(found.entry)
            let dst = (dir as NSString).appendingPathComponent("\(newName).\(found.suffix)\(found.rotation)")
            try? fm.removeItem(atPath: dst)
            try? fm.moveItem(atPath: src, toPath: dst)
        }
    }

    /// Removes a program's default log files and their rotated backups — used when the
    /// program itself is deleted, so its logs don't linger and get appended to by a
    /// same-named program created later.
    public static func removeServiceLogs(name: String, logsDir: String) {
        let dir = (logsDir as NSString).appendingPathComponent("programs")
        for found in defaultLogEntries(name: name, dir: dir) {
            try? FileManager.default.removeItem(atPath: (dir as NSString).appendingPathComponent(found.entry))
        }
    }

    struct FoundLog {
        let entry: String
        /// `out.log` or `err.log` — the part after the program name.
        let suffix: String
        /// `""` for the live file, `.1`/`.2`/… for a rotated backup.
        let rotation: String
    }

    /// A program's default log files in `dir`: the `.out.log` / `.err.log` themselves plus any
    /// `.N` rotation of them. Enumerating the directory rather than counting up to
    /// `logBackups` means a file left behind by an older, larger backup setting still gets
    /// picked up.
    ///
    /// Only the exact base name or `base + "." + <positive integer>` counts as this program's
    /// — a plain `entry.hasPrefix(base + ".")` used to also match e.g. program `api`'s
    /// `api.out.log` against program `api.out.log.worker`'s own live file, so renaming or
    /// deleting `api` would rename/delete a completely different program's log out from under
    /// it (R03).
    private static func defaultLogEntries(name: String, dir: String) -> [FoundLog] {
        guard let entries = try? FileManager.default.contentsOfDirectory(atPath: dir) else { return [] }
        var result: [FoundLog] = []
        for suffix in ["out.log", "err.log"] {
            let base = "\(name).\(suffix)"
            for entry in entries {
                if entry == base {
                    result.append(FoundLog(entry: entry, suffix: suffix, rotation: ""))
                } else if entry.hasPrefix(base + "."), let n = Int(entry.dropFirst(base.count + 1)), n > 0 {
                    result.append(FoundLog(entry: entry, suffix: suffix, rotation: ".\(n)"))
                }
            }
        }
        return result
    }

    public static func closeFDs(_ fds: LogFDs) {
        close(fds.outFD)
        if fds.errFD != fds.outFD { close(fds.errFD) }
    }

    private static func writeSeparatorLine(fd: Int32, name: String, pid: Int32? = nil) {
        let timestamp = Date().formatted(.iso8601)
        var line = "\n----- \(timestamp) start \(name)"
        if let pid { line += " pid=\(pid)" }
        line += " -----\n"
        line.withCString { cstr in
            _ = write(fd, cstr, strlen(cstr))
        }
    }

    /// Rename-based rotation for `.onRestart` before a new process opens the log file:
    /// avoids copying multi-megabyte logs when no live fd needs to stay attached to the inode.
    public static func rotateByRename(path: String, backups: Int) throws -> Bool {
        var st = stat()
        guard Darwin.fstatat(AT_FDCWD, path, &st, 0) == 0, st.st_size > 0 else { return false }
        let fm = FileManager.default
        if backups > 0 {
            var isDir: ObjCBool = false
            let firstBackup = "\(path).1"
            if fm.fileExists(atPath: firstBackup, isDirectory: &isDir), isDir.boolValue {
                throw LogManagerError.rotationFailed(String(localized: "备份 \(path).1 失败：\(String(cString: strerror(EISDIR)))"))
            }
            shiftBackups(path: path, backups: backups, fm: fm)
            do {
                try fm.moveItem(atPath: path, toPath: firstBackup)
            } catch {
                throw LogManagerError.rotationFailed(String(localized: "备份 \(path).1 失败：\(error.localizedDescription)"))
            }
        } else {
            do {
                try fm.removeItem(atPath: path)
            } catch {
                throw LogManagerError.rotationFailed(String(localized: "截断 \(path) 失败：errno=\(errno)"))
            }
        }
        return true
    }

    private static func shiftBackups(path: String, backups: Int, fm: FileManager) {
        guard backups > 0 else { return }
        let oldest = "\(path).\(backups)"
        var isDir: ObjCBool = false
        if fm.fileExists(atPath: oldest, isDirectory: &isDir), !isDir.boolValue {
            try? fm.removeItem(atPath: oldest)
        }
        var n = backups - 1
        while n >= 1 {
            let src = "\(path).\(n)"
            let dst = "\(path).\(n + 1)"
            if fm.fileExists(atPath: src) {
                if fm.fileExists(atPath: dst, isDirectory: &isDir), !isDir.boolValue {
                    try? fm.removeItem(atPath: dst)
                }
                try? fm.moveItem(atPath: src, toPath: dst)
            }
            n -= 1
        }
    }

    /// Copy-then-truncate rotation (design.md D-7): only way to keep the child's fd valid
    /// since it holds the file open via O_APPEND on the original inode.
    /// `force` rotates regardless of size — used when a live file must be rotated on demand.
    public static func rotateIfNeeded(path: String, maxBytes: Int64, backups: Int, force: Bool = false) throws -> Bool {
        guard force || maxBytes > 0 else { return false }
        var st = stat()
        guard Darwin.fstatat(AT_FDCWD, path, &st, 0) == 0 else { return false }
        let size = Int64(st.st_size)
        guard force ? size > 0 : size >= maxBytes else { return false }

        let fm = FileManager.default
        if backups > 0 {
            let firstBackup = "\(path).1"
            var isDir: ObjCBool = false
            if fm.fileExists(atPath: firstBackup, isDirectory: &isDir), isDir.boolValue {
                throw LogManagerError.rotationFailed(String(localized: "备份 \(path).1 失败：\(String(cString: strerror(EISDIR)))"))
            }
            // Copy to a temporary staging file before shifting existing backups so a failed
            // copy (ENOSPC / permissions) never deletes `.N` or corrupts the backup chain.
            let staging = "\(path).rotating-\(UUID().uuidString)"
            do {
                try fm.copyItem(atPath: path, toPath: staging)
                chmod(staging, 0o600)
            } catch {
                try? fm.removeItem(atPath: staging)
                throw LogManagerError.rotationFailed(String(localized: "备份 \(path).1 失败：\(error.localizedDescription)"))
            }
            shiftBackups(path: path, backups: backups, fm: fm)
            do {
                try fm.moveItem(atPath: staging, toPath: firstBackup)
            } catch {
                try? fm.removeItem(atPath: staging)
                throw LogManagerError.rotationFailed(String(localized: "备份 \(path).1 失败：\(error.localizedDescription)"))
            }
        }

        let fd = open(path, O_WRONLY | O_APPEND | O_CLOEXEC)
        guard fd >= 0 else { throw LogManagerError.rotationFailed(String(localized: "无法打开 \(path) 进行截断")) }
        defer { close(fd) }
        // Checking the return value matters here for the same reason as the copy above: an
        // unchecked `ftruncate` used to report `rotated: true` (and log a plain `.logRotated`
        // info event) even on failure, hiding the fact that the live file never actually
        // shrank (R02).
        guard ftruncate(fd, 0) == 0 else {
            throw LogManagerError.rotationFailed(String(localized: "截断 \(path) 失败：errno=\(errno)"))
        }
        let marker = "----- rotated \(Date().formatted(.iso8601)) -----\n"
        marker.withCString { cstr in _ = write(fd, cstr, strlen(cstr)) }
        return true
    }
}
