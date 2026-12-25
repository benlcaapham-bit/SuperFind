import Foundation

/// Chuẩn hoá tên: chữ thường, bỏ dấu tiếng Việt ("Báo Cáo Đợt 1" -> "bao cao dot 1").
enum Fold {
    /// Bảng tra cho mọi ký tự trong mặt phẳng cơ bản. 0 = bỏ hẳn ký tự (dấu tổ hợp).
    static let map: [UInt16] = {
        var m = [UInt16](repeating: 0, count: 65536)
        for i in 1..<65536 {
            m[i] = UInt16(i)
            if i < 128 {
                if i >= 65 && i <= 90 { m[i] = UInt16(i + 32) }
                continue
            }
            if i >= 0x3400 && i < 0xF900 { continue } // Hán, Hàn, surrogate, vùng riêng: giữ nguyên
            guard let u = Unicode.Scalar(UInt32(i)) else { continue }
            if i == 0x110 || i == 0x111 { m[i] = 100; continue } // đ, Đ
            if u.properties.generalCategory == .nonspacingMark { m[i] = 0; continue }
            let d = Array(String(Character(u)).decomposedStringWithCanonicalMapping.unicodeScalars)
            var base = u
            if let first = d.first, d.dropFirst().allSatisfy({ $0.properties.generalCategory == .nonspacingMark }) { base = first }
            let low = Array(base.properties.lowercaseMapping.unicodeScalars)
            let r = low.count == 1 ? low[0] : base
            if r.value < 65536 { m[i] = UInt16(r.value) }
        }
        return m
    }()

    static func scalar(_ u: Unicode.Scalar) -> UInt32 {
        u.value < 65536 ? UInt32(map[Int(u.value)]) : u.value
    }

    static func string(_ s: String) -> String {
        var r = String.UnicodeScalarView()
        for u in s.unicodeScalars {
            let v = scalar(u)
            if v != 0, let x = Unicode.Scalar(v) { r.append(x) }
        }
        return String(r)
    }

    static func bytes(_ s: String) -> [UInt8] { Array(string(s).utf8) }

    /// Chuẩn hoá trực tiếp trên byte UTF-8. `out` phải chứa được ít nhất 3 * n byte.
    static func fold(_ p: UnsafePointer<UInt8>, _ n: Int, into out: UnsafeMutablePointer<UInt8>, _ map: UnsafePointer<UInt16>) -> Int {
        var i = 0, k = 0
        while i < n {
            let b = p[i]
            if b < 0x80 {
                out[k] = UInt8(truncatingIfNeeded: map[Int(b)]); k += 1; i += 1
                continue
            }
            var v: UInt32 = 0, len = 0
            if b & 0xE0 == 0xC0 { len = 2; v = UInt32(b & 0x1F) }
            else if b & 0xF0 == 0xE0 { len = 3; v = UInt32(b & 0x0F) }
            if len == 0 || i + len > n { out[k] = b; k += 1; i += 1; continue } // 4 byte (emoji) hoặc byte lạ: chép nguyên
            for j in 1..<len { v = (v << 6) | UInt32(p[i + j] & 0x3F) }
            i += len
            let f = map[Int(v & 0xFFFF)]
            if f == 0 { continue }
            if f < 0x80 { out[k] = UInt8(f); k += 1 }
            else if f < 0x800 { out[k] = UInt8(0xC0 | (f >> 6)); out[k + 1] = UInt8(0x80 | (f & 63)); k += 2 }
            else { out[k] = UInt8(0xE0 | (f >> 12)); out[k + 1] = UInt8(0x80 | ((f >> 6) & 63)); out[k + 2] = UInt8(0x80 | (f & 63)); k += 3 }
        }
        return k
    }
}

enum Filter: Int, CaseIterable {
    case all, apps, folders, docs, images, videos, audio
    var title: String {
        switch self {
        case .all: return "Tất cả"
        case .apps: return "Ứng dụng"
        case .folders: return "Thư mục"
        case .docs: return "Tài liệu"
        case .images: return "Ảnh"
        case .videos: return "Video"
        case .audio: return "Âm thanh"
        }
    }
}

struct Query {
    private(set) var words: [String] = []
    private(set) var terms: [[UInt8]] = []
    let phrase: [UInt8]
    let filter: Filter
    var isEmpty: Bool { terms.isEmpty }

    init(_ text: String, _ filter: Filter) {
        self.filter = filter
        var list: [String] = []
        var cur = ""
        func flush() {
            let w = cur.trimmingCharacters(in: .whitespaces)
            cur = ""
            if !w.isEmpty && list.count < 8 && !list.contains(w) { list.append(w) }
        }
        var quoted = false
        for c in Fold.string(text) {
            if c == "*" { continue }
            if c == "\"" { quoted.toggle(); flush(); continue }
            if c == "/" || (!quoted && c.isWhitespace) { flush(); continue }
            cur.append(c)
        }
        flush()
        words = list
        terms = list.map { Array($0.utf8) }
        phrase = Array(list.joined(separator: " ").utf8)
    }
}
