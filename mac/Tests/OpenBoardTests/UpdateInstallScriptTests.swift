import XCTest
@testable import OpenBoard

final class UpdateInstallScriptTests: XCTestCase {
    /// The script moves the app bundle, so a path with a space or an apostrophe must stay one word.
    @MainActor func testPathsAreQuotedAndTheScriptParses() throws {
        let script = AppModel.installScript(
            app: "/Users/o'neil/My Apps/OpenBoard.app", folder: "/tmp/it's/OpenBoard-update", processID: 4242)
        XCTAssertTrue(script.contains("kill -0 4242 2>/dev/null"))
        XCTAssertTrue(script.contains("mv '/Users/o'\\''neil/My Apps/OpenBoard.app' '/tmp/it'\\''s/OpenBoard-update/OpenBoard-old.app'\n"))
        XCTAssertTrue(script.contains("ditto '/tmp/it'\\''s/OpenBoard-update/mount/OpenBoard.app' '/Users/o'\\''neil/My Apps/OpenBoard.app.new'\n"))

        // `sh -n` reads the script without running it.
        let file = FileManager.default.temporaryDirectory.appending(path: "openboard-install-\(UUID().uuidString).sh")
        try script.write(to: file, atomically: true, encoding: .utf8)
        defer { try? FileManager.default.removeItem(at: file) }
        let shell = Process()
        shell.executableURL = URL(fileURLWithPath: "/bin/sh")
        shell.arguments = ["-n", file.path]
        try shell.run()
        shell.waitUntilExit()
        XCTAssertEqual(shell.terminationStatus, 0)
    }
}
