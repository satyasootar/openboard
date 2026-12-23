using System.Globalization;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using OpenBoard.Core;
using Windows.Graphics;

namespace OpenBoard.App;

public static class Program
{
    public static Launch Launch { get; private set; } = null!;

    [STAThread]
    public static int Main(string[] args)
    {
        Launch = Launch.FromEnvironment();
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log($"fatal: {e.ExceptionObject}");
        Log("starting");
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(start =>
            {
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(DispatcherQueue.GetForCurrentThread()));
                _ = new App();
            });
        }
        catch (Exception error)
        {
            Log($"fatal: {error}");
            throw;
        }
        return 0;
    }

    public static void Log(string line)
    {
        if (Launch is not { IsTest: true } launch) return;
        try
        {
            File.AppendAllText(Path.Combine(Path.GetDirectoryName(launch.StorePath)!, "app.log"),
                $"{DateTime.Now:HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch (IOException)
        {
        }
    }
}

public sealed record Launch(string StorePath, string SettingsPath, bool IsTest, bool Seed, string? Assignments)
{
    /// Where a test run's main window opens, from APP_WINDOW: "x,y,width,height" in pixels of the
    /// whole desktop, so x is negative on a display to the left of the primary one. The window is
    /// shown there and not activated (`MainWindow.BringUp`), so a test copy can open on another
    /// display without taking the front or the keyboard. Read only with APP_STORE: a normal start
    /// never looks at it.
    public RectInt32? Window { get; init; }

    private static RectInt32? WindowFrom(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var numbers = value.Split(',').Select(part => int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : (int?)null).ToArray();
        if (numbers is [{ } x, { } y, { } width and > 0, { } height and > 0]) return new RectInt32(x, y, width, height);
        // Not ignored: the window would open in front on the primary display, which is what the
        // setting is there to prevent.
        throw new InvalidOperationException($"APP_WINDOW must be x,y,width,height in pixels, such as -1900,40,1280,800; it is \"{value}\".");
    }

    public static Launch FromEnvironment()
    {
        var testStore = Environment.GetEnvironmentVariable("APP_STORE");
        if (!string.IsNullOrEmpty(testStore))
        {
            var full = Path.GetFullPath(testStore);
            var temp = Path.GetFullPath(Path.GetTempPath());
            if (!full.StartsWith(temp, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidOperationException($"APP_STORE must be in the temp folder ({temp}); test runs never use real data.");
            }
            return new Launch(full, Path.Combine(Path.GetDirectoryName(full)!, "settings.json"), true,
                Environment.GetEnvironmentVariable("APP_SEED") == "1", Environment.GetEnvironmentVariable("APP_SET"))
            {
                Window = WindowFrom(Environment.GetEnvironmentVariable("APP_WINDOW")),
            };
        }
        var store = ProjectStore.DefaultPath();
        return new Launch(store, Path.Combine(Path.GetDirectoryName(store)!, "settings.json"), false, false, null);
    }

    public AppSettings LoadSettings() => IsTest ? AppSettings.ForTest(SettingsPath, Assignments) : AppSettings.Load(SettingsPath);
}
