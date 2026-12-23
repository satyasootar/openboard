using System.Diagnostics;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace OpenBoard.Core;

/// A newer release: its version, the zip for this machine, and the SHA-256 GitHub reports for it (when it does).
public sealed record AppUpdate(Version Version, string DownloadUrl, string? Sha256, string PageUrl);

/// Finds new versions in the repository's GitHub releases and installs one over the app's folder.
/// The app is a plain unzipped folder, so an update is: download the zip, check it, wait for the app to
/// close, copy the files over, start it again. Data lives beside the store, never in the app's folder.
public static class Updater
{
    public const string Repository = "satyasootar/openboard";
    public const string ReleasesPage = $"https://github.com/{Repository}/releases/latest";
    private const string LatestRelease = $"https://api.github.com/repos/{Repository}/releases/latest";
    private const string DownloadPrefix = $"https://github.com/{Repository}/releases/download/";

    public static string Architecture => RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.Arm64 ? "arm64" : "x64";

    public static void MarkChecked(AppSettings settings) =>
        settings.Set(SettingKey.LastUpdateCheckAt, new DateTimeOffset(Day.Now()).ToUnixTimeMilliseconds() / 1000.0);

    /// Reads GitHub's "latest release" answer. Null when it isn't newer than `current`, is a draft or
    /// prerelease, has no zip for `architecture`, or its zip isn't one of this repository's release files.
    public static AppUpdate? Parse(string json, Version current, string architecture)
    {
        using var document = JsonDocument.Parse(json);
        var release = document.RootElement;
        if (Flag(release, "draft") || Flag(release, "prerelease")) return null;
        var tag = Text(release, "tag_name")?.TrimStart('v', 'V');
        if (!Version.TryParse(tag, out var version) || Normalized(version) <= Normalized(current)) return null;
        if (!release.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;
        var wanted = $"OpenBoard-windows-{architecture}.zip";
        foreach (var asset in assets.EnumerateArray())
        {
            if (Text(asset, "name") != wanted) continue;
            var url = Text(asset, "browser_download_url");
            if (url is null || !url.StartsWith(DownloadPrefix, StringComparison.Ordinal)) return null;
            var digest = Text(asset, "digest");
            var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..] : null;
            return new AppUpdate(version, url, sha, Text(release, "html_url") ?? ReleasesPage);
        }
        return null;
    }

    /// Asks GitHub. In test runs `feedFile` is a file holding the same JSON, read instead.
    public static async Task<AppUpdate?> Check(Version current, HttpClient http, string? feedFile = null)
    {
        string json;
        if (feedFile is not null) json = await File.ReadAllTextAsync(feedFile);
        else
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, LatestRelease);
            request.Headers.UserAgent.ParseAdd("OpenBoard");
            request.Headers.Accept.ParseAdd("application/vnd.github+json");
            using var response = await http.SendAsync(request);
            // No release published yet.
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
            response.EnsureSuccessStatusCode();
            json = await response.Content.ReadAsStringAsync();
        }
        return Parse(json, current, Architecture);
    }

    /// Downloads the update's zip into `folder` and checks it against the release's SHA-256.
    /// A file that doesn't match is deleted and refused.
    public static async Task<string> Download(AppUpdate update, string folder, HttpClient http, IProgress<double>? progress = null,
        CancellationToken cancel = default)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"OpenBoard-{update.Version}.zip");
        using (var request = new HttpRequestMessage(HttpMethod.Get, update.DownloadUrl))
        {
            request.Headers.UserAgent.ParseAdd("OpenBoard");
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancel);
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancel);
            await using var target = File.Create(path);
            var buffer = new byte[81920];
            long done = 0;
            int read;
            while ((read = await source.ReadAsync(buffer, cancel)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), cancel);
                done += read;
                if (total is > 0) progress?.Report((double)done / total.Value);
            }
        }
        if (update.Sha256 is { } expected)
        {
            string actual;
            await using (var file = File.OpenRead(path)) actual = Convert.ToHexString(await SHA256.HashDataAsync(file, cancel));
            if (!actual.Equals(expected, StringComparison.OrdinalIgnoreCase))
            {
                File.Delete(path);
                throw new InvalidDataException("The downloaded update doesn't match the release's checksum, so it wasn't installed.");
            }
        }
        return path;
    }

    public static bool CanWrite(string folder)
    {
        try
        {
            var probe = Path.Combine(folder, $".update-{Guid.NewGuid():N}");
            File.WriteAllText(probe, "");
            File.Delete(probe);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// Unpacks `zip` beside itself and returns the folder holding OpenBoard.exe.
    public static string Unpack(string zip)
    {
        var folder = Path.Combine(Path.GetDirectoryName(zip)!, Path.GetFileNameWithoutExtension(zip));
        if (Directory.Exists(folder)) Directory.Delete(folder, recursive: true);
        ZipFile.ExtractToDirectory(zip, folder);
        if (!File.Exists(Path.Combine(folder, "OpenBoard.exe")))
            throw new InvalidDataException("The downloaded update has no OpenBoard.exe in it.");
        return folder;
    }

    /// What runs after the app closes: wait for it, copy the new files over the app's folder, start the app.
    /// The copy adds and replaces files and never deletes, so an app unzipped into a shared folder loses nothing.
    // ponytail: a file still in use (an agent's `openboard mcp`) is skipped after 5 tries and stays the old
    // version until the next update; the log beside the zip says which. Add a retry prompt if that bites.
    // The wait names the app by its id and its start time: Windows hands a closed process's id to
    // the next one started, and waiting on the id alone would then wait for a stranger.
    public static string InstallScript(string from, string to, Process app)
    {
        static string Quote(string value) => "'" + value.Replace("'", "''") + "'";
        var log = Path.Combine(Path.GetDirectoryName(from)!, "update.log");
        return $"Get-Process -Id {app.Id} -ErrorAction SilentlyContinue | " +
            $"Where-Object {{ $_.StartTime.ToFileTimeUtc() -eq {app.StartTime.ToFileTimeUtc()} }} | " +
            "Wait-Process -ErrorAction SilentlyContinue; " +
            $"robocopy {Quote(from)} {Quote(to.TrimEnd('\\', '/'))} /E /R:5 /W:1 /NP /LOG:{Quote(log)} | Out-Null; " +
            $"Start-Process -FilePath {Quote(Path.Combine(to, "OpenBoard.exe"))}";
    }

    /// Starts the hidden installer for an unpacked update. The caller then closes the app.
    public static void StartInstall(string from, string to)
    {
        var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
        using var app = Process.GetCurrentProcess();
        foreach (var argument in new[] { "-NoProfile", "-WindowStyle", "Hidden", "-Command", InstallScript(from, to, app) })
            start.ArgumentList.Add(argument);
        using var _ = Process.Start(start);
    }

    private static Version Normalized(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0), Math.Max(version.Revision, 0));

    private static bool Flag(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
