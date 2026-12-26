// A disposable, local AppKit window. No network, keyboard events or client automation.
import AppKit

let app = NSApplication.shared
app.setActivationPolicy(.regular)
let window = NSWindow(contentRect: NSRect(x: 0, y: 0, width: 350, height: 140),
                      styleMask: [.titled], backing: .buffered, defer: false)
window.title = CommandLine.arguments[1]
window.center()
for (index, title) in ["Skydive MCP", "核验通过", "Hidden fixture"].enumerated() {
    let label = NSTextField(labelWithString: title)
    label.frame = NSRect(x: 24, y: 86 - index * 30, width: 300, height: 25)
    label.isHidden = index == 2
    window.contentView?.addSubview(label)
}
let field = NSSecureTextField(frame: NSRect(x: 24, y: 15, width: 200, height: 24))
field.stringValue = "Private fixture"
window.contentView?.addSubview(field)
let button = NSButton(title: "Verify", target: nil, action: nil)
button.frame = NSRect(x: 228, y: 14, width: 102, height: 30)
window.contentView?.addSubview(button)
app.finishLaunching()
window.makeKeyAndOrderFront(nil)
app.activate(ignoringOtherApps: true)
DispatchQueue.global().async {
    _ = readLine()
    DispatchQueue.main.async { app.terminate(nil) }
}
DispatchQueue.main.asyncAfter(deadline: .now() + 28) { app.terminate(nil) }
app.run()
