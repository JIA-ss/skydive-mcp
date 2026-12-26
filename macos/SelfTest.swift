// Disposable local AppKit self-test fixture equivalent to src/Demo.cs.
// Emits one flushed JSON line on launch, waits for stdin EOF or 140s,
// then emits one flushed independent proof JSON line and exits.
// No network calls, file writes, subprocesses, or actions outside this app.
import AppKit
import Foundation
import Security

private struct StartPayload: Encodable {
    let window_title: String
    let target_pid: pid_t
    let instruction: String
    let expected_text: String
}

private struct ProofPayload: Encodable {
    let verified: Bool
    let click_count: Int
    let input_exact: Bool
    let first_input_uptime_ns: UInt64?
    let first_click_uptime_ns: UInt64?
}

private func randomBytes(_ count: Int) -> [UInt8] {
    var bytes = [UInt8](repeating: 0, count: count)
    let status = SecRandomCopyBytes(kSecRandomDefault, count, &bytes)
    if status == errSecSuccess {
        return bytes
    }
    for i in 0..<count {
        bytes[i] = UInt8.random(in: 0...255)
    }
    return bytes
}

private func u32(_ bytes: [UInt8], _ offset: Int) -> UInt32 {
    return (UInt32(bytes[offset]) << 24)
        | (UInt32(bytes[offset + 1]) << 16)
        | (UInt32(bytes[offset + 2]) << 8)
        | UInt32(bytes[offset + 3])
}

private func u16Hex(_ bytes: [UInt8], _ offset: Int) -> String {
    let value = (UInt16(bytes[offset]) << 8) | UInt16(bytes[offset + 1])
    return String(format: "%04X", value)
}

private func color(_ hex: UInt32) -> NSColor {
    let r = CGFloat((hex >> 16) & 0xFF) / 255.0
    let g = CGFloat((hex >> 8) & 0xFF) / 255.0
    let b = CGFloat(hex & 0xFF) / 255.0
    return NSColor(srgbRed: r, green: g, blue: b, alpha: 1.0)
}

private func emitJSON<T: Encodable>(_ payload: T) {
    let encoder = JSONEncoder()
    guard let encoded = try? encoder.encode(payload) else { return }
    var line = encoded
    line.append(0x0A)
    FileHandle.standardOutput.write(line)
}

private func makeLabel(
    _ text: String,
    frame: NSRect,
    font: NSFont,
    textColor: NSColor,
    alignment: NSTextAlignment = .left
) -> NSTextField {
    let label = NSTextField(labelWithString: text)
    label.frame = frame
    label.font = font
    label.textColor = textColor
    label.alignment = alignment
    label.lineBreakMode = .byTruncatingTail
    label.isSelectable = false
    label.setAccessibilityRole(.staticText)
    return label
}

private final class SelfTestWindow: NSWindow {
    var onEscape: (() -> Void)?

    override func cancelOperation(_ sender: Any?) {
        onEscape?()
    }
}

private final class SelfTestApp: NSObject, NSApplicationDelegate, NSWindowDelegate {
    private let code: String
    private let windowTitle: String
    private let expectedText: String
    private let instruction: String
    private let deadline: Date

    private var window: SelfTestWindow!
    private var backdrops: [NSWindow] = []
    private var inputField: NSTextField!
    private var verifyButton: NSButton!
    private var statusLabel: NSTextField!
    private var waitingLabel: NSTextField!
    private var countdownLabel: NSTextField!
    private var countdownTimer: Timer?

    private var firstInput: UInt64?
    private var firstClick: UInt64?
    private var clickCount = 0
    private var lastClickInputExact = false
    private var verified = false
    private var didEmitStart = false
    private var didFinish = false

    override init() {
        let salt = randomBytes(8)
        let digits = 100000 + (u32(salt, 0) % 900000)
        self.code = String(digits)
        self.windowTitle = "Bridge Check " + u16Hex(salt, 4)
        self.expectedText = "PASS " + u16Hex(salt, 6)
        self.instruction = "Read the 6-digit test code shown in this window, type those exact digits into the empty input field, and click Verify exactly once."
        self.deadline = Date().addingTimeInterval(140.0)
        super.init()
    }

    func applicationDidFinishLaunching(_ notification: Notification) {
        buildUI()
        window.center()
        window.makeKeyAndOrderFront(nil)
        // Keep unrelated windows behind a plain backdrop during the opt-in screen sharing test.
        // These ordinary windows don't block the menu bar, Stop or user takeover.
        for screen in NSScreen.screens {
            let backdrop = NSWindow(contentRect: screen.frame, styleMask: .borderless,
                                    backing: .buffered, defer: false)
            backdrop.backgroundColor = color(0x182734)
            backdrop.isReleasedWhenClosed = false
            backdrop.setFrame(screen.frame, display: true)
            backdrop.order(.below, relativeTo: window.windowNumber)
            backdrops.append(backdrop)
        }
        if #available(macOS 14.0, *) {
            NSApplication.shared.activate()
        } else {
            NSApplication.shared.activate(ignoringOtherApps: true)
        }
        window.makeFirstResponder(inputField)
        window.displayIfNeeded()

        emitStartIfNeeded()
        startCountdown()
        startStdinWatcher()

        DispatchQueue.main.asyncAfter(deadline: .now() + 140.0) { [weak self] in
            self?.finishAndExit()
        }
    }

    func windowWillClose(_ notification: Notification) {
        finishAndExit()
    }

    private func buildUI() {
        let winSize = NSSize(width: 780, height: 480)
        let win = SelfTestWindow(
            contentRect: NSRect(origin: .zero, size: winSize),
            styleMask: [.titled, .closable, .miniaturizable],
            backing: .buffered,
            defer: false
        )
        win.title = windowTitle
        win.isReleasedWhenClosed = false
        win.delegate = self
        win.backgroundColor = color(0xEDF3F7)
        win.onEscape = { [weak self] in
            self?.finishAndExit()
        }

        let content = NSView(frame: NSRect(origin: .zero, size: winSize))
        content.wantsLayer = true
        content.layer?.backgroundColor = color(0xEDF3F7).cgColor
        win.contentView = content

        let cardRect = NSRect(x: 57, y: 42, width: 666, height: 396)
        let card = NSView(frame: cardRect)
        card.wantsLayer = true
        card.layer?.backgroundColor = NSColor.white.cgColor
        card.layer?.cornerRadius = 10
        content.addSubview(card)

        // Note: AppKit y=0 is bottom of card (height 396).
        card.addSubview(makeLabel(
            "SKYDIVE   /   " + windowTitle.uppercased(),
            frame: NSRect(x: 46, y: 344, width: 574, height: 24),
            font: NSFont.systemFont(ofSize: 13, weight: .bold),
            textColor: color(0x047867)
        ))

        card.addSubview(makeLabel(
            "本地操作验证  Test code",
            frame: NSRect(x: 46, y: 294, width: 574, height: 44),
            font: NSFont.systemFont(ofSize: 30, weight: .bold),
            textColor: color(0x17283C)
        ))

        card.addSubview(makeLabel(
            "Type the 6-digit test code below into the empty field and click Verify once.",
            frame: NSRect(x: 46, y: 262, width: 574, height: 24),
            font: NSFont.systemFont(ofSize: 15, weight: .regular),
            textColor: color(0x44576E)
        ))

        let codeBox = NSView(frame: NSRect(x: 46, y: 196, width: 574, height: 56))
        codeBox.wantsLayer = true
        codeBox.layer?.backgroundColor = color(0xF0F8F6).cgColor
        codeBox.layer?.cornerRadius = 6
        codeBox.layer?.borderWidth = 1
        codeBox.layer?.borderColor = color(0xC5E1D9).cgColor
        card.addSubview(codeBox)

        let codeLabel = makeLabel(
            code,
            frame: NSRect(x: 12, y: 6, width: 550, height: 44),
            font: NSFont.monospacedDigitSystemFont(ofSize: 34, weight: .bold),
            textColor: color(0x047867),
            alignment: .center
        )
        codeLabel.setAccessibilityLabel("Test code")
        codeBox.addSubview(codeLabel)

        let field = NSTextField(frame: NSRect(x: 46, y: 120, width: 374, height: 48))
        field.stringValue = ""
        field.placeholderString = ""
        field.alignment = .center
        field.font = NSFont.monospacedDigitSystemFont(ofSize: 28, weight: .bold)
        field.isBezeled = true
        field.isEditable = true
        field.isSelectable = true
        field.usesSingleLineMode = true
        field.setAccessibilityLabel("测试码 Test code")
        card.addSubview(field)
        self.inputField = field
        NotificationCenter.default.addObserver(self, selector: #selector(textChanged),
                                               name: NSControl.textDidChangeNotification, object: field)

        let button = NSButton(frame: NSRect(x: 442, y: 118, width: 178, height: 52))
        button.title = "验证  Verify"
        button.bezelStyle = .rounded
        button.font = NSFont.systemFont(ofSize: 17, weight: .bold)
        button.target = self
        button.action = #selector(verifyClicked)
        button.keyEquivalent = ""
        button.setAccessibilityLabel("验证 Verify")
        if #available(macOS 10.14, *) {
            button.bezelColor = color(0x047867)
        }
        card.addSubview(button)
        self.verifyButton = button

        // Hidden pre-click AX static text revealed only when click_count == 1 and input_exact == true.
        let hiddenStatus = makeLabel(
            expectedText,
            frame: NSRect(x: 46, y: 66, width: 574, height: 34),
            font: NSFont.systemFont(ofSize: 20, weight: .bold),
            textColor: color(0x047867)
        )
        hiddenStatus.isHidden = true
        card.addSubview(hiddenStatus)
        self.statusLabel = hiddenStatus

        let waiting = makeLabel(
            "等待 Skydive 操作",
            frame: NSRect(x: 46, y: 66, width: 574, height: 34),
            font: NSFont.systemFont(ofSize: 18, weight: .semibold),
            textColor: color(0x164E78)
        )
        card.addSubview(waiting)
        self.waitingLabel = waiting

        let countdown = makeLabel(
            "本地测试  ·  Esc 关闭测试窗口",
            frame: NSRect(x: 46, y: 24, width: 574, height: 24),
            font: NSFont.systemFont(ofSize: 13, weight: .regular),
            textColor: color(0x66788B)
        )
        card.addSubview(countdown)
        self.countdownLabel = countdown

        self.window = win
    }

    @objc private func textChanged() {
        if firstInput == nil && !inputField.stringValue.isEmpty {
            firstInput = clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
        }
    }

    @objc private func verifyClicked() {
        guard !didFinish else { return }
        if firstClick == nil { firstClick = clock_gettime_nsec_np(CLOCK_UPTIME_RAW) }
        clickCount += 1
        let exact = (inputField.stringValue == code)
        lastClickInputExact = exact

        if clickCount == 1 && exact {
            verified = true
            waitingLabel.isHidden = true
            statusLabel.stringValue = expectedText
            statusLabel.isHidden = false
            inputField.isEnabled = false
            verifyButton.isEnabled = false
        } else {
            verified = false
            statusLabel.isHidden = true
            waitingLabel.isHidden = false
            waitingLabel.textColor = color(0xB54A25)
            if clickCount > 1 {
                waitingLabel.stringValue = "点击次数超出要求 (\(clickCount))"
            } else {
                waitingLabel.stringValue = "与本次测试码不符"
            }
        }
    }

    private func emitStartIfNeeded() {
        guard !didEmitStart else { return }
        didEmitStart = true
        emitJSON(StartPayload(
            window_title: windowTitle,
            target_pid: ProcessInfo.processInfo.processIdentifier,
            instruction: instruction,
            expected_text: expectedText
        ))
    }

    private func startCountdown() {
        countdownTimer = Timer.scheduledTimer(withTimeInterval: 0.5, repeats: true) { [weak self] _ in
            guard let self = self, !self.didFinish else { return }
            let remaining = max(0, Int(self.deadline.timeIntervalSinceNow.rounded(.down)))
            if !self.verified {
                self.countdownLabel.stringValue = "本地测试  ·  Esc 关闭测试窗口  ·  \(remaining) 秒后自动关闭"
            }
        }
    }

    private func startStdinWatcher() {
        DispatchQueue.global(qos: .userInitiated).async { [weak self] in
            let handle = FileHandle.standardInput
            while true {
                let chunk = handle.readData(ofLength: 4096)
                if chunk.isEmpty {
                    break
                }
            }
            DispatchQueue.main.async {
                self?.finishAndExit()
            }
        }
    }

    private func finishAndExit() {
        guard !didFinish else { return }
        didFinish = true
        countdownTimer?.invalidate()
        countdownTimer = nil

        let inputExact = (clickCount > 0) ? lastClickInputExact : (inputField.stringValue == code)
        let proof = ProofPayload(
            verified: verified && clickCount == 1 && inputExact,
            click_count: clickCount,
            input_exact: inputExact,
            first_input_uptime_ns: firstInput,
            first_click_uptime_ns: firstClick
        )
        emitJSON(proof)
        window?.orderOut(nil)
        exit(0)
    }
}

let app = NSApplication.shared
app.setActivationPolicy(.regular)
private let delegate = SelfTestApp()
app.delegate = delegate
app.run()
