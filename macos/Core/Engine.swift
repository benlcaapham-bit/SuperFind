import CoreServices
import Foundation

/// Kết quả liệt kê một thư mục: tên nằm nối nhau trong `names`.
final class Listing {
    struct Entry { var off: Int; var len: Int; var dir: Bool; var ino: UInt64 }
    enum Status { case ok, notFound, failed }
    var entries: [Entry] = []
    let names = Buf<UInt8>(1 << 14)

    func bytes(_ e: Entry) -> UnsafeBufferPointer<UInt8> { UnsafeBufferPointer(start: UnsafePointer(names.p + e.off), count: e.len) }

    func read(_ path: String) -> Status {
        entries.removeAll(keepingCapacity: true)
        names.n = 0
        guard let d = opendir(path) else { return errno == ENOENT || errno == ENOTDIR ? .notFound : .failed }
        defer { closedir(d) }
        let nameAt = MemoryLayout<dirent>.offset(of: \dirent.d_name)!
        while true {
            errno = 0
            guard let e = readdir(d) else { return errno == 0 ? .ok : .failed }
            let len = Int(e.pointee.d_namlen)
            let n = UnsafeRawPointer(e).advanced(by: nameAt).assumingMemoryBound(to: UInt8.self)
            if len == 0 || (n[0] == 46 && (len == 1 || (len == 2 && n[1] == 46))) { continue }
            var dir = Int32(e.pointee.d_type) == Int32(DT_DIR)
            if Int32(e.pointee.d_type) == Int32(DT_UNKNOWN) {
                var st = stat()
                let name = String(decoding: UnsafeBufferPointer(start: n, count: len), as: UTF8.self)
                dir = lstat(path + "/" + name, &st) == 0 && st.st_mode & S_IFMT == S_IFDIR
            }
            entries.append(Entry(off: names.n, len: len, dir: dir, ino: UInt64(e.pointee.d_ino)))
            names.append(n, len)
        }
    }
}

enum Disk {
    /// Bản sao của cùng dữ liệu, ổ gắn ngoài và thiết bị ảo
    static let skip: Set<String> = ["/System/Volumes", "/Volumes", "/dev", "/.vol", "/.nofollow", "/.resolve", "/net", "/home"]

    static func join(_ dir: String, _ name: String) -> String { dir == "/" ? "/" + name : dir + "/" + name }

    /// File iCloud chưa tải về: chỉ đọc phần đã có trên máy, không kích hoạt tải xuống.
    static func neverDownload() { _ = setiopolicy_np(3 /* VFS_MATERIALIZE_DATALESS_FILES */, 0 /* cả tiến trình */, 1 /* OFF */) }

    /// Có Full Disk Access thì mới mở được cơ sở dữ liệu quyền của hệ thống.
    static var hasFullAccess: Bool {
        let fd = open(NSHomeDirectory() + "/Library/Application Support/com.apple.TCC/TCC.db", O_RDONLY)
        if fd < 0 { return false }
        close(fd)
        return true
    }

    /// Mã của kho nhật ký FSEvents; đổi khi nhật ký bị tạo lại
    static func eventStore() -> String {
        var st = stat()
        guard stat("/System/Volumes/Data", &st) == 0 || stat("/", &st) == 0, let u = FSEventsCopyUUIDForDevice(st.st_dev) else { return "" }
        return CFUUIDCreateString(nil, u) as String
    }
}

/// Quét toàn bộ một cây thư mục bằng nhiều luồng.
enum Scanner {
    static func scan(_ ix: FileIndex, root: String = "/", cancelled: @escaping () -> Bool) {
        let first: Int32 = ix.write {
            var cur = ix.add(-1, "", dir: true)
            for part in root.split(separator: "/") { cur = ix.add(cur, String(part), dir: true) }
            return cur
        }
        var todo: [(Int32, String)] = [(first, root)]
        var busy = 0
        let cond = NSCondition()
        let group = DispatchGroup()
        for _ in 0..<8 {
            group.enter()
            let t = Thread {
                defer { group.leave() }
                let list = Listing()
                while true {
                    cond.lock()
                    while todo.isEmpty && busy > 0 { cond.wait() }
                    guard let (dir, path) = todo.popLast() else { cond.broadcast(); cond.unlock(); return }
                    busy += 1
                    cond.unlock()
                    var sub: [(Int32, String)] = []
                    if !cancelled() {
                        _ = list.read(path) // lỗi giữa chừng: vẫn giữ phần đọc được
                        ix.write {
                            for e in list.entries {
                                let b = list.bytes(e)
                                let i = ix.add(dir, b, dir: e.dir, ino: e.ino)
                                if !e.dir { continue }
                                let p = Disk.join(path, String(decoding: b, as: UTF8.self))
                                if !Disk.skip.contains(p) { sub.append((i, p)) }
                            }
                            ix.changes += 1
                        }
                    }
                    cond.lock()
                    todo.append(contentsOf: sub)
                    busy -= 1
                    cond.broadcast()
                    cond.unlock()
                }
            }
            t.stackSize = 1 << 20
            t.start()
        }
        group.wait()
    }
}

/// Liệt kê lại những thư mục vừa đổi và so với chỉ mục.
struct Updater {
    let ix: FileIndex
    private(set) var killedDir = false
    private let pool = (0..<256).map { _ in Listing() }

    init(_ ix: FileIndex) { self.ix = ix }

    mutating func takeKilledDir() -> Bool { defer { killedDir = false }; return killedDir }

    /// `dirty`: đường dẫn -> có phải xét cả cây con không. Trả false nếu bị dừng giữa chừng.
    @discardableResult
    mutating func apply(_ dirty: [String: Bool], cancelled: () -> Bool = { false }) -> Bool {
        var next: [Int32: Bool] = [:]
        for (path, deep) in dirty {
            var p = path == "/System/Volumes/Data" ? "/" : path
            if p.hasPrefix("/System/Volumes/Data/") { p = String(p.dropFirst("/System/Volumes/Data".count)) }
            if Disk.skip.contains(where: { p == $0 || p.hasPrefix($0 + "/") }) { continue }
            // Thư mục chưa biết: liệt kê lại cha gần nhất, nó sẽ được phát hiện là mới
            let r = ix.resolve(p)
            next[r.index] = (next[r.index] ?? false) || (deep && r.exact)
        }
        var rounds = 0
        while !next.isEmpty && rounds < 4096 {
            let level = next.keys.filter { ix.reachable($0) }
            let kids = ix.children(of: level)
            var found: [Int32: Bool] = [:]
            // Chia lô để không giữ cả một tầng thư mục khổng lồ trong RAM và không khoá chỉ mục quá lâu
            for a in stride(from: 0, to: level.count, by: pool.count) {
                if cancelled() { return false }
                autoreleasepool { sync(Array(level[a..<min(a + pool.count, level.count)]), next, kids, &found) }
            }
            next = found
            rounds += 1
        }
        return true
    }

    private mutating func sync(_ batch: [Int32], _ dirty: [Int32: Bool], _ kids: [Int32: [Int32]], _ next: inout [Int32: Bool]) {
        let dirs = batch.filter { ix.reachable($0) }
        if dirs.isEmpty { return }
        let paths = dirs.map { ix.path($0) }
        let lists = pool
        var status = [Listing.Status](repeating: .failed, count: dirs.count)
        status.withUnsafeMutableBufferPointer { s in
            let out = s.baseAddress!
            DispatchQueue.concurrentPerform(iterations: dirs.count) { k in out[k] = lists[k].read(paths[k]) }
        }
        var killed = false
        ix.write {
            var changed = false
            for (k, d) in dirs.enumerated() where status[k] == .ok { // bị chặn quyền hoặc vừa biến mất: thư mục cha sẽ lo
                var have: [String: Int32] = [:]
                for c in kids[d]! { have[ix.name(c)] = c }
                for e in lists[k].entries {
                    let b = lists[k].bytes(e)
                    let name = String(decoding: b, as: UTF8.self)
                    let full = Disk.join(paths[k], name)
                    let old = have[name]
                    // Thư mục cùng tên nhưng khác inode là thư mục khác: thay mới cả cây
                    if let c = old, (ix.flags(c) & FileIndex.fDir != 0) == e.dir, !e.dir || ix.inode(c) == e.ino || ix.inode(c) == 0 {
                        have[name] = nil
                        if e.dir && dirty[d]! && !Disk.skip.contains(full) { next[c] = true }
                        continue
                    }
                    if let c = old { if ix.flags(c) & FileIndex.fDir != 0 { killed = true }; ix.kill(c); have[name] = nil }
                    let i = ix.add(d, b, dir: e.dir, ino: e.ino)
                    changed = true
                    if e.dir && !Disk.skip.contains(full) { next[i] = false }
                }
                for c in have.values {
                    if ix.flags(c) & FileIndex.fDir != 0 { killed = true }
                    ix.kill(c); changed = true
                }
            }
            if changed { ix.changes += 1 }
        }
        if killed { killedDir = true }
    }
}

/// Nghe thay đổi trên đĩa qua FSEvents.
final class Watcher {
    private var stream: FSEventStreamRef?
    private let queue = DispatchQueue(label: "superfind.fsevents")
    private let lock = NSLock()
    private var dirty: [String: Bool] = [:]
    private var last: UInt64
    private var lost = false

    init(since: UInt64, path: String = "/") {
        last = since
        var ctx = FSEventStreamContext(version: 0, info: Unmanaged.passUnretained(self).toOpaque(), retain: nil, release: nil, copyDescription: nil)
        let cb: FSEventStreamCallback = { _, info, n, paths, flags, ids in
            let me = Unmanaged<Watcher>.fromOpaque(info!).takeUnretainedValue()
            let p = paths.assumingMemoryBound(to: UnsafePointer<CChar>.self)
            me.lock.lock()
            for i in 0..<n {
                let f = Int(flags[i])
                if f & kFSEventStreamEventFlagEventIdsWrapped != 0 { me.lost = true }
                if f & kFSEventStreamEventFlagHistoryDone != 0 { continue }
                me.last = max(me.last, ids[i])
                var s = String(cString: p[i])
                if s.count > 1 && s.hasSuffix("/") { s.removeLast() }
                me.dirty[s] = (me.dirty[s] ?? false) || f & kFSEventStreamEventFlagMustScanSubDirs != 0
            }
            me.lock.unlock()
        }
        stream = FSEventStreamCreate(nil, cb, &ctx, [path] as CFArray, since, 0.5, FSEventStreamCreateFlags(kFSEventStreamCreateFlagNoDefer))
        if let s = stream {
            FSEventStreamSetDispatchQueue(s, queue)
            if !FSEventStreamStart(s) { FSEventStreamInvalidate(s); FSEventStreamRelease(s); stream = nil }
        }
    }

    var running: Bool { stream != nil }

    func take() -> (dirty: [String: Bool], last: UInt64, lost: Bool) {
        lock.lock(); defer { lock.unlock() }
        let d = dirty
        dirty = [:]
        return (d, last, lost)
    }

    func flush() { if let s = stream { FSEventStreamFlushSync(s) } }

    func stop() {
        guard let s = stream else { return }
        FSEventStreamStop(s); FSEventStreamInvalidate(s)
        queue.sync {} // đợi lượt báo cuối xong rồi mới giải phóng
        FSEventStreamRelease(s)
        stream = nil
    }
}

/// Luồng nền sở hữu chỉ mục: nạp, quét, cập nhật, lưu.
final class Engine {
    let file: String
    private let lock = NSLock()
    private let wake = DispatchSemaphore(value: 0)
    private let done = DispatchSemaphore(value: 0)
    private var _current = FileIndex()
    private var _scanning = false, _stop = false, _rescan = false, _started = false
    private var _notice: (String, Date)?

    init(dir: String) {
        try? FileManager.default.createDirectory(atPath: dir, withIntermediateDirectories: true)
        file = dir + "/index.bin"
    }

    private func sync<R>(_ f: () -> R) -> R { lock.lock(); defer { lock.unlock() }; return f() }
    var current: FileIndex { sync { _current } }
    var scanning: Bool { sync { _scanning } }
    var started: Bool { sync { _started } }
    private var stopping: Bool { sync { _stop } }
    /// Lỗi cần báo cho người dùng, tự hết sau 15 giây
    var notice: String? { sync { _notice.flatMap { Date().timeIntervalSince($0.1) < 15 ? $0.0 : nil } } }

    func start() {
        if sync({ let s = _started; _started = true; return s }) { return }
        Thread { self.run(); self.done.signal() }.start()
    }
    func rescan() { sync { _rescan = true }; wake.signal() }
    func stop() {
        if !started { return }
        sync { _stop = true }
        wake.signal()
        _ = done.wait(timeout: .now() + 8)
    }
    /// Dùng cho kiểm thử giao diện
    func pretendStarted() { sync { _started = true } }
    func use(_ ix: FileIndex) { sync { _current = ix } }

    // Không lưu được (đầy ổ…) thì chỉ mục trong RAM vẫn tốt: báo rồi thử lại sau
    private func trySave(_ ix: FileIndex) -> Bool {
        do { try ix.save(file); return true }
        catch { sync { _notice = ("Chưa lưu được chỉ mục: " + error.localizedDescription, Date()) }; return false }
    }

    private func run() {
        var up: Updater?
        var watcher: Watcher?
        var saved = -1
        if let ix = autoreleasepool(invoking: { FileIndex.load(file) }) {
            let access = Disk.hasFullAccess
            use(ix) // dùng được ngay, kể cả khi sắp phải quét lại
            if !ix.volume.isEmpty && ix.volume == Disk.eventStore() && (ix.full || !access) {
                up = Updater(ix); saved = ix.changes
                // Mất quyền: từ giờ có thay đổi không thấy được, nên khi có quyền lại phải quét lại
                if ix.full && !access { ix.full = false; saved = -1 }
                watcher = Watcher(since: ix.eventId)
            }
        }
        var lastSave = Date(), lastCount = Date()
        while !stopping {
            if up == nil || watcher?.running != true || sync({ _rescan }) {
                sync { _rescan = false; _scanning = true }
                watcher?.stop()
                let ix = FileIndex()
                ix.volume = Disk.eventStore()
                ix.eventId = FSEventsGetCurrentEventId() // lấy TRƯỚC khi quét để không lọt thay đổi
                ix.full = Disk.hasFullAccess
                if current.count == 0 { use(ix) } // lần đầu: tìm được ngay trên phần đã quét
                Scanner.scan(ix) { self.stopping }
                sync { _scanning = false }
                if stopping { break }
                use(ix)
                up = Updater(ix)
                watcher = Watcher(since: ix.eventId)
                saved = trySave(ix) ? ix.changes : -1
                lastSave = Date()
                if watcher?.running != true { sync { _notice = ("Không theo dõi được thay đổi trên đĩa", Date()) }; _ = wake.wait(timeout: .now() + 600); continue }
            }
            let ev = watcher!.take()
            if ev.lost { sync { _rescan = true }; continue }
            if !ev.dirty.isEmpty && !autoreleasepool(invoking: { up!.apply(ev.dirty) { self.stopping } }) { break }
            up!.ix.eventId = ev.last
            if Date().timeIntervalSince(lastCount) > 60 {
                if up!.takeKilledDir() { up!.ix.recountDead() }
                lastCount = Date()
            }
            if up!.ix.dead > 50000 && up!.ix.dead > up!.ix.count / 5 {
                let n = up!.ix.compact()
                use(n); up = Updater(n); saved = -1
            }
            if up!.ix.changes != saved && Date().timeIntervalSince(lastSave) > 3600 {
                if trySave(up!.ix) { saved = up!.ix.changes }
                lastSave = Date()
            }
            _ = wake.wait(timeout: .now() + 1)
        }
        watcher?.stop()
        // Chỉ lưu khi đã có bản quét trọn vẹn
        if let u = up, u.ix === current { u.ix.recountDead(); _ = trySave(u.ix) }
    }
}
