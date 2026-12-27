import Foundation
import ApplicationServices

// Compiled only into the repository's MCP build of skydive-cli.
struct MCPRequest: Decodable {
    let job_id: String
    let task: String
    let target: WindowQuery

    static func read() -> MCPRequest {
        let input = FileHandle.standardInput.readDataToEndOfFile()
        guard let request = try? JSONDecoder().decode(MCPRequest.self, from: input),
              request.job_id.utf8.count == 32, request.job_id.allSatisfy({ $0.isHexDigit && !$0.isUppercase }),
              (request.target.target_pid ?? 0) > 0, !request.target.window_title.isEmpty else {
            fail("invalid_mcp_request")
        }
        return request
    }

    func checkCancellation() {
        let file = FileManager.default.homeDirectoryForCurrentUser
            .appendingPathComponent("Library/Application Support/SkydiveMCP/jobs/\(job_id).cancel")
        if FileManager.default.fileExists(atPath: file.path) { finish(["state": "cancelled"], 2) }
    }

    func checkTarget() {
        checkCancellation()
        let obs = target.inspect()
        guard obs.target_state == "matched", !obs.observed else {
            finish(["state": "target_changed"], 2)
        }
    }

    // Persist only correlation data. No instruction, reply or arbitrary path from the client.
    func save(_ ticket: String, in directory: URL = FileManager.default.homeDirectoryForCurrentUser
              .appendingPathComponent("Library/Application Support/SkydiveMCP/jobs")) throws {
        _ = try checkedFile(directory, directory: true, privateMode: true)
        let encoded = try JSONEncoder().encode(target)
        guard var record = try JSONSerialization.jsonObject(with: encoded) as? [String: Any] else {
            throw Problem("invalid_target")
        }
        record["ticket"] = ticket
        let data = try JSONSerialization.data(withJSONObject: record)
        try data.write(to: directory.appendingPathComponent(job_id), options: .withoutOverwriting)
    }
}

// The launcher can rebuild its AX text area as a long instruction wraps. Never
// hold the pre-typing AX element across that change or submit an edited draft.
struct ComposerGate {
    enum Decision { case wait, ready, stop }
    let expected: String
    private(set) var reason = "composer_unavailable"
    private var exactSeen = false
    private var previousReady = false
    private(set) var busySamples = 0

    init(expected: String) { self.expected = expected }

    // As soon as the complete, focused draft is idle, use the same second
    // sampling interval as a warm composer. Preserve the entire busy history.
    func nextDelayUS(checks: Int) -> useconds_t {
        if previousReady { return 12000 }
        if busySamples > 0 { return 95000 }
        return checks < 3 ? 12000 : 65000
    }

    mutating func observe(value: String?, focused: Bool, phase: String, steering: Bool = false) -> Decision {
        let stable = previousReady
        previousReady = false
        let expectedPhase = steering ? (phase == "active" || phase == "working") : phase == "idle"
        guard expectedPhase else {
            if phase == "unknown" {
                reason = "composer_state_unknown"
                return .wait
            }
            reason = "session_changed"
            // On reconnect the Stop menu can become enabled while the same
            // tagged draft is still in the editor. Wait, but never submit into
            // an active session. Any loss of ownership after this aborts.
            if !steering, phase == "active", focused, let value,
               value.utf8.elementsEqual(expected.utf8) {
                exactSeen = true
                busySamples += 1
                return .wait
            }
            return .stop
        }
        if busySamples > 0 && (!focused || value == nil) {
            reason = "composer_changed"
            return .stop
        }
        guard let value else {
            reason = "composer_unavailable"
            return .wait
        }
        guard value.utf8.elementsEqual(expected.utf8) else {
            let catchingUp = !exactSeen && expected.utf8.starts(with: value.utf8)
            reason = catchingUp ? "draft_incomplete" : "draft_changed"
            return catchingUp ? .wait : .stop
        }
        exactSeen = true
        guard focused else {
            reason = "composer_not_focused"
            return .wait
        }
        previousReady = true
        reason = "composer_unstable"
        return stable ? .ready : .wait
    }
}

#if !SKYDIVE_TESTS
extension MCPRequest {
    func sendOnce(_ text: String, ticket: Ticket, owner: pid_t, sample: () -> (String, E?),
                  field: () -> E?, state: () -> String, submit: () -> Void) -> Int {
        var gate = ComposerGate(expected: text)
        func decline(_ reason: String) -> Never {
            finish(["id": ticket.id, "state": "draft_unsubmitted", "reason": reason,
                    "composer_busy_samples": gate.busySamples], 2)
        }
        func storeReady() -> Bool {
            guard let db = try? TaskDB(), let high = try? db.highWater() else { return false }
            guard db.profile == ticket.profile, high == ticket.before else { decline("store_changed") }
            if gate.busySamples > 0 {
                guard (try? db.scalar("SELECT NOT EXISTS(SELECT 1 FROM pending)")) == 1 else { decline("store_changed") }
            }
            return true
        }
        func checkWindow() {
            checkCancellation()
            let obs = target.inspect()
            guard obs.target_state == "matched", !obs.observed else { decline("target_changed") }
        }
        let start = ProcessInfo.processInfo.systemUptime
        var refocused = false
        var storeUnavailable = false
        // A newly focused launcher can briefly connect before the first Return.
        // Allow that transition more time only with the exact, focused draft.
        var checks = 0
        while ProcessInfo.processInfo.systemUptime - start < (gate.busySamples > 0 ? 8.0 : 2.5) {
            // Two quick reads for a responsive editor. Limit AX work during reconnect.
            usleep(gate.nextDelayUS(checks: checks))
            checks += 1
            checkCancellation()
            storeUnavailable = false
            let (phase, input) = sample()
            var pid: pid_t = 0
            if let input {
                guard AXUIElementGetPid(input, &pid) == .success, pid == owner else { decline("composer_changed") }
            }
            let value = input.flatMap { get($0, "Value") as? String }
            let focused = input.flatMap { get($0, "Focused") as? Bool }
            switch gate.observe(value: value, focused: focused == true, phase: phase) {
            case .stop:
                decline(gate.reason)
            case .wait:
                if phase == "active" {
                    checkWindow()
                    guard storeReady() else { decline("store_unavailable") }
                    continue
                }
                // Refocus only our exact tagged draft in the original, otherwise idle session.
                if !refocused, let input, focused == false, gate.reason == "composer_not_focused",
                   ProcessInfo.processInfo.systemUptime - start >= 0.5, WindowQuery.idle {
                    checkWindow()
                    guard storeReady() else { storeUnavailable = true; continue }
                    guard state() == "idle", let live = field(), CFEqual(input, live),
                          let actual = get(live, "Value") as? String, actual.utf8.elementsEqual(text.utf8)
                    else { decline("composer_changed") }
                    refocused = true
                    AXUIElementSetAttributeValue(live, "AXFocused" as CFString, kCFBooleanTrue)
                }
            case .ready:
                checkWindow()
                guard storeReady() else { storeUnavailable = true; continue }
                let finalPhase = state()
                if finalPhase != "idle" {
                    guard gate.observe(value: value, focused: focused == true, phase: finalPhase) == .wait
                    else { decline(gate.reason) }
                    continue
                }
                guard let input, let current = field(), CFEqual(input, current),
                      let actual = get(current, "Value") as? String,
                      get(current, "Focused") as? Bool == true else { continue }
                guard actual.utf8.elementsEqual(text.utf8) else { decline("draft_changed") }
                checkCancellation()
                submit()
                return gate.busySamples
            }
        }
        decline(storeUnavailable ? "store_unavailable" : gate.reason)
    }
}
#endif
