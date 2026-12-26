import Foundation

func testMCPDispatch() throws {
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
