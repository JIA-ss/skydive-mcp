import AppKit
import ApplicationServices

private func attribute(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
    var value: CFTypeRef?
    guard AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success else { return nil }
    return value
}

// Batch AX IPC within a single node. Keep value and child access behind
// the secure/hidden checks. An unsupported batch falls back to scalar reads.
private func attributes(_ element: AXUIElement, _ names: [String]) -> [Any?] {
    var values: CFArray?
    if AXUIElementCopyMultipleAttributeValues(element, names as CFArray, [], &values) == .success,
       let fields = values as? [Any], fields.count == names.count {
        return fields
    }
    return names.map { attribute(element, $0) }
}

struct Observation: Encodable {
    let target_state: String
    var target_pid: pid_t = 0
    var target_foreground = false
    var observed = false
    var matched_indices: [Int] = []
    var seen_markers: [Int] = []
    var activation_blocked = false
    var input_idle = WindowQuery.idle
}

struct Control: Codable {
    let name: String
    let state: String

    func matches(_ node: AXUIElement, role: String) -> Bool {
        func flag(_ key: String, _ expected: Bool) -> Bool {
            (attribute(node, key) as? Bool) == expected
        }
        switch state {
        case "enabled", "disabled": return flag("AXEnabled", state == "enabled")
        case "selected", "unselected": return flag("AXSelected", state == "selected")
        case "expanded", "collapsed": return flag("AXExpanded", state == "expanded")
        case "checked", "unchecked":
            guard ["AXCheckBox", "AXRadioButton", "AXSwitch"].contains(role) else { return false }
            return (attribute(node, "AXValue") as? NSNumber)?.intValue == (state == "checked" ? 1 : 0)
        case "editable", "read_only":
            guard ["AXTextField", "AXTextArea", "AXComboBox"].contains(role) else { return false }
            var writable = DarwinBoolean(false)
            guard AXUIElementIsAttributeSettable(node, "AXValue" as CFString, &writable) == .success else { return false }
            return (writable.boolValue && flag("AXEnabled", true)) == (state == "editable")
        default: return false
        }
    }
}

struct WindowQuery: Codable {
    let window_title: String
    let target_pid: pid_t?
    let expected_text: String?
    let expected_texts: [String]?
    let expected_control: Control?
    let progress_markers: [String]?

    static var idle: Bool {
        let input: [CGEventType] = [.keyDown, .leftMouseDown, .rightMouseDown, .leftMouseDragged,
                                    .rightMouseDragged, .mouseMoved, .scrollWheel]
        return input.allSatisfy {
            CGEventSource.secondsSinceLastEventType(.combinedSessionState, eventType: $0) > 0.45
        }
    }

    // Keep values of editable controls out of observations. Reject ambiguous control names.
    private func scan(_ root: AXUIElement, _ result: inout Observation) {
        let expected = expected_texts ?? expected_text.map { [$0] } ?? []
        let markers = progress_markers ?? []
        if expected.isEmpty && markers.isEmpty && expected_control == nil { return }
        var found = Set<Int>(), seen = Set<Int>(), controls = 0, met = false, truncated = false
        var queue = [root], cursor = 0
        while cursor < queue.count {
            let node = queue[cursor]
            cursor += 1
            let identity = attributes(node, ["AXRole", "AXSubrole", "AXHidden"])
            let role = identity[0] as? String ?? ""
            if role == "AXSecureTextField" || identity[1] as? String == "AXSecureTextField" ||
                identity[2] as? Bool == true { continue }
            let fields = attributes(node, role == "AXStaticText"
                ? ["AXChildren", "AXTitle", "AXDescription", "AXValue"]
                : ["AXChildren", "AXTitle", "AXDescription"])
            let labels = fields.dropFirst().compactMap { $0 as? String }
            if role != "AXWindow" {
                for label in labels {
                    if let i = expected.firstIndex(of: label) { found.insert(i + 1) }
                    if let i = markers.firstIndex(of: label) { seen.insert(i + 1) }
                }
                if let control = expected_control, labels.contains(control.name) {
                    controls += 1
                    met = control.matches(node, role: role)
                }
            }
            if expected_control == nil && found.count == expected.count && seen.count == markers.count { break }
            if let children = fields[0] as? [AXUIElement] {
                let room = 1200 - queue.count
                if children.count > room { truncated = true }
                queue.append(contentsOf: children.prefix(room))
            }
        }
        result.matched_indices = found.sorted()
        result.seen_markers = seen.sorted()
        result.observed = expected_control == nil ? !expected.isEmpty && found.count == expected.count
                                                : controls == 1 && met && !truncated
    }

    private func allowed(_ app: NSRunningApplication) -> Bool {
        let blocked = ["com.apple.terminal", "com.googlecode.iterm2", "com.apple.systempreferences",
                       "com.apple.keychainaccess", "com.apple.passwords", "com.apple.securityagent",
                       "com.mitchellh.ghostty", "dev.warp.warp-stable", "org.alacritty", "net.kovidgoyal.kitty"]
        guard let bundle = app.bundleIdentifier?.lowercased() else { return false }
        return !app.isHidden && !app.isTerminated && !blocked.contains(bundle) && !bundle.hasPrefix("com.openai.")
            && !["1password","bitwarden","keepass","lastpass"].contains { bundle.contains($0) }
    }

    func inspect(visible: Bool = false, activate: Bool = false) -> Observation {
        guard AXIsProcessTrusted() else { return Observation(target_state: "accessibility_required") }
        guard !window_title.isEmpty else { return Observation(target_state: "target_unavailable") }
        let apps: [NSRunningApplication]
        if let pid = target_pid, let app = NSRunningApplication(processIdentifier: pid) {
            apps = [app]
        } else if target_pid != nil {
            return Observation(target_state: "target_changed")
        } else if visible {
            apps = NSWorkspace.shared.runningApplications.filter { $0.activationPolicy == .regular }
        } else {
            apps = [NSWorkspace.shared.frontmostApplication].compactMap { $0 }
        }
        var matches: [(NSRunningApplication, AXUIElement, AXUIElement)] = []
        for app in apps where allowed(app) {
            let ax = AXUIElementCreateApplication(app.processIdentifier)
            AXUIElementSetMessagingTimeout(ax, 0.4)
            guard let windows = attribute(ax, "AXWindows") as? [AXUIElement] else { continue }
            for w in windows where attribute(w, "AXTitle") as? String == window_title &&
                (attribute(w, "AXMinimized") as? Bool) != true {
                matches.append((app, ax, w))
            }
        }
        guard matches.count == 1, let (app, ax, window) = matches.first else {
            return Observation(target_state: "target_not_unique_or_hidden")
        }
        func focused() -> Bool {
            guard let current = attribute(ax, "AXFocusedWindow"),
                  NSWorkspace.shared.frontmostApplication?.processIdentifier == app.processIdentifier else { return false }
            return CFEqual(current, window)
        }
        if activate && !focused() {
            guard target_pid == app.processIdentifier, Self.idle else {
                return Observation(target_state: "target_not_focused", activation_blocked: true)
            }
            // The stdio helper has no key window to transfer. Ask AX to bring the
            // specific application and window forward, then verify both observations.
            _ = NSApplication.shared
            app.activate(options: [])
            AXUIElementSetAttributeValue(ax, kAXFrontmostAttribute as CFString, kCFBooleanTrue)
            AXUIElementPerformAction(window, kAXRaiseAction as CFString)
            AXUIElementSetAttributeValue(window, kAXMainAttribute as CFString, kCFBooleanTrue)
            AXUIElementSetAttributeValue(window, kAXFocusedAttribute as CFString, kCFBooleanTrue)
            for _ in 0..<30 {
                RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.035))
                if focused() { break }
            }
        }
        if !visible && !focused() {
            return Observation(target_state: "target_not_focused", activation_blocked: activate)
        }
        var result = Observation(target_state: "matched", target_pid: app.processIdentifier)
        scan(window, &result)
        result.target_foreground = focused()
        guard allowed(app), visible || result.target_foreground,
              attribute(window, "AXTitle") as? String == window_title,
              attribute(window, "AXMinimized") as? Bool != true else {
            return Observation(target_state: "target_changed")
        }
        return result
    }
}
