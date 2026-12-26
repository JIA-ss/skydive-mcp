import Foundation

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
