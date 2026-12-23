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
    public void UpdateChecksRunAtLaunchAndEveryHourUnlessTurnedOff()
    {
        var settings = AppSettings.InMemory();
        var start = new DateTime(2026, 1, 1, 9, 0, 0);
        try
        {
            Day.Now = () => start;
            var schedule = new UpdateSchedule(settings, isTest: false);
            // A few seconds after the window is up, at every launch: no once-a-day limit.
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddSeconds(5);
            Assert.True(schedule.IsDue);
            // A check a moment ago doesn't hold back the next launch.
            Updater.MarkChecked(settings);
            var openedAgain = new UpdateSchedule(settings, isTest: false);
            Day.Now = () => start.AddSeconds(10);
            Assert.True(openedAgain.IsAutomatic && openedAgain.IsDue);
            // After a check (whatever came of it), the next look is an hour away.
            schedule.Wait();
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddMinutes(59);
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddMinutes(61);
            Assert.True(schedule.IsDue);
            // Later, 30 minutes after that check was due: an hour from then, not from the last check.
            schedule.Wait();
            Day.Now = () => start.AddMinutes(91);
            schedule.Wait();
            Day.Now = () => start.AddMinutes(130);
            Assert.False(schedule.IsDue);
            Day.Now = () => start.AddMinutes(151);
            Assert.True(schedule.IsDue);
            Assert.True(schedule.Shows(asked: false));

            // The setting turns the launch and hourly checks off, and back on.
            settings.Set(SettingKey.CheckForUpdates, false);
            Assert.False(schedule.IsDue);
            Assert.False(new UpdateSchedule(settings, isTest: false).IsAutomatic);
            settings.Set(SettingKey.CheckForUpdates, true);
            Assert.True(schedule.IsDue);

            // Don't show again: nothing by itself for the rest of the session, the hourly look
            // included; a check the user asks for still shows. The next launch starts fresh.
            schedule.HideUntilRestart();
            Day.Now = () => start.AddDays(2);
            Assert.False(schedule.IsDue);
            Assert.False(schedule.Shows(asked: false));
            Assert.True(schedule.Shows(asked: true));
            var relaunched = new UpdateSchedule(settings, isTest: false);
            Day.Now = () => start.AddDays(2).AddSeconds(5);
            Assert.True(relaunched.IsDue && relaunched.Shows(asked: false));

            // Never in a test run, unless it sets its own interval.
            Assert.False(new UpdateSchedule(settings, isTest: true).IsAutomatic);
            settings.Set(SettingKey.UpdateCheckSeconds, 20.0);
            var tested = new UpdateSchedule(settings, isTest: true);
            Assert.True(tested.IsAutomatic);
            Assert.Equal(TimeSpan.FromSeconds(20), tested.Every);
            tested.Wait();
            Assert.False(tested.IsDue);
            Day.Now = () => start.AddDays(2).AddSeconds(26);
            Assert.True(tested.IsDue);
        }
        finally
        {
            Day.Now = () => DateTime.Now;
        }
    }

    [Fact]
    public void ToastsShowOneAtATimeAndWaitForDialogs()
    {
        var toasts = new ToastQueue();
        var changes = 0;
        toasts.Changed += () => changes++;
        var closed = 0;
        var update = new Toast { Id = "update-available", Title = "OpenBoard 9.0.0 is available", WaitsForDialogs = true, Closed = () => closed++ };
        toasts.Show(update);
        toasts.Show(new Toast { Id = "copied", Title = "Copied" });
        toasts.Show(new Toast { Id = "saved", Title = "Export saved" });
        Assert.Same(update, toasts.Current);
        Assert.Equal((2, 3), (toasts.Waiting, changes));

        // An update toast waits while a dialog is open; other toasts don't.
        Assert.Null(toasts.Visible(dialogOpen: true));
        Assert.Same(update, toasts.Visible(dialogOpen: false));

        // The same id takes the place of what shows (the offer turns into progress) or waits.
        var progress = new Toast { Id = "update-available", Title = "Downloading OpenBoard 9.0.0…", Stays = TimeSpan.Zero, Progress = 0 };
        toasts.Show(progress);
        Assert.Same(progress, toasts.Current);
        var reported = 0;
        progress.ProgressChanged += () => reported++;
        progress.Progress = 0.5;
        Assert.Equal((1, 0.5), (reported, progress.Progress));
        toasts.Show(new Toast { Id = "saved", Title = "Export saved again" });
        Assert.Equal(2, toasts.Waiting);

        // Gone: the next one waiting shows, in the order they were asked for.
        toasts.Dismiss("update-available");
        Assert.Equal("copied", toasts.Current?.Id);
        Assert.Same(toasts.Current, toasts.Visible(dialogOpen: true));
        toasts.Dismiss("saved");
        Assert.Equal(("copied", 0), (toasts.Current?.Id, toasts.Waiting));
        toasts.Dismiss("copied");
        Assert.Null(toasts.Current);
        var before = changes;
        toasts.Dismiss("nothing");
        Assert.Equal(before, changes);
        Assert.Equal(0, closed);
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
            var script = Updater.InstallScript(from, to + Path.DirectorySeparatorChar, app);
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

            // An app that is already gone, its id maybe handed to another process by now (here: this
            // test's own id with a start time that isn't its own): the script doesn't wait for it.
            using var stranger = Process.GetCurrentProcess();
            var wait = Updater.InstallScript(from, to, stranger).Split("; ")[0]
                .Replace(stranger.StartTime.ToFileTimeUtc().ToString(), app.StartTime.ToFileTimeUtc().ToString());
            Assert.Contains($"-Id {stranger.Id} ", wait);
            var waiting = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true };
            foreach (var argument in new[] { "-NoProfile", "-Command", wait }) waiting.ArgumentList.Add(argument);
            using var waiter = Process.Start(waiting)!;
            Assert.True(waiter.WaitForExit(60_000));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
