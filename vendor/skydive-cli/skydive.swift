import AppKit
import ApplicationServices
import SQLite3
import CryptoKit

typealias E = AXUIElement
func get(_ e: E, _ key: String) -> AnyObject? {
  var v: CFTypeRef?
  AXUIElementCopyAttributeValue(e, "AX" + key as CFString, &v)
  return v
}
func str(_ e: E, _ k: String) -> String { get(e, k) as? String ?? "" }
func kids(_ e: E, _ k: String = "Children") -> [E] { get(e, k) as? [E] ?? [] }
func label(_ e: E) -> String {
  ["Title", "Description", "Help", "Value", "Identifier"].map { str(e, $0) }.filter { !$0.isEmpty }
    .joined(separator: "|")
}
func finish(_ object: [String: Any], _ code: Int32 = 0) -> Never {
  print(
    String(
      decoding: try! JSONSerialization.data(withJSONObject: object, options: .sortedKeys),
      as: UTF8.self))
  exit(code)
}
func fail(_ reason: String) -> Never { finish(["error": reason], 1) }
// A visible launcher can temporarily expose only its window, without the Instructions field.
// Never toggle Hide Composer to recover: doing so can discard a draft.
enum ComposerStep { case ready, wait, show, raiseLauncher, stop }

func composerStep(
  idle: Bool, hasField: Bool, canShow: Bool, bareLauncher: Bool, attempt: Int,
  triedShow: Bool, triedRaise: Bool
) -> ComposerStep {
  guard idle else { return .stop }
  if hasField { return .ready }
  if canShow && !triedShow { return .show }
  if bareLauncher && attempt >= 6 && !triedRaise { return .raiseLauncher }
  return .wait
}

let version = "0.3.0"
let fm = FileManager.default
let cliRoot = fm.homeDirectoryForCurrentUser.appendingPathComponent(
  "Library/Application Support/SkydiveAXCLI")
let ticketDir = cliRoot.appendingPathComponent("tickets-v1")
let storeRoot = fm.homeDirectoryForCurrentUser.appendingPathComponent(
  "Library/Application Support/com.openai.sky.dive/Tasks")

struct Problem: LocalizedError {
  let message: String
  init(_ message: String) { self.message = message }
  var errorDescription: String? { message }
}
func hashText(_ s: String) -> String {
  Data(SHA256.hash(data: Data(s.utf8))).base64EncodedString()
}
func checkedFile(_ path: URL, directory: Bool = false, privateMode: Bool = false) throws -> stat {
  var info = stat()
  guard lstat(path.path, &info) == 0, info.st_uid == getuid(),
    (info.st_mode & S_IFMT) == (directory ? S_IFDIR : S_IFREG),
    !privateMode || info.st_mode & 0o077 == 0
  else { throw Problem("文件类型、属主或权限异常") }
  return info
}
func validID(_ id: String) -> Bool {
  id.utf8.count == 8 && id.range(of: #"^ZK[0-9]{6}\z"#, options: .regularExpression) != nil
}
struct Record: Codable {
  let id: Int64
  let submission_id: String
  let request: String
  let source: String
  let state: String
  let title: String?
  let reason: String?
  #if SKYDIVE_MCP
  let created: Double?
  let hidden: Bool?
  #endif
}

// The original request and reply stay in the client. Store only correlation metadata.
struct Ticket: Codable, Equatable {
  let id: String
  let profile: String
  let before: Int64
  let requestHash: String
  let tag: String
  let url: Bool
  var row: Int64?
  var submission: String?

  static func make(_ task: String, url: Bool, store: TaskDB) throws -> (Ticket, String) {
    var id: String
    repeat { id = "ZK" + String(Int.random(in: 100000...999999)) }
    while fm.fileExists(atPath: ticketDir.appendingPathComponent(id + ".json").path)
    let tag = String(UUID().uuidString.replacingOccurrences(of: "-", with: "").prefix(16))
    let value = url ? "<original URL>" : "<answer>"
    let request = task + " Finish by setting the task title to exactly 'OK \(value) \(tag)'. "
      + "Replace the angle-bracket placeholder with the exact single-line answer. "
      + "On failure set title 'NO <reason> \(tag)'. Use the task title only. "
      + "Do not draw, speak, type or paste the reply into any app."
    let ticket = Ticket(id: id, profile: store.profile, before: try store.highWater(),
                        requestHash: hashText(request), tag: tag, url: url)
    return (ticket, request)
  }
  func save(first: Bool, in dir: URL = ticketDir) throws {
    let path = dir.appendingPathComponent(id + ".json")
    let bytes = try JSONEncoder().encode(self)
    if first { try bytes.write(to: path, options: .withoutOverwriting) }
    else { try bytes.write(to: path, options: .atomic) }
  }
  static func load(_ id: String, in dir: URL = ticketDir) throws -> Ticket {
    guard validID(id) else { throw Problem("无效任务编号") }
    let path = dir.appendingPathComponent(id + ".json")
    let info = try checkedFile(path, privateMode: true)
    guard info.st_size < 16384 else { throw Problem("派发记录过大") }
    let t = try JSONDecoder().decode(Ticket.self, from: Data(contentsOf: path))
    guard t.id == id, t.before >= 0, t.tag.utf8.count == 16, t.tag.allSatisfy(\.isHexDigit),
      (t.row == nil) == (t.submission == nil)
    else { throw Problem("派发记录不匹配") }
    return t
  }
  func decode(_ record: Record) -> (String, String?) {
    let failed = ["failed", "cancelled", "canceled", "stopped", "error", "interrupted"]
    if failed.contains(record.state) || failed.contains(record.reason ?? "") { return ("failed", nil) }
    guard record.state == "done" else { return ("pending", nil) }
    let title = record.title ?? ""
    let end = " " + tag
    let ok = title.hasPrefix("OK ")
    guard title.utf8.count <= 65536, title.count > 3 + end.count,
      ok || title.hasPrefix("NO "), title.hasSuffix(end),
      title.rangeOfCharacter(from: .controlCharacters.union(.newlines)) == nil
    else { return ("unverified", nil) }
    let raw = String(title.dropFirst(3).dropLast(end.count))
    guard !raw.isEmpty, raw.trimmingCharacters(in: .whitespaces) == raw, !raw.contains(tag),
      !["<answer>", "<original URL>", "<reason>"].contains(raw)
    else { return ("unverified", nil) }
    if ok && url {
      guard !raw.contains("\\"), raw.rangeOfCharacter(from: .whitespacesAndNewlines) == nil,
        let parts = URLComponents(string: raw),
        ["http", "https"].contains(parts.scheme?.lowercased() ?? ""), !(parts.host ?? "").isEmpty
      else { return ("unverified", nil) }
    }
    return (ok ? "result" : "failed", raw)
  }
}

final class TaskDB {
  private let db: OpaquePointer
  private let file: URL
  #if SKYDIVE_MCP
  func watchWrites() -> StoreWake? { StoreWake(URL(fileURLWithPath: file.path + "-wal")) }
  #endif
  let profile: String
  static let invalid = Problem("Skydive 任务库不可用，需唯一的活动配置和 schema 4。")
  static func identity(_ file: URL) throws -> String {
    let info = try checkedFile(file)
    return hashText("\(file.path)\n\(info.st_dev):\(info.st_ino)")
  }
  static func openProfiles(_ root: URL) throws -> Set<String> {
    let apps = NSRunningApplication.runningApplications(withBundleIdentifier: "com.openai.sky.dive")
    guard apps.count == 1 else { throw invalid }
    let proc = Process(), pipe = Pipe()
    proc.executableURL = URL(fileURLWithPath: "/usr/sbin/lsof")
    proc.arguments = ["-nP", "-a", "-p", String(apps[0].processIdentifier), "-Fn"]
    proc.standardOutput = pipe
    proc.standardError = FileHandle.nullDevice
    try proc.run()
    let data = pipe.fileHandleForReading.readDataToEndOfFile()
    proc.waitUntilExit()
    guard proc.terminationStatus == 0, !apps[0].isTerminated else { throw invalid }
    let prefix = "n" + root.path + "/"
    return Set(String(decoding: data, as: UTF8.self).split(separator: "\n").compactMap { line in
      guard line.hasPrefix(prefix) else { return nil }
      let parts = line.dropFirst(prefix.count).split(separator: "/")
      return parts.count == 2 && parts[1] == "primary.sqlite3" ? String(parts[0]) : nil
    })
  }
  init(root: URL = storeRoot, active: (URL) throws -> Set<String> = TaskDB.openProfiles) throws {
    _ = try checkedFile(root, directory: true)
    let names = try fm.contentsOfDirectory(atPath: root.path).filter {
      $0.utf8.count == 64 && $0.allSatisfy(\.isHexDigit)
    }
    let candidates = Set(names)
    let selected = names.count > 1 ? try active(root) : candidates
    guard selected.count == 1, let name = selected.first, candidates.contains(name) else { throw Self.invalid }
    let folder = root.appendingPathComponent(name)
    _ = try checkedFile(folder, directory: true)
    for suffix in ["-wal", "-shm"] {
      _ = try checkedFile(folder.appendingPathComponent("primary.sqlite3" + suffix))
    }
    file = folder.appendingPathComponent("primary.sqlite3")
    profile = try Self.identity(file)
    var handle: OpaquePointer?
    guard sqlite3_open_v2(file.path, &handle, SQLITE_OPEN_READONLY, nil) == SQLITE_OK, let h = handle
    else { sqlite3_close(handle); throw Self.invalid }
    db = h
    sqlite3_busy_timeout(h, 800)
    guard sqlite3_db_readonly(h, "main") == 1,
      sqlite3_exec(h, "PRAGMA query_only=ON; PRAGMA trusted_schema=OFF", nil, nil, nil) == SQLITE_OK,
      try scalar("PRAGMA user_version") == 4,
      try scalar("SELECT count(*) FROM sqlite_master WHERE name='tasks' AND type='table'") == 1,
      try scalar("SELECT count(*) FROM pragma_table_info('tasks') WHERE (name='id' AND type='INTEGER' AND pk=1) OR (name='record' AND type='BLOB')") == 2
    else { throw Self.invalid }
  }
  deinit { sqlite3_close(db) }
  func prepare(_ sql: String) throws -> OpaquePointer {
    var stmt: OpaquePointer?
    guard sqlite3_prepare_v2(db, sql, -1, &stmt, nil) == SQLITE_OK, let result = stmt
    else { throw Self.invalid }
    return result
  }
  func scalar(_ sql: String) throws -> Int64 {
    let stmt = try prepare(sql)
    defer { sqlite3_finalize(stmt) }
    guard sqlite3_step(stmt) == SQLITE_ROW else { throw Self.invalid }
    return sqlite3_column_int64(stmt, 0)
  }
  func highWater() throws -> Int64 { try scalar("SELECT IFNULL(MAX(id),0) FROM tasks") }

  func lookup(_ ticket: Ticket) throws -> Record? {
    guard profile == ticket.profile, try Self.identity(file) == profile,
      try scalar("PRAGMA user_version") == 4, try highWater() >= ticket.before
    else { throw Problem("任务库已更换或回退") }
    let stmt = try prepare("""
      SELECT id, record FROM tasks
      WHERE id > ?1 AND instr(CAST(record AS TEXT), ?2) > 0
      """)
    defer { sqlite3_finalize(stmt) }
    let transient = unsafeBitCast(-1, to: sqlite3_destructor_type.self)
    guard sqlite3_bind_int64(stmt, 1, ticket.before) == SQLITE_OK,
      sqlite3_bind_text(stmt, 2, ticket.tag, -1, transient) == SQLITE_OK
    else { throw Self.invalid }
    var matched: Record?
    while true {
      let code = sqlite3_step(stmt)
      if code == SQLITE_DONE { break }
      guard code == SQLITE_ROW, let ptr = sqlite3_column_blob(stmt, 1) else { throw Self.invalid }
      let n = Int(sqlite3_column_bytes(stmt, 1))
      guard (1...1048576).contains(n) else { throw Self.invalid }
      let record = try JSONDecoder().decode(Record.self, from: Data(bytes: ptr, count: n))
      if hashText(record.request) != ticket.requestHash { continue }
      guard matched == nil, record.id == sqlite3_column_int64(stmt, 0),
        record.source == "typed", !record.submission_id.isEmpty,
        ticket.row == nil || (ticket.row == record.id && ticket.submission == record.submission_id)
      else { throw Problem("任务来源、记录或提交编号不唯一或已更换") }
      matched = record
    }
    if ticket.row != nil && matched == nil { throw Problem("已绑定的任务缺失或发生变化") }
    return matched
  }
}

func validFrameTarget(_ target: String) -> Bool {
  target == "screen" || (target.utf8.count <= 255 &&
    target.range(of: #"\A[A-Za-z0-9][A-Za-z0-9-]*(?:\.[A-Za-z0-9][A-Za-z0-9-]*)+\z"#, options: .regularExpression) != nil)
}

func shouldCapture(_ requested: Bool, _ record: Record, _ status: String) -> Bool {
  requested && record.state == "done" && status != "failed"
}

// Keyboard events are scoped to the selected process, never the global keyboard stream.
struct ComposerKeyboard {
  let pid: pid_t
  func submitKey() {
    for down in [true, false] {
      let ev = CGEvent(keyboardEventSource: nil, virtualKey: 36, keyDown: down)!
      ev.flags = []
      ev.postToPid(pid)
    }
  }
  private func postText(_ part: [UInt16]) {
    for down in [true, false] {
      let event = CGEvent(keyboardEventSource: nil, virtualKey: 0, keyDown: down)!
      event.flags = []
      if down { event.keyboardSetUnicodeString(stringLength: part.count, unicodeString: part) }
      event.postToPid(pid)
    }
  }
  #if SKYDIVE_MCP
  // One scoped Unicode event pair, with no clipboard access. The caller must
  // still read back the exact draft before posting a separate Return.
  func typeDraft(_ text: String) {
    if #available(macOS 27, *), text.utf16.count <= 1024 {
      postText(Array(text.utf16))
    } else {
      typeText(text)
    }
  }
  #endif
  func typeText(_ text: String) {
    let u = Array(text.utf16)
    var i = 0
    while i < u.count {
      var end = min(i + 16, u.count)
      if end < u.count && (0xD800...0xDBFF).contains(u[end - 1]) { end -= 1 }
      postText(Array(u[i..<end]))
      i = end
      usleep(25000)
    }
  }
}

#if SKYDIVE_TESTS
umask(0o077)
#if SKYDIVE_MCP
try testMCPDispatch()
#else
testComposer()
try testStore()
#endif
#else
func capture(_ id: String, target: String, idle: () -> Bool) -> Never {
  let dir = ticketDir
  var opts = ["-x", "-o"]
  if target == "screen" {
    opts.append("-m")
  } else {
    let pids = Set(
      NSRunningApplication.runningApplications(withBundleIdentifier: target).map {
        $0.processIdentifier
      })
    let windows = CGWindowListCopyWindowInfo([.optionOnScreenOnly], 0) as? [[String: Any]] ?? []
    guard
      let w = windows.first(where: {
        pids.contains($0["kCGWindowOwnerPID"] as? Int32 ?? -1) && $0["kCGWindowLayer"] as? Int == 0
      }), let num = w["kCGWindowNumber"] as? Int
    else { finish(["id": id, "state": "window_unavailable", "target": target], 2) }
    opts.append("-l" + String(num))
  }
  let url = dir.appendingPathComponent(id + ".png")
  let tmp = dir.appendingPathComponent(UUID().uuidString + ".png")
  let process = Process()
  process.executableURL = URL(fileURLWithPath: "/usr/sbin/screencapture")
  process.arguments = opts + [tmp.path]
  do {
    try process.run()
    process.waitUntilExit()
    guard process.terminationStatus == 0, NSImage(contentsOf: tmp) != nil, idle() else {
      throw CocoaError(.fileReadUnknown)
    }
    try fm.setAttributes([.posixPermissions: 0o600], ofItemAtPath: tmp.path)
    try fm.moveItem(at: tmp, to: url)
    finish([
      "id": id, "state": "frame_ready", "path": url.path, "target": target,
      "source": "macos_snapshot",
    ])
  } catch {
    try? fm.removeItem(at: tmp)
    finish(["id": id, "state": "capture_failed"], 2)
  }
}

#if SKYDIVE_MCP
let rawArgs = Array(CommandLine.arguments.dropFirst())
if rawArgs == ["--observe-result"] {
  do { try observeResults(); exit(0) } catch { exit(2) }
}
let control: SessionControl? = {
  guard rawArgs == ["--mcp-control"] else { return nil }
  guard let input = try? JSONDecoder().decode(SessionControl.self, from: FileHandle.standardInput.readDataToEndOfFile())
  else { fail("invalid_control") }
  return input
}()
let mcpRequest = (rawArgs == ["send", "--mcp"] || rawArgs == ["run", "--mcp"]) ? MCPRequest.read() : nil
let mcpWait: TimeInterval? = {
  guard rawArgs.count == 4, rawArgs[0] == "result", rawArgs[2] == "--wait-ms" else { return nil }
  guard let ms = Int(rawArgs[3]), (0...45000).contains(ms) else { fail("invalid_wait_ms") }
  return Double(ms) / 1000
}()
let args = control != nil ? ["send", "control"] : mcpRequest.map { [rawArgs[0], $0.task] } ?? (mcpWait == nil ? rawArgs : Array(rawArgs.prefix(2)))
#else
let args = Array(CommandLine.arguments.dropFirst())
#endif
let command = args.first ?? "help"
if command == "--version" { finish(["version": version]) }
if ["help","--help","-h"].contains(command) {
  finish(["usage": "skydive status | run [--url] TASK | send [--url] TASK | prepare [--url] TASK | result ID | wait ID | frame BUNDLE_ID|screen TASK",
          "note": "Replies come from the local task store. Skydive can see and control the desktop."])
}
let frame = command == "frame"
let dispatch = frame || ["run","send","prepare"].contains(command)
let urlMode = !frame && args.count == 3 && args[1] == "--url"
if frame {
  guard args.count == 3, validFrameTarget(args[1])
  else { fail("frame 需要应用的 Bundle ID 或 screen，以及单行任务") }
}
if dispatch {
  guard frame || args.count == 2 || urlMode else { fail("参数错误，请查看 --help") }
  let task = args.last!
  #if SKYDIVE_MCP
  let inputLimit = mcpRequest == nil ? 800 : 1024
  #else
  let inputLimit = 800
  #endif
  guard !task.isEmpty, task.trimmingCharacters(in: .whitespacesAndNewlines) == task,
    !task.hasPrefix("--"), task.utf16.count <= inputLimit,
    task.rangeOfCharacter(from: .controlCharacters.union(.newlines)) == nil
  else { fail("请输入不含首尾空格的单行任务，最长 800 个 UTF-16 单元") }
} else if ["result","wait"].contains(command) {
  guard args.count == 2, validID(args[1]) else { fail("无效任务编号") }
} else if command != "status" || args.count != 1 { fail("参数错误，请查看 --help") }

func poll(_ store: TaskDB, _ ticket: inout Ticket, timings: [String: Int] = [:], idle: ((Int64) -> Bool)? = nil) throws -> Never {
  #if SKYDIVE_MCP
  // poll() starts immediately after submitKey(). The lookup may take several seconds.
  let posted = mcpRequest == nil ? nil : clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
  // Arm before the first read. A write only wakes the next ticket lookup.
  let wake = (posted != nil || mcpWait != nil) ? store.watchWrites() : nil
  #endif
  let start = ProcessInfo.processInfo.systemUptime
  let until = start + (command == "send" ? 8 : 90)
  var grace: TimeInterval?
  while true {
    let now = ProcessInfo.processInfo.systemUptime
    var state = "unconfirmed"
    if let row = try store.lookup(ticket) {
      #if SKYDIVE_MCP
      let matched = clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
      #endif
      if ticket.row == nil {
        ticket.row = row.id
        ticket.submission = row.submission_id
        try ticket.save(first: false)
      }
      #if SKYDIVE_MCP
      if mcpRequest != nil || command == "result" {
        var snap = ticket.snapshot(store, row, mcpRequest != nil)
        for (key, value) in timings { snap[key] = value }
        snap["matched_uptime_ns"] = matched
        if let posted {
          snap["return_posted"] = true
          snap["return_uptime_ns"] = posted
        }
        if snap["state"] as? String != "pending" || mcpWait == nil || now >= start + (mcpWait ?? 0) {
          finish(snap)
        }
      }
      #endif
      let (status, value) = ticket.decode(row)
      state = status
      if shouldCapture(frame, row, state), let idle {
        if idle(row.id) {
          usleep(250000)
          if idle(row.id) { capture(ticket.id, target: args[1]) { idle(row.id) } }
        }
        state = "pending"
      }
      if state == "result" || state == "failed" {
        var obj: [String: Any] = ["id": ticket.id, "state": state, "task_id": row.id,
          "submission_id": row.submission_id, "request_matched": true, "source": "skydive_task_title"]
        if let value { obj["text"] = value }
        finish(obj, state == "result" ? 0 : 2)
      }
      if state == "pending" && command == "send" {
        finish(["id": ticket.id, "state":"submitted", "task_id":row.id])
      }
      if state == "unverified" && grace == nil { grace = now + 2.5 }
    }
    #if SKYDIVE_MCP
    if let wait = mcpWait, state == "pending" {
      let left = start + wait - ProcessInfo.processInfo.systemUptime
      if left > 0 {
        waitForStore(wake, seconds: min(left, 0.32))
        continue
      }
    }
    #endif
    if command == "result" || now > until || now > (grace ?? .infinity) {
      if state == "pending" && command != "result" { state = "timeout" }
      #if SKYDIVE_MCP
      if let posted { finish(["id":ticket.id, "state":state, "return_posted":true, "return_uptime_ns":posted], 2) }
      #endif
      finish(["id": ticket.id, "state":state, "warning":"没有可核对的返回值，请复查，不要自动重发。"], 2)
    }
    #if SKYDIVE_MCP
    // The first record usually arrives within a few seconds. Back off on cold starts.
    if mcpRequest != nil {
      waitForStore(wake, seconds: now - start < 4 ? 0.09 : 0.32)
      continue
    }
    #endif
    usleep(320000)
  }
}

func run() throws -> Never {
  umask(0o077)
  var store: TaskDB?
  if command == "status" {
    store = try? TaskDB()
  } else {
    store = try TaskDB()
    for path in [cliRoot, ticketDir] {
      try fm.createDirectory(at: path, withIntermediateDirectories: true, attributes: [.posixPermissions:0o700])
      _ = try checkedFile(path, directory: true, privateMode: true)
    }
  }
  var held: Int32 = -1
  if command != "status", let db = store {
    if !dispatch {
      var saved = try Ticket.load(args[1])
      do { try poll(db, &saved) }
      catch { finish(["id":saved.id, "state":"unconfirmed", "error":error.localizedDescription],2) }
    }
    held = open(ticketDir.appendingPathComponent("send.lock").path, O_RDWR|O_CREAT|O_NOFOLLOW|O_CLOEXEC, 0o600)
    guard held >= 0, flock(held, LOCK_EX|LOCK_NB) == 0 else { fail("有其他进程正在派发") }
    if command == "prepare" {
      let (ticket, request) = try Ticket.make(args.last!, url: urlMode, store: db)
      try ticket.save(first: true)
      finish(["id":ticket.id, "state":"prepared", "request":request])
    }
  }
  defer { if held >= 0 { close(held) } }
  let apps = NSRunningApplication.runningApplications(withBundleIdentifier: "com.openai.sky.dive")
  let trusted = AXIsProcessTrusted()
  if command == "status" && (!trusted || apps.count != 1) {
    finish(["state":apps.isEmpty ? "closed" : "unknown", "accessibility":trusted, "ready":false,
            "composer":false, "result_store":store != nil, "source":"skydive_task_title"])
  }
  guard trusted else { fail("自动派发需要辅助功能权限，可用 prepare 生成手动请求") }
  guard apps.count == 1 else { fail("请先在 ChatGPT 中打开 Skydive，确保只有一个实例") }
  let app = AXUIElementCreateApplication(apps.first!.processIdentifier)
  guard let menu = get(app, "MenuBar") else { fail("菜单不可用") }
  let bar = menu as! E
  func menus() -> [E] {
    kids(bar).filter { str($0, "Title") == "Session" }.flatMap { kids($0) }.flatMap { kids($0) }
  }
  func press(_ e: E) -> Bool { AXUIElementPerformAction(e, "AXPress" as CFString) == .success }
  func tree(_ e: E, _ d: Int = 0) -> [E] { [e] + (d < 9 ? kids(e).flatMap { tree($0, d + 1) } : []) }
  func nodes() -> [E] { kids(app, "Windows").flatMap { tree($0) } }
  func isComposer(_ element: E) -> Bool {
    str(element, "Role") == "AXTextArea" && str(element, "Description") == "Instructions"
  }

  func launcher() -> E? {
    let matches = kids(app, "Windows").filter { str($0, "Title") == "Skydive Launcher" }
    return matches.count == 1 ? matches[0] : nil
  }

  // Read the launcher's AX bounds. No window list or screen capture permission.
  func fieldAtLauncher() -> E? {
    guard let window = launcher(), let pos = get(window,"Position"), let size = get(window,"Size"),
      CFGetTypeID(pos) == AXValueGetTypeID(), CFGetTypeID(size) == AXValueGetTypeID() else { return nil }
    var p = CGPoint.zero
    var s = CGSize.zero
    guard AXValueGetValue(pos as! AXValue,.cgPoint,&p), AXValueGetValue(size as! AXValue,.cgSize,&s),
      s.width > 0, s.height > 0 else { return nil }
    let rect = CGRect(origin:p,size:s)
    let pid = apps[0].processIdentifier
    var hit: E?
    var owner: pid_t = 0
    guard AXUIElementCopyElementAtPosition(app, Float(rect.midX), Float(rect.midY), &hit) == .success,
      let hit, AXUIElementGetPid(hit, &owner) == .success, owner == pid,
      let input = tree(hit).first(where: isComposer),
      AXUIElementGetPid(input, &owner) == .success, owner == pid
    else { return nil }
    return input
  }

  func field(in elements: [E]) -> E? {
    #if SKYDIVE_MCP
    let inputs = elements.filter(isComposer)
    guard inputs.count < 2 else { return nil }
    return inputs.first ?? fieldAtLauncher()
    #else
    return elements.first(where: isComposer) ?? fieldAtLauncher()
    #endif
  }
  func field() -> E? { field(in: nodes()) }

  let keyboard = ComposerKeyboard(pid: apps[0].processIdentifier)
  let submitKey = keyboard.submitKey
  let typeText = keyboard.typeText
  func submitLegacy(_ e: E, _ text: String) throws {
    typeText(text)
    usleep(200000)
    guard try TaskDB().profile == store?.profile else { fail("任务库已切换，未提交，请检查草稿") }
    guard state() == "idle", str(e, "Value").utf8.elementsEqual(text.utf8),
      get(e, "Focused") as? Bool == true else { fail("输入校验失败，未按回车，请检查草稿") }
    submitKey()
  }

  func state() -> String { state(in: nodes()) }
  func state(in ns: [E]) -> String {
    if ns.contains(where: { str($0, "Role") == "AXUnknown" && label($0) == "Working" }) {
      return "working"
    }
    guard let stop = menus().first(where: { str($0, "Title") == "Stop Skydive" }),
      let enabled = get(stop, "Enabled") as? Bool
    else { return "unknown" }
    return enabled ? "active" : "idle"
  }
  if command == "status" {
    let view = nodes()
    let status = state(in: view)
    let editor = field(in: view)
    let draft = editor.map { !str($0, "Value").isEmpty } ?? false
    let show = menus().contains { str($0,"Title") == "Show Composer" && get($0,"Enabled") as? Bool == true }
    var report: [String: Any] = ["state":status,"composer":editor != nil,"accessibility":trusted,
      "ready":store != nil && status == "idle" && !draft && (editor != nil || show),
      "draft":draft,"result_store":store != nil,"source":"skydive_task_title"]
    #if SKYDIVE_MCP
    report["session_schema"] = store?.supportsSessions ?? false
    report["composer_focused"] = editor.flatMap { get($0, "Focused") as? Bool } ?? false
    report["input_idle"] = WindowQuery.idle
    report["foreground_required"] = true
    report["independent_input"] = false
    report["execution_surface"] = "shared_desktop"
    #endif
    finish(report)
  }
  guard let db = store else { throw TaskDB.invalid }
  #if SKYDIVE_MCP
  if let control {
    try control.perform(db, writer: apps[0].processIdentifier, state: state, stop: {
      guard let button = menus().first(where: { str($0, "Title") == "Stop Skydive" }),
            get(button, "Enabled") as? Bool == true else { return false }
      return press(button)
    }, field: field, typeText: keyboard.typeDraft, submit: submitKey)
  }
  mcpRequest?.checkTarget()
  #endif
  var triedShow = false
  var triedRaise = false
  opening: for attempt in 0..<40 {
    let show = menus().first {
      str($0, "Title") == "Show Composer" && get($0, "Enabled") as? Bool == true
    }
    let bare = attempt >= 6 && !triedRaise ? launcher() : nil
    switch composerStep(
      idle: state() == "idle", hasField: field() != nil, canShow: show != nil,
      bareLauncher: bare.map { kids($0).isEmpty } ?? false,
      attempt: attempt, triedShow: triedShow, triedRaise: triedRaise)
    {
    case .stop: fail("客户端忙或状态未知，未派发")
    case .ready: break opening
    case .wait: break
    case .show:
      triedShow = true
      if let show, str(show, "Title") == "Show Composer" { _ = press(show) }
    case .raiseLauncher:
      triedRaise = true
      if let bare { AXUIElementPerformAction(bare, "AXRaise" as CFString) }
    }
    usleep(100000)
  }
  guard field() != nil else {
    fail("未检测到 Instructions 输入框，请点开 Skydive 的 Control computer 后重试，未派发")
  }
  if triedShow || triedRaise { usleep(300000) }
  guard let input = field(), get(input, "Value") as? String == "", state() == "idle"
  else { fail("已有草稿或客户端状态变化，未派发") }
  if get(input, "Focused") as? Bool == false {
    AXUIElementSetAttributeValue(input, "AXFocused" as CFString, kCFBooleanTrue)
    for attempt in 0..<15 {
      usleep(50000)
      guard let current = field(), get(current, "Value") as? String == "" else { break }
      if get(current, "Focused") as? Bool == true { break }
      #if SKYDIVE_MCP
      if attempt == 3, let request = mcpRequest {
        // After Stop, setting AXFocused may be acknowledged without acquiring focus.
        // Only press the original empty Instructions area, never a neighbouring button.
        request.checkTarget()
        var pid: pid_t = 0
        guard state() == "idle", CFEqual(current, input), isComposer(current),
              AXUIElementGetPid(current, &pid) == .success, pid == apps[0].processIdentifier,
              get(current, "Value") as? String == "", get(current, "Focused") as? Bool == false
        else { break }
        _ = press(current)
      }
      #endif
    }
  }
  guard let e = field(), (get(e, "Value") as? String) == "", get(e, "Focused") as? Bool == true,
    state() == "idle"
  else { fail("输入框未聚焦、已有草稿或正在工作") }
  var (ticket, text) = try Ticket.make(args.last!, url: urlMode, store: db)
  #if SKYDIVE_MCP
  if let request = mcpRequest {
    text = request.task + " 任务标题格式「OK 简短结果 " + ticket.tag + "」。缺信息用 ASK 和简短问题，失败用 NO 和简短原因。保留空格与末尾标记。禁止把回执输入应用、朗读或外发。"
    guard text.utf16.count <= 1024 else { finish(["state": "instruction_too_long"], 2) }
    ticket = Ticket(id: ticket.id, profile: ticket.profile, before: ticket.before,
                    requestHash: hashText(text), tag: ticket.tag, url: false)
    request.checkCancellation()
  }
  #endif
  try ticket.save(first: true)
  var timings: [String: Int] = [:]
  #if SKYDIVE_MCP
  if let request = mcpRequest {
    // A failed receipt write must never strand an untraceable draft in the composer.
    do { try request.save(ticket.id) }
    catch { finish(["state": "receipt_unavailable"], 2) }
    request.checkTarget()
    guard state() == "idle", let current = field(), CFEqual(e, current),
          get(current, "Value") as? String == "", get(current, "Focused") as? Bool == true
    else { finish(["state": "composer_changed"], 2) }
    let beforeWrite = clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
    keyboard.typeDraft(text)
    let afterWrite = clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
    let busy = request.sendOnce(text, ticket: ticket, owner: apps[0].processIdentifier,
                                sample: {
                                  let view = nodes()
                                  return (state(in: view), field(in: view))
                                }, field: field, state: state, submit: submitKey)
    let afterReturn = clock_gettime_nsec_np(CLOCK_UPTIME_RAW)
    timings["text_post_ms"] = Int((afterWrite - beforeWrite) / 1_000_000)
    timings["composer_wait_ms"] = Int((afterReturn - afterWrite) / 1_000_000)
    timings["composer_busy_samples"] = busy
  } else {
    try submitLegacy(e, text)
  }
  #else
  try submitLegacy(e, text)
  #endif
  do {
    try poll(db, &ticket, timings: timings) { rowID in
      state() == "idle" && (try? TaskDB().profile) == db.profile && (try? db.highWater()) == rowID
    }
  }
  catch {
    #if SKYDIVE_MCP
    if mcpRequest != nil { finish(["id":ticket.id,"state":"unconfirmed","return_posted":true],2) }
    #endif
    finish(["id":ticket.id,"state":"unconfirmed","error":error.localizedDescription],2)
  }
}
do { try run() } catch { fail(error.localizedDescription) }
#endif
