using System.Diagnostics;
using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using OpenBoard.Core;
using Xunit;

namespace OpenBoard.Core.Tests;

public class UpdaterTests
{
    private const string Files = "https://github.com/" + Updater.Repository + "/releases/download/";

    private static string Release(string tag, string extra = "", string? url = null, string? digest = "sha256:AB12") => $$"""
        {
          "tag_name": "{{tag}}", "html_url": "https://github.com/{{Updater.Repository}}/releases/tag/{{tag}}", "draft": false {{extra}},
          "assets": [
            { "name": "OpenBoard-windows-arm64.zip", "browser_download_url": "{{Files}}{{tag}}/OpenBoard-windows-arm64.zip" },
            { "name": "OpenBoard-windows-x64.zip", "browser_download_url": "{{url ?? $"{Files}{tag}/OpenBoard-windows-x64.zip"}}"
              {{(digest is null ? "" : $", \"digest\": \"{digest}\"")}} }
          ]
        }
        """;

    [Fact]
    public void ANewerReleaseGivesItsZipForThisMachine()
    {
        var update = Updater.Parse(Release("v0.3.0"), new Version(0, 2, 0), "x64");
        Assert.NotNull(update);
        Assert.Equal(new Version(0, 3, 0), update.Version);
        Assert.Equal($"{Files}v0.3.0/OpenBoard-windows-x64.zip", update.DownloadUrl);
        Assert.Equal("AB12", update.Sha256);
        Assert.EndsWith("/releases/tag/v0.3.0", update.PageUrl);

        Assert.EndsWith("arm64.zip", Updater.Parse(Release("v0.3.0"), new Version(0, 2, 0), "arm64")!.DownloadUrl);
        Assert.Null(Updater.Parse(Release("v0.3.0", digest: null), new Version(0, 2, 0), "x64")!.Sha256);
        // An assembly version has four parts and a tag three: 0.3.0.0 is 0.3.0, not older than it.
        Assert.NotNull(Updater.Parse(Release("v0.3.1"), new Version(0, 3, 0, 0), "x64"));
    }

    [Fact]
    public void NoUpdateWhenTheReleaseIsNotNewerOrNotOurs()
    {
        var current = new Version(0, 3, 0, 0);
        Assert.Null(Updater.Parse(Release("v0.3.0"), current, "x64"));
        Assert.Null(Updater.Parse(Release("v0.2.9"), current, "x64"));
        Assert.Null(Updater.Parse(Release("nightly"), current, "x64"));
        Assert.Null(Updater.Parse(Release("v0.4.0", ", \"prerelease\": true"), current, "x64"));
        Assert.Null(Updater.Parse(Release("v0.4.0"), current, "x86"));
        Assert.Null(Updater.Parse(Release("v0.4.0", url: "https://example.com/OpenBoard-windows-x64.zip"), current, "x64"));
        Assert.Null(Updater.Parse("""{ "tag_name": "v0.4.0" }""", current, "x64"));
    }

    [Fact]
    public void UpdateChecksRunOnceADayUnlessTurnedOff()
    {
        var settings = AppSettings.InMemory();
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        try
        {
            Day.Now = () => start;
            Assert.True(Updater.IsDue(settings));
            Updater.MarkChecked(settings);
            Assert.False(Updater.IsDue(settings));
            Day.Now = () => start.AddHours(25);
            Assert.True(Updater.IsDue(settings));
            settings.Set(SettingKey.CheckForUpdates, false);
            Assert.False(Updater.IsDue(settings));
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    private sealed class Serves(byte[] body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(body) });
    }

    [Fact]
    public async Task ADownloadMustMatchTheReleaseChecksum()
    {
        var folder = Directory.CreateTempSubdirectory("openboard-update-test").FullName;
        try
        {
            var body = new byte[] { 1, 2, 3, 4 };
            using var http = new HttpClient(new Serves(body));
            var good = new AppUpdate(new Version(0, 3, 0), $"{Files}v0.3.0/OpenBoard-windows-x64.zip", Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant(), "");
            double reported = 0;
            var path = await Updater.Download(good, folder, http, new SynchronousProgress(value => reported = value));
            Assert.Equal(body, File.ReadAllBytes(path));
            Assert.Equal(1, reported);

            var bad = good with { Sha256 = new string('0', 64) };
            await Assert.ThrowsAsync<InvalidDataException>(() => Updater.Download(bad, folder, http));
            Assert.False(File.Exists(path));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private sealed class SynchronousProgress(Action<double> report) : IProgress<double>
    {
        public void Report(double value) => report(value);
    }

    [Fact]
    public void UnpackWantsTheAppInTheZip()
    {
        var folder = Directory.CreateTempSubdirectory("openboard-update-test").FullName;
        try
        {
            string Zip(string name, string entry)
            {
                var path = Path.Combine(folder, name);
                using var zip = ZipFile.Open(path, ZipArchiveMode.Create);
                using var writer = new StreamWriter(zip.CreateEntry(entry).Open());
                writer.Write("x");
                return path;
            }
            Assert.True(File.Exists(Path.Combine(Updater.Unpack(Zip("OpenBoard-0.3.0.zip", "OpenBoard.exe")), "OpenBoard.exe")));
            Assert.Throws<InvalidDataException>(() => Updater.Unpack(Zip("OpenBoard-0.4.0.zip", "readme.txt")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    /// The real installer script, against a stand-in app: it waits for the "app" to exit, copies the new
    /// files over the old folder without deleting what else is there, and starts OpenBoard.exe.
    [Fact]
    public void TheInstallScriptReplacesTheAppAfterItCloses()
    {
        if (!OperatingSystem.IsWindows()) return;
        var root = Directory.CreateTempSubdirectory("openboard update's test").FullName;
        try
        {
            var from = Directory.CreateDirectory(Path.Combine(root, "new")).FullName;
            var to = Directory.CreateDirectory(Path.Combine(root, "app")).FullName;
            Directory.CreateDirectory(Path.Combine(from, "bin"));
            // The stand-in OpenBoard.exe: rundll32.exe, which without arguments exits at once and shows no window.
            File.Copy(Path.Combine(Environment.SystemDirectory, "rundll32.exe"), Path.Combine(from, "OpenBoard.exe"));
            File.WriteAllText(Path.Combine(from, "bin", "openboard.exe"), "new command");
            File.WriteAllText(Path.Combine(to, "OpenBoard.exe"), "old app");
            File.WriteAllText(Path.Combine(to, "mine.txt"), "not the app's");

            using var app = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command Start-Sleep -Seconds 2")
            { UseShellExecute = false, CreateNoWindow = true })!;
            var script = Updater.InstallScript(from, to + Path.DirectorySeparatorChar, app.Id);
            var start = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-NoProfile", "-Command", script }) start.ArgumentList.Add(argument);
            using var installer = Process.Start(start)!;
            Assert.Equal("old app", File.ReadAllText(Path.Combine(to, "OpenBoard.exe")));
            Assert.True(installer.WaitForExit(60_000));

            Assert.True(app.HasExited);
            Assert.Equal(new FileInfo(Path.Combine(from, "OpenBoard.exe")).Length, new FileInfo(Path.Combine(to, "OpenBoard.exe")).Length);
            Assert.Equal("new command", File.ReadAllText(Path.Combine(to, "bin", "openboard.exe")));
            Assert.Equal("not the app's", File.ReadAllText(Path.Combine(to, "mine.txt")));
            Assert.Contains("OpenBoard.exe", File.ReadAllText(Path.Combine(root, "update.log")));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
