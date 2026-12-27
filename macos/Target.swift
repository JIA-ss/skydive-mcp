// Only the one-shot dispatch path may request activation.
import Foundation

private struct Probe: Decodable {
    let serial: Int
    let visible: Bool
    let query: WindowQuery
}
private struct Sample: Encodable {
    let serial: Int
    let observation: Observation
}

@main
struct Target {
    static func main() throws {
        let decoder = JSONDecoder(), encoder = JSONEncoder()
        let flags = Array(CommandLine.arguments.dropFirst())
        if flags == ["--observe"] {
            var first = true
            while let line = readLine() {
                try autoreleasepool {
                    guard line.utf8.count <= 32768,
                          let probe = try? decoder.decode(Probe.self, from: Data(line.utf8))
                    else { exit(2) }
                    // Allow workspace notifications to arrive. Each lookup still
                    // re-resolves the running app, title and controls from scratch.
                    if !first { RunLoop.current.run(until: Date(timeIntervalSinceNow: 0.001)) }
                    first = false
                    let observation = probe.query.inspect(visible: probe.visible)
                    let data = try encoder.encode(Sample(serial: probe.serial, observation: observation))
                    print(String(decoding:data, as: UTF8.self))
                    fflush(stdout)
                }
            }
            return
        }
        let input = FileHandle.standardInput.readDataToEndOfFile()
        let request = try? decoder.decode(WindowQuery.self, from: input)
        let result = request?.inspect(visible: flags == ["--visible"], activate: flags == ["--activate"])
            ?? Observation(target_state: "target_unavailable")
        print(String(decoding: try encoder.encode(result), as: UTF8.self))
    }
}
