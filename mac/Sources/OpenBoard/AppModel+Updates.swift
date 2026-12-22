import AppKit
import CryptoKit
import OpenBoardCore

/// Updates from the repository's GitHub releases, as in the Windows app (`Updater.cs`). The core reads
/// GitHub's answer (`update.rs`: which release is newer, and that the download is one of this
/// repository's own); this fetches it, asks, downloads and checks the DMG, and leaves the swap to a
/// script that runs once the app has quit. Data lives beside the store, never in the app bundle.
extension AppModel {
    private static var currentVersion: String {
        Bundle.main.infoDictionary?["CFBundleShortVersionString"] as? String ?? "0.0.0"
    }

    /// The launch check: while the setting is on, at most once a day.
    func checkForUpdatesIfDue() {
        guard defaults.bool(forKey: SettingKey.checkForUpdates) else { return }
        let last = defaults.double(forKey: SettingKey.lastUpdateCheckAt)
        if last > 0, Date.now.timeIntervalSince1970 - last < 24 * 60 * 60 { return }
        checkForUpdates(quiet: true)
    }

    /// Looks for a newer release and offers to install it. Quiet (the launch check) says nothing
    /// unless there is one.
    func checkForUpdates(quiet: Bool) {
        guard !isCheckingForUpdates else { return }
        isCheckingForUpdates = true
        Task {
            defer { self.isCheckingForUpdates = false }
            let current = Self.currentVersion
            let newest: AppUpdate?
            do {
                newest = try await Self.newestUpdate(after: current)
            } catch {
                if !quiet { Self.ask("Couldn’t check for updates", error.localizedDescription) }
                return
            }
            self.defaults.set(Date.now.timeIntervalSince1970, forKey: SettingKey.lastUpdateCheckAt)
            guard let update = newest else {
                if !quiet { Self.ask("OpenBoard is up to date", "You have version \(current).") }
                return
            }
            // Only a real app bundle in a folder we can write to is swapped: a bare executable's
            // "bundle" is the folder it sits in, and an app opened from its disk image is read-only.
            let app = Bundle.main.bundleURL
            let canInstall = app.pathExtension == "app"
                && FileManager.default.isWritableFile(atPath: app.deletingLastPathComponent().path)
            let detail = canInstall
                ? "OpenBoard will download the new version, close, and start again. Your data stays where it is."
                : "OpenBoard can’t write to its own folder, so download the new version and replace the app. Your data stays where it is."
            guard Self.ask("OpenBoard \(update.version) is available", "You have version \(current). \(detail)",
                           buttons: [canInstall ? "Install and Restart" : "Open Download Page", "Later"])
            else { return }
            if canInstall {
                await self.install(update, over: app.path)
            } else if let page = URL(string: update.pageUrl) {
                NSWorkspace.shared.open(page)
            }
        }
    }

    /// GitHub's newest release when it is newer than `current` and has a DMG. A repository with no
    /// release yet (404) has no update.
    private static func newestUpdate(after current: String) async throws -> AppUpdate? {
        guard let url = URL(string: latestReleaseUrl()) else { throw failure("The releases address isn’t a URL.") }
        var request = URLRequest(url: url)
        request.setValue("application/vnd.github+json", forHTTPHeaderField: "Accept")
        request.setValue("OpenBoard", forHTTPHeaderField: "User-Agent")
        let (data, response) = try await URLSession.shared.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        if status == 404 { return nil }
        guard (200..<300).contains(status) else { throw failure("GitHub answered with status \(status).") }
        return newerRelease(releaseJson: String(decoding: data, as: UTF8.self), current: current, asset: "OpenBoard.dmg")
    }

    /// Downloads and checks the DMG, starts the script that swaps the app, and quits so it can.
    // ponytail: no progress or Cancel while the DMG (about 6 MB) downloads; add a sheet if it grows.
    private func install(_ update: AppUpdate, over appPath: String) async {
        let folder = FileManager.default.temporaryDirectory.appending(path: "OpenBoard-update", directoryHint: .isDirectory)
        do {
            // What the last update left behind.
            try? FileManager.default.removeItem(at: folder)
            try FileManager.default.createDirectory(
                at: folder.appending(path: "mount", directoryHint: .isDirectory), withIntermediateDirectories: true)
            try await Self.download(update, to: folder.appending(path: "OpenBoard.dmg"))
            let script = folder.appending(path: "install.sh")
            try Self.installScript(app: appPath, folder: folder.path, processID: ProcessInfo.processInfo.processIdentifier)
                .write(to: script, atomically: true, encoding: .utf8)
            let process = Process()
            process.executableURL = URL(fileURLWithPath: "/bin/sh")
            process.arguments = [script.path]
            try process.run()
            NSApp.terminate(nil)
        } catch {
            Self.ask("The update couldn’t be installed", error.localizedDescription)
        }
    }

    /// Writes the update's DMG to `file`, unless it doesn't match the SHA-256 the release states: a
    /// download that doesn't match is refused before it reaches the disk.
    // ponytail: the whole DMG is held in memory to hash it; download to a file and hash in pieces if it gets big.
    private static func download(_ update: AppUpdate, to file: URL) async throws {
        guard let url = URL(string: update.downloadUrl) else { throw failure("The update’s download address isn’t a URL.") }
        var request = URLRequest(url: url)
        request.setValue("OpenBoard", forHTTPHeaderField: "User-Agent")
        let (data, response) = try await URLSession.shared.data(for: request)
        let status = (response as? HTTPURLResponse)?.statusCode ?? 0
        guard (200..<300).contains(status) else { throw failure("The download answered with status \(status).") }
        let actual = SHA256.hash(data: data).map { String(format: "%02x", $0) }.joined()
        guard update.sha256.isEmpty || actual.caseInsensitiveCompare(update.sha256) == .orderedSame else {
            throw failure("The downloaded update doesn’t match the release’s checksum, so it wasn’t installed.")
        }
        try data.write(to: file)
    }

    /// What runs after the app has quit, as `/bin/sh` text: wait for process `processID`, mount
    /// `folder`/OpenBoard.dmg at `folder`/mount, copy its OpenBoard.app beside the old one, swap the
    /// two (the old one goes to `folder`), and open the app. A step that fails before the swap leaves
    /// the old app where it is, and it is the one opened again; `folder`/update.log says why.
    /// Internal for `UpdateInstallScriptTests`.
    static func installScript(app appPath: String, folder: String, processID: Int32) -> String {
        func quoted(_ path: String) -> String {
            "'" + path.replacingOccurrences(of: "'", with: "'\\''") + "'"
        }
        let app = quoted(appPath)
        let newApp = quoted(appPath + ".new")
        let oldApp = quoted(folder + "/OpenBoard-old.app")
        let mount = quoted(folder + "/mount")
        return """
            #!/bin/sh
            exec >\(quoted(folder + "/update.log")) 2>&1
            while kill -0 \(processID) 2>/dev/null; do sleep 0.2; done
            (
              set -e
              hdiutil attach -nobrowse -readonly -mountpoint \(mount) \(quoted(folder + "/OpenBoard.dmg"))
              rm -rf \(newApp)
              ditto \(quoted(folder + "/mount/OpenBoard.app")) \(newApp)
              mv \(app) \(oldApp)
              mv \(newApp) \(app) || { mv \(oldApp) \(app); exit 1; }
            )
            hdiutil detach \(mount) -force
            open \(app)

            """
    }

    private static func failure(_ message: String) -> NSError {
        NSError(domain: "OpenBoard.Update", code: 1, userInfo: [NSLocalizedDescriptionKey: message])
    }

    /// An alert with `buttons` (OK when there are none). True when the first one was pressed.
    // ponytail: NSAlert instead of a Presentation case; make it model state if it ever needs to swap with other sheets
    @discardableResult
    private static func ask(_ title: String, _ detail: String, buttons: [String] = []) -> Bool {
        let alert = NSAlert()
        alert.messageText = title
        alert.informativeText = detail
        for button in buttons { alert.addButton(withTitle: button) }
        return alert.runModal() == .alertFirstButtonReturn
    }
}
