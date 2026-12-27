import AppKit
import SQLite3

// Use the same read-only handle and identity checks as the ticket matcher.
extension TaskDB {
    var supportsSessions: Bool {
        (try? scalar("""
          SELECT COUNT(*) FROM history_session WHERE singleton=1 AND confirmed=1 AND id IS NOT NULL
          AND writer_pid>0 AND number>0 AND NOT EXISTS(SELECT 1 FROM pending)
          AND NOT EXISTS(SELECT 1 FROM history_items WHERE 0 AND created>0 AND kind='user_text' AND record IS NULL)
          """)) != nil
    }

    func session(_ writer: pid_t) throws -> Int64 {
        try scalar("""
          SELECT coalesce((SELECT number FROM history_session WHERE singleton=1 AND confirmed=1
          AND id IS NOT NULL AND writer_pid=\(writer) AND NOT EXISTS(SELECT 1 FROM pending)),0)
          """)
    }

    func linked(_ row: Record, _ request: String) throws -> Bool {
        guard let created = row.created, created > 0, row.id > 0 else { return false }
        let stmt = try prepare("""
          SELECT count(*) FROM history_items WHERE kind='user_text' AND created>=?1 AND
          CASE WHEN length(record)<=1048576 AND json_valid(CAST(record AS TEXT)) THEN
          json_extract(CAST(record AS TEXT),'$.text')=?2 AND
          json_array_length(CAST(record AS TEXT),'$.task_ids')=1 AND
          json_type(CAST(record AS TEXT),'$.task_ids[0]')='integer' AND
          json_extract(CAST(record AS TEXT),'$.task_ids[0]')=?3 ELSE 0 END
          """)
        defer { sqlite3_finalize(stmt) }
        guard sqlite3_bind_double(stmt, 1, created) == SQLITE_OK,
              sqlite3_bind_text(stmt, 2, request, -1, unsafeBitCast(-1, to: sqlite3_destructor_type.self)) == SQLITE_OK,
              sqlite3_bind_int64(stmt, 3, row.id) == SQLITE_OK, sqlite3_step(stmt) == SQLITE_ROW else {
            throw TaskDB.invalid
        }
        return sqlite3_column_int64(stmt, 0) == 1
    }

    func activity(_ row: Record) throws -> [String: Any] {
        guard let created = row.created, created > 0 else { return [:] }
        let stmt = try prepare("""
          SELECT kind, COUNT(*), min(created), max(created) FROM history_items
          WHERE created>=?1 AND created<=?1+300 AND kind IN ('command','command_result','reasoning')
          AND CASE WHEN length(record)<=1048576 AND json_valid(CAST(record AS TEXT)) THEN
          EXISTS(SELECT 1 FROM json_each(CAST(record AS TEXT),'$.task_ids')
                 WHERE type='integer' AND value=?2) ELSE 0 END GROUP BY kind
          """)
        defer { sqlite3_finalize(stmt) }
        sqlite3_bind_double(stmt, 1, created)
        sqlite3_bind_int64(stmt, 2, row.id)
        var result: [String: Any] = ["native_commands": 0, "native_results": 0, "native_reasoning_events": 0]
        var last = 0.0
        while true {
            let step = sqlite3_step(stmt)
            if step == SQLITE_DONE { break }
            guard step == SQLITE_ROW else { throw TaskDB.invalid }
            let kind = String(cString: sqlite3_column_text(stmt, 0))
            let name = kind == "command_result" ? "result" : kind
            result[kind == "reasoning" ? "native_reasoning_events" : "native_\(name)s"] = sqlite3_column_int(stmt, 1)
            if kind != "reasoning" {
                result["first_\(name)_after_creation_ms"] = Int((sqlite3_column_double(stmt, 2) - created) * 1000)
            }
            if sqlite3_column_double(stmt, 3) > last {
                last = sqlite3_column_double(stmt, 3)
                result["last_native_event"] = kind
            }
        }
        return result
    }
}

extension Ticket {
    func question(_ row: Record) -> String? {
        guard let title = row.title, title.hasPrefix("ASK "), title.hasSuffix(" " + tag),
              title.utf16.count <= 512, title.rangeOfCharacter(from: .controlCharacters.union(.newlines)) == nil
        else { return nil }
        let text = String(title.dropFirst(4).dropLast(tag.count + 1))
        return text.isEmpty || text.contains(tag) || text.trimmingCharacters(in: .whitespaces) != text ? nil : text
    }

    func snapshot(_ db: TaskDB, _ row: Record, _ submitted: Bool) -> [String: Any] {
        var (state, text) = decode(row)
        if row.state == "user_takeover" || row.reason == "user_takeover" {
            state = "takeover"; text = nil
        } else if state != "failed", let q = question(row) {
            state = "question"; text = q
        } else if ["needs_input", "waiting_for_input"].contains(row.state) {
            state = "question"; text = nil
        } else if submitted && state == "pending" { state = "submitted" }
        var out = (try? db.activity(row)) ?? [:]
        out["native_file_count"] = try? db.scalar("SELECT COUNT(*) FROM file_task_refs WHERE task_id=\(row.id)")
        out["state"] = state
        out["id"] = id
        out["request_matched"] = true
        if state == "result", row.hidden == false, row.state == "done",
           (row.reason ?? "").isEmpty || row.reason == "success" {
            // Used only for a bounded chain handoff. Missing queue evidence
            // cannot authorize a delayed switch to the next window.
            out["latest_completed"] = (try? db.scalar("""
              SELECT NOT EXISTS(SELECT 1 FROM pending) AND (SELECT MAX(id) FROM tasks)=\(row.id)
              """)) == 1
        }
        out["text"] = text
        out["active"] = row.state == "active" && row.hidden != true
        let stopped = ["cancelled", "canceled", "stopped"]
        if stopped.contains(row.state) || stopped.contains(row.reason ?? "") { out["confirmed_stopped"] = true }
        let blocked = ["safety_blocked", "safetystopped", "focus_changed", "input_blocked", "permission_denied",
                       "paused", "connection_error", "disconnected", "usage_limit_reached", "access_denied"]
        if let reason = row.reason, blocked.contains(reason) { out["native_hint"] = reason }
        if row.state == "active", row.hidden == false, (row.reason ?? "").isEmpty, out["native_hint"] == nil,
           let writer = skydivePID(), let epoch = try? db.session(writer), epoch > 0,
           (try? db.linked(row, row.request)) == true {
            out["epoch"] = epoch
            out["high"] = try? db.highWater()
            out["row"] = row.id
        }
        return out
    }
}

private func skydivePID() -> pid_t? {
    let apps = NSRunningApplication.runningApplications(withBundleIdentifier: "com.openai.sky.dive")
    return apps.count == 1 ? apps[0].processIdentifier : nil
}

struct SessionControl: Decodable {
    let operation: String
    let ticket: String
    let epoch: Int64
    let high: Int64
    let question: String?
    let instruction: String?
    let target: WindowQuery

    func perform(_ db: TaskDB, writer: pid_t, state: () -> String, stop: () -> Bool,
                 field: () -> E?, typeText: (String) -> Void, submit: () -> Void) throws -> Never {
        let original = try Ticket.load(ticket)
        func current() throws -> Record {
            guard epoch > 0, original.row != nil, skydivePID() == writer,
                  ["active", "working"].contains(state()), try db.session(writer) == epoch,
                  try db.highWater() == high, let row = try db.lookup(original),
                  row.state == "active", row.hidden == false, (row.reason ?? "").isEmpty,
                  try db.linked(row, row.request), original.question(row) == question else {
                throw Problem("session_changed")
            }
            return row
        }
        let row = try current()
        if operation == "stop" {
            guard question == nil, stop() else { throw Problem("stop_unconfirmed") }
            // The native Stop action may close a row as done/paused. A pause
            // alone is ambiguous. Confirm the same bound row and idle UI twice.
            var stable = 0
            for _ in 0..<12 {
                usleep(150000)
                guard skydivePID() == writer, try db.highWater() == high,
                      let ended = try db.lookup(original), ended.id == row.id,
                      ended.submission_id == row.submission_id else { break }
                if ended.state == "done" && ended.reason == "paused" && ended.hidden == false,
                   state() == "idle", try db.scalar("SELECT NOT EXISTS(SELECT 1 FROM pending)") == 1 {
                    stable += 1
                    if stable == 2 { finish(["state": "stop_observed"]) }
                } else {
                    stable = 0
                }
                if ended.state == "user_takeover" || ended.reason == "user_takeover" { break }
            }
            finish(["state": "cancellation_requested"])
        }
        guard operation == "steer", let instruction, instruction.utf16.count <= 1024,
              target.inspect().target_state == "matched", let editor = field(), str(editor, "Role") == "AXTextArea",
              get(editor, "Value") as? String == "" else { throw Problem("session_not_ready") }
        let text = instruction + " 回执仍使用原任务末尾标记 " + original.tag + "。"
        guard text.utf16.count <= 1024 else { throw Problem("instruction_too_long") }
        if get(editor, "Focused") as? Bool != true {
            AXUIElementSetAttributeValue(editor, "AXFocused" as CFString, kCFBooleanTrue)
            usleep(80000)
        }
        func editorReady(_ value: String) throws {
            _ = try current()
            guard target.inspect().target_state == "matched", let input = field(), CFEqual(input, editor),
                  get(input, "Focused") as? Bool == true, let actual = get(input, "Value") as? String,
                  actual.utf8.elementsEqual(value.utf8) else { throw Problem("composer_changed") }
        }
        let wake = db.watchWrites()
        try editorReady("")
        typeText(text)
        var gate = ComposerGate(expected: text)
        let deadline = ProcessInfo.processInfo.systemUptime + 2.5
        var checks = 0
        while true {
            guard ProcessInfo.processInfo.systemUptime < deadline else { throw Problem(gate.reason) }
            usleep(gate.nextDelayUS(checks: checks))
            checks += 1
            let input = field()
            let value = input.flatMap { get($0, "Value") as? String }
            let focused = input.flatMap { get($0, "Focused") as? Bool } == true
            switch gate.observe(value: value, focused: focused, phase: state(), steering: true) {
            case .stop: throw Problem(gate.reason)
            case .wait: continue
            case .ready:
                _ = try current()
                var pid: pid_t = 0
                guard target.inspect().target_state == "matched", let input, let live = field(),
                      CFEqual(input, live), AXUIElementGetPid(live, &pid) == .success, pid == writer,
                      get(live, "Focused") as? Bool == true, let actual = get(live, "Value") as? String,
                      actual.utf8.elementsEqual(text.utf8) else { throw Problem("composer_changed") }
            }
            break
        }
        submit()
        let addition = Ticket(id: original.id, profile: original.profile, before: high,
                              requestHash: hashText(text), tag: original.tag, url: false)
        let mergeDeadline = ProcessInfo.processInfo.systemUptime + 4.8
        while ProcessInfo.processInfo.systemUptime < mergeDeadline {
            waitForStore(wake, seconds: 0.12)
            let latest = try db.highWater()
            if latest == high { continue }
            guard latest == high + 1, let ack = try db.lookup(addition), ack.id == latest,
                  ack.submission_id != row.submission_id, (ack.created ?? 0) >= (row.created ?? 0),
                  try db.lookup(original) != nil else { break }
            if try db.linked(row, text), ack.hidden == true, ack.state == "done", (ack.reason ?? "").isEmpty {
                finish(["state": "merged", "high": latest])
            }
        }
        finish(["state": "unconfirmed"], 2)
    }
}

// WAL changes are only a scheduling hint. Keep the original timeout on
// unsupported filesystems, no traffic, or a replaced/closed WAL.
final class StoreWake {
    private let file: Int32
    private let queue: Int32

    init?(_ url: URL) {
        guard let meta = try? checkedFile(url) else { return nil }
        let fd = open(url.path, O_EVTONLY | O_CLOEXEC | O_NOFOLLOW)
        guard fd >= 0 else { return nil }
        var opened = stat()
        guard fstat(fd, &opened) == 0, opened.st_dev == meta.st_dev, opened.st_ino == meta.st_ino
        else { close(fd); return nil }
        let kq = kqueue()
        guard kq >= 0 else { close(fd); return nil }
        var request = kevent64_s()
        request.ident = UInt64(fd)
        request.filter = Int16(EVFILT_VNODE)
        request.flags = UInt16(EV_ADD | EV_CLEAR)
        request.fflags = UInt32(NOTE_WRITE | NOTE_EXTEND)
        guard kevent64(kq, &request, 1, nil, 0, 0, nil) == 0 else {
            close(kq); close(fd); return nil
        }
        file = fd
        queue = kq
    }

    deinit { close(queue); close(file) }

    func changed(within seconds: TimeInterval) -> Bool {
        var timeout = timespec(tv_sec: 0, tv_nsec: Int(seconds * 1e9))
        var event = kevent64_s()
        return kevent64(queue, nil, 0, &event, 1, 0, &timeout) > 0
            && event.flags & UInt16(EV_ERROR | EV_EOF) == 0
    }
}

func waitForStore(_ wake: StoreWake?, seconds: TimeInterval) {
    let start = ProcessInfo.processInfo.systemUptime
    // Coalesce write bursts and let a transaction commit before re-reading.
    let wait = wake?.changed(within: seconds) == true ? min(seconds, 0.016) : seconds
    let left = wait - (ProcessInfo.processInfo.systemUptime - start)
    if left > 0 { Thread.sleep(forTimeInterval: left) }
}

private struct ResultProbe: Decodable {
    let ticket: String
    let serial: Int
}

// Read only an already-bound ticket. Reopen the active store and recheck
// the ticket and row on every pull, even when the last sample was identical.
func observeResults() throws {
    var bound: Ticket?
    let decoder = JSONDecoder()
    while let line = readLine() {
        try autoreleasepool {
            guard line.utf8.count <= 128 else { throw TaskDB.invalid }
            let probe = try decoder.decode(ResultProbe.self, from: Data(line.utf8))
            if bound != nil { RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.001)) }
            let ticket = try Ticket.load(probe.ticket)
            guard ticket.row != nil, bound == nil || bound == ticket else { throw TaskDB.invalid }
            bound = ticket
            let observation: [String: Any]
            do {
                let store = try TaskDB()
                guard let row = try store.lookup(ticket) else { throw TaskDB.invalid }
                observation = ticket.snapshot(store, row, false)
            } catch {
                // Store locks and missing evidence never authorize any control.
                observation = ["id": ticket.id, "state": "unconfirmed", "request_matched": false]
            }
            let output: [String: Any] = ["serial": probe.serial, "observation": observation]
            let data = try JSONSerialization.data(withJSONObject: output)
            print(String(decoding: data, as: UTF8.self))
            fflush(stdout)
        }
    }
}
