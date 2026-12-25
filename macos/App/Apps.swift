import AppKit

/// Ứng dụng đã cài, tìm được cả theo tên file lẫn tên hiển thị theo ngôn ngữ máy ("Notes" và "Ghi chú").
final class AppList {
    private struct App { let name: String; let path: String; let keys: [[UInt8]]; let initials: [UInt8] }
    private let lock = NSLock()
    private var apps: [App] = []
    private var loaded = Date.distantPast
    private var loading = false
    var onLoad: () -> Void = {}

    func refreshIfOld() {
        lock.lock()
        let go = !loading && Date().timeIntervalSince(loaded) > 300
        if go { loading = true }
        lock.unlock()
        if go { DispatchQueue.global(qos: .utility).async { self.load(); DispatchQueue.main.async { self.onLoad() } } }
    }

    func load() {
        let fm = FileManager.default
        var paths = ["/System/Library/CoreServices/Finder.app"]
        for d in ["/Applications", "/System/Applications", "/System/Cryptexes/App/System/Applications", NSHomeDirectory() + "/Applications"] {
            for n in (try? fm.contentsOfDirectory(atPath: d)) ?? [] {
                if n.hasSuffix(".app") { paths.append(d + "/" + n); continue }
                // Thư mục con một tầng: Utilities, Adobe…
                for m in (try? fm.contentsOfDirectory(atPath: d + "/" + n)) ?? [] where m.hasSuffix(".app") { paths.append(d + "/" + n + "/" + m) }
            }
        }
        var seen = Set<String>()
        var r: [App] = []
        for p in paths {
            let file = ((p as NSString).lastPathComponent as NSString).deletingPathExtension
            // /Applications/Safari.app chỉ là liên kết tới bản trong /System
            if !seen.insert(URL(fileURLWithPath: p).resolvingSymlinksInPath().path + "\n" + file).inserted { continue }
            var shown = fm.displayName(atPath: p)
            if shown.hasSuffix(".app") { shown.removeLast(4) }
            let f = Fold.string(file)
            let initials = f.split(whereSeparator: { " -.".contains($0) }).compactMap { $0.utf8.first }
            r.append(App(name: shown, path: p, keys: shown == file ? [Array(f.utf8)] : [Fold.bytes(shown), Array(f.utf8)], initials: initials))
        }
        lock.lock(); apps = r; loaded = Date(); loading = false; lock.unlock()
    }

    /// Ứng dụng được cộng điểm để đứng trên file trùng tên
    func search(_ q: Query) -> [Hit] {
        if q.isEmpty || (q.filter != .all && q.filter != .apps) { return [] }
        lock.lock(); let list = apps; lock.unlock()
        return list.compactMap { a in
            var s = a.keys.compactMap { FileIndex.scoreText($0, q) }.max()
            if s == nil, q.terms.count == 1, q.terms[0].count >= 2, a.initials.starts(with: q.terms[0]) { s = 300 } // "vsc" -> Visual Studio Code
            guard let v = s, FileManager.default.fileExists(atPath: a.path) else { return nil }
            return Hit(name: a.name, dir: (a.path as NSString).deletingLastPathComponent, path: a.path, isDir: true, isApp: true,
                       score: v + (v >= 300 ? 1200 : 300) - min(a.keys[0].count, 80))
        }
    }
}
