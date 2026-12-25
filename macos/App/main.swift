import AppKit
import Carbon.HIToolbox
import ServiceManagement

/// Phím tắt toàn hệ thống qua Carbon: không cần xin quyền Trợ năng.
final class HotKey {
    static var action: () -> Void = {}
    private static var ref: EventHotKeyRef?

    static func register() -> String {
        var spec = EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32(kEventHotKeyPressed))
        InstallEventHandler(GetApplicationEventTarget(), { _, _, _ in HotKey.action(); return noErr }, 1, &spec, nil, nil)
        let id = EventHotKeyID(signature: 0x5346_4E44, id: 1)
        for (mod, name) in [(optionKey, "⌥Space"), (controlKey | optionKey, "⌃⌥Space")] {
            if RegisterEventHotKey(UInt32(kVK_Space), UInt32(mod), id, GetApplicationEventTarget(), 0, &ref) == noErr { return name }
        }
        return ""
    }
}

final class AppDelegate: NSObject, NSApplicationDelegate, NSMenuDelegate {
    let engine = Engine(dir: NSHomeDirectory() + "/Library/Application Support/SuperFind")
    let apps = AppList()
    var ui: Controller!
    var item: NSStatusItem!
    let login = NSMenuItem(title: "Khởi động cùng máy", action: #selector(toggleLogin), keyEquivalent: "")

    func applicationDidFinishLaunching(_ n: Notification) {
        apps.refreshIfOld()
        ui = Controller(engine: engine, apps: apps)
        ui.onGrant = { [weak self] in self?.askAccess() }
        ui.hotkey = HotKey.register()
        HotKey.action = { [weak self] in self?.ui.toggle() }

        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.squareLength)
        item.button?.image = NSImage(systemSymbolName: "magnifyingglass", accessibilityDescription: "SuperFind")
        let m = NSMenu()
        m.delegate = self
        m.addItem(withTitle: "Mở SuperFind" + (ui.hotkey.isEmpty ? "" : "  " + ui.hotkey), action: #selector(show), keyEquivalent: "").target = self
        m.addItem(withTitle: "Quyền xem toàn bộ máy…", action: #selector(askAccess), keyEquivalent: "").target = self
        m.addItem(withTitle: "Quét lại", action: #selector(rescan), keyEquivalent: "").target = self
        login.target = self
        m.addItem(login)
        m.addItem(.separator())
        m.addItem(withTitle: "Thoát", action: #selector(quit), keyEquivalent: "").target = self
        item.menu = m

        // Quét khi chưa có quyền sẽ khiến macOS hỏi từng thư mục một, nên hỏi người dùng trước
        if Disk.hasFullAccess || UserDefaults.standard.bool(forKey: "limited") { engine.start(); ui.show() }
        else { askAccess() }
    }

    func applicationShouldHandleReopen(_ a: NSApplication, hasVisibleWindows: Bool) -> Bool { ui.show(); return false }
    func applicationWillTerminate(_ n: Notification) { engine.stop() }
    func menuNeedsUpdate(_ m: NSMenu) { login.state = SMAppService.mainApp.status == .enabled ? .on : .off }

    @objc func show() { ui.show() }
    @objc func rescan() { if engine.started { engine.rescan() } else { engine.start() } }
    @objc func quit() { NSApp.terminate(nil) }

    @objc func toggleLogin() {
        do { if SMAppService.mainApp.status == .enabled { try SMAppService.mainApp.unregister() } else { try SMAppService.mainApp.register() } }
        catch { alert("Không đổi được thiết lập khởi động", error.localizedDescription, ["OK"]) }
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
        ui.hide()
        if Disk.hasFullAccess {
            alert("SuperFind đã có quyền xem toàn bộ máy", "Nếu vừa cấp quyền, hãy thoát và mở lại SuperFind để quét thêm phần còn thiếu.", ["OK"])
            return
        }
        let r = alert("Cho SuperFind xem toàn bộ máy?",
                      "Trong Cài đặt hệ thống → Quyền riêng tư & Bảo mật → Truy cập toàn bộ ổ đĩa, bật SuperFind (chưa thấy thì bấm + để thêm), rồi mở lại app.\n\nApp chỉ đọc tên file để lập danh sách tìm kiếm và không gửi gì ra mạng.",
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
    Controller(engine: e, apps: list).snap(args[3], args[4])
    exit(0)
}
let delegate = AppDelegate()
app.delegate = delegate
app.run()
