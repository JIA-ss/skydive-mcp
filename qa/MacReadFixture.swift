// Disposable, read-only, non-activating local AppKit panel for qa/mac_read_bench.py.
// No network, no foreground activation, no input injection, no screenshots.
import AppKit
import Foundation

final class NonActivatingPanel: NSPanel {
    override var canBecomeKey: Bool { false }
    override var canBecomeMain: Bool { false }
}

private func fail(_ message: String) -> Never {
    FileHandle.standardError.write(Data((message + "\n").utf8))
    exit(2)
}

private func nextChallenge(excluding previous: String) -> String {
    var candidate: String
    repeat {
        candidate = String(Int.random(in: 100000...999999))
    } while candidate == previous
    return candidate
}

let arguments = CommandLine.arguments
guard arguments.count == 3 || arguments.count == 4 else {
    fail("usage: MacReadFixture <window-title> <label-count> [timeout-seconds]")
}

let windowTitle = arguments[1]
guard !windowTitle.isEmpty else {
    fail("window-title must be non-empty")
}
guard let labelCount = Int(arguments[2]), (2...1000).contains(labelCount) else {
    fail("label-count must be an integer between 2 and 1000")
}

let timeoutSeconds: TimeInterval
if arguments.count == 4 {
    guard let parsed = Int(arguments[3]), (5...600).contains(parsed) else {
        fail("timeout-seconds must be an integer between 5 and 600")
    }
    timeoutSeconds = TimeInterval(parsed)
} else {
    timeoutSeconds = 180
}

let app = NSApplication.shared
app.setActivationPolicy(.accessory)

let screenFrame = NSScreen.main?.frame
    ?? NSScreen.screens.first?.frame
    ?? NSRect(x: 0, y: 0, width: 1200, height: 800)
let panelFrame = NSRect(
    x: screenFrame.midX - 550,
    y: screenFrame.midY - 350,
    width: 1100,
    height: 700
)

let panel = NonActivatingPanel(
    contentRect: panelFrame,
    styleMask: [.borderless, .nonactivatingPanel],
    backing: .buffered,
    defer: false
)
panel.hidesOnDeactivate = false
panel.ignoresMouseEvents = true
panel.hasShadow = false
panel.isFloatingPanel = false
panel.level = NSWindow.Level(rawValue: Int(CGWindowLevelForKey(.desktopWindow)) - 1)
panel.title = windowTitle

guard let content = panel.contentView else {
    fail("fixture panel missing contentView")
}

// Keep insertion order stable: excluded/hidden/challenge first, then generated
// labels, then controls so end-of-scan targets sit at the end of BFS traversal.
let secretField = NSSecureTextField(frame: NSRect(x: 10, y: 665, width: 100, height: 25))
secretField.stringValue = "Excluded test label"
content.addSubview(secretField)

let hiddenLabel = NSTextField(labelWithString: "Hidden test label")
hiddenLabel.frame = NSRect(x: 10, y: 640, width: 100, height: 20)
hiddenLabel.isHidden = true
content.addSubview(hiddenLabel)

let challengeLabel = NSTextField(labelWithString: "Original")
challengeLabel.frame = NSRect(x: 120, y: 645, width: 120, height: 33)
content.addSubview(challengeLabel)

for index in 0..<labelCount {
    let label = NSTextField(labelWithString: "Label \(index)")
    label.frame = NSRect(
        x: (index / 33) * 48,
        y: (index % 33) * 19,
        width: 48,
        height: 19
    )
    content.addSubview(label)
}

let endButton = NSButton(title: "End of scan", target: nil, action: nil)
endButton.frame = NSRect(x: 420, y: 647, width: 192, height: 45)
content.addSubview(endButton)

let disabledButton = NSButton(title: "Disabled control", target: nil, action: nil)
disabledButton.frame = NSRect(x: 625, y: 647, width: 145, height: 45)
disabledButton.isEnabled = false
content.addSubview(disabledButton)

let duplicateFirst = NSButton(title: "Duplicate control", target: nil, action: nil)
duplicateFirst.frame = NSRect(x: 780, y: 647, width: 145, height: 45)
content.addSubview(duplicateFirst)

let duplicateSecond = NSButton(title: "Duplicate control", target: nil, action: nil)
duplicateSecond.frame = NSRect(x: 935, y: 647, width: 145, height: 45)
content.addSubview(duplicateSecond)

app.finishLaunching()
panel.orderBack(nil)
print("ready")
fflush(stdout)

DispatchQueue.global(qos: .userInitiated).async {
    while let command = readLine() {
        if command == "random" {
            DispatchQueue.main.sync {
                let updated = nextChallenge(excluding: challengeLabel.stringValue)
                challengeLabel.stringValue = updated
                print(updated)
                fflush(stdout)
            }
        } else if command == "close" || command == "quit" {
            break
        } else {
            DispatchQueue.main.async {
                panel.close()
                FileHandle.standardError.write(Data("unknown fixture command\n".utf8))
                exit(2)
            }
            return
        }
    }
    DispatchQueue.main.async {
        panel.close()
        app.terminate(nil)
    }
}

DispatchQueue.main.asyncAfter(deadline: .now() + timeoutSeconds) {
    panel.close()
    app.terminate(nil)
}

app.run()
