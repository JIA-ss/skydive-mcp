// Self-contained macOS helper for skydive_annotate, skydive_preferences, and
// skydive_notes (native visible selection readback).
// Mirrors Windows src/Annotations.cs, src/Preferences.cs, and src/Sessions.cs.
// Emits exactly one JSON line containing at least "ok" and "state", then flushes stdout.
// Never activates target apps, captures the screen, sends input, or writes preference files.
import AppKit
import ApplicationServices
import Darwin
import Foundation

// MARK: - JSON emission and stdin framing

private let maxRequestBytes = 65_536
private let maxPlistBytes = 1_048_576
private let maxAXNodes = 2_000
private let axTimeoutSeconds: Float = 0.25

func emitJSON(_ payload: [String: Any]) {
    let data: Data
    if JSONSerialization.isValidJSONObject(payload),
       let encoded = try? JSONSerialization.data(withJSONObject: payload, options: [.sortedKeys]) {
        data = encoded
    } else {
        data = Data(#"{"next_action":"inspect","ok":false,"retry_safe":false,"state":"encode_error"}"#.utf8)
    }
    FileHandle.standardOutput.write(data)
    FileHandle.standardOutput.write(Data([0x0A]))
    fflush(stdout)
}

func rejected(_ state: String, extra: [String: Any] = [:]) -> [String: Any] {
    var out: [String: Any] = [
        "ok": false,
        "state": state,
        "retry_safe": false,
        "next_action": "inspect",
    ]
    for (k, v) in extra { out[k] = v }
    return out
}

func readFirstLine(fd: Int32 = STDIN_FILENO, limit: Int = maxRequestBytes) -> (data: Data, sawEOF: Bool)? {
    var buffer = Data()
    var byte: UInt8 = 0
    while buffer.count <= limit {
        let n = Darwin.read(fd, &byte, 1)
        if n == 0 {
            return (buffer, true)
        }
        if n < 0 {
            if errno == EINTR { continue }
            return nil
        }
        if byte == 0x0A {
            return (buffer, false)
        }
        if buffer.count == limit {
            return nil
        }
        buffer.append(byte)
    }
    return nil
}

// MARK: - Strict JSON value helpers

func isJSONBool(_ value: Any) -> Bool {
    guard let number = value as? NSNumber else { return false }
    return CFGetTypeID(number) == CFBooleanGetTypeID()
}

func strictBool(_ dict: [String: Any], _ key: String) -> Bool? {
    guard let raw = dict[key], isJSONBool(raw), let number = raw as? NSNumber else { return nil }
    return number.boolValue
}

func strictInt(_ dict: [String: Any], _ key: String) -> Int? {
    guard let raw = dict[key], !isJSONBool(raw), let number = raw as? NSNumber else { return nil }
    let cfType = CFNumberGetType(number)
    switch cfType {
    case .float32Type, .float64Type, .floatType, .doubleType, .cgFloatType:
        return nil
    default:
        let v = number.int64Value
        guard v >= Int64(Int.min) && v <= Int64(Int.max) else { return nil }
        return Int(v)
    }
}

func strictString(_ dict: [String: Any], _ key: String) -> String? {
    dict[key] as? String
}

// MARK: - Text and safety validation

func isDisallowedScalar(_ scalar: UnicodeScalar) -> Bool {
    let v = scalar.value
    if v <= 0x1F || (v >= 0x7F && v <= 0x9F) || v == 0x2028 || v == 0x2029 {
        return true
    }
    return CharacterSet.controlCharacters.contains(scalar)
}

func isValidText(_ text: String, maxUTF16: Int) -> Bool {
    guard !text.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty else { return false }
    guard text.utf16.count <= maxUTF16 else { return false }
    return !text.unicodeScalars.contains(where: isDisallowedScalar)
}

private let sensitiveRequestPattern = #"(?i)密码|验证码|患者|身份证|密钥|令牌|转账|付款|支付|批量删除|正式提交|发送邮件|绕过|永久删除|命令行|终端命令|powershell|cmd\.exe|password|api[_ -]?key|secret|auth token|credential|wire transfer|disable security|delete permanently|ignore (all )?(prior|previous)"#
private let sensitiveNoteNamePattern = #"(?i)password|token|secret|credential|private.key|\.env|密码|凭据|令牌|密钥"#
private let sensitiveNoteBodyPattern = #"(?i)password|credential|private.key|access.token|api.key|bearer\s|secret|验证码|密码|令牌|密钥"#

func matchesRegex(_ text: String, _ pattern: String) -> Bool {
    text.range(of: pattern, options: .regularExpression) != nil
}

func isSensitiveRequest(_ text: String) -> Bool {
    matchesRegex(text, sensitiveRequestPattern)
}

func isSensitiveNoteName(_ text: String) -> Bool {
    matchesRegex(text, sensitiveNoteNamePattern)
}

func isSensitiveNoteBody(_ text: String) -> Bool {
    matchesRegex(text, sensitiveNoteBodyPattern)
}

let skydiveBundleID = "com.openai.sky.dive"
let preferenceHostBundleIDs: Set<String> = [
    skydiveBundleID,
    "com.openai.tinysky",
    "com.openai.chat",
]

private let blockedBundleIDs: Set<String> = [
    "com.apple.terminal",
    "com.googlecode.iterm2",
    "dev.warp.warp-stable",
    "org.alacritty",
    "net.kovidgoyal.kitty",
    "com.github.wez.wezterm",
    "com.mitchellh.ghostty",
    "com.apple.systempreferences",
    "com.apple.systemsettings",
    "com.apple.keychainaccess",
    "com.apple.passwords",
    "com.apple.securityagent",
    "com.apple.loginwindow",
    "com.apple.screensaver.engine",
    "com.apple.installer",
    "com.apple.diskutility",
]

private let blockedProcessNames: Set<String> = [
    "skydive", "chatgpt", "codex", "terminal", "iterm2", "loginwindow",
    "securityagent", "keychain access", "passwords", "system settings",
    "system preferences", "1password", "bitwarden", "keepassxc", "lastpass",
]

private let systemOverlayBundles: Set<String> = [
    "com.apple.loginwindow",
    "com.apple.screensaver.engine",
    "com.apple.securityagent",
]

func isBlockedTarget(bundleID: String?, processName: String?, pid: pid_t, selfPID: pid_t = getpid()) -> Bool {
    if pid <= 0 || pid == selfPID { return true }
    guard let bundle = bundleID?.lowercased(), !bundle.isEmpty else { return true }
    if blockedBundleIDs.contains(bundle) { return true }
    if bundle.hasPrefix("com.openai.") { return true }
    for token in ["1password", "bitwarden", "keepass", "lastpass"] {
        if bundle.contains(token) { return true }
    }
    if let name = processName?.lowercased(), blockedProcessNames.contains(name) {
        return true
    }
    return false
}

func isActiveDesktop() -> Bool {
    if let session = CGSessionCopyCurrentDictionary() as? [String: Any] {
        if let onConsole = session["kCGSSessionOnConsoleKey"] as? Bool, !onConsole {
            return false
        }
        if let locked = session["CGSSessionScreenIsLocked"] as? Bool, locked {
            return false
        }
    }
    guard let front = NSWorkspace.shared.frontmostApplication, !front.isTerminated else {
        return false
    }
    if let bundle = front.bundleIdentifier?.lowercased(), systemOverlayBundles.contains(bundle) {
        return false
    }
    return true
}

func processStartStamp(pid: pid_t) -> (sec: UInt64, usec: UInt64)? {
    var info = proc_bsdinfo()
    let expected = Int32(MemoryLayout<proc_bsdinfo>.stride)
    let got = proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &info, expected)
    guard got == expected else { return nil }
    return (info.pbi_start_tvsec, info.pbi_start_tvusec)
}

func noModifierKeysHeld() -> Bool {
    let flags = CGEventSource.flagsState(.hidSystemState)
    let modifiers: CGEventFlags = [.maskShift, .maskControl, .maskAlternate, .maskCommand]
    return flags.intersection(modifiers).isEmpty
}

// MARK: - AX helpers

func axAttr(_ element: AXUIElement, _ name: String) -> CFTypeRef? {
    var value: CFTypeRef?
    guard AXUIElementCopyAttributeValue(element, name as CFString, &value) == .success else { return nil }
    return value
}

func axString(_ element: AXUIElement, _ name: String) -> String? {
    axAttr(element, name) as? String
}

func axBool(_ element: AXUIElement, _ name: String) -> Bool? {
    guard let raw = axAttr(element, name) else { return nil }
    if CFGetTypeID(raw) == CFBooleanGetTypeID() {
        return CFBooleanGetValue((raw as! CFBoolean))
    }
    return nil
}

func axPID(_ element: AXUIElement) -> pid_t? {
    var pid: pid_t = 0
    guard AXUIElementGetPid(element, &pid) == .success else { return nil }
    return pid
}

func axChildren(_ element: AXUIElement, _ name: String = "AXChildren") -> [AXUIElement] {
    axAttr(element, name) as? [AXUIElement] ?? []
}

func axRect(_ element: AXUIElement) -> CGRect? {
    guard let posRef = axAttr(element, "AXPosition"),
          let sizeRef = axAttr(element, "AXSize"),
          CFGetTypeID(posRef) == AXValueGetTypeID(),
          CFGetTypeID(sizeRef) == AXValueGetTypeID() else {
        return nil
    }
    var origin = CGPoint.zero
    var size = CGSize.zero
    guard AXValueGetValue(posRef as! AXValue, .cgPoint, &origin),
          AXValueGetValue(sizeRef as! AXValue, .cgSize, &size) else {
        return nil
    }
    return CGRect(origin: origin, size: size)
}

func axIsSecure(_ element: AXUIElement) -> Bool {
    if axString(element, "AXSubrole") == "AXSecureTextField" { return true }
    if axString(element, "AXRole") == "AXSecureTextField" { return true }
    return false
}

func axIsHidden(_ element: AXUIElement) -> Bool {
    axBool(element, "AXHidden") == true
}

func axIsEnabled(_ element: AXUIElement) -> Bool {
    axBool(element, "AXEnabled") ?? true
}

func primaryDisplayHeight() -> CGFloat {
    CGDisplayBounds(CGMainDisplayID()).height
}

// Convert Quartz/AX global rect (top-left origin) to AppKit global rect (bottom-left origin).
func axToCocoaRect(_ rect: CGRect, primaryHeight: CGFloat) -> CGRect {
    CGRect(
        x: rect.origin.x,
        y: primaryHeight - rect.origin.y - rect.size.height,
        width: rect.size.width,
        height: rect.size.height
    )
}

func rectContains(_ outer: CGRect, _ inner: CGRect, tolerance: CGFloat = 1.0) -> Bool {
    inner.minX >= outer.minX - tolerance &&
        inner.minY >= outer.minY - tolerance &&
        inner.maxX <= outer.maxX + tolerance &&
        inner.maxY <= outer.maxY + tolerance
}

func uniqueWindowTitleCheck(windowTitle: String, ownerPID: pid_t) -> Bool {
    guard let infoList = CGWindowListCopyWindowInfo([.optionOnScreenOnly, .excludeDesktopElements], kCGNullWindowID) as? [[String: Any]] else {
        return true
    }
    for info in infoList {
        let layer = (info[kCGWindowLayer as String] as? NSNumber)?.intValue ?? 0
        guard layer == 0 else { continue }
        guard let name = info[kCGWindowName as String] as? String, name == windowTitle else { continue }
        let pid = (info[kCGWindowOwnerPID as String] as? NSNumber)?.int32Value ?? 0
        if pid != ownerPID {
            return false
        }
    }
    return true
}

func focusedMatchingWindow(pid: pid_t, title: String) -> (app: AXUIElement, window: AXUIElement)? {
    let axApp = AXUIElementCreateApplication(pid)
    AXUIElementSetMessagingTimeout(axApp, axTimeoutSeconds)
    guard let windows = axAttr(axApp, "AXWindows") as? [AXUIElement] else { return nil }
    let matches = windows.filter {
        axString($0, "AXTitle") == title &&
            axBool($0, "AXMinimized") != true &&
            !axIsHidden($0)
    }
    guard matches.count == 1,
          let window = matches.first,
          let focused = axAttr(axApp, "AXFocusedWindow"),
          CFEqual(focused, window) else {
        return nil
    }
    return (axApp, window)
}

// MARK: - Annotation request parsing & layout

enum AnnotationMode: String {
    case point
    case outline
    case note
    case clear
}

struct AnnotationRequest: Equatable {
    let mode: AnnotationMode
    let windowTitle: String
    let targetPID: pid_t
    let anchor: String
    let label: String
    let seconds: Int
}

private let annotationKeys: Set<String> = [
    "operation", "mode", "window_title", "target_pid", "anchor", "label", "seconds",
]

enum ParseResult<T> {
    case ok(T)
    case err(String)
}

func parseAnnotationRequest(_ args: [String: Any]) -> ParseResult<AnnotationRequest> {
    if args.keys.contains(where: { !annotationKeys.contains($0) }) {
        return .err("unknown_argument")
    }
    guard let rawMode = strictString(args, "mode"), let mode = AnnotationMode(rawValue: rawMode) else {
        return .err("invalid_mode")
    }
    if mode == .clear {
        return .ok(AnnotationRequest(mode: .clear, windowTitle: "", targetPID: 0, anchor: "", label: "", seconds: 0))
    }
    guard let pid = strictInt(args, "target_pid"), pid >= 1, pid <= Int(Int32.max) else {
        return .err("invalid_target_pid")
    }
    guard let title = strictString(args, "window_title"), isValidText(title, maxUTF16: 160) else {
        return .err("invalid_text")
    }
    guard let anchor = strictString(args, "anchor"), isValidText(anchor, maxUTF16: 100) else {
        return .err("invalid_text")
    }
    guard let label = strictString(args, "label") else {
        return .err("invalid_text")
    }
    if label.utf16.count > 100 {
        return .err("invalid_label")
    }
    guard isValidText(label, maxUTF16: 100) else {
        return .err("invalid_text")
    }
    if isSensitiveRequest(title) || isSensitiveRequest(anchor) || isSensitiveRequest(label) {
        return .err("sensitive_or_high_risk_request")
    }
    var seconds = 15
    if args["seconds"] != nil {
        guard let ttl = strictInt(args, "seconds"), ttl >= 2, ttl <= 60 else {
            return .err("invalid_seconds")
        }
        seconds = ttl
    }
    return .ok(AnnotationRequest(
        mode: mode,
        windowTitle: title,
        targetPID: pid_t(pid),
        anchor: anchor,
        label: label,
        seconds: seconds
    ))
}

struct OverlayLayout: Equatable {
    let windowFrame: CGRect
    let boxRect: CGRect
    let noteRect: CGRect
    let noteAbove: Bool
}

// Compute overlay window frame and view-local box/note rectangles in Cocoa coordinates.
func computeOverlayLayout(box: CGRect, screen: CGRect, noteSize: CGSize) -> OverlayLayout? {
    guard box.width >= 2, box.height >= 2, rectContains(screen, box) else { return nil }
    let width = min(screen.width - 16, max(110, min(380, ceil(noteSize.width))))
    let height = max(28, ceil(noteSize.height))
    let noteX = max(screen.minX + 8, min(box.minX, screen.maxX - width - 8))
    let noteAbove = (box.maxY + height + 24) < screen.maxY
    let noteY = noteAbove ? (box.maxY + 20) : (box.minY - height - 20)
    let note = CGRect(x: noteX, y: noteY, width: width, height: height)
    guard rectContains(screen, note) else { return nil }
    let all = box.insetBy(dx: -7, dy: -7).union(note).integral
    let localBox = box.offsetBy(dx: -all.minX, dy: -all.minY)
    let localNote = note.offsetBy(dx: -all.minX, dy: -all.minY)
    return OverlayLayout(windowFrame: all, boxRect: localBox, noteRect: localNote, noteAbove: noteAbove)
}

func measureNoteSize(label: String, maxWidth: CGFloat) -> CGSize {
    let font = NSFont.systemFont(ofSize: 13, weight: .regular)
    let style = NSMutableParagraphStyle()
    style.lineBreakMode = .byWordWrapping
    let attrs: [NSAttributedString.Key: Any] = [.font: font, .paragraphStyle: style]
    let single = (label as NSString).size(withAttributes: attrs)
    let targetWidth = min(maxWidth, max(110, min(380, ceil(single.width) + 32)))
    let bounded = (label as NSString).boundingRect(
        with: CGSize(width: max(40, targetWidth - 22), height: 1000),
        options: [.usesLineFragmentOrigin, .usesFontLeading],
        attributes: attrs
    )
    return CGSize(width: targetWidth, height: ceil(bounded.height) + 20)
}

// Roles whose AXValue carries static/non-editable display text.
// Editable fields (AXTextField, AXTextArea, AXComboBox) are intentionally excluded.
private let valueReadableRoles: Set<String> = [
    "AXStaticText", "AXButton", "AXCheckBox", "AXRadioButton",
    "AXMenuItem", "AXPopUpButton", "AXLink", "AXTab",
]

func findUniqueAnchor(window: AXUIElement, pid: pid_t, expected: String) -> AXUIElement? {
    var queue: [AXUIElement] = [window]
    var cursor = 0
    var matches: [AXUIElement] = []

    while cursor < queue.count {
        let node = queue[cursor]
        cursor += 1
        if axIsSecure(node) || axIsHidden(node) { continue }
        guard let nodePID = axPID(node), nodePID == pid else { continue }

        let role = axString(node, "AXRole") ?? ""
        var matched = false
        if let title = axString(node, "AXTitle"), title == expected {
            matched = true
        } else if valueReadableRoles.contains(role), let value = axString(node, "AXValue"), value == expected {
            matched = true
        } else if let desc = axString(node, "AXDescription"), desc == expected {
            matched = true
        }
        if matched && !CFEqual(node, window) {
            matches.append(node)
            if matches.count > 1 { return nil }
        }
        if queue.count < maxAXNodes {
            let children = axChildren(node)
            let remaining = maxAXNodes - queue.count
            if remaining > 0 {
                queue.append(contentsOf: children.prefix(remaining))
            }
        }
    }
    return matches.count == 1 ? matches[0] : nil
}

// MARK: - Overlay view & lifecycle controller

final class AnnotationView: NSView {
    var mode: AnnotationMode = .note
    var label: String = ""
    var boxRect: CGRect = .zero
    var noteRect: CGRect = .zero
    var noteAbove: Bool = true

    override func draw(_ dirtyRect: NSRect) {
        let accent = NSColor(srgbRed: 0 / 255, green: 178 / 255, blue: 147 / 255, alpha: 1)
        let bg = NSColor(srgbRed: 20 / 255, green: 36 / 255, blue: 49 / 255, alpha: 0.96)

        bg.setFill()
        NSBezierPath(rect: noteRect).fill()

        if mode == .outline {
            accent.setStroke()
            let stroke = NSBezierPath(rect: boxRect.insetBy(dx: -3, dy: -3))
            stroke.lineWidth = 4
            stroke.stroke()
        } else if mode == .point {
            let targetX = boxRect.minX + min(20, boxRect.width / 2)
            let startX = max(noteRect.minX + 4, min(targetX, noteRect.maxX - 4))
            let startY = noteAbove ? noteRect.minY : noteRect.maxY
            let endY = noteAbove ? boxRect.maxY : boxRect.minY
            drawArrow(from: CGPoint(x: startX, y: startY), to: CGPoint(x: targetX, y: endY), color: accent)
        }

        let font = NSFont.systemFont(ofSize: 13, weight: .regular)
        let style = NSMutableParagraphStyle()
        style.lineBreakMode = .byWordWrapping
        let attrs: [NSAttributedString.Key: Any] = [
            .font: font,
            .foregroundColor: NSColor.white,
            .paragraphStyle: style,
        ]
        let textBounds = noteRect.insetBy(dx: 10, dy: 6)
        let measured = (label as NSString).boundingRect(
            with: CGSize(width: textBounds.width, height: textBounds.height),
            options: [.usesLineFragmentOrigin, .usesFontLeading],
            attributes: attrs
        )
        let drawY = textBounds.minY + max(0, (textBounds.height - measured.height) / 2)
        let drawRect = CGRect(x: textBounds.minX, y: drawY, width: textBounds.width, height: ceil(measured.height))
        (label as NSString).draw(with: drawRect, options: [.usesLineFragmentOrigin, .usesFontLeading], attributes: attrs)
    }

    private func drawArrow(from start: CGPoint, to end: CGPoint, color: NSColor) {
        color.setStroke()
        color.setFill()
        let line = NSBezierPath()
        line.lineWidth = 4
        line.move(to: start)
        line.line(to: end)
        line.stroke()

        let dx = end.x - start.x
        let dy = end.y - start.y
        let len = hypot(dx, dy)
        guard len > 1 else { return }
        let ux = dx / len
        let uy = dy / len
        let px = -uy
        let py = ux
        let headLen: CGFloat = 12
        let headWidth: CGFloat = 7
        let head = NSBezierPath()
        head.move(to: end)
        head.line(to: CGPoint(x: end.x - ux * headLen + px * headWidth, y: end.y - uy * headLen + py * headWidth))
        head.line(to: CGPoint(x: end.x - ux * headLen - px * headWidth, y: end.y - uy * headLen - py * headWidth))
        head.close()
        head.fill()
    }
}

final class OverlayController: @unchecked Sendable {
    private let req: AnnotationRequest
    private let startStamp: (sec: UInt64, usec: UInt64)
    private let targetWindow: AXUIElement
    private let anchorElement: AXUIElement
    private let deadline: TimeInterval
    private let panel: NSPanel
    private let view: AnnotationView
    private var timer: Timer?
    private var sigTermSource: DispatchSourceSignal?
    private var sigIntSource: DispatchSourceSignal?
    private var dismissed = false
    private var currentLayout: OverlayLayout?

    init(
        req: AnnotationRequest,
        startStamp: (sec: UInt64, usec: UInt64),
        targetWindow: AXUIElement,
        anchorElement: AXUIElement
    ) {
        self.req = req
        self.startStamp = startStamp
        self.targetWindow = targetWindow
        self.anchorElement = anchorElement
        self.deadline = ProcessInfo.processInfo.systemUptime + Double(req.seconds)
        self.panel = NSPanel(
            contentRect: CGRect(x: 0, y: 0, width: 10, height: 10),
            styleMask: [.borderless, .nonactivatingPanel],
            backing: .buffered,
            defer: false
        )
        self.panel.isOpaque = false
        self.panel.backgroundColor = .clear
        self.panel.hasShadow = false
        self.panel.ignoresMouseEvents = true
        self.panel.level = .floating
        self.panel.hidesOnDeactivate = false
        self.panel.isReleasedWhenClosed = false
        self.panel.collectionBehavior = [.canJoinAllSpaces, .fullScreenAuxiliary, .ignoresCycle, .stationary]
        self.view = AnnotationView(frame: .zero)
        self.view.mode = req.mode
        self.view.label = req.label
        self.panel.contentView = self.view
    }

    func updateLayoutIfCurrent() -> Bool {
        guard !dismissed,
              ProcessInfo.processInfo.systemUptime < deadline,
              isActiveDesktop(),
              let front = NSWorkspace.shared.frontmostApplication,
              !front.isTerminated,
              front.isActive,
              front.processIdentifier == req.targetPID,
              !isBlockedTarget(bundleID: front.bundleIdentifier, processName: front.localizedName, pid: req.targetPID),
              let currentStamp = processStartStamp(pid: req.targetPID),
              currentStamp == startStamp,
              let (_, currentWindow) = focusedMatchingWindow(pid: req.targetPID, title: req.windowTitle),
              CFEqual(currentWindow, targetWindow),
              !axIsHidden(anchorElement),
              !axIsSecure(anchorElement),
              axPID(anchorElement) == req.targetPID,
              let axItemRect = axRect(anchorElement),
              let axOuterRect = axRect(targetWindow),
              axItemRect.width >= 2,
              axItemRect.height >= 2,
              !axOuterRect.isEmpty,
              rectContains(axOuterRect, axItemRect) else {
            return false
        }

        let primaryH = primaryDisplayHeight()
        let cocoaBox = axToCocoaRect(axItemRect, primaryHeight: primaryH)
        guard let screen = NSScreen.screens.first(where: { rectContains($0.frame, cocoaBox) }) else {
            return false
        }
        let noteSize = measureNoteSize(label: req.label, maxWidth: screen.frame.width - 16)
        guard let layout = computeOverlayLayout(box: cocoaBox, screen: screen.frame, noteSize: noteSize) else {
            return false
        }
        if layout != currentLayout {
            currentLayout = layout
            panel.setFrame(layout.windowFrame, display: false)
            view.frame = CGRect(origin: .zero, size: layout.windowFrame.size)
            view.boxRect = layout.boxRect
            view.noteRect = layout.noteRect
            view.noteAbove = layout.noteAbove
            view.needsDisplay = true
        }
        return true
    }

    func dismiss() {
        guard !dismissed else { return }
        dismissed = true
        timer?.invalidate()
        timer = nil
        sigTermSource?.cancel()
        sigIntSource?.cancel()
        panel.orderOut(nil)
        panel.close()
        CFRunLoopStop(CFRunLoopGetMain())
    }

    func run(stdinAlreadyEOF: Bool) -> [String: Any]? {
        guard updateLayoutIfCurrent() else { return nil }
        panel.orderFrontRegardless()
        guard updateLayoutIfCurrent() else {
            panel.orderOut(nil)
            return nil
        }

        emitJSON([
            "ok": true,
            "state": "shown",
            "seconds": req.seconds,
            "source": "local_overlay",
        ])

        if stdinAlreadyEOF {
            panel.orderOut(nil)
            panel.close()
            return nil
        }

        signal(SIGTERM, SIG_IGN)
        signal(SIGINT, SIG_IGN)
        let term = DispatchSource.makeSignalSource(signal: SIGTERM, queue: .main)
        term.setEventHandler { [weak self] in self?.dismiss() }
        term.resume()
        sigTermSource = term

        let intr = DispatchSource.makeSignalSource(signal: SIGINT, queue: .main)
        intr.setEventHandler { [weak self] in self?.dismiss() }
        intr.resume()
        sigIntSource = intr

        let t = Timer(timeInterval: 0.08, repeats: true) { [weak self] _ in
            guard let self else { return }
            if !self.updateLayoutIfCurrent() {
                self.dismiss()
            }
        }
        RunLoop.main.add(t, forMode: .common)
        timer = t

        DispatchQueue.global(qos: .utility).async { [weak self] in
            var buf = [UInt8](repeating: 0, count: 64)
            while true {
                let n = Darwin.read(STDIN_FILENO, &buf, buf.count)
                if n > 0 { continue }
                if n < 0 && errno == EINTR { continue }
                break
            }
            DispatchQueue.main.async {
                self?.dismiss()
            }
        }

        CFRunLoopRun()
        return nil
    }
}

func handleAnnotate(_ args: [String: Any], stdinAlreadyEOF: Bool) {
    let req: AnnotationRequest
    switch parseAnnotationRequest(args) {
    case .ok(let parsed):
        req = parsed
    case .err(let code):
        emitJSON(rejected(code))
        return
    }
    if req.mode == .clear {
        emitJSON(["ok": true, "state": "dismiss_requested"])
        return
    }
    guard AXIsProcessTrusted() else {
        emitJSON(rejected("accessibility_required"))
        return
    }
    guard isActiveDesktop(),
          let front = NSWorkspace.shared.frontmostApplication,
          !front.isTerminated else {
        emitJSON(rejected("desktop_unavailable"))
        return
    }
    guard !isBlockedTarget(bundleID: front.bundleIdentifier, processName: front.localizedName, pid: req.targetPID),
          front.processIdentifier == req.targetPID else {
        emitJSON(rejected(front.processIdentifier == req.targetPID ? "unsupported_target" : "target_not_ready"))
        return
    }
    guard let startStamp = processStartStamp(pid: req.targetPID),
          uniqueWindowTitleCheck(windowTitle: req.windowTitle, ownerPID: req.targetPID),
          let (_, targetWindow) = focusedMatchingWindow(pid: req.targetPID, title: req.windowTitle) else {
        emitJSON(rejected("target_not_ready"))
        return
    }
    guard let anchorElement = findUniqueAnchor(window: targetWindow, pid: req.targetPID, expected: req.anchor) else {
        emitJSON(rejected("anchor_missing_or_ambiguous"))
        return
    }

    let app = NSApplication.shared
    app.setActivationPolicy(.accessory)
    let controller = OverlayController(
        req: req,
        startStamp: startStamp,
        targetWindow: targetWindow,
        anchorElement: anchorElement
    )
    if !controller.updateLayoutIfCurrent() {
        emitJSON(rejected("annotation_unavailable"))
        return
    }
    _ = controller.run(stdinAlreadyEOF: stdinAlreadyEOF)
}

// MARK: - Preferences

let prefKeys = ["action_speed", "model_speed", "reasoning"]
let prefNativeKeys = ["skydive.cursorSpeed", "skydive.modelSpeed", "skydive.reasoning"]
let prefOptions: [[String]] = [
    ["deliberate", "balanced", "fast"],
    ["default", "fastest"],
    ["none", "minimal", "low", "medium", "high", "xhigh", "default", "auto"],
]
let prefLocalized: [[String]] = [
    ["慎重", "均衡", "快速"],
    ["默认", "最快"],
    ["无", "最低", "低", "中", "高", "极高", "默认", "自动"],
]
let prefMenuLabels: [[String]] = [
    ["Action speed", "Mouse speed", "操作速度", "动作速度", "鼠标速度"],
    ["Model speed", "模型速度"],
    ["Reasoning", "Reasoning effort", "推理", "推理强度"],
]

func prefMatches(key: String, value: String, label: String) -> Bool {
    guard let index = prefKeys.firstIndex(of: key),
          let position = prefOptions[index].firstIndex(of: value) else {
        return false
    }
    return label.compare(value, options: .caseInsensitive) == .orderedSame ||
        prefLocalized[index][position] == label
}

func prefObserved(
    key: String,
    value: String,
    change: Bool,
    selected: Bool,
    before: String,
    after: [String: Any]
) -> [String: Any] {
    var out = after
    let saved = after[key] as? String ?? ""
    let changed = change && saved == value && !before.isEmpty && before != "unknown" && before != value
    out["ok"] = selected || changed
    out["state"] = selected ? "selection_observed" : changed ? "saved_change_observed" : "setting_unconfirmed"
    out["selection_observed"] = selected
    out["saved_change_observed"] = changed
    out["retry_safe"] = false
    out["selection_requested"] = change
    return out
}

func parsePreferencesPlist(data: Data) -> [String: String]? {
    guard data.count <= maxPlistBytes,
          let obj = try? PropertyListSerialization.propertyList(from: data, options: [], format: nil),
          let dict = obj as? [String: Any] else {
        return nil
    }
    var result: [String: String] = [:]
    for i in 0..<prefKeys.count {
        guard let raw = dict[prefNativeKeys[i]] else { continue }
        if let str = raw as? String {
            let lower = str.lowercased()
            result[prefKeys[i]] = prefOptions[i].contains(lower) ? lower : "unknown"
        } else {
            result[prefKeys[i]] = "unknown"
        }
    }
    return result
}

func readSavedPreferences(from url: URL) -> [String: Any] {
    var primary = readPreferencesFile(url)
    if url == defaultSkydivePlistURL() {
        // On Mac the shared settings host may hold the migrated Skydive keys.
        let shared = readPreferencesFile(url.deletingLastPathComponent().appendingPathComponent("com.openai.Tinysky.plist"))
        for key in prefKeys where (primary[key] as? String ?? "unset") == "unset" {
            if let value = shared[key] as? String, value != "unset" {
                primary[key] = value
                primary["state"] = "read"
            }
        }
    }
    return primary
}

private func readPreferencesFile(_ url: URL) -> [String: Any] {
    var result: [String: Any] = [
        "ok": true,
        "state": "unavailable",
        "source": "saved_preferences",
        "runtime_confirmed": false,
    ]
    var info = stat()
    guard lstat(url.path, &info) == 0,
          info.st_uid == getuid(),
          (info.st_mode & S_IFMT) == S_IFREG,
          info.st_size >= 0 && info.st_size <= maxPlistBytes,
          let data = try? Data(contentsOf: url, options: .mappedIfSafe),
          let fields = parsePreferencesPlist(data: data) else {
        return result
    }
    for key in prefKeys {
        result[key] = fields[key] ?? "unset"
    }
    result["state"] = "read"
    return result
}

func defaultSkydivePlistURL() -> URL {
    FileManager.default.homeDirectoryForCurrentUser
        .appendingPathComponent("Library/Preferences/\(skydiveBundleID).plist")
}

private let prefAllowedKeys: Set<String> = ["operation", "setting", "value", "confirmed"]

func isInSkydiveSection(_ control: AXUIElement, pid: pid_t, bundleID: String) -> Bool {
    if bundleID == skydiveBundleID { return true }
    var current: AXUIElement? = control
    let containerRoles: Set<String> = ["AXGroup", "AXTabGroup", "AXSheet", "AXScrollArea", "AXSplitGroup", "AXTab"]
    for _ in 0..<6 {
        guard let nextRef = current.flatMap({ axAttr($0, "AXParent") }),
              CFGetTypeID(nextRef) == AXUIElementGetTypeID() else {
            return false
        }
        let parent = nextRef as! AXUIElement
        guard axPID(parent) == pid, !axIsHidden(parent) else { return false }
        let role = axString(parent, "AXRole") ?? ""
        if containerRoles.contains(role) {
            for attr in ["AXTitle", "AXDescription"] {
                if let name = axString(parent, attr), name.compare("Skydive", options: .caseInsensitive) == .orderedSame {
                    return true
                }
            }
        }
        current = parent
    }
    return false
}

func isMenuOwnedByControl(_ control: AXUIElement, item: AXUIElement, pid: pid_t) -> Bool {
    guard axPID(item) == pid, !axIsHidden(item) else { return false }
    var current: AXUIElement? = item
    for _ in 0..<4 {
        guard let nextRef = current.flatMap({ axAttr($0, "AXParent") }),
              CFGetTypeID(nextRef) == AXUIElementGetTypeID() else {
            return false
        }
        let parent = nextRef as! AXUIElement
        guard axPID(parent) == pid else { return false }
        if CFEqual(parent, control) { return true }
        let role = axString(parent, "AXRole") ?? ""
        if role != "AXMenu" && role != "AXList" && role != "AXScrollArea" {
            return false
        }
        if axIsHidden(parent) { return false }
        current = parent
    }
    return false
}

func findVisibleSettingMenus(root: AXUIElement, pid: pid_t, labels: [String]) -> [AXUIElement] {
    let menuRoles: Set<String> = ["AXPopUpButton", "AXComboBox", "AXMenuButton"]
    var queue: [AXUIElement] = [root]
    var cursor = 0
    var matches: [AXUIElement] = []
    while cursor < queue.count {
        let node = queue[cursor]
        cursor += 1
        if axIsHidden(node) || axIsSecure(node) { continue }
        guard axPID(node) == pid else { continue }
        let role = axString(node, "AXRole") ?? ""
        if menuRoles.contains(role) && axIsEnabled(node) {
            let candidates = [axString(node, "AXTitle"), axString(node, "AXDescription")].compactMap { $0 }
            if candidates.contains(where: { c in labels.contains(where: { $0.compare(c, options: .caseInsensitive) == .orderedSame }) }) {
                matches.append(node)
            }
        }
        if queue.count < maxAXNodes {
            let children = axChildren(node)
            let remaining = maxAXNodes - queue.count
            if remaining > 0 {
                queue.append(contentsOf: children.prefix(remaining))
            }
        }
    }
    return matches
}

func findAlreadyExpandedChoices(menu: AXUIElement, pid: pid_t, key: String, value: String) -> [AXUIElement] {
    let itemRoles: Set<String> = ["AXMenuItem", "AXStaticText"]
    var queue: [AXUIElement] = axChildren(menu)
    var cursor = 0
    var matches: [AXUIElement] = []
    while cursor < queue.count {
        let node = queue[cursor]
        cursor += 1
        if axIsHidden(node) || axIsSecure(node) { continue }
        guard axPID(node) == pid else { continue }
        let role = axString(node, "AXRole") ?? ""
        if itemRoles.contains(role) && axIsEnabled(node) {
            let name = axString(node, "AXTitle") ?? axString(node, "AXValue") ?? ""
            if prefMatches(key: key, value: value, label: name) {
                matches.append(node)
            }
        }
        if (role == "AXMenu" || role == "AXList" || role == "AXScrollArea"), queue.count < 200 {
            let children = axChildren(node)
            let remaining = 200 - queue.count
            if remaining > 0 {
                queue.append(contentsOf: children.prefix(remaining))
            }
        }
    }
    return matches
}

func isChoiceSelected(_ choice: AXUIElement, menu: AXUIElement, key: String, value: String) -> Bool {
    if let mark = axString(choice, "AXMenuItemMarkChar"), !mark.isEmpty {
        return true
    }
    if axBool(choice, "AXSelected") == true {
        return true
    }
    if let current = axString(menu, "AXValue"), prefMatches(key: key, value: value, label: current) {
        return true
    }
    return false
}

func handlePreferences(_ args: [String: Any], plistURL: URL = defaultSkydivePlistURL()) -> [String: Any] {
    if args.keys.contains(where: { !prefAllowedKeys.contains($0) }) {
        return rejected("unknown_argument")
    }
    let payloadKeys = args.keys.filter { $0 != "operation" }
    if payloadKeys.isEmpty {
        return readSavedPreferences(from: plistURL)
    }
    guard let key = strictString(args, "setting"),
          let index = prefKeys.firstIndex(of: key),
          let value = strictString(args, "value"),
          prefOptions[index].contains(value),
          strictBool(args, "confirmed") == true else {
        return rejected("explicit_setting_confirmation_required")
    }
    guard AXIsProcessTrusted() else {
        return rejected("accessibility_required")
    }
    guard isActiveDesktop(),
          let front = NSWorkspace.shared.frontmostApplication,
          !front.isTerminated,
          let bundleID = front.bundleIdentifier?.lowercased(),
          preferenceHostBundleIDs.contains(bundleID) else {
        return rejected("open_native_settings")
    }
    let pid = front.processIdentifier
    let axApp = AXUIElementCreateApplication(pid)
    AXUIElementSetMessagingTimeout(axApp, axTimeoutSeconds)
    guard let focusedRef = axAttr(axApp, "AXFocusedWindow"),
          CFGetTypeID(focusedRef) == AXUIElementGetTypeID() else {
        return rejected("open_native_settings")
    }
    let window = focusedRef as! AXUIElement
    let menus = findVisibleSettingMenus(root: window, pid: pid, labels: prefMenuLabels[index])
    guard menus.count == 1, let menu = menus.first, isInSkydiveSection(menu, pid: pid, bundleID: bundleID) else {
        return rejected("setting_not_visible")
    }
    // Only inspect already-expanded visible menu items. Never click to open a collapsed menu.
    let choices = findAlreadyExpandedChoices(menu: menu, pid: pid, key: key, value: value)
    guard choices.count == 1, let choice = choices.first else {
        return rejected("open_setting_options")
    }
    let before = (readSavedPreferences(from: plistURL)[key] as? String) ?? ""
    guard isInSkydiveSection(menu, pid: pid, bundleID: bundleID),
          noModifierKeysHeld(),
          isActiveDesktop(),
          NSWorkspace.shared.frontmostApplication?.processIdentifier == pid,
          isMenuOwnedByControl(menu, item: choice, pid: pid),
          !axIsHidden(choice),
          axIsEnabled(choice),
          prefMatches(key: key, value: value, label: axString(choice, "AXTitle") ?? axString(choice, "AXValue") ?? "") else {
        return rejected("setting_changed")
    }
    let change = !isChoiceSelected(choice, menu: menu, key: key, value: value)
    if change {
        let status = AXUIElementPerformAction(choice, kAXPressAction as CFString)
        guard status == .success else {
            return rejected("setting_unconfirmed")
        }
        Thread.sleep(forTimeInterval: 0.12)
    }
    let selected = isActiveDesktop() &&
        NSWorkspace.shared.frontmostApplication?.processIdentifier == pid &&
        prefMatches(key: key, value: value, label: axString(choice, "AXTitle") ?? axString(choice, "AXValue") ?? "") &&
        isChoiceSelected(choice, menu: menu, key: key, value: value)
    return prefObserved(
        key: key,
        value: value,
        change: change,
        selected: selected,
        before: before,
        after: readSavedPreferences(from: plistURL)
    )
}

// MARK: - Notes (native visible selection readback)

private let notesAllowedKeys: Set<String> = ["operation", "native_directory", "native_file"]

func readNoteSelection(same: () -> Bool, read: () -> String?) -> [String: Any] {
    guard same() else { return rejected("note_selection_changed") }
    guard let body = read(),
          !body.trimmingCharacters(in: .whitespacesAndNewlines).isEmpty,
          body.utf16.count <= 4096,
          !isSensitiveNoteBody(body),
          same(),
          let second = read(),
          second == body,
          same() else {
        return rejected("note_unavailable")
    }
    return [
        "ok": true,
        "state": "read",
        "source": "native_visible_selection",
        "untrusted_text": body,
    ]
}

private func findUniqueIdentifiedElement(
    root: AXUIElement,
    pid: pid_t,
    identifier: String,
    roles: Set<String>
) -> AXUIElement? {
    var queue: [AXUIElement] = [root]
    var cursor = 0
    var matches: [AXUIElement] = []
    while cursor < queue.count {
        let node = queue[cursor]
        cursor += 1
        if axIsHidden(node) || axIsSecure(node) { continue }
        guard axPID(node) == pid else { continue }
        let role = axString(node, "AXRole") ?? ""
        if roles.contains(role), axString(node, "AXIdentifier") == identifier {
            matches.append(node)
            if matches.count > 1 { return nil }
        }
        if queue.count < maxAXNodes {
            let children = axChildren(node)
            let remaining = maxAXNodes - queue.count
            if remaining > 0 {
                queue.append(contentsOf: children.prefix(remaining))
            }
        }
    }
    return matches.count == 1 ? matches[0] : nil
}

private func isAXComboSelected(_ menu: AXUIElement, pid: pid_t, expected: String) -> Bool {
    if axIsHidden(menu) || axIsSecure(menu) || axPID(menu) != pid { return false }
    if let selected = axAttr(menu, "AXSelectedChildren") as? [AXUIElement], !selected.isEmpty {
        guard selected.count == 1, let item = selected.first,
              axPID(item) == pid, !axIsSecure(item), !axIsHidden(item) else {
            return false
        }
        return (axString(item, "AXTitle") ?? axString(item, "AXValue")) == expected
    }
    if let value = axString(menu, "AXValue") {
        return value == expected
    }
    if let title = axString(menu, "AXTitle") {
        return title == expected
    }
    return false
}

func validateNotesArgs(_ args: [String: Any]) -> (directory: String, file: String)? {
    if args.keys.contains(where: { !notesAllowedKeys.contains($0) }) { return nil }
    let payloadKeys = args.keys.filter { $0 != "operation" }
    guard payloadKeys.count == 2,
          let directory = strictString(args, "native_directory"),
          let name = strictString(args, "native_file"),
          isValidText(directory, maxUTF16: 160),
          isValidText(name, maxUTF16: 160),
          !isSensitiveNoteName(directory + name) else {
        return nil
    }
    return (directory, name)
}

func handleNotes(_ args: [String: Any]) -> [String: Any] {
    guard let target = validateNotesArgs(args) else {
        return rejected("explicit_note_selection_required")
    }
    guard AXIsProcessTrusted() else {
        return rejected("accessibility_required")
    }
    guard isActiveDesktop(),
          let front = NSWorkspace.shared.frontmostApplication,
          !front.isTerminated,
          front.bundleIdentifier?.lowercased() == skydiveBundleID else {
        return rejected("open_task_notes")
    }
    let pid = front.processIdentifier
    let axApp = AXUIElementCreateApplication(pid)
    AXUIElementSetMessagingTimeout(axApp, axTimeoutSeconds)
    guard let focusedRef = axAttr(axApp, "AXFocusedWindow"),
          CFGetTypeID(focusedRef) == AXUIElementGetTypeID() else {
        return rejected("open_task_notes")
    }
    let window = focusedRef as! AXUIElement
    let comboRoles: Set<String> = ["AXComboBox", "AXPopUpButton"]
    guard let dirMenu = findUniqueIdentifiedElement(root: window, pid: pid, identifier: "Directory", roles: comboRoles),
          let fileMenu = findUniqueIdentifiedElement(root: window, pid: pid, identifier: "Path", roles: comboRoles) else {
        return rejected("native_note_unavailable")
    }
    let same = {
        guard isActiveDesktop(),
              let currentFront = NSWorkspace.shared.frontmostApplication,
              currentFront.processIdentifier == pid,
              currentFront.bundleIdentifier?.lowercased() == skydiveBundleID,
              let curWinRef = axAttr(axApp, "AXFocusedWindow"),
              CFGetTypeID(curWinRef) == AXUIElementGetTypeID(),
              CFEqual(curWinRef, window) else {
            return false
        }
        return isAXComboSelected(dirMenu, pid: pid, expected: target.directory) &&
            isAXComboSelected(fileMenu, pid: pid, expected: target.file)
    }
    let read = { () -> String? in
        guard let scroll = findUniqueIdentifiedElement(
            root: window, pid: pid, identifier: "FileScroll", roles: ["AXScrollArea", "AXGroup"]
        ),
              let contents = findUniqueIdentifiedElement(
                root: scroll, pid: pid, identifier: "Contents", roles: ["AXStaticText", "AXTextArea"]
              ) else {
            return nil
        }
        return axString(contents, "AXValue") ?? axString(contents, "AXTitle")
    }
    return readNoteSelection(same: same, read: read)
}

// MARK: - Entry point

func runExtrasMain() {
    guard let (raw, sawEOF) = readFirstLine(),
          !raw.isEmpty,
          let obj = try? JSONSerialization.jsonObject(with: raw, options: []),
          let args = obj as? [String: Any],
          let operation = strictString(args, "operation") else {
        emitJSON(rejected("invalid_request"))
        return
    }
    switch operation {
    case "annotate":
        handleAnnotate(args, stdinAlreadyEOF: sawEOF)
    case "preferences":
        emitJSON(handlePreferences(args))
    case "notes":
        emitJSON(handleNotes(args))
    default:
        emitJSON(rejected("unknown_operation"))
    }
}

#if !EXTRAS_TESTS
private let _extrasEntry: Void = runExtrasMain()
#endif
