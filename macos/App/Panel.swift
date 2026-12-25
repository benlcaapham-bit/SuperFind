import AppKit
import UniformTypeIdentifiers

/// Một dòng kết quả.
final class RowView: NSView {
    let icon = NSImageView(), name = NSTextField(labelWithString: ""), dir = NSTextField(labelWithString: "")
    let date = NSTextField(labelWithString: ""), size = NSTextField(labelWithString: "")
    override var isFlipped: Bool { true }

    override init(frame: NSRect) {
        super.init(frame: frame)
        name.font = .systemFont(ofSize: 14)
        name.lineBreakMode = .byTruncatingTail
        dir.lineBreakMode = .byTruncatingMiddle
        for l in [dir, date, size] { l.font = .systemFont(ofSize: 11); l.textColor = .secondaryLabelColor }
        for l in [date, size] { l.alignment = .right }
        for v in [icon, name, dir, date, size] as [NSView] { addSubview(v) }
    }
    required init?(coder: NSCoder) { fatalError("không dùng") }

    override func layout() {
        super.layout()
        let w = bounds.width, right: CGFloat = 130
        icon.frame = NSRect(x: 12, y: 9, width: 32, height: 32)
        name.frame = NSRect(x: 56, y: 6, width: max(0, w - 56 - right - 32), height: 20)
        dir.frame = NSRect(x: 56, y: 26, width: max(0, w - 56 - right - 32), height: 16)
        date.frame = NSRect(x: w - right - 18, y: 8, width: right, height: 16)
        size.frame = NSRect(x: w - right - 18, y: 26, width: right, height: 16)
    }

    private static let dates: DateFormatter = { let f = DateFormatter(); f.dateFormat = "dd/MM/yyyy HH:mm"; return f }()
    private static var icons: [String: NSImage] = [:]

    private static func image(_ h: Hit) -> NSImage {
        let ext = (h.name as NSString).pathExtension.lowercased()
        if h.isApp || (h.isDir && !ext.isEmpty) { return NSWorkspace.shared.icon(forFile: h.path) }
        let k = h.isDir ? "/" : ext
        if let i = icons[k] { return i }
        let i = NSWorkspace.shared.icon(for: h.isDir ? .folder : (UTType(filenameExtension: ext) ?? .data))
        icons[k] = i
        return i
    }

    func show(_ h: Hit, words: [String]) {
        icon.image = Self.image(h)
        name.attributedStringValue = Self.marked(h.name, words)
        dir.stringValue = h.dir
        date.stringValue = ""; size.stringValue = ""
        var st = stat()
        if lstat(h.path, &st) == 0 {
            date.stringValue = Self.dates.string(from: Date(timeIntervalSince1970: TimeInterval(st.st_mtimespec.tv_sec)))
            if !h.isDir { size.stringValue = ByteCountFormatter.string(fromByteCount: Int64(st.st_size), countStyle: .file) }
        } else if errno == ENOENT || errno == ENOTDIR {
            date.stringValue = "không còn"
            name.textColor = .secondaryLabelColor
        } else { date.stringValue = "bị chặn quyền" }
        needsLayout = true
    }

    /// Đổi màu và in đậm chỗ khớp. Tên đã bỏ dấu có thể ngắn hơn tên gốc nên phải dò lại vị trí.
    private static func marked(_ s: String, _ words: [String]) -> NSAttributedString {
        let r = NSMutableAttributedString(string: s, attributes: [.font: NSFont.systemFont(ofSize: 14), .foregroundColor: NSColor.labelColor])
        let u = s.unicodeScalars
        var folded: [UInt32] = [], at: [String.Index] = []
        for i in u.indices { let v = Fold.scalar(u[i]); if v != 0 { folded.append(v); at.append(i) } }
        at.append(u.endIndex)
        for w in words {
            let t = w.unicodeScalars.map { $0.value }
            if t.isEmpty || t.count > folded.count { continue }
            for p in 0...(folded.count - t.count) where folded[p] == t[0] && Array(folded[p..<(p + t.count)]) == t {
                r.addAttributes([.foregroundColor: NSColor.controlAccentColor, .font: NSFont.systemFont(ofSize: 14, weight: .semibold)], range: NSRange(at[p]..<at[p + t.count], in: s))
                break
            }
        }
        return r
    }
}

final class Table: NSTableView {
    // Giữ con trỏ gõ luôn ở ô tìm kiếm
    override var acceptsFirstResponder: Bool { false }
    var onMenu: ((Int) -> NSMenu?)?
    override func menu(for e: NSEvent) -> NSMenu? {
        let r = row(at: convert(e.locationInWindow, from: nil))
        if r < 0 { return nil }
        selectRowIndexes([r], byExtendingSelection: false)
        return onMenu?(r)
    }
}

final class SearchPanel: NSPanel {
    var onKey: ((NSEvent) -> Bool)?
    override var canBecomeKey: Bool { true }
    override func performKeyEquivalent(with e: NSEvent) -> Bool { onKey?(e) == true || super.performKeyEquivalent(with: e) }
}

enum Size { static let width: CGFloat = 760, bar: CGFloat = 64, full: CGFloat = 616, corner: CGFloat = 32 }

/// Lớp chứa nội dung, gốc toạ độ ở trên để phần đầu đứng yên khi cửa sổ mở rộng xuống dưới.
final class Stage: NSView {
    var onLayout: (NSRect) -> Void = { _ in }
    override var isFlipped: Bool { true }
    override func layout() { super.layout(); onLayout(bounds) }
}

/// Kính thật của hệ thống từ macOS 26; bản cũ hơn dùng vật liệu mờ của macOS.
/// Cả hai tự đổi theo "Giảm độ trong suốt" và "Tăng độ tương phản".
func glassSurface(_ content: NSView, radius: CGFloat) -> NSView {
    content.autoresizingMask = [.width, .height]
    #if compiler(>=6.2)
    if #available(macOS 26.0, *) {
        let g = NSGlassEffectView()
        g.style = .regular
        g.cornerRadius = radius
        g.contentView = content
        return g
    }
    #endif
    let v = NSVisualEffectView(frame: NSRect(x: 0, y: 0, width: Size.width, height: Size.bar))
    v.material = .popover; v.state = .active; v.blendingMode = .behindWindow
    let mask = NSImage(size: NSSize(width: radius * 2 + 1, height: radius * 2 + 1), flipped: false) {
        NSColor.black.set()
        NSBezierPath(roundedRect: $0, xRadius: radius, yRadius: radius).fill()
        return true
    }
    mask.capInsets = NSEdgeInsets(top: radius, left: radius, bottom: radius, right: radius)
    mask.resizingMode = .stretch
    v.maskImage = mask
    content.frame = v.bounds
    v.addSubview(content)
    return v
}

/// Dòng đang chọn: một mảng mờ bo góc đồng tâm với cửa sổ, không chồng thêm lớp kính nào.
final class RoundRow: NSTableRowView {
    override var isEmphasized: Bool { get { false } set {} }
    override func drawSelection(in dirty: NSRect) {
        NSColor.labelColor.withAlphaComponent(0.09).setFill()
        NSBezierPath(roundedRect: bounds.insetBy(dx: 0, dy: 1), xRadius: 18, yRadius: 18).fill()
    }
}

/// Cửa sổ tìm kiếm.
final class Controller: NSObject, NSTextFieldDelegate, NSTableViewDataSource, NSTableViewDelegate, NSWindowDelegate {
    let engine: Engine, apps: AppList
    let panel: SearchPanel
    private let box = NSTextField(), tabs = NSSegmentedControl(), table = Table(), scroll = NSScrollView()
    private let status = NSTextField(labelWithString: ""), hint = NSTextField(wrappingLabelWithString: ""), grant = NSButton()
    private let stage = Stage(), fade = CAGradientLayer(), keysHint = NSTextField(labelWithString: "↩ Mở     ⌘↩ Finder     ⌘C Chép")
    var hotkey = "" { didSet { box.placeholderString = "Tìm ứng dụng, file, thư mục" + (hotkey.isEmpty ? "" : "   ·   " + hotkey) } }
    var keepOpen = false   // khi chụp thử giao diện
    var onGrant: () -> Void = {}

    private let queue = DispatchQueue(label: "superfind.search", qos: .userInteractive)
    private let genLock = NSLock()
    private var _gen = 0
    private var gen: Int { genLock.lock(); defer { genLock.unlock() }; return _gen }
    private var shownGen = 0, shownText: String?, shownFilter = Filter.all
    private var result = SearchResult(), words: [String] = []
    private var pending: ((Hit) -> Void)?
    private var resizing = false
    private var autoSelected = false // chữ đang được bôi đen là do app tự chọn lúc mở
    private weak var seenIndex: FileIndex?
    private var seenChanges = -1

    private var filter: Filter { Filter(rawValue: tabs.selectedSegment) ?? .all }

    init(engine: Engine, apps: AppList) {
        self.engine = engine; self.apps = apps
        panel = SearchPanel(contentRect: NSRect(x: 0, y: 0, width: Size.width, height: Size.bar), styleMask: [.borderless, .nonactivatingPanel], backing: .buffered, defer: false)
        super.init()
        panel.title = "SuperFind"
        panel.isOpaque = false; panel.backgroundColor = .clear; panel.hasShadow = true
        panel.isFloatingPanel = true; panel.level = .floating; panel.hidesOnDeactivate = false
        panel.isReleasedWhenClosed = false; panel.isMovableByWindowBackground = true
        panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary]
        panel.delegate = self
        panel.onKey = { [weak self] in self?.key($0) ?? false }
        panel.contentView = glassSurface(stage, radius: Size.corner)

        let lens = NSImageView(image: NSImage(systemSymbolName: "magnifyingglass", accessibilityDescription: nil)!)
        lens.symbolConfiguration = .init(pointSize: 20, weight: .medium); lens.contentTintColor = .secondaryLabelColor
        box.isBordered = false; box.drawsBackground = false; box.focusRingType = .none
        box.font = .systemFont(ofSize: 24)
        box.cell?.usesSingleLineMode = true; box.cell?.isScrollable = true
        box.delegate = self
        tabs.segmentCount = Filter.allCases.count
        for f in Filter.allCases { tabs.setLabel(f.title, forSegment: f.rawValue) }
        tabs.selectedSegment = 0; tabs.target = self; tabs.action = #selector(tabChanged)
        tabs.refusesFirstResponder = true
        tabs.sizeToFit()

        let col = NSTableColumn(identifier: .init("main"))
        col.resizingMask = .autoresizingMask
        table.addTableColumn(col); table.headerView = nil; table.rowHeight = 50
        table.columnAutoresizingStyle = .firstColumnOnlyAutoresizingStyle
        table.intercellSpacing = NSSize(width: 0, height: 2); table.backgroundColor = .clear
        table.style = .plain
        table.dataSource = self; table.delegate = self
        table.target = self; table.doubleAction = #selector(doubleClick)
        table.onMenu = { [weak self] in self?.menu($0) }
        scroll.documentView = table; scroll.hasVerticalScroller = true; scroll.scrollerStyle = .overlay; scroll.drawsBackground = false
        scroll.wantsLayer = true; scroll.layer?.mask = fade
        scroll.contentView.postsBoundsChangedNotifications = true
        NotificationCenter.default.addObserver(self, selector: #selector(updateFade), name: NSView.boundsDidChangeNotification, object: scroll.contentView)

        hint.alignment = .center; hint.textColor = .secondaryLabelColor; hint.font = .systemFont(ofSize: 13)
        status.font = .systemFont(ofSize: 11); status.textColor = .secondaryLabelColor; status.lineBreakMode = .byTruncatingTail
        keysHint.font = .systemFont(ofSize: 11); keysHint.textColor = .secondaryLabelColor; keysHint.alignment = .right
        grant.title = "Cấp quyền xem toàn bộ máy"; grant.isBordered = false; grant.contentTintColor = .linkColor
        grant.font = .systemFont(ofSize: 11, weight: .semibold); grant.alignment = .right; grant.refusesFirstResponder = true
        grant.target = self; grant.action = #selector(grantClicked)
        for v in [lens, box, tabs, scroll, hint, status, keysHint, grant] as [NSView] { stage.addSubview(v) }
        stage.onLayout = { [weak self] b in
            guard let me = self else { return }
            lens.frame = NSRect(x: 20, y: 18, width: 28, height: 28)
            me.box.frame = NSRect(x: 56, y: 16, width: b.width - 84, height: 32)
            me.tabs.setFrameOrigin(NSPoint(x: 18, y: 66))
            me.scroll.frame = NSRect(x: 12, y: 104, width: b.width - 24, height: max(0, b.height - 104 - 36))
            me.hint.frame = NSRect(x: 60, y: b.height / 2 - 20, width: b.width - 120, height: 80)
            me.status.frame = NSRect(x: 24, y: b.height - 27, width: b.width / 2 - 24, height: 16)
            me.keysHint.frame = NSRect(x: b.width / 2, y: b.height - 27, width: b.width / 2 - 26, height: 16)
            me.grant.frame = NSRect(x: b.width - 266, y: b.height - 29, width: 240, height: 20)
            // Lúc còn là thanh tìm kiếm thì không có gì khác lộ ra
            let open = b.height > 170
            for v in [me.tabs, me.scroll, me.status] as [NSView] { v.isHidden = !open }
            me.updateFade()
            me.showFooter()
        }

        Timer.scheduledTimer(withTimeInterval: 1, repeats: true) { [weak self] _ in self?.tick() }
        ask()
    }

    // MARK: Hiện / ẩn

    func toggle() { if panel.isVisible && panel.isKeyWindow { hide() } else { show() } }

    func show() {
        if NSApp.isHidden { NSApp.unhideWithoutActivation() }
        let at = NSEvent.mouseLocation
        let s = (NSScreen.screens.first { NSMouseInRect(at, $0.frame, false) } ?? NSScreen.main)?.visibleFrame ?? .zero
        if !panel.isVisible {
            let h = wantedHeight, top = s.minY + (s.height - Size.full) * 2 / 3 + Size.full
            panel.setFrame(NSRect(x: s.midX - Size.width / 2, y: top - h, width: Size.width, height: h), display: true)
        }
        apps.refreshIfOld()
        panel.makeKeyAndOrderFront(nil)
        panel.makeFirstResponder(box)
        box.selectText(nil)
        autoSelected = true
        tick()
    }
    /// Trả bàn phím về app trước đó nếu SuperFind đang là app chính
    func hide() {
        panel.orderOut(nil)
        if NSApp.isActive && NSApp.modalWindow == nil { NSApp.hide(nil) }
    }
    func windowDidResignKey(_ n: Notification) { if !keepOpen { panel.orderOut(nil) } }

    // Chưa gõ gì thì chỉ là một thanh tìm kiếm; gõ vào thì mở rộng xuống dưới
    private var wantedHeight: CGFloat { box.stringValue.isEmpty && engine.started ? Size.bar : Size.full }
    private func fit() {
        var f = panel.frame
        let h = wantedHeight
        if f.height == h && !resizing { return }
        f.origin.y += f.height - h; f.size.height = h
        if NSWorkspace.shared.accessibilityDisplayShouldReduceMotion || !panel.isVisible { panel.setFrame(f, display: true); return }
        // Lúc đang chạy dở, mép trên vẫn cố định nên có thể đổi hướng ngay
        resizing = true
        NSAnimationContext.runAnimationGroup({ c in
            c.duration = 0.26
            c.timingFunction = CAMediaTimingFunction(controlPoints: 0.2, 0.9, 0.3, 1)
            panel.animator().setFrame(f, display: true)
        }, completionHandler: { [weak self] in
            guard let me = self else { return }
            me.resizing = false
            me.panel.invalidateShadow()
            if me.panel.frame.height != me.wantedHeight { me.fit() }
        })
    }

    /// Nội dung tan dần ở mép cuộn, chỉ khi thật sự còn nội dung phía đó
    @objc private func updateFade() {
        let v = scroll.bounds, c = scroll.contentView.bounds
        if v.height < 40 { return }
        let up = c.minY > 1, down = c.maxY < table.frame.height - 1
        let e = NSNumber(value: Double(18 / v.height)), n = NSNumber(value: 1 - Double(18 / v.height))
        CATransaction.begin(); CATransaction.setDisableActions(true)
        fade.frame = v
        // Lớp của NSScrollView có gốc ở trên
        fade.startPoint = CGPoint(x: 0.5, y: 0); fade.endPoint = CGPoint(x: 0.5, y: 1)
        fade.locations = [0, e, n, 1]
        let on = NSColor.black.cgColor, off = NSColor.clear.cgColor
        fade.colors = [up ? off : on, on, on, down ? off : on]
        CATransaction.commit()
    }

    private func showFooter() {
        let open = panel.frame.height > 170
        grant.isHidden = !open || Disk.hasFullAccess
        keysHint.isHidden = !open || !grant.isHidden
        if !open { hint.isHidden = true }
    }

    // MARK: Bàn phím

    func controlTextDidChange(_ n: Notification) { pending = nil; autoSelected = false; fit(); ask() }

    func control(_ c: NSControl, textView: NSTextView, doCommandBy s: Selector) -> Bool {
        switch s {
        case #selector(NSResponder.moveDown(_:)): step(1)
        case #selector(NSResponder.moveUp(_:)): step(-1)
        case #selector(NSResponder.scrollPageDown(_:)), #selector(NSResponder.pageDown(_:)): step(9)
        case #selector(NSResponder.scrollPageUp(_:)), #selector(NSResponder.pageUp(_:)): step(-9)
        case #selector(NSResponder.insertNewline(_:)): onCurrent { self.open($0) }
        case #selector(NSResponder.cancelOperation(_:)): hide()
        case #selector(NSResponder.insertTab(_:)): move(1)
        case #selector(NSResponder.insertBacktab(_:)): move(-1)
        default: return false
        }
        return true
    }

    // App chạy ở thanh menu không có menu Edit nên phải tự nối các phím ⌘
    private func key(_ e: NSEvent) -> Bool {
        guard e.modifierFlags.intersection(.deviceIndependentFlagsMask).subtracting([.capsLock, .numericPad]) == .command else { return false }
        if e.keyCode == 36 { onCurrent { self.reveal($0) }; return true }
        switch e.charactersIgnoringModifiers?.lowercased() {
        case "c":
            if !autoSelected, let ed = box.currentEditor(), ed.selectedRange.length > 0 { ed.copy(nil) } else { onCurrent { self.copyPath($0) } }
        case "v": box.currentEditor()?.paste(nil)
        case "x": box.currentEditor()?.cut(nil)
        case "a":
            autoSelected = false
            box.currentEditor()?.selectAll(nil)
        case "w": hide()
        default: return false
        }
        return true
    }

    private func step(_ d: Int) {
        if result.hits.isEmpty { return }
        let r = max(0, min(result.hits.count - 1, table.selectedRow + d))
        table.selectRowIndexes([r], byExtendingSelection: false)
        table.scrollRowToVisible(r)
    }
    private func move(_ d: Int) {
        let n = Filter.allCases.count
        tabs.selectedSegment = (tabs.selectedSegment + d + n) % n
        tabChanged()
    }
    @objc private func tabChanged() { pending = nil; ask() }

    private var selected: Hit? { result.hits.indices.contains(table.selectedRow) ? result.hits[table.selectedRow] : nil }

    /// Kết quả của từ vừa gõ có thể chưa về: khi đó đợi rồi mới làm, để không mở nhầm mục của lần tìm trước
    private func onCurrent(_ a: @escaping (Hit) -> Void) {
        if shownGen != gen { pending = a; return }
        if let h = selected { a(h) }
    }

    // MARK: Hành động

    @objc private func doubleClick() { if table.clickedRow >= 0, let h = selected { open(h) } }
    @objc private func grantClicked() { onGrant() }

    private func open(_ h: Hit) {
        hide()
        NSWorkspace.shared.open(URL(fileURLWithPath: h.path), configuration: .init()) { _, err in
            guard let err = err else { return }
            DispatchQueue.main.async {
                let a = NSAlert()
                a.messageText = "Không mở được “\(h.name)”"; a.informativeText = err.localizedDescription
                NSApp.activate(ignoringOtherApps: true)
                a.runModal()
            }
        }
    }
    private func reveal(_ h: Hit) { hide(); NSWorkspace.shared.activateFileViewerSelecting([URL(fileURLWithPath: h.path)]) }
    private func copyPath(_ h: Hit) {
        NSPasteboard.general.clearContents()
        if NSPasteboard.general.setString(h.path, forType: .string) { status.stringValue = "Đã chép: " + h.path }
    }

    private func menu(_ row: Int) -> NSMenu? {
        guard result.hits.indices.contains(row) else { return nil }
        let m = NSMenu()
        m.addItem(withTitle: "Mở", action: #selector(menuOpen), keyEquivalent: "").target = self
        m.addItem(withTitle: "Hiện trong Finder", action: #selector(menuReveal), keyEquivalent: "").target = self
        m.addItem(withTitle: "Chép đường dẫn", action: #selector(menuCopy), keyEquivalent: "").target = self
        return m
    }
    @objc private func menuOpen() { if let h = selected { open(h) } }
    @objc private func menuReveal() { if let h = selected { reveal(h) } }
    @objc private func menuCopy() { if let h = selected { copyPath(h) } }

    // MARK: Tìm kiếm

    func ask() {
        genLock.lock(); _gen += 1; let my = _gen; genLock.unlock()
        let text = box.stringValue, f = filter
        queue.async { [weak self] in
            guard let self = self, self.gen == my else { return }
            let t = DispatchTime.now().uptimeNanoseconds
            let q = Query(text, f)
            guard var r = self.engine.current.search(q, limit: 500, cancelled: { self.gen != my }) else { return }
            let a = self.apps.search(q)
            let known = Set(a.map { $0.path })
            let rest = r.hits.filter { !known.contains($0.path) } // cùng một ứng dụng chỉ hiện một lần
            r.total += a.count - (r.hits.count - rest.count)
            r.hits = (a + rest).enumerated().sorted { ($0.element.score, $1.offset) > ($1.element.score, $0.offset) }.map { $0.element }
            r.ms = Double(DispatchTime.now().uptimeNanoseconds - t) / 1e6
            DispatchQueue.main.async { if self.gen == my { self.display(r, q, text, f, my) } }
        }
    }

    private func display(_ r: SearchResult, _ q: Query, _ text: String, _ f: Filter, _ my: Int) {
        let keep = text == shownText && f == shownFilter // cùng câu tìm = làm mới tự động, giữ chỗ đang cuộn
        let old = keep ? selected?.path : nil, oldRow = table.selectedRow
        let y = scroll.contentView.bounds.origin
        shownText = text; shownFilter = f; shownGen = my
        result = r; words = q.words
        table.reloadData()
        if !r.hits.isEmpty {
            let row = old.flatMap { p in r.hits.firstIndex { $0.path == p } } ?? (keep ? max(0, min(oldRow, r.hits.count - 1)) : 0)
            table.selectRowIndexes([row], byExtendingSelection: false)
            if keep { scroll.contentView.scroll(to: y); scroll.reflectScrolledClipView(scroll.contentView) } else { table.scrollRowToVisible(0) }
        }
        hint.isHidden = !r.hits.isEmpty
        hint.stringValue = q.isEmpty
            ? (engine.started ? "" : "Chưa quét ổ đĩa nên mới tìm được ứng dụng.\nBấm “Cấp quyền xem toàn bộ máy” ở góc dưới để bắt đầu.")
            : !engine.started ? "Chưa quét ổ đĩa nên mới tìm được ứng dụng.\nBấm “Cấp quyền xem toàn bộ máy” ở góc dưới để bắt đầu."
            : engine.scanning ? "Chưa thấy, đang quét tiếp…" : "Không tìm thấy"
        showStatus()
        let p = pending
        pending = nil
        if let p = p, panel.isVisible, let h = selected { p(h) }
    }

    private func showStatus() {
        let ix = engine.current
        func n(_ v: Int) -> String { NumberFormatter.localizedString(from: NSNumber(value: v), number: .decimal) }
        var s = n(ix.live) + " mục"
        if !box.stringValue.trimmingCharacters(in: .whitespaces).isEmpty {
            s = n(result.total) + " kết quả" + (result.total > result.hits.count ? " (hiện \(result.hits.count))" : "") + String(format: " · %.0f ms · ", result.ms) + s
        }
        if engine.scanning { s += " · đang quét ổ đĩa…" }
        status.stringValue = engine.notice ?? s
        if !engine.started { status.stringValue = "Chưa quét ổ đĩa" }
        showFooter()
    }

    private func tick() {
        guard panel.isVisible else { return }
        let ix = engine.current
        if ix !== seenIndex || ix.changes != seenChanges {
            seenIndex = ix; seenChanges = ix.changes
            ask()
        }
        showStatus()
    }

    // MARK: Bảng

    func numberOfRows(in t: NSTableView) -> Int { result.hits.count }
    func tableView(_ t: NSTableView, rowViewForRow row: Int) -> NSTableRowView? { RoundRow() }
    func tableView(_ t: NSTableView, viewFor c: NSTableColumn?, row: Int) -> NSView? {
        let id = NSUserInterfaceItemIdentifier("row")
        let v = t.makeView(withIdentifier: id, owner: nil) as? RowView ?? RowView(frame: .zero)
        v.identifier = id
        if result.hits.indices.contains(row) { v.show(result.hits[row], words: words) }
        return v
    }

    /// Dùng cho kiểm thử: hiện trên một hình nền nhiều màu rồi chụp màn hình thật (kính không có trong ảnh vẽ lại)
    func snap(_ text: String, _ out: String) {
        keepOpen = true
        let screen = NSScreen.main!.frame
        let back = NSWindow(contentRect: screen, styleMask: .borderless, backing: .buffered, defer: false)
        back.isReleasedWhenClosed = false
        back.contentView = Wallpaper(frame: screen)
        back.level = .floating
        back.orderFrontRegardless()
        panel.level = .popUpMenu
        func shoot(_ f: String) {
            RunLoop.main.run(until: Date().addingTimeInterval(2))
            let p = Process()
            p.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
            p.arguments = ["-x", "-t", "png", f]
            do { try p.run(); p.waitUntilExit() } catch { print(error); exit(1) }
        }
        show()
        shoot(out.replacingOccurrences(of: ".png", with: "-bar.png"))
        box.stringValue = text
        fit(); ask()
        shoot(out)
        print("\(result.total) kết quả, \(String(format: "%.1f", result.ms)) ms; đầu tiên: \(result.hits.first?.path ?? "-"); cao \(panel.frame.height)")
    }
}

private final class Wallpaper: NSView {
    override func draw(_ r: NSRect) {
        NSGradient(colors: [.systemBlue, .systemPurple, .systemOrange])!.draw(in: bounds, angle: -40)
        let c: [NSColor] = [.systemTeal, .systemPink, .systemYellow, .systemGreen, .systemIndigo, .systemRed]
        for i in 0..<18 {
            c[i % 6].withAlphaComponent(0.75).setFill()
            let s = CGFloat(90 + (i * 67) % 240)
            NSBezierPath(ovalIn: NSRect(x: CGFloat((i * 311) % 1000) / 1000 * bounds.width - 60, y: CGFloat((i * 197) % 1000) / 1000 * bounds.height - 60, width: s, height: s)).fill()
        }
        NSColor.white.setStroke()
        for i in 0..<12 {
            let l = NSBezierPath(); l.lineWidth = 5
            l.move(to: NSPoint(x: 0, y: CGFloat(i) * 110 - 100)); l.line(to: NSPoint(x: bounds.width, y: CGFloat(i) * 110 + 60)); l.stroke()
        }
    }
}
