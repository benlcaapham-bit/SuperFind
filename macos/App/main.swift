import AppKit
import Carbon.HIToolbox
import ServiceManagement

/// Phím tắt toàn hệ thống qua Carbon: không cần xin quyền Trợ năng.
final class HotKey {
    static var action: () -> Void = {}
    private static var ref: EventHotKeyRef?

    static let choices: [(name: String, mod: Int)] = [("⌥Space", optionKey), ("⌥⇧Space", optionKey | shiftKey), ("⌘⇧Space", cmdKey | shiftKey)]

    static func install() {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, _, _ in HotKey.action(); return noErr }, 1, &spec, nil, nil)
    }

    /// Đăng ký phím đã chọn trong menu; trả về tên phím, rỗng nếu không được.
    static func register(_ i: Int) -> String {
        if let r = ref { UnregisterEventHotKey(r); ref = nil }
        let c = choices[choices.indices.contains(i) ? i : 0]
        let id = EventHotKeyID(signature: 0x5346_4E44, id: 1)
        return RegisterEventHotKey(UInt32(kVK_Space), UInt32(c.mod), id, GetApplicationEventTarget(), 0, &ref) == noErr ? c.name : ""
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    let engine = Engine(dir: NSHomeDirectory() + "/Library/Application Support/SuperFind")
    let apps = AppList()
    var ui: Controller!
    var item: NSStatusItem!
    let open = NSMenuItem(title: "Mở SuperFind", action: #selector(show), keyEquivalent: "")
    let keys = NSMenu()
    let login = NSMenuItem(title: "Khởi động cùng máy", action: #selector(toggleLogin), keyEquivalent: "")

    func applicationDidFinishLaunching(_ n: Notification) {
        apps.refreshIfOld()
        ui = Controller(engine: engine, apps: apps)
        ui.onGrant = { [weak self] in self?.askAccess() }
        apps.onLoad = { [weak self] in self?.ui.ask() }
        HotKey.install()
        HotKey.action = { [weak self] in
            // Đang có hộp thoại thì đưa nó lên, vì lúc đó cửa sổ tìm kiếm không nhận phím
            if let w = NSApp.modalWindow { NSApp.activate(ignoringOtherApps: true); w.makeKeyAndOrderFront(nil); return }
            guard let me = self else { return }
            if me.ui.panel.isVisible { me.ui.toggle() } else { me.show() }
        }

        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = NSImage(systemSymbolName: "magnifyingglass", accessibilityDescription: "SuperFind")
        let m = NSMenu()
        m.delegate = self
        open.target = self
        m.addItem(open)
        for (i, c) in HotKey.choices.enumerated() {
            let k = keys.addItem(withTitle: c.name, action: #selector(pickKey), keyEquivalent: "")
            k.tag = i; k.target = self
        }
        m.addItem(withTitle: "Phím gọi nhanh", action: nil, keyEquivalent: "").submenu = keys
        useKey(UserDefaults.standard.integer(forKey: "hotkey"))
        m.addItem(withTitle: "Quyền xem toàn bộ máy…", action: #selector(askAccess), keyEquivalent: "").target = self
        m.addItem(withTitle: "Quét lại", action: #selector(rescan), keyEquivalent: "").target = self
        login.target = self
        m.addItem(login)
        m.addItem(.separator())
        m.addItem(withTitle: "Thoát", action: #selector(quit), keyEquivalent: "").target = self
        item.menu = m

        // Quét khi chưa có quyền sẽ khiến macOS hỏi từng thư mục một, nên hỏi người dùng trước
        if Disk.hasFullAccess { UserDefaults.standard.removeObject(forKey: "limited") }
        // Mở tự động lúc đăng nhập thì chạy ngầm, không giành bàn phím
        let ev = NSAppleEventManager.shared().currentAppleEvent
        let atLogin = ev?.eventID == AEEventID(kAEOpenApplication)
            && ev?.paramDescriptor(forKeyword: AEKeyword(keyAEPropData))?.enumCodeValue == OSType(keyAELaunchedAsLogInItem)
        if Disk.hasFullAccess || UserDefaults.standard.bool(forKey: "limited") {
            engine.start()
            if !atLogin { ui.show() }
        } else if !atLogin { askAccess() }
    }

    func useKey(_ i: Int) {
        ui.hotkey = HotKey.register(i)
        open.title = "Mở SuperFind" + (ui.hotkey.isEmpty ? "" : "  " + ui.hotkey)
        for k in keys.items { k.state = k.tag == i ? .on : .off }
    }
    @objc func pickKey(_ s: NSMenuItem) {
        UserDefaults.standard.set(s.tag, forKey: "hotkey")
        useKey(s.tag)
        if ui.hotkey.isEmpty { alert("Phím này đang bị chiếm", "Hãy chọn phím khác trong menu.", ["OK"]) }
        ui.ask()
    }

    /// Vừa được cấp quyền khi app đang chạy: quét ngay, không bắt mở lại app
    func useNewAccess() {
        if !Disk.hasFullAccess { return }
        if !engine.started { engine.start() } else if !engine.scanning && !engine.current.full && engine.current.count > 0 { engine.rescan() }
    }

    func applicationShouldHandleReopen(_ a: NSApplication, hasVisibleWindows: Bool) -> Bool { show(); return false }
    func applicationWillTerminate(_ n: Notification) { engine.stop() }
    func menuNeedsUpdate(_ m: NSMenu) { login.state = SMAppService.mainApp.status == .enabled ? .on : .off }

    @objc func show() { useNewAccess(); ui.show() }
    @objc func rescan() { if engine.started { engine.rescan() } else { engine.start() } }
    @objc func quit() { NSApp.terminate(nil) }

    @objc func toggleLogin() {
        do { if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() } else { try SMAppService.mainApp.register() } }
        catch { if SMAppService.mainApp.status != .requiresApproval { alert("Không đổi được thiết lập khởi động", error.localizedDescription, ["OK"]) } }
        if SMAppService.mainApp.status == .requiresApproval,
           alert("macOS cần bạn cho phép", "Hãy bật SuperFind trong Cài đặt hệ thống → Cài đặt chung → Mục đăng nhập.", ["Mở Cài đặt", "Để sau"]) == 0 {
            SMAppService.openSystemSettingsLoginItems()
        }
    }

    @discardableResult
    func alert(_ title: String, _ text: String, _ buttons: [String]) -> Int {
        let a = NSAlert()
        a.messageText = title; a.informativeText = text
        for b in buttons { a.addButton(withTitle: b) }
        NSApp.activate(ignoringOtherApps: true)
        return a.runModal().rawValue - NSApplication.ModalResponse.alertFirstButtonReturn.rawValue
    }

    @objc func askAccess() {
        ui.panel.orderOut(nil)
        if Disk.hasFullAccess {
            useNewAccess()
            alert("SuperFind đã có quyền xem toàn bộ máy", "Phần còn thiếu, nếu có, đang được quét thêm.", ["OK"])
            return
        }
        let r = alert("Cho SuperFind xem toàn bộ máy?",
                      "Trong Cài đặt hệ thống → Quyền riêng tư & Bảo mật → Truy cập toàn bộ ổ đĩa, bật SuperFind (chưa thấy thì bấm + để thêm), rồi mở lại app. Nếu SuperFind đã bật sẵn mà vẫn hỏi, hãy bấm − để xoá nó khỏi danh sách rồi thêm lại: việc này cần làm sau mỗi lần cập nhật app.\n\nApp chỉ đọc tên file để lập danh sách tìm kiếm và không gửi gì ra mạng.",
                      ["Mở Cài đặt", engine.started ? "Để sau" : "Chỉ quét phần được phép"])
        if r == 0 { NSWorkspace.shared.open(URL(string: "x-apple.systempreferences:com.apple.preference.security?Privacy_AllFiles")!) }
        else if !engine.started {
            UserDefaults.standard.set(true, forKey: "limited")
            engine.start(); ui.show()
        }
    }
}

Disk.neverDownload()
let app = NSApplication.shared
app.setActivationPolicy(.accessory)
let args = CommandLine.arguments
if args.count == 5 && args[1] == "--snap" { // --snap <thư mục cần quét> <từ khoá> <file png>
    let e = Engine(dir: NSTemporaryDirectory() + "superfind-snap")
    let ix = FileIndex()
    Scanner.scan(ix, root: args[2]) { false }
    ix.full = true
    e.use(ix)
    let list = AppList()
    list.load()
    e.pretendStarted()
    if ProcessInfo.processInfo.environment["DARK"] != nil { app.appearance = NSAppearance(named: .darkAqua) }
    let ui = Controller(engine: e, apps: list)
    ui.hotkey = "⌥Space"
    ui.snap(args[3], args[4])
    exit(0)
}
let delegate = AppDelegate()
app.delegate = delegate
app.run()
