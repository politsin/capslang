import Cocoa
import Carbon

struct Problem: LocalizedError {
    let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

enum Layout {
    static func id(_ source: TISInputSource) -> String {
        let value = TISGetInputSourceProperty(source, kTISPropertyInputSourceID)!
        return Unmanaged<CFString>.fromOpaque(value).takeUnretainedValue() as String
    }

    static func current() -> String {
        id(TISCopyCurrentKeyboardInputSource().takeRetainedValue())
    }

    static func advance() throws {
        let filter = [kTISPropertyInputSourceType as String: kTISTypeKeyboardLayout!,
                      kTISPropertyInputSourceIsSelectCapable as String: kCFBooleanTrue!] as [String: Any]
        let sources = TISCreateInputSourceList(filter as CFDictionary, false)
            .takeRetainedValue() as! [TISInputSource]
        guard sources.count >= 2 else { throw Problem("Добавьте вторую раскладку в настройках клавиатуры.") }
        let active = current()
        let index = sources.firstIndex { id($0) == active } ?? -1
        guard TISSelectInputSource(sources[(index + 1) % sources.count]) == noErr else {
            throw Problem("macOS не удалось сменить раскладку.")
        }
    }
}

enum Mapping {
    typealias Rule = [String: UInt64]
    static let source = "HIDKeyboardModifierMappingSrc"
    static let destination = "HIDKeyboardModifierMappingDst"
    static let rule: Rule = [source: 0x700000039, destination: 0x70000006D] // Caps Lock → F18

    static func hidutil(_ args: [String]) throws -> Data {
        let task = Process()
        task.executableURL = URL(fileURLWithPath: "/usr/bin/hidutil")
        task.arguments = ["property"] + args
        let output = Pipe()
        task.standardOutput = output
        try task.run()
        let data = output.fileHandleForReading.readDataToEndOfFile()
        task.waitUntilExit()
        guard task.terminationStatus == 0 else { throw Problem("Ошибка hidutil.") }
        return data
    }

    static func read() throws -> [Rule] {
        let data = try hidutil(["--get", "UserKeyMapping"])
        if String(decoding: data, as: UTF8.self).trimmingCharacters(in: .whitespacesAndNewlines) == "(null)" {
            return []
        }
        let plist = try PropertyListSerialization.propertyList(from: data, format: nil)
        guard let rows = plist as? [[String: String]] else { throw Problem("Неизвестный формат UserKeyMapping.") }
        return try rows.map { row in
            try row.mapValues {
                guard let value = UInt64($0) else { throw Problem("Неизвестный код клавиши.") }
                return value
            }
        }
    }

    static func set(_ enabled: Bool) throws {
        var rules = try read()
        if rules.contains(rule) == enabled { return }
        if enabled {
            guard !rules.contains(where: { $0[source] == rule[source] || $0[destination] == rule[destination] }) else {
                throw Problem("Caps Lock или F18 уже переназначена в hidutil.")
            }
            rules.append(rule)
        } else {
            rules.removeAll { $0 == rule }
        }
        let json = try JSONSerialization.data(withJSONObject: ["UserKeyMapping": rules])
        _ = try hidutil(["--set", String(decoding: json, as: UTF8.self)])
        guard try read().contains(rule) == enabled else {
            throw Problem("macOS отклонила переназначение Caps Lock.")
        }
    }
}

final class Controller: NSObject, NSApplicationDelegate {
    private var item: NSStatusItem!
    private var active = false
    private var pressed = false
    private let modifiers: NSEvent.ModifierFlags = [.shift, .control, .option, .command]

    func applicationDidFinishLaunching(_ notification: Notification) {
        item = NSStatusBar.system.statusItem(withLength: NSStatusItem.variableLength)
        item.button?.image = NSImage(systemSymbolName: "capslock", accessibilityDescription: "CapsLang")
        item.button?.toolTip = "CapsLang"
        let menu = NSMenu()
        menu.addItem(withTitle: "Сменить раскладку", action: #selector(change), keyEquivalent: "").target = self
        menu.addItem(.separator())
        menu.addItem(withTitle: "Выйти из CapsLang", action: #selector(quit), keyEquivalent: "q").target = self
        item.menu = menu
        do {
            try registerKeys()
            try Mapping.set(true)
            active = true
            NSWorkspace.shared.notificationCenter.addObserver(self, selector: #selector(wake),
                name: NSWorkspace.didWakeNotification, object: nil)
        } catch {
            report(error)
            quit()
        }
    }

    private func registerKeys() throws {
        var events = [kEventHotKeyPressed, kEventHotKeyReleased].map {
            EventTypeSpec(eventClass: OSType(kEventClassKeyboard), eventKind: UInt32($0))
        }
        let result = InstallEventHandler(GetApplicationEventTarget(), { _, event, context in
            guard let context else { return OSStatus(eventNotHandledErr) }
            let controller = Unmanaged<Controller>.fromOpaque(context).takeUnretainedValue()
            controller.keyChanged(GetEventKind(event) == kEventHotKeyPressed)
            return noErr
        }, 2, &events, Unmanaged.passUnretained(self).toOpaque(), nil)
        guard result == noErr else { throw Problem("Ошибка регистрации обработчика клавиш.") }
        let flags = [shiftKey, controlKey, optionKey, cmdKey]
        var combinations = [0]
        for flag in flags { combinations += combinations.map { $0 | flag } }
        for mask in combinations {
            var key: EventHotKeyRef?
            let id = EventHotKeyID(signature: 0x434C4E47, id: UInt32(mask))
            guard RegisterEventHotKey(UInt32(kVK_F18), UInt32(mask), id,
                    GetApplicationEventTarget(), 0, &key) == noErr else {
                throw Problem("Сочетание с F18 занято другой программой.")
            }
        }
    }

    func keyChanged(_ down: Bool) {
        guard down != pressed else { return }
        pressed = down
        if down { waitForModifiers(until: ProcessInfo.processInfo.systemUptime + 1) }
    }

    private func waitForModifiers(until deadline: TimeInterval) {
        guard ProcessInfo.processInfo.systemUptime <= deadline else { return }
        if NSEvent.modifierFlags.intersection(modifiers).isEmpty {
            change()
        } else {
            DispatchQueue.main.asyncAfter(deadline: .now() + 0.02) { self.waitForModifiers(until: deadline) }
        }
    }

    @objc func change() {
        do { try Layout.advance() } catch { report(error) }
    }

    @objc func wake() {
        pressed = false
        do { try Mapping.set(true) } catch { report(error) }
    }

    func report(_ error: Error) {
        let alert = NSAlert(error: error)
        alert.runModal()
    }

    @objc func quit() { NSApp.terminate(nil) }

    func applicationWillTerminate(_ notification: Notification) {
        guard active else { return }
        do { try Mapping.set(false) } catch { report(error) }
    }
}

let app = NSApplication.shared
let controller = Controller()
app.delegate = controller
// Route SIGTERM through normal AppKit cleanup.
signal(SIGTERM, SIG_IGN)
let termination = DispatchSource.makeSignalSource(signal: SIGTERM, queue: .main)
termination.setEventHandler { controller.quit() }
termination.resume()
app.run()
