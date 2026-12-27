import Foundation

func testMCPDispatch() throws {
    if CommandLine.arguments.count > 1 {
        try checkComposerEvents()
        return
    }
    testComposerGate()
    let directory = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
    try FileManager.default.createDirectory(at: directory, withIntermediateDirectories: false)
    defer { try? FileManager.default.removeItem(at: directory) }
    let job = String(repeating: "a", count: 32)
    let payload = """
    {"job_id":"\(job)","target":{"window_title":"Fixture","target_pid":42,
    "expected_texts":["Skydive","核验通过"]},"task":"Read the fixture"}
    """
    let request = try JSONDecoder().decode(MCPRequest.self, from: Data(payload.utf8))
    try request.save("ZK123456", in: directory)
    let file = directory.appendingPathComponent(job)
    let info = try checkedFile(file, privateMode: true)
    precondition(info.st_mode & 0o777 == 0o600)
    do {
        try request.save("ZK654321", in: directory)
        fatalError("unexpected receipt overwrite")
    } catch {}
    let bytes = try Data(contentsOf: file)
    let stored = try JSONSerialization.jsonObject(with: bytes) as! [String: Any]
    precondition(stored.count == 4 && stored["ticket"] as? String == "ZK123456")
    precondition(stored["target_pid"] as? Int == 42 && stored["window_title"] as? String == "Fixture")
    precondition(stored["expected_texts"] as? [String] == ["Skydive", "核验通过"])
    print("PASS private, exclusive MCP receipt without instruction text")
}

private func testComposerGate() {
    let text = "核对 😀 café 01234567"
    var gate = ComposerGate(expected: text)
    precondition(gate.observe(value: nil, focused: false, phase: "idle") == .wait)
    precondition(gate.observe(value: "核对", focused: true, phase: "idle") == .wait)
    precondition(gate.observe(value: text, focused: false, phase: "idle") == .wait)
    precondition(gate.observe(value: text, focused: true, phase: "idle") == .wait)
    precondition(gate.observe(value: nil, focused: false, phase: "unknown") == .wait)
    precondition(gate.observe(value: text, focused: true, phase: "idle") == .wait)
    precondition(gate.observe(value: text, focused: true, phase: "idle") == .ready)
    for wrong in ["completely different", text + "!", text.decomposedStringWithCanonicalMapping] {
        var test = ComposerGate(expected: text)
        precondition(test.observe(value: wrong, focused: true, phase: "idle") == .stop)
        precondition(test.reason == "draft_changed")
    }
    var busy = ComposerGate(expected: text)
    precondition(busy.observe(value: text, focused: true, phase: "working") == .stop)
    for _ in 0..<3 {
        precondition(busy.observe(value: text, focused: true, phase: "active") == .wait)
    }
    precondition(busy.busySamples == 3 && busy.nextDelayUS(checks: 3) == 95000)
    precondition(busy.observe(value: text, focused: true, phase: "idle") == .wait)
    precondition(busy.nextDelayUS(checks: 4) == 12000)
    precondition(busy.observe(value: text, focused: true, phase: "active") == .wait)
    precondition(busy.busySamples == 4 && busy.nextDelayUS(checks: 5) == 95000)
    precondition(busy.observe(value: text, focused: true, phase: "idle") == .wait)
    precondition(busy.observe(value: text, focused: true, phase: "idle") == .ready)
    precondition(busy.observe(value: "", focused: true, phase: "idle") == .stop)
    precondition(busy.observe(value: text, focused: false, phase: "active") == .stop)
    precondition(busy.observe(value: text, focused: false, phase: "idle") == .stop)
    var live = ComposerGate(expected: text)
    precondition(live.observe(value: text, focused: true, phase: "active", steering: true) == .wait)
    precondition(live.observe(value: text, focused: true, phase: "working", steering: true) == .ready)
    precondition(live.observe(value: text, focused: true, phase: "idle", steering: true) == .stop)
    var edited = ComposerGate(expected: text)
    _ = edited.observe(value: text, focused: true, phase: "idle")
    precondition(edited.observe(value: "核对", focused: true, phase: "idle") == .stop)
    var blurred = ComposerGate(expected: text)
    for _ in 0..<6 {
        precondition(blurred.observe(value: text, focused: false, phase: "idle") == .wait)
    }
    precondition(blurred.reason == "composer_not_focused")
    print("PASS late draft, focus, changed text, active session and exact UTF-8 checks")
}
