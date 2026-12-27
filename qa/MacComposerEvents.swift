// Real process-targeted key delivery. The only possible recipient is a new,
// windowless child of this test binary. No native Skydive or global event tap.
import AppKit

private let lengths = [1, 16, 17, 331, 362, 1024]

private func instruction(_ count: Int) -> String {
    let sample = "测试工作窗口与辅助功能接口信息传递🙂abc「xyz」"
    var value = ""
    while value.utf16.count + sample.utf16.count <= count { value += sample }
    return value + String(repeating: "x", count: count - value.utf16.count)
}

private func receive() {
    let app = NSApplication.shared
    app.setActivationPolicy(.prohibited)
    var value = "", received = 0, events = 0
    _ = NSEvent.addLocalMonitorForEvents(matching: [.keyDown]) { event in
        if event.keyCode == 36 {
            guard received < lengths.count,
                  value.utf8.elementsEqual(instruction(lengths[received]).utf8) else { exit(3) }
            if #available(macOS 27, *), events != 1 { exit(6) }
            events = 0
            received += 1
            value = ""
            if received == lengths.count {
                DispatchQueue.main.asyncAfter(deadline: .now() + 0.25) {
                    exit(value.isEmpty ? 0 : 4)
                }
            }
        } else if event.keyCode == 0 {
            events += 1
            value += event.characters ?? ""
        }
        return nil
    }
    DispatchQueue.main.asyncAfter(deadline: .now() + 12) { exit(5) }
    print("ready")
    fflush(stdout)
    app.run()
}

func checkComposerEvents() throws {
    if CommandLine.arguments[1] == "--receive-test" { receive(); return }
    guard CommandLine.arguments[1] == "--test-composer" else { exit(2) }
    let child = Process(), pipe = Pipe()
    child.executableURL = Bundle.main.executableURL
    child.arguments = ["--receive-test"]
    child.standardOutput = pipe
    child.standardInput = FileHandle.nullDevice
    try child.run()
    guard pipe.fileHandleForReading.availableData == Data("ready\n".utf8), child.isRunning else { exit(1) }
    let keyboard = ComposerKeyboard(pid: child.processIdentifier)
    for length in lengths {
        guard child.isRunning else { exit(1) }
        let text = instruction(length)
        keyboard.typeDraft(text)
        var gate = ComposerGate(expected: text)
        // Simulate a replaced AX field which becomes ready after the old 200 ms cutoff.
        for index in 0..<8 {
            usleep(65000)
            let verdict = gate.observe(value: index < 4 ? nil : text, focused: index >= 5, phase: "idle")
            if verdict == .ready {
                guard child.isRunning else { exit(1) }
                keyboard.submitKey()
                break
            }
        }
    }
    child.waitUntilExit()
    guard child.terminationStatus == 0 else {
        print("FAIL actual key delivery to isolated receiver", child.terminationStatus)
        exit(1)
    }
    print("PASS receiver confirmed complete UTF-8 and exactly one Return per draft at lengths", lengths)
}
