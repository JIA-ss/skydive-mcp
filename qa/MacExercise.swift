// Local AppKit acceptance driver. Can only operate the sibling self-test build.
import AppKit
import ApplicationServices

func get(_ e: AXUIElement, _ key: String) -> AnyObject? {
    var result: CFTypeRef?
    guard AXUIElementCopyAttributeValue(e, key as CFString, &result) == .success else { return nil }
    return result
}
guard CommandLine.arguments.count == 3, let pid = pid_t(CommandLine.arguments[1]),
      let app = NSRunningApplication(processIdentifier: pid),
      app.bundleIdentifier == "local.skydive.mcp-test",
      NSWorkspace.shared.frontmostApplication?.processIdentifier == pid,
      app.executableURL?.resolvingSymlinksInPath() == URL(fileURLWithPath: "dist/SkydiveTest.app/Contents/MacOS/SkydiveTest").resolvingSymlinksInPath() else {
    print("fixture_not_foreground"); exit(1)
}
var info = proc_bsdinfo()
let size = Int32(MemoryLayout<proc_bsdinfo>.stride)
guard proc_pidinfo(pid, PROC_PIDTBSDINFO, 0, &info, size) == size, info.pbi_ppid == getppid() else { exit(2) }
let ax = AXUIElementCreateApplication(pid)
// The privacy backdrops are also AX windows. Only the unique, focused
// test window with the exact nonce title may receive the test action.
let windows = (get(ax, "AXWindows") as? [AXUIElement] ?? []).filter {
    get($0, "AXTitle") as? String == CommandLine.arguments[2]
}
guard windows.count == 1, let root = windows.first, let focused = get(ax, "AXFocusedWindow"),
      CFEqual(focused, root) else { print("fixture_target_not_unique_or_focused"); exit(3) }
var nodes = [root], code = [String](), inputs = [AXUIElement](), buttons = [AXUIElement]()
var index = 0
while index < nodes.count && index < 128 {
    let node = nodes[index]
    index += 1
    nodes.append(contentsOf: get(node, "AXChildren") as? [AXUIElement] ?? [])
    switch get(node, "AXRole") as? String {
    case "AXStaticText":
        if let text = get(node, "AXValue") as? String, text.count == 6 && text.allSatisfy({ $0.isNumber }) { code.append(text) }
    case "AXTextField": inputs.append(node)
    case "AXButton":
        if (get(node,"AXTitle") as? String ?? "").hasSuffix("Verify") { buttons.append(node) }
    default: break
    }
}
guard code.count == 1, inputs.count == 1, buttons.count == 1,
      get(inputs[0],"AXValue") as? String == "",
      AXUIElementSetAttributeValue(inputs[0], "AXValue" as CFString, code[0] as CFString) == .success,
      get(inputs[0], "AXValue") as? String == code[0], app.isActive,
      AXUIElementPerformAction(buttons[0], "AXPress" as CFString) == .success else {
    print("fixture_controls_unavailable"); exit(4)
}
