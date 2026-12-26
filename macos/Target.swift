// Only the dispatch path requests activation. Discovery and verification never move focus.
import Foundation

@main
struct Target {
    static func main() throws {
        let input = FileHandle.standardInput.readDataToEndOfFile()
        let request = try? JSONDecoder().decode(WindowQuery.self, from: input)
        let result = request?.inspect(visible: CommandLine.arguments.contains("--visible"),
                                      activate: CommandLine.arguments.contains("--activate")) ?? Observation(target_state: "target_unavailable")
        print(String(decoding: try JSONEncoder().encode(result), as: UTF8.self))
    }
}
