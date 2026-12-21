// A read-only check of the frontmost native window. Never raise or activate it.
import AppKit
import ApplicationServices

func emit(_ state: String, pid: pid_t = 0, observed: Bool = false) -> Never {
    let fields: [String: Any] = ["target_state": state, "target_pid": pid, "observed": observed]
    let data = try! JSONSerialization.data(withJSONObject: fields)
    print(String(decoding: data, as: UTF8.self))
    exit(0)
}

func read(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
    var value: CFTypeRef?
    guard AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success else { return nil }
    return value
}

func contains(_ root: AXUIElement, _ expected: String) -> Bool {
    var queue = [root]
    var cursor = 0
    while cursor < queue.count {
        let node = queue[cursor]
        cursor += 1
        if read(node, "AXSubrole") as? String == "AXSecureTextField" { continue }
        if read(node, "AXHidden") as? Bool == true { continue }
        if read(node, "AXRole") as? String == "AXStaticText",
           ["AXValue", "AXTitle"].contains(where: { (read(node, $0) as? String) == expected }) {
            return true
        }
        if queue.count < 800, let children = read(node, "AXChildren") as? [AXUIElement] {
            queue.append(contentsOf: children.prefix(800 - queue.count))
        }
    }
    return false
}

guard AXIsProcessTrusted() else { emit("accessibility_required") }
let input = FileHandle.standardInput.readDataToEndOfFile()
guard let request = try? JSONDecoder().decode([String: String].self, from: input),
      let title = request["window_title"], !title.isEmpty,
      let app = NSWorkspace.shared.frontmostApplication,
      let bundle = app.bundleIdentifier?.lowercased() else { emit("target_unavailable") }

let blocked = ["com.apple.terminal", "com.googlecode.iterm2", "com.apple.systempreferences",
               "com.apple.keychainaccess", "com.apple.passwords", "com.apple.securityagent"]
guard !blocked.contains(bundle), !bundle.hasPrefix("com.openai."),
      !bundle.contains("1password"), !bundle.contains("bitwarden") else { emit("unsupported_target") }
let pid = app.processIdentifier
let ax = AXUIElementCreateApplication(pid)
guard let windows = read(ax, "AXWindows") as? [AXUIElement] else { emit("target_unavailable") }
let targets = windows.filter {
    (read($0, "AXTitle") as? String) == title && (read($0, "AXMinimized") as? Bool) != true
}
guard targets.count == 1, let window = targets.first,
      let focused = read(ax, "AXFocusedWindow"), CFEqual(focused, window) else { emit("target_not_focused") }
let observed = request["expected_text"].map { contains(window, $0) } ?? false
guard !app.isTerminated, app.isActive, let current = read(ax, "AXFocusedWindow"),
      CFEqual(current, window) else { emit("target_changed") }
emit("matched", pid: pid, observed: observed)
