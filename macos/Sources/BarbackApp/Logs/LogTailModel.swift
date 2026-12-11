import Foundation
import Combine
import BarbackCore
#if canImport(Darwin)
import Darwin
#endif

/// Loads the tail of a log file and follows appends via `DispatchSource.makeFileSystemObjectSource`
/// (design.md §4: only the last ~2 MB / 5000 lines are ever held in memory).
/// All filesystem I/O, kqueue watches, and `LogLineAssembler` decoding run on a dedicated
/// serial `.utility` queue so chatty logs never stall the main thread.
@MainActor
final class LogTailModel: ObservableObject {
    private let path: String
    /// Bumped whenever the displayed text changes; views compare it with what they last drew.
    @Published private(set) var revision = 0
    @Published var sizeDescription: String = ""
    @Published private(set) var fileAvailable = false
    @Published var failure: String?
    private(set) var isTailTruncated = false

    /// Completed lines, already cleaned for display (`LogLineAssembler`).
    private var lines: [String] = []
    private var linesUTF8Bytes = 0
    private var committedUTF16Length = 0
    /// The unfinished last line, shown after committed lines until its newline arrives.
    private var partial = ""

    private struct Edit {
        let revision: Int
        /// UTF-16 offset where this edit begins (`nil` = full redraw required).
        let from: Int?
        /// Newly committed lines text (`line\n...`) appended at `from` by this edit.
        let appendedCommitted: String
    }

    private var edits: [Edit] = []
    private var filterCache: (revision: Int, query: String, text: String, count: Int)?
    private let reader: FileReader

    nonisolated static let maxBytes: Int64 = 2 * 1024 * 1024
    nonisolated static let maxLines = 5000
    /// Old lines are dropped in batches of this many, so the text view rebuilds once per batch
    /// instead of on every line once the limit is reached — everything else is an append.
    static let trimBatch = 500
    private static let editHistory = 16

    init(path: String) {
        self.path = path
        self.reader = FileReader(path: path)
    }

    deinit {
        reader.stopAsync()
    }

    func start() {
        resumeFollowing()
    }

    /// One-shot tail load for completed historical runs — opens no kqueue descriptors.
    func loadOnce() {
        reader.stopSync()
        let update = reader.loadOnceSync()
        apply(update)
    }

    func stop() {
        reader.stopSync()
    }

    /// Stops watching and drains any final bytes written inside the 100ms fs-event throttle
    /// window so short-lived runs never lose their trailing output when `isLive` flips false.
    func finishFollowing() {
        if let update = reader.stopAndFlushSync() {
            apply(update)
        }
    }

    func resumeFollowing() {
        let update = reader.startAndLoadSync { [weak self] update in
            DispatchQueue.main.async {
                MainActor.assumeIsolated {
                    self?.apply(update)
                }
            }
        }
        apply(update)
    }

    func pauseFollowing() {
        stop()
    }

    /// Truncates the file on disk. Irreversible — callers confirm with the user first.
    func clearFile() {
        switch reader.clearFileSync() {
        case .success(let update):
            apply(update)
        case .failure(let error):
            failure = error.localizedDescription
        }
    }

    var fileName: String { (path as NSString).lastPathComponent }

    var loadedRangeDescription: String {
        let count = lines.count + (partial.isEmpty || !fileAvailable ? 0 : 1)
        return isTailTruncated
            ? String(localized: "仅显示末尾 \(count) 行，较早内容请外部打开")
            : String(localized: "已加载 \(count) 行")
    }

    func matchingLineCount(_ query: String) -> Int {
        guard fileAvailable else { return 0 }
        return lines.filter { $0.localizedCaseInsensitiveContains(query) }.count
            + (!partial.isEmpty && partial.localizedCaseInsensitiveContains(query) ? 1 : 0)
    }

    func filteredResult(matching query: String) -> (text: String, count: Int) {
        guard !query.isEmpty else {
            return (text, lines.count + (partial.isEmpty || !fileAvailable ? 0 : 1))
        }
        guard fileAvailable else { return ("", 0) }
        if let cached = filterCache, cached.revision == revision, cached.query == query {
            return (cached.text, cached.count)
        }
        var matches: [String] = []
        for line in lines where line.localizedCaseInsensitiveContains(query) {
            matches.append(line)
        }
        if !partial.isEmpty && partial.localizedCaseInsensitiveContains(query) {
            matches.append(partial)
        }
        let joined = matches.joined(separator: "\n")
        filterCache = (revision, query, joined, matches.count)
        return (joined, matches.count)
    }

    /// The whole display text.
    var text: String {
        if lines.isEmpty { return partial }
        var result = lines.joined(separator: "\n")
        result.append("\n")
        result.append(partial)
        return result
    }

    /// Incremental UTF-16 edit payload since `applied` revision, or `nil` when the view
    /// should redraw the full text (reload, trim, or a revision older than our history).
    func incrementalEdit(since applied: Int) -> (from: Int, text: String)? {
        guard applied < revision, let oldest = edits.first, oldest.revision <= applied + 1 else { return nil }
        var start = Int.max
        var delta = ""
        for edit in edits where edit.revision > applied {
            guard let from = edit.from else { return nil }
            start = min(start, from)
            delta += edit.appendedCommitted
        }
        guard start != Int.max else { return nil }
        delta += partial
        return (start, delta)
    }

    func displayText(matching query: String) -> String {
        filteredResult(matching: query).text
    }

    private func apply(_ update: FileReader.Update) {
        switch update {
        case .replace(let newLines, let newPartial, let available, let truncated, let size):
            fileAvailable = available
            isTailTruncated = truncated
            sizeDescription = size
            replaceAll(lines: newLines, partial: newPartial)
        case .append(let newLines, let newPartial, let size):
            fileAvailable = true
            sizeDescription = size
            append(lines: newLines, partial: newPartial)
        }
    }

    private func replaceAll(lines newLines: [String], partial newPartial: String) {
        lines = newLines
        linesUTF8Bytes = newLines.reduce(0) { $0 + $1.utf8.count + 1 }
        committedUTF16Length = newLines.reduce(0) { $0 + ($1 as NSString).length + 1 }
        partial = newPartial
        record(from: nil, appendedCommitted: "")
    }

    private func append(lines newLines: [String], partial newPartial: String) {
        guard !newLines.isEmpty || newPartial != partial else { return }
        let changedFrom = committedUTF16Length
        lines.append(contentsOf: newLines)
        var addedCommitted = ""
        var addedUTF16 = 0
        for line in newLines {
            linesUTF8Bytes += line.utf8.count + 1
            addedCommitted += line
            addedCommitted += "\n"
            addedUTF16 += (line as NSString).length + 1
        }
        let maxByteLimit = Int(Self.maxBytes) + 256 * 1024
        if lines.count > Self.maxLines + Self.trimBatch || linesUTF8Bytes > maxByteLimit {
            isTailTruncated = true
            var trimmed = lines.count > Self.maxLines ? Array(lines.suffix(Self.maxLines)) : lines
            var bytes = trimmed.reduce(0) { $0 + $1.utf8.count + 1 }
            if bytes > Int(Self.maxBytes) {
                var dropCount = 0
                while dropCount < trimmed.count && bytes > Int(Self.maxBytes) {
                    bytes -= trimmed[dropCount].utf8.count + 1
                    dropCount += 1
                }
                if dropCount > 0 { trimmed.removeFirst(dropCount) }
            }
            replaceAll(lines: trimmed, partial: newPartial)
            return
        }
        committedUTF16Length += addedUTF16
        partial = newPartial
        record(from: changedFrom, appendedCommitted: addedCommitted)
    }

    private func record(from: Int?, appendedCommitted: String) {
        revision += 1
        filterCache = nil
        edits.append(Edit(revision: revision, from: from, appendedCommitted: appendedCommitted))
        if edits.count > Self.editHistory { edits.removeFirst(edits.count - Self.editHistory) }
    }

    // MARK: - Background I/O & kqueue watcher

    private final class FileReader: @unchecked Sendable {
        enum Update: Sendable {
            case replace(lines: [String], partial: String, available: Bool, truncated: Bool, sizeDescription: String)
            case append(lines: [String], partial: String, sizeDescription: String)
        }

        private let path: String
        private let ioQueue = DispatchQueue(label: "barback.logtail", qos: .utility)
        private var assembler = LogLineAssembler()
        private var source: DispatchSourceFileSystemObject?
        private var directorySource: DispatchSourceFileSystemObject?
        private var watchedDirectory: String?
        private var watchedDirectoryInode: UInt64?
        private var isFollowing = false
        private var lastInode: UInt64?
        private var readOffset: UInt64 = 0
        private var pendingFSWork: DispatchWorkItem?
        private var watchGeneration = UUID()
        private var onUpdate: (@Sendable (Update) -> Void)?

        init(path: String) {
            self.path = path
        }

        func stopSync() {
            ioQueue.sync { teardownLocked() }
        }

        func stopAndFlushSync() -> Update? {
            ioQueue.sync {
                teardownLocked()
                guard let inode = Self.inodeOf(path) else {
                    return lastInode != nil ? loadTailLocked() : nil
                }
                if lastInode != inode {
                    return loadTailLocked()
                }
                return appendNewDataLocked()
            }
        }

        func stopAsync() {
            ioQueue.async { self.teardownLocked() }
        }

        func loadOnceSync() -> Update {
            ioQueue.sync {
                teardownLocked()
                return loadTailLocked()
            }
        }

        func startAndLoadSync(onUpdate: @escaping @Sendable (Update) -> Void) -> Update {
            ioQueue.sync {
                teardownLocked()
                self.onUpdate = onUpdate
                isFollowing = true
                watchDirectoryLocked()
                watchFileLocked()
                return loadTailLocked()
            }
        }

        func clearFileSync() -> Result<Update, Error> {
            ioQueue.sync {
                do {
                    let handle = try FileHandle(forWritingTo: URL(fileURLWithPath: path))
                    defer { try? handle.close() }
                    try handle.truncate(atOffset: 0)
                    return .success(loadTailLocked())
                } catch {
                    return .failure(error)
                }
            }
        }

        private func teardownLocked() {
            isFollowing = false
            onUpdate = nil
            watchGeneration = UUID()
            pendingFSWork?.cancel()
            pendingFSWork = nil
            source?.cancel()
            source = nil
            directorySource?.cancel()
            directorySource = nil
            watchedDirectory = nil
            watchedDirectoryInode = nil
        }

        private func watchFileLocked() {
            guard isFollowing, source == nil else { return }
            let newFD = open(path, O_EVTONLY)
            guard newFD >= 0 else { return }
            let src = DispatchSource.makeFileSystemObjectSource(fileDescriptor: newFD, eventMask: [.write, .extend, .rename, .delete], queue: ioQueue)
            src.setEventHandler { [weak self] in
                self?.handleFSEventLocked()
            }
            src.setCancelHandler {
                close(newFD)
            }
            src.resume()
            source = src
        }

        private func watchDirectoryLocked() {
            guard isFollowing else { return }
            var directory = (path as NSString).deletingLastPathComponent
            var isDirectory: ObjCBool = false
            while !directory.isEmpty {
                if FileManager.default.fileExists(atPath: directory, isDirectory: &isDirectory), isDirectory.boolValue { break }
                let parent = (directory as NSString).deletingLastPathComponent
                if parent == directory { return }
                directory = parent
            }
            let inode = Self.inodeOf(directory)
            guard !directory.isEmpty, directory != watchedDirectory || inode != watchedDirectoryInode else { return }
            directorySource?.cancel()
            directorySource = nil
            watchedDirectory = nil
            let fd = open(directory, O_EVTONLY)
            guard fd >= 0 else { return }
            let watcher = DispatchSource.makeFileSystemObjectSource(fileDescriptor: fd, eventMask: [.write, .rename, .delete], queue: ioQueue)
            watcher.setEventHandler { [weak self] in self?.handleFSEventLocked() }
            watcher.setCancelHandler { close(fd) }
            watchedDirectory = directory
            watchedDirectoryInode = inode
            directorySource = watcher
            watcher.resume()
        }

        /// Coalesces bursts of filesystem events to one pass per ~100ms on `ioQueue` without
        /// postponing updates under continuous writes (throttle, not debounce — R13).
        private func handleFSEventLocked() {
            guard isFollowing, pendingFSWork == nil else { return }
            let generation = watchGeneration
            let work = DispatchWorkItem { [weak self] in
                guard let self, self.watchGeneration == generation else { return }
                self.pendingFSWork = nil
                self.processFSEventLocked()
            }
            pendingFSWork = work
            ioQueue.asyncAfter(deadline: .now() + 0.1, execute: work)
        }

        private func processFSEventLocked() {
            guard isFollowing else { return }
            if source == nil {
                watchDirectoryLocked()
            }
            guard let inode = Self.inodeOf(path) else {
                source?.cancel()
                source = nil
                lastInode = nil
                watchDirectoryLocked()
                onUpdate?(loadTailLocked())
                return
            }
            if lastInode != inode {
                // Rotated (or recreated); re-arm watch on the new inode and reload.
                source?.cancel()
                source = nil
                watchDirectoryLocked()
                watchFileLocked()
                onUpdate?(loadTailLocked())
                return
            }
            if source == nil {
                watchFileLocked()
            }
            if let update = appendNewDataLocked() {
                onUpdate?(update)
            }
        }

        private func loadTailLocked() -> Update {
            assembler = LogLineAssembler()
            guard let handle = FileHandle(forReadingAtPath: path) else {
                lastInode = nil
                readOffset = 0
                return .replace(
                    lines: [],
                    partial: String(localized: "(日志文件尚不存在)"),
                    available: false,
                    truncated: false,
                    sizeDescription: "0 B"
                )
            }
            defer { try? handle.close() }
            let size = (try? handle.seekToEnd()) ?? 0
            let maxRead = UInt64(LogTailModel.maxBytes)
            let start = size > maxRead ? size - maxRead : 0
            try? handle.seek(toOffset: start)
            var data = (try? handle.read(upToCount: Int(LogTailModel.maxBytes))) ?? Data()
            readOffset = start + UInt64(data.count)
            // Starting mid-file means starting mid-line (and maybe mid-character): begin at the
            // first full line instead.
            if start > 0 {
                if let newline = data.firstIndex(of: 0x0A) {
                    data = data.subdata(in: data.index(after: newline)..<data.endIndex)
                } else {
                    data = Data()
                }
            }
            var loaded = assembler.append(data)
            let truncated = start > 0 || loaded.count > LogTailModel.maxLines
            if loaded.count > LogTailModel.maxLines {
                loaded = Array(loaded.suffix(LogTailModel.maxLines))
            }
            lastInode = Self.inodeOf(path)
            let sizeText = ByteCountFormatter.string(fromByteCount: Int64(readOffset), countStyle: .file)
            return .replace(
                lines: loaded,
                partial: assembler.partial,
                available: true,
                truncated: truncated,
                sizeDescription: sizeText
            )
        }

        private func appendNewDataLocked() -> Update? {
            guard let handle = FileHandle(forReadingAtPath: path) else { return nil }
            defer { try? handle.close() }
            let size = (try? handle.seekToEnd()) ?? 0
            if size < readOffset {
                // Truncated (copytruncate rotation) — restart from the top.
                return loadTailLocked()
            }
            guard size - readOffset <= UInt64(LogTailModel.maxBytes) else {
                return loadTailLocked()
            }
            try? handle.seek(toOffset: readOffset)
            let data = (try? handle.read(upToCount: Int(LogTailModel.maxBytes))) ?? Data()
            guard !data.isEmpty else { return nil }
            readOffset += UInt64(data.count)
            let newLines = assembler.append(data)
            let sizeText = ByteCountFormatter.string(fromByteCount: Int64(readOffset), countStyle: .file)
            return .append(lines: newLines, partial: assembler.partial, sizeDescription: sizeText)
        }

        private static func inodeOf(_ path: String) -> UInt64? {
            var st = stat()
            guard Darwin.fstatat(AT_FDCWD, path, &st, 0) == 0 else { return nil }
            return UInt64(st.st_ino)
        }
    }
}
