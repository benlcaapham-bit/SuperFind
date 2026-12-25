import Foundation

// tests <thư mục làm việc> : kiểm thử, chỉ tạo/chuyển file trong thư mục đó
// tests bench              : quét cả máy trong RAM và đo tốc độ
setvbuf(stdout, nil, _IOLBF, 0)
var fails = 0
func check(_ ok: Bool, _ what: String) { print((ok ? "PASS  " : "FAIL  ") + what); if !ok { fails += 1 } }
func find(_ ix: FileIndex, _ q: String, _ f: Filter = .all) -> SearchResult { ix.search(Query(q, f), limit: 500) { false }! }
func has(_ ix: FileIndex, _ q: String, _ path: String) -> Bool { find(ix, q).hits.contains { $0.path == path } }

func unit(_ work: String) {
    check(Fold.string("Báo Cáo ĐỢT Ưu tiên") == "bao cao dot uu tien", "bỏ dấu tiếng Việt")
    check(Fold.string("Ba\u{301}o") == "bao", "bỏ dấu dạng tổ hợp (NFD)")
    check(Array(Fold.string("한글日本😀").utf8) == Array("한글日本😀".utf8), "giữ chữ Hàn/Nhật/emoji")
    let ix = FileIndex()
    let c = ix.add(-1, "", dir: true)
    let proj = ix.add(c, "Dự Án", dir: true)
    ix.add(proj, "Báo cáo tháng 5.docx".decomposedStringWithCanonicalMapping, dir: false)
    ix.add(proj, "xbáo cáo.docx", dir: false)
    ix.add(c, "báo cáo.docx", dir: false)
    let trash = ix.add(c, ".Trash", dir: true)
    ix.add(trash, "báo cáo xoá.docx", dir: false)
    ix.add(proj, "😀 ảnh.PNG", dir: false)
    let r = find(ix, "bao cao")
    check(r.total == 3, "không tính thùng rác, tổng = 3 (\(r.total))")
    check(r.hits[0].name == "báo cáo.docx", "trùng khớp đứng đầu")
    check(r.hits[1].path == "/Dự Án/Báo cáo tháng 5.docx", "đầu tên đứng trước giữa từ")
    check(find(ix, "báo dự").total == 2, "từ khoá khớp cả tên thư mục cha")
    check(find(ix, "\"cao thang\"").total == 1, "cụm trong ngoặc kép")
    check(find(ix, "*.png").total == 1 && find(ix, "anh", .images).total == 1, "đuôi file và bộ lọc ảnh")
    check(find(ix, "zzz").total == 0 && find(ix, "  ").total == 0, "không có kết quả / rỗng")
    let app = ix.add(c, "Notes.app", dir: true)
    ix.add(app, "notes.dat", dir: false)
    check(find(ix, "notes").hits.first?.isApp == true && find(ix, "notes", .apps).total == 1, "nhận ra gói .app")
    check(ix.resolve("/Dự Án".precomposedStringWithCanonicalMapping).index == proj && ix.resolve("/Dự Án".decomposedStringWithCanonicalMapping).exact, "lần đường dẫn NFC và NFD")
    let lib = ix.add(c, "Library", dir: true)
    let cloud = ix.add(ix.add(lib, "Mobile Documents", dir: true), "Docs", dir: true)
    ix.add(lib, "hoadon hethong.pdf", dir: false)
    ix.add(cloud, ".Hoá đơn.pdf.icloud", dir: false)
    let inv = find(ix, "hoa", .docs).hits
    check(inv.first?.name == "Hoá đơn.pdf" && inv.first?.path == "/Library/Mobile Documents/Docs/.Hoá đơn.pdf.icloud", "file iCloud chưa tải về hiện tên thật")
    check((find(ix, "hoa").hits.first?.score ?? 0) - (find(ix, "hoadon").hits.first?.score ?? 0) > 250, "file iCloud Drive không bị hạ điểm như thư mục hệ thống")
    ix.kill(proj)
    check(find(ix, "bao cao").total == 1 && !ix.resolve("/Dự Án").exact, "xoá thư mục thì con biến mất")
    let file = work + "/index.bin"
    do { try ix.compact().save(file) } catch { check(false, "lưu: \(error)"); return }
    let y = FileIndex.load(file)
    check(y != nil && find(y!, "bao cao").hits.first?.path == "/báo cáo.docx", "nén + lưu + nạp")
    let good = try! Data(contentsOf: URL(fileURLWithPath: file))
    try! good.dropLast(9).write(to: URL(fileURLWithPath: file))
    check(FileIndex.load(file) == nil, "file chỉ mục cụt bị từ chối")
    var rng = SystemRandomNumberGenerator()
    for _ in 0..<1000 {
        var m = good
        for _ in 0..<4 { m[Int.random(in: 0..<m.count, using: &rng)] = UInt8.random(in: 0...255, using: &rng) }
        try! m.write(to: URL(fileURLWithPath: file))
        if let q = FileIndex.load(file) { _ = find(q, "bao") }
    }
    check(true, "1000 file chỉ mục hỏng ngẫu nhiên không làm sập")
}

func live(_ given: String) {
    let fm = FileManager.default
    var buf = [CChar](repeating: 0, count: Int(PATH_MAX))
    guard realpath(given, &buf) != nil else { check(false, "realpath"); return }
    let root = String(cString: buf), w = root + "/w"
    func mk(_ p: String) { try! fm.createDirectory(atPath: p, withIntermediateDirectories: true) }
    func put(_ p: String) { fm.createFile(atPath: p, contents: Data("x".utf8)) }
    func mv(_ a: String, _ b: String) { try! fm.moveItem(atPath: a, toPath: b) }
    mk(w + "/a/sub/deep"); put(w + "/a/sub/deep/qzxold.txt"); mk(w + "/b"); mk(root + "/outside")
    let ix = FileIndex()
    let since = FSEventsGetCurrentEventId()
    Scanner.scan(ix, root: w) { false }
    check(has(ix, "qzxold", w + "/a/sub/deep/qzxold.txt"), "quét cây thư mục")
    let watch = Watcher(since: since, path: w)
    check(watch.running, "FSEvents chạy được")
    var up = Updater(ix)
    // Đợi tới khi điều kiện đúng, tối đa 15 giây
    func until(_ what: String, _ ok: () -> Bool) {
        let t = Date()
        var good = false
        while !good && Date().timeIntervalSince(t) < 15 {
            usleep(100_000); watch.flush()
            // Chỉ nhận thay đổi bên trong w; phần ngoài không thuộc chỉ mục thử này
            up.apply(watch.take().dirty.filter { $0.key == w || $0.key.hasPrefix(w + "/") })
            good = ok()
        }
        check(good, what + String(format: " (%.1f s)", Date().timeIntervalSince(t)))
    }
    put(w + "/b/qzxnew.txt")
    until("file mới xuất hiện") { has(ix, "qzxnew", w + "/b/qzxnew.txt") }
    mv(w + "/b/qzxnew.txt", w + "/b/qzxren.txt")
    until("đổi tên file") { has(ix, "qzxren", w + "/b/qzxren.txt") && find(ix, "qzxnew").total == 0 }
    mv(w + "/a/sub", w + "/b/qzxsub")
    until("chuyển thư mục kèm nội dung") { has(ix, "qzxold", w + "/b/qzxsub/deep/qzxold.txt") && find(ix, "qzxold").total == 1 }
    mk(w + "/n1/n2/n3"); put(w + "/n1/n2/n3/qzxdeep.txt")
    until("cây thư mục mới nhiều tầng") { has(ix, "qzxdeep", w + "/n1/n2/n3/qzxdeep.txt") }
    mk(w + "/p/proj/lib"); put(w + "/p/proj/lib/qzxreal.txt")
    until("chuẩn bị thư mục proj") { has(ix, "qzxreal", w + "/p/proj/lib/qzxreal.txt") }
    mv(w + "/p/proj", w + "/p/proj_old"); mk(w + "/p/proj/lib"); put(w + "/p/proj/lib/qzxfresh.txt")
    until("đổi tên rồi tạo lại cùng tên") {
        has(ix, "qzxreal", w + "/p/proj_old/lib/qzxreal.txt") && find(ix, "qzxreal").total == 1
            && has(ix, "qzxfresh", w + "/p/proj/lib/qzxfresh.txt") && find(ix, "qzxfresh").total == 1
    }
    mv(w + "/b/qzxsub", root + "/outside/gone")
    until("cả cây rời đi thì biến khỏi kết quả") { find(ix, "qzxold").total == 0 }
    try! fm.createSymbolicLink(atPath: w + "/n1/loop", withDestinationPath: w)
    until("liên kết vòng lặp không bị đi vào") { find(ix, "loop").total == 1 && find(ix, "qzxdeep").total == 1 }
    for i in 0..<3000 { put(w + "/b/qzxbulk\(i)") }
    until("3000 file mới") { find(ix, "qzxbulk").total == 3000 }
    // MustScanSubDirs: xét lại cả cây, không nhân đôi, không mất mục nào
    let n = find(ix, "qzx").total
    up.apply([w: true])
    check(find(ix, "qzx").total == n, "xét lại cả cây giữ nguyên \(n) mục")
    check(!up.apply([w: true]) { true }, "dừng được giữa chừng")
    watch.stop()
}

func bench() {
    func time<R>(_ f: () -> R) -> (R, Double) { let t = DispatchTime.now().uptimeNanoseconds; let r = f(); return (r, Double(DispatchTime.now().uptimeNanoseconds - t) / 1e6) }
    let ix = FileIndex()
    let (_, scan) = time { Scanner.scan(ix) { false } }
    print(String(format: "Quét: %.1f s, %d mục", scan / 1000, ix.live))
    for q in ["a", "report", "bao cao", "safari", ".pdf", "users txt", "khongtontai123"] {
        var best = Double.infinity, sum = 0.0, n = 0
        for _ in 0..<10 { let (r, t) = time { find(ix, q) }; best = min(best, t); sum += t; n = r.total }
        print("\(q): \(n) kết quả, " + String(format: "tb %.1f ms, nhanh nhất %.1f ms", sum / 10, best))
    }
}

Disk.neverDownload()
let args = CommandLine.arguments
if args.count == 2 && args[1] == "bench" { bench(); exit(0) }
guard args.count == 2 else { print("tests <thư mục> | tests bench"); exit(2) }
let work = args[1] + "/sf_test_\(getpid())"
try! FileManager.default.createDirectory(atPath: work, withIntermediateDirectories: true)
unit(work)
live(work)
print(fails == 0 ? "TẤT CẢ ĐẠT" : "\(fails) LỖI")
exit(fails == 0 ? 0 : 1)
