import Foundation

/// Mảng phẳng tự nới, dùng con trỏ thô để quét nhanh. Chỉ dùng với kiểu số.
final class Buf<T> {
    private(set) var p: UnsafeMutablePointer<T>
    var n = 0
    private var cap: Int

    init(_ capacity: Int = 4096) { cap = max(capacity, 16); p = .allocate(capacity: cap) }
    deinit { p.deallocate() }

    func reserve(_ extra: Int) {
        if n + extra <= cap { return }
        cap = max(n + extra, cap + cap / 2)
        let q = UnsafeMutablePointer<T>.allocate(capacity: cap)
        q.update(from: p, count: n)
        p.deallocate()
        p = q
    }
    func append(_ v: T) { reserve(1); p[n] = v; n += 1 }
    func append(_ src: UnsafePointer<T>, _ count: Int) {
        reserve(count)
        (p + n).update(from: src, count: count)
        n += count
    }
}

enum Cat: UInt8 { case other, doc, image, video, audio, program, archive, folder }

struct Hit {
    var name: String
    var dir: String
    var path: String
    var isDir: Bool
    var isApp: Bool
    var score: Int
}

struct SearchResult { var hits: [Hit] = []; var total = 0; var ms = 0.0 }

/// Toàn bộ tên file nằm trong vài mảng phẳng trong RAM: mỗi lần tìm là một lượt quét song song.
final class FileIndex {
    static let fDir: UInt8 = 1, fDead: UInt8 = 2, fNoise: UInt8 = 4, fExcluded: UInt8 = 8, fHidden: UInt8 = 16
    static let fPackage: UInt8 = 32 // bên trong gói .app, .framework…: hạ điểm phần con
    static let fOwn: UInt8 = 64     // iCloud Drive, Google Drive…: file của người dùng dù nằm trong ~/Library
    private static let magic: UInt32 = 0x5346_4D32

    private var rw = UnsafeMutablePointer<pthread_rwlock_t>.allocate(capacity: 1)
    private let parentB = Buf<Int32>(), foldOff = Buf<Int64>(), origOff = Buf<Int64>()
    private let foldLen = Buf<UInt16>(), origLen = Buf<UInt16>()
    private let flagB = Buf<UInt8>(), catB = Buf<UInt8>(), inoB = Buf<UInt64>()
    private let foldB = Buf<UInt8>(1 << 16), origB = Buf<UInt8>(1 << 16)
    private var tmp = [UInt8](repeating: 0, count: 8192)
    private var dirMap: [UInt64: Int32] = [:]      // (cha, tên) -> thư mục, để lần từ đường dẫn ra mục
    private let masks = Buf<UInt8>()

    var eventId: UInt64 = 0      // vị trí trong nhật ký FSEvents
    var volume = ""              // mã của kho nhật ký FSEvents
    var full = false             // đã quét khi có Full Disk Access
    var dead = 0
    var changes = 0              // tăng mỗi khi nội dung đổi

    var count: Int { parentB.n }
    var live: Int { count - dead }

    init() { pthread_rwlock_init(rw, nil) }
    deinit { pthread_rwlock_destroy(rw); rw.deallocate() }

    func write<R>(_ f: () throws -> R) rethrows -> R {
        pthread_rwlock_wrlock(rw); defer { pthread_rwlock_unlock(rw) }
        return try f()
    }
    private func read<R>(_ f: () throws -> R) rethrows -> R {
        pthread_rwlock_rdlock(rw); defer { pthread_rwlock_unlock(rw) }
        return try f()
    }

    func parent(_ i: Int32) -> Int32 { parentB.p[Int(i)] }
    func flags(_ i: Int32) -> UInt8 { flagB.p[Int(i)] }
    func inode(_ i: Int32) -> UInt64 { inoB.p[Int(i)] }

    // MARK: Ghi

    @discardableResult
    func add(_ par: Int32, _ name: UnsafeBufferPointer<UInt8>, dir: Bool, ino: UInt64) -> Int32 {
        let i = Int32(count)
        let len = min(name.count, 2000)
        let src = name.baseAddress!
        // File iCloud chưa tải về trên macOS 13 mang tên ".tên thật.icloud": tìm theo tên thật
        let ghost = !dir && Self.isPlaceholder(src, len)
        let fl = tmp.withUnsafeMutableBufferPointer { t in
            Fold.map.withUnsafeBufferPointer { Fold.fold(ghost ? src + 1 : src, ghost ? len - 8 : len, into: t.baseAddress!, $0.baseAddress!) }
        }
        foldOff.append(Int64(foldB.n)); foldLen.append(UInt16(fl))
        tmp.withUnsafeBufferPointer { foldB.append($0.baseAddress!, fl) }
        origLen.append(UInt16(len))
        let same = fl == len && tmp.withUnsafeBufferPointer { memcmp($0.baseAddress!, src, len) == 0 }
        if same { origOff.append(-1) }
        else { origOff.append(Int64(origB.n)); origB.append(src, len) }
        parentB.append(par)
        inoB.append(dir ? ino : 0)

        var f: UInt8 = 0
        if len > 0 && src[0] == 46 && !ghost { f |= Self.fHidden }
        var c = Cat.other
        if dir {
            f |= Self.fDir
            c = .folder
            let fn = String(decoding: UnsafeBufferPointer(start: foldB.p + foldB.n - fl, count: fl), as: UTF8.self)
            let top = par >= 0 && parentB.p[Int(par)] < 0
            if fn == ".trash" || fn == ".trashes" { f |= Self.fExcluded }
            if Self.noiseAny.contains(fn) || (top && Self.noiseTop.contains(fn)) { f |= Self.fNoise }
            if fn == "mobile documents" || fn == "cloudstorage" { f |= Self.fOwn }
            if let dot = fn.lastIndex(of: "."), dot != fn.startIndex {
                let ext = String(fn[fn.index(after: dot)...])
                if Self.packages.contains(ext) { f |= Self.fPackage }
                if ext == "app" { c = .program }
            }
            dirMap[key(par, name: src, len)] = i
        } else {
            c = category(Int(foldOff.p[Int(i)]), fl)
        }
        flagB.append(f)
        catB.append(c.rawValue)
        return i
    }

    @discardableResult
    func add(_ par: Int32, _ name: String, dir: Bool, ino: UInt64 = 0) -> Int32 {
        let b = Array(name.utf8) + [0]
        return b.withUnsafeBufferPointer { add(par, UnsafeBufferPointer(start: $0.baseAddress!, count: b.count - 1), dir: dir, ino: ino) }
    }

    private static func isPlaceholder(_ p: UnsafePointer<UInt8>, _ n: Int) -> Bool {
        n > 8 && p[0] == 46 && memcmp(p + n - 7, ".icloud", 7) == 0
    }

    func kill(_ i: Int32) {
        let k = Int(i)
        if flagB.p[k] & Self.fDead != 0 { return }
        flagB.p[k] |= Self.fDead
        dead += 1
        if flagB.p[k] & Self.fDir != 0 {
            let h = key(parentB.p[k], name(i))
            if dirMap[h] == i { dirMap[h] = nil }
        }
    }

    /// Xoá một thư mục chỉ đánh dấu chính nó; đếm lại để biết cả phần con đã thành rác.
    func recountDead() {
        var d = 0
        for i in 0..<count where !reachable(Int32(i)) { d += 1 }
        dead = d
    }

    private static let noiseAny: Set<String> = ["node_modules", ".git", "__pycache__", "site-packages", ".cache", ".npm", ".gradle", "caches", "library", "deriveddata"]
    private static let noiseTop: Set<String> = ["system", "private", "usr", "bin", "sbin", "opt", "cores", ".spotlight-v100", ".fseventsd"]
    private static let packages: Set<String> = ["app", "framework", "bundle", "photoslibrary", "xcodeproj", "plugin", "appex", "kext", "xcassets"]

    // Băm FNV-1a trên tên đã đưa về dạng NFC, vì APFS coi "é" dựng sẵn và tổ hợp là một
    private func key(_ par: Int32, name p: UnsafePointer<UInt8>, _ n: Int) -> UInt64 {
        var ascii = true
        for i in 0..<n where p[i] >= 0x80 { ascii = false; break }
        if !ascii { return key(par, String(decoding: UnsafeBufferPointer(start: p, count: n), as: UTF8.self)) }
        var h = Self.seed(par)
        for i in 0..<n { h = (h ^ UInt64(p[i])) &* 0x100_0000_01B3 }
        return h
    }
    private func key(_ par: Int32, _ name: String) -> UInt64 {
        var h = Self.seed(par)
        if name.utf8.allSatisfy({ $0 < 0x80 }) {
            for b in name.utf8 { h = (h ^ UInt64(b)) &* 0x100_0000_01B3 }
            return h
        }
        for b in name.precomposedStringWithCanonicalMapping.utf8 { h = (h ^ UInt64(b)) &* 0x100_0000_01B3 }
        return h
    }
    private static func seed(_ par: Int32) -> UInt64 {
        (0xCBF2_9CE4_8422_2325 ^ UInt64(UInt32(bitPattern: par))) &* 0x9E37_79B9_7F4A_7C15
    }

    /// Lần theo đường dẫn. `exact` = false nghĩa là chỉ tìm được tới thư mục cha gần nhất còn biết.
    func resolve(_ path: String) -> (index: Int32, exact: Bool) {
        var cur: Int32 = 0
        for part in path.split(separator: "/") {
            guard let n = dirMap[key(cur, String(part))], flagB.p[Int(n)] & Self.fDead == 0 else { return (cur, false) }
            cur = n
        }
        return (cur, true)
    }

    private static let exts: [String: Cat] = {
        var d: [String: Cat] = [:]
        func reg(_ c: Cat, _ s: String) { for e in s.split(separator: " ") { d[String(e)] = c } }
        reg(.doc, "doc docx docm dot dotx rtf rtfd odt pdf txt md xls xlsx xlsm xlsb csv tsv ods ppt pptx pptm pps ppsx odp epub mobi djvu tex pages numbers key")
        reg(.image, "jpg jpeg png gif bmp webp tif tiff heic heif avif svg ico icns psd ai eps raw cr2 cr3 nef arw dng jfif")
        reg(.video, "mp4 mkv avi mov wmv flv webm m4v mpg mpeg 3gp mts m2ts vob")
        reg(.audio, "mp3 wav flac aac m4a ogg wma opus aiff mid amr caf")
        reg(.program, "app dmg pkg command")
        reg(.archive, "zip rar 7z tar gz bz2 xz iso")
        return d
    }()
    private func category(_ off: Int, _ len: Int) -> Cat {
        let s = foldB.p + off
        var p = len - 1
        while p >= 0 && len - p <= 9 {
            if s[p] == 46 {
                if p == len - 1 { return .other }
                return Self.exts[String(decoding: UnsafeBufferPointer(start: s + p + 1, count: len - p - 1), as: UTF8.self)] ?? .other
            }
            p -= 1
        }
        return .other
    }

    // MARK: Đọc

    func name(_ i: Int32) -> String {
        let k = Int(i), o = Int(origOff.p[k])
        let base = o < 0 ? foldB.p + Int(foldOff.p[k]) : origB.p + o
        return String(decoding: UnsafeBufferPointer(start: base, count: Int(origLen.p[k])), as: UTF8.self)
    }

    func path(_ i: Int32) -> String {
        if parent(i) < 0 { return "/" }
        var parts: [String] = []
        var p = i
        while p >= 0 && parent(p) >= 0 && parts.count < 4096 { parts.append(name(p)); p = parent(p) }
        return "/" + parts.reversed().joined(separator: "/")
    }

    func reachable(_ i: Int32) -> Bool {
        var p = i, g = 0
        while p >= 0 {
            if flagB.p[Int(p)] & Self.fDead != 0 || g > 4096 { return false }
            p = parentB.p[Int(p)]; g += 1
        }
        return true
    }

    /// Gom con của những thư mục được chỉ định
    func children(of dirs: [Int32]) -> [Int32: [Int32]] {
        var r: [Int32: [Int32]] = [:]
        var mark = [Bool](repeating: false, count: count)
        for d in dirs { mark[Int(d)] = true; r[d] = [] }
        for i in 0..<count {
            let p = parentB.p[i]
            if p >= 0 && mark[Int(p)] && flagB.p[i] & Self.fDead == 0 { r[p]!.append(Int32(i)) }
        }
        return r
    }

    // MARK: Tìm

    @inline(__always)
    private static func find(_ s: UnsafePointer<UInt8>, _ n: Int, _ t: UnsafePointer<UInt8>, _ m: Int, _ from: Int) -> Int {
        let f = t[0]
        var i = from
        while i <= n - m {
            if s[i] == f {
                var k = 1
                while k < m && s[i + k] == t[k] { k += 1 }
                if k == m { return i }
            }
            i += 1
        }
        return -1
    }

    @inline(__always)
    private static func alnum(_ b: UInt8) -> Bool { b >= 128 || (b >= 48 && b <= 57) || (b >= 97 && b <= 122) }

    /// 1000 trùng khớp, 600 đầu tên, 400 đầu một từ, 200 giữa từ, -1 không có
    private static func scoreTerm(_ s: UnsafePointer<UInt8>, _ n: Int, _ term: [UInt8]) -> Int {
        term.withUnsafeBufferPointer { tb in
            let t = tb.baseAddress!, m = tb.count
            var p = find(s, n, t, m, 0)
            if p < 0 { return -1 }
            if p == 0 {
                if n == m { return 1000 }
                if s[m] == 46 {
                    var dot = n - 1
                    while dot > m && s[dot] != 46 { dot -= 1 }
                    if dot == m { return 1000 }
                }
                return alnum(s[m]) ? 600 : 650
            }
            while p >= 0 {
                if !alnum(s[p - 1]) || !alnum(t[0]) { return p + m == n || !alnum(s[p + m]) ? 440 : 400 }
                p = find(s, n, t, m, p + 1)
            }
            return 200
        }
    }

    private static func scoreName(_ s: UnsafePointer<UInt8>, _ n: Int, _ q: Query) -> Int {
        if q.terms.count > 1 {
            let ph = scoreTerm(s, n, q.phrase)
            if ph > 0 { return ph + 100 }
        }
        var sum = 0
        for t in q.terms { let v = scoreTerm(s, n, t); sum += v < 0 ? 50 : v }
        return sum / q.terms.count
    }

    /// Dùng cho danh sách ứng dụng: mọi từ phải nằm trong tên. nil = không khớp
    static func scoreText(_ folded: [UInt8], _ q: Query) -> Int? {
        if folded.isEmpty { return nil }
        return folded.withUnsafeBufferPointer { b in
            for t in q.terms where scoreTerm(b.baseAddress!, b.count, t) < 0 { return nil }
            return scoreName(b.baseAddress!, b.count, q)
        }
    }

    private static func pass(_ f: Filter, _ c: UInt8) -> Bool {
        switch f {
        case .all: return true
        case .apps: return c == Cat.program.rawValue
        case .folders: return c == Cat.folder.rawValue
        case .docs: return c == Cat.doc.rawValue
        case .images: return c == Cat.image.rawValue
        case .videos: return c == Cat.video.rawValue
        case .audio: return c == Cat.audio.rawValue
        }
    }

    /// Giữ lại K điểm cao nhất
    private struct Top {
        var h: [Int64] = []
        var total = 0
        let limit: Int
        init(_ k: Int) { limit = k; h.reserveCapacity(k) }
        mutating func push(_ v: Int64) {
            if h.count < limit {
                h.append(v)
                var i = h.count - 1
                while i > 0 && h[(i - 1) / 2] > h[i] { h.swapAt(i, (i - 1) / 2); i = (i - 1) / 2 }
            } else if v > h[0] {
                h[0] = v
                var i = 0
                while true {
                    var c = 2 * i + 1
                    if c >= h.count { break }
                    if c + 1 < h.count && h[c + 1] < h[c] { c += 1 }
                    if h[c] >= h[i] { break }
                    h.swapAt(i, c); i = c
                }
            }
        }
    }

    /// Chỉ một luồng gọi search tại một thời điểm. Trả nil nếu bị huỷ.
    func search(_ q: Query, limit: Int, cancelled: @escaping () -> Bool) -> SearchResult? {
        if q.isEmpty { return SearchResult() }
        return read {
            let count = self.count, chunk = 16384
            let chunks = (count + chunk - 1) / chunk
            let full = (1 << q.terms.count) - 1
            masks.n = 0; masks.reserve(count)
            let ms = masks.p, fp = UnsafePointer(foldB.p), fo = foldOff.p, fl = foldLen.p
            let par = parentB.p, fg = flagB.p, ct = catB.p

            // Lượt 1: tên nào chứa từ nào
            DispatchQueue.concurrentPerform(iterations: chunks) { c in
                if cancelled() { return }
                let a = c * chunk, b = min(count, a + chunk)
                for i in a..<b { ms[i] = 0 }
                for (k, term) in q.terms.enumerated() {
                    term.withUnsafeBufferPointer { t in
                        for i in a..<b where Self.find(fp + Int(fo[i]), Int(fl[i]), t.baseAddress!, t.count, 0) >= 0 { ms[i] |= 1 << UInt8(k) }
                    }
                }
            }
            if cancelled() { return nil }

            // Lượt 2: từ còn thiếu được phép nằm ở thư mục cha; chấm điểm
            var all = Top(limit)
            let lock = NSLock()
            DispatchQueue.concurrentPerform(iterations: chunks) { c in
                if cancelled() { return }
                var top = Top(limit)
                let a = c * chunk, b = min(count, a + chunk)
                for i in a..<b {
                    var acc = Int(ms[i])
                    if acc == 0 || fg[i] & (Self.fDead | Self.fExcluded) != 0 || !Self.pass(q.filter, ct[i]) { continue }
                    var f: UInt8 = 0, depth = 0, p = par[i]
                    while p >= 0 && depth < 4096 {
                        acc |= Int(ms[Int(p)])
                        // Trên kho đám mây thì không tính là thư mục hệ thống nữa
                        f |= f & Self.fOwn != 0 ? fg[Int(p)] & ~Self.fNoise : fg[Int(p)]
                        depth += 1; p = par[Int(p)]
                    }
                    if acc != full || f & (Self.fDead | Self.fExcluded) != 0 { continue }
                    top.total += 1
                    var s = Self.scoreName(fp + Int(fo[i]), Int(fl[i]), q)
                    s -= min(Int(fl[i]), 80) + min(depth, 20) * 4
                    if (f | fg[i]) & Self.fNoise != 0 || f & Self.fPackage != 0 { s -= 300 }
                    if fg[i] & Self.fHidden != 0 { s -= 60 }
                    switch Cat(rawValue: ct[i]) {
                    case .folder: s += 80
                    case .doc, .program: s += 60
                    case .image, .video, .audio: s += 30
                    default: break
                    }
                    top.push(Int64(s) << 32 | Int64(Int32.max - Int32(i)))
                }
                if top.total == 0 { return }
                lock.lock()
                all.total += top.total
                for v in top.h { all.push(v) }
                lock.unlock()
            }
            if cancelled() { return nil }

            var r = SearchResult()
            r.total = all.total
            for v in all.h.sorted(by: >) {
                let i = Int32.max - Int32(v & 0xFFFF_FFFF)
                let isDir = flags(i) & Self.fDir != 0
                var shown = parent(i) < 0 ? "/" : name(i)
                if !isDir && shown.hasPrefix(".") && shown.hasSuffix(".icloud") && shown.utf8.count > 8 { shown = String(shown.dropFirst().dropLast(7)) }
                r.hits.append(Hit(name: shown, dir: parent(i) < 0 ? "" : path(parent(i)), path: path(i),
                                  isDir: isDir, isApp: isDir && catB.p[Int(i)] == Cat.program.rawValue, score: Int(v >> 32)))
            }
            return r
        }
    }

    // MARK: Nén, lưu, nạp

    func compact() -> FileIndex {
        let n = FileIndex()
        n.full = full; n.eventId = eventId; n.volume = volume
        // Cha luôn được thêm trước con nên một lượt là đủ
        var map = [Int32](repeating: -1, count: count)
        for i in 0..<count {
            let i32 = Int32(i), p = parentB.p[i]
            if flagB.p[i] & Self.fDead != 0 || (p >= 0 && map[Int(p)] < 0) { continue }
            let o = Int(origOff.p[i])
            let base = o < 0 ? foldB.p + Int(foldOff.p[i]) : origB.p + o
            map[i] = n.add(p < 0 ? -1 : map[Int(p)], UnsafeBufferPointer(start: UnsafePointer(base), count: Int(origLen.p[i])),
                           dir: flags(i32) & Self.fDir != 0, ino: inoB.p[i])
        }
        return n
    }

    struct SaveError: LocalizedError { let errorDescription: String? }

    /// Gọi từ luồng cập nhật (luồng duy nhất ghi vào chỉ mục)
    func save(_ file: String) throws {
        let t = file + ".tmp"
        guard let f = fopen(t, "wb") else { throw SaveError(errorDescription: String(cString: strerror(errno))) }
        var ok = true
        func put<T>(_ p: UnsafePointer<T>, _ n: Int) { if n > 0 && fwrite(p, MemoryLayout<T>.stride, n, f) != n { ok = false } }
        func put(_ v: UInt64) { withUnsafePointer(to: v) { put($0, 1) } }
        let vol = Array(volume.utf8)
        for v in [UInt64(Self.magic), UInt64(count), UInt64(dead), UInt64(foldB.n), UInt64(origB.n), eventId, full ? 1 : 0, UInt64(vol.count)] { put(v) }
        vol.withUnsafeBufferPointer { if let b = $0.baseAddress { put(b, vol.count) } }
        put(parentB.p, count); put(foldOff.p, count); put(origOff.p, count); put(foldLen.p, count); put(origLen.p, count)
        put(flagB.p, count); put(catB.p, count); put(inoB.p, count); put(foldB.p, foldB.n); put(origB.p, origB.n)
        put(UInt64(Self.magic))
        if fclose(f) != 0 { ok = false }
        if !ok || rename(t, file) != 0 {
            let e = String(cString: strerror(errno))
            unlink(t)
            throw SaveError(errorDescription: e)
        }
    }

    /// Trả nil nếu file không có hoặc hỏng
    static func load(_ file: String) -> FileIndex? {
        guard let f = fopen(file, "rb") else { return nil }
        defer { fclose(f) }
        var st = stat()
        guard fstat(fileno(f), &st) == 0 else { return nil }
        func num() -> UInt64? { var v: UInt64 = 0; return fread(&v, 8, 1, f) == 1 ? v : nil }
        func get<T>(_ b: Buf<T>, _ n: Int) -> Bool {
            b.reserve(n + 1024)
            b.n = n
            return n == 0 || fread(b.p, MemoryLayout<T>.stride, n, f) == n
        }
        var head: [Int] = []
        var event: UInt64 = 0
        for k in 0..<8 {
            guard let v = num() else { return nil }
            if k == 5 { event = v; head.append(0); continue }
            guard v < 1 << 40 else { return nil }
            head.append(Int(v))
        }
        let n = head[1], fn = head[3], on = head[4], vn = head[7]
        guard head[0] == Int(magic), n > 0, n < Int(Int32.max), vn < 200, n * 34 + fn + on + vn + 72 == Int(st.st_size) else { return nil }
        let x = FileIndex()
        x.eventId = event; x.full = head[6] == 1; x.dead = min(head[2], n)
        let vol = Buf<UInt8>()
        guard get(vol, vn) else { return nil }
        x.volume = String(decoding: UnsafeBufferPointer(start: vol.p, count: vn), as: UTF8.self)
        guard get(x.parentB, n), get(x.foldOff, n), get(x.origOff, n), get(x.foldLen, n), get(x.origLen, n),
              get(x.flagB, n), get(x.catB, n), get(x.inoB, n), get(x.foldB, fn), get(x.origB, on), num() == UInt64(magic) else { return nil }
        // Tìm kiếm dùng con trỏ thô nên phải chắc mọi vị trí đều hợp lệ
        for i in 0..<n {
            let p = Int(x.parentB.p[i]), o = Int(x.origOff.p[i]), a = Int(x.foldOff.p[i])
            guard i == 0 ? p == -1 : (p >= 0 && p < i) else { return nil }
            guard a >= 0, a <= fn, a + Int(x.foldLen.p[i]) <= fn else { return nil }
            guard o < 0 ? x.origLen.p[i] <= x.foldLen.p[i] : (o <= on && o + Int(x.origLen.p[i]) <= on) else { return nil }
        }
        for i in 0..<n where x.flagB.p[i] & (fDir | fDead) == fDir { x.dirMap[x.key(x.parentB.p[i], x.name(Int32(i)))] = Int32(i) }
        return x
    }
}
