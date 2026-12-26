// Offline unit tests for macos/Extras.swift.
// Never opens overlay windows, touches live AX targets, or reads personal preferences.
import Foundation

@main
struct ExtrasTests {
    static func run() throws {
        testAnnotationParsing()
        testBlockedTargets()
        testLayoutAndCoordinates()
        try testPreferencesPlistAndObserved()
        testNotesValidationAndReadSelection()
        testStrictJSONHelpers()
        print("PASS offline Extras unit tests")
    }

    static func main() throws {
        try run()
    }

    static func expect(_ cond: Bool, _ msg: String) {
        if !cond {
            fputs("FAIL: \(msg)\n", stderr)
            exit(1)
        }
    }

    static func testStrictJSONHelpers() {
        let dict: [String: Any] = [
            "flagTrue": true,
            "flagFalse": false,
            "intVal": 15,
            "floatVal": 15.5,
            "zero": 0,
            "strVal": "15",
        ]
        expect(strictBool(dict, "flagTrue") == true, "bool true")
        expect(strictBool(dict, "flagFalse") == false, "bool false")
        expect(strictBool(dict, "intVal") == nil, "int rejected as bool")
        expect(strictInt(dict, "intVal") == 15, "int parsed")
        expect(strictInt(dict, "flagTrue") == nil, "bool rejected as int")
        expect(strictInt(dict, "flagFalse") == nil, "bool false rejected as int")
        expect(strictInt(dict, "floatVal") == nil, "float rejected as int")
        expect(strictInt(dict, "strVal") == nil, "string rejected as int")
    }

    static func testAnnotationParsing() {
        switch parseAnnotationRequest(["operation": "annotate", "mode": "clear"]) {
        case .ok(let req): expect(req.mode == .clear, "clear ok")
        case .err(let e): expect(false, "clear failed: \(e)")
        }

        switch parseAnnotationRequest(["operation": "annotate", "mode": "invalid"]) {
        case .err(let e): expect(e == "invalid_mode", "invalid_mode")
        case .ok: expect(false, "invalid mode accepted")
        }

        let valid: [String: Any] = [
            "operation": "annotate",
            "mode": "point",
            "window_title": "Demo Window",
            "target_pid": 42,
            "anchor": "Verify",
            "label": "Click here",
            "seconds": 5,
        ]
        switch parseAnnotationRequest(valid) {
        case .ok(let req):
            expect(req.mode == .point && req.targetPID == 42 && req.seconds == 5, "valid point")
        case .err(let e): expect(false, "valid failed: \(e)")
        }

        var bad = valid
        bad["seconds"] = 1
        if case .err(let e) = parseAnnotationRequest(bad) {
            expect(e == "invalid_seconds", "seconds min")
        } else { expect(false, "seconds=1 accepted") }

        bad = valid
        bad["seconds"] = 61
        if case .err(let e) = parseAnnotationRequest(bad) {
            expect(e == "invalid_seconds", "seconds max")
        } else { expect(false, "seconds=61 accepted") }

        bad = valid
        bad["label"] = String(repeating: "a", count: 101)
        if case .err(let e) = parseAnnotationRequest(bad) {
            expect(e == "invalid_label", "label > 100")
        } else { expect(false, "label > 100 accepted") }

        bad = valid
        bad["anchor"] = "Enter password"
        if case .err(let e) = parseAnnotationRequest(bad) {
            expect(e == "sensitive_or_high_risk_request", "sensitive anchor")
        } else { expect(false, "sensitive anchor accepted") }

        bad = valid
        bad["extra"] = "nope"
        if case .err(let e) = parseAnnotationRequest(bad) {
            expect(e == "unknown_argument", "unknown key")
        } else { expect(false, "unknown key accepted") }

        bad = valid
        bad["target_pid"] = true
        if case .err(let e) = parseAnnotationRequest(bad) {
            expect(e == "invalid_target_pid", "bool pid rejected")
        } else { expect(false, "bool pid accepted") }

        bad = valid
        bad["label"] = "Line1\nLine2"
        if case .err(let e) = parseAnnotationRequest(bad) {
            expect(e == "invalid_text", "newline rejected")
        } else { expect(false, "newline accepted") }
    }

    static func testBlockedTargets() {
        expect(isBlockedTarget(bundleID: "com.apple.Terminal", processName: "Terminal", pid: 100), "Terminal blocked")
        expect(isBlockedTarget(bundleID: "com.openai.sky.dive", processName: "Skydive", pid: 101), "Skydive blocked")
        expect(isBlockedTarget(bundleID: "com.1password.1password", processName: "1Password", pid: 102), "1Password blocked")
        expect(isBlockedTarget(bundleID: "com.apple.SecurityAgent", processName: "SecurityAgent", pid: 103), "SecurityAgent blocked")
        expect(isBlockedTarget(bundleID: "com.example.App", processName: "App", pid: getpid()), "self blocked")
        expect(!isBlockedTarget(bundleID: "local.skydive.fixture", processName: "Fixture", pid: getpid() + 10), "normal app allowed")
    }

    static func testLayoutAndCoordinates() {
        let converted = axToCocoaRect(CGRect(x: 100, y: 200, width: 80, height: 40), primaryHeight: 1000)
        expect(converted == CGRect(x: 100, y: 760, width: 80, height: 40), "AX to Cocoa conversion")

        let screen = CGRect(x: 0, y: 0, width: 1440, height: 900)
        let box = CGRect(x: 200, y: 300, width: 120, height: 32)
        guard let above = computeOverlayLayout(box: box, screen: screen, noteSize: CGSize(width: 150, height: 40)) else {
            expect(false, "above layout missing"); return
        }
        expect(above.noteAbove, "placed above when room")
        expect(above.noteRect.minY > above.boxRect.maxY, "note above box in local coords")

        let nearTop = CGRect(x: 200, y: 860, width: 120, height: 30)
        guard let below = computeOverlayLayout(box: nearTop, screen: screen, noteSize: CGSize(width: 150, height: 40)) else {
            expect(false, "below layout missing"); return
        }
        expect(!below.noteAbove, "placed below when near top")
        expect(below.noteRect.maxY < below.boxRect.minY, "note below box in local coords")

        let tiny = CGRect(x: 10, y: 10, width: 1, height: 20)
        expect(computeOverlayLayout(box: tiny, screen: screen, noteSize: CGSize(width: 120, height: 32)) == nil, "tiny rejected")

        let offscreen = CGRect(x: -50, y: 10, width: 100, height: 30)
        expect(computeOverlayLayout(box: offscreen, screen: screen, noteSize: CGSize(width: 120, height: 32)) == nil, "offscreen rejected")
    }

    static func testPreferencesPlistAndObserved() throws {
        let dir = FileManager.default.temporaryDirectory.appendingPathComponent("skydive-extras-test-\(UUID().uuidString)")
        try FileManager.default.createDirectory(at: dir, withIntermediateDirectories: true)
        defer { try? FileManager.default.removeItem(at: dir) }

        let missing = readSavedPreferences(from: dir.appendingPathComponent("missing.plist"))
        expect(missing["ok"] as? Bool == true && missing["state"] as? String == "unavailable", "missing plist unavailable")
        expect(missing["runtime_confirmed"] as? Bool == false, "runtime_confirmed false")

        let plistURL = dir.appendingPathComponent("com.openai.sky.dive.plist")
        let plistDict: [String: Any] = [
            "skydive.cursorSpeed": "FAST",
            "skydive.modelSpeed": "weird",
        ]
        let plistData = try PropertyListSerialization.data(fromPropertyList: plistDict, format: .xml, options: 0)
        try plistData.write(to: plistURL)

        let read = handlePreferences(["operation": "preferences"], plistURL: plistURL)
        expect(read["state"] as? String == "read", "plist read")
        expect(read["action_speed"] as? String == "fast", "normalized fast")
        expect(read["model_speed"] as? String == "unknown", "unknown value")
        expect(read["reasoning"] as? String == "unset", "unset value")

        // Symlink must be refused.
        let linkURL = dir.appendingPathComponent("link.plist")
        try FileManager.default.createSymbolicLink(at: linkURL, withDestinationURL: plistURL)
        let linked = readSavedPreferences(from: linkURL)
        expect(linked["state"] as? String == "unavailable", "symlink refused")

        // Unconfirmed write denied.
        let denied = handlePreferences(
            ["operation": "preferences", "setting": "action_speed", "value": "fast", "confirmed": false],
            plistURL: plistURL
        )
        expect(denied["ok"] as? Bool == false && denied["state"] as? String == "explicit_setting_confirmation_required", "unconfirmed denied")

        expect(prefMatches(key: "action_speed", value: "fast", label: "FAST"), "EN match")
        expect(prefMatches(key: "action_speed", value: "fast", label: "快速"), "ZH match")
        expect(!prefMatches(key: "action_speed", value: "fast", label: "慢速"), "mismatch")

        let obsSel = prefObserved(key: "action_speed", value: "fast", change: true, selected: true, before: "balanced", after: ["action_speed": "fast"])
        expect(obsSel["ok"] as? Bool == true && obsSel["state"] as? String == "selection_observed", "selection_observed")

        let obsSaved = prefObserved(key: "action_speed", value: "fast", change: true, selected: false, before: "balanced", after: ["action_speed": "fast"])
        expect(obsSaved["ok"] as? Bool == true && obsSaved["state"] as? String == "saved_change_observed", "saved_change_observed")

        let obsUnconf = prefObserved(key: "action_speed", value: "fast", change: true, selected: false, before: "fast", after: ["action_speed": "fast"])
        expect(obsUnconf["ok"] as? Bool == false && obsUnconf["state"] as? String == "setting_unconfirmed", "setting_unconfirmed")
    }

    static func testNotesValidationAndReadSelection() {
        expect(validateNotesArgs(["operation": "notes", "native_file": "a.txt"]) == nil, "missing dir rejected")
        expect(validateNotesArgs(["operation": "notes", "native_directory": "demo", "native_file": ".env"]) == nil, "sensitive filename rejected")
        expect(validateNotesArgs(["operation": "notes", "native_directory": "demo", "native_file": "a.txt", "extra": "x"]) == nil, "extra key rejected")
        expect(validateNotesArgs(["operation": "notes", "native_directory": "demo", "native_file": "notes.md"]) != nil, "valid selection")

        var calls = 0
        let ok = readNoteSelection(same: { true }, read: { calls += 1; return "Hello note" })
        expect(ok["ok"] as? Bool == true && ok["untrusted_text"] as? String == "Hello note" && calls == 2, "double read ok")

        let changed = readNoteSelection(same: { false }, read: { "Hello" })
        expect(changed["state"] as? String == "note_selection_changed", "selection changed")

        var flip = false
        let unstable = readNoteSelection(same: { true }, read: { flip.toggle(); return flip ? "A" : "B" })
        expect(unstable["state"] as? String == "note_unavailable", "unstable body rejected")

        let secret = readNoteSelection(same: { true }, read: { "my api_key is 123" })
        expect(secret["state"] as? String == "note_unavailable", "secret body rejected")

        let tooLong = readNoteSelection(same: { true }, read: { String(repeating: "x", count: 4097) })
        expect(tooLong["state"] as? String == "note_unavailable", "overlong body rejected")
    }
}
