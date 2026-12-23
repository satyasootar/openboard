namespace OpenBoard.Core;

/// <summary>A button on a toast. Its action decides what happens to the toast (hide it, replace it).</summary>
public sealed record ToastButton(string Title, string Id, Action Run, bool Accent = false);

/// <summary>
/// A short message in a corner of the window that blocks nothing: a title, a line of text, up to
/// three buttons, and how long it stays. The model asks for one (<see cref="ToastQueue.Show"/>);
/// the window draws it.
/// </summary>
public sealed class Toast
{
    /// <summary>Names the toast: its AutomationId, and showing another with the same id replaces it in place.</summary>
    public required string Id { get; init; }
    public required string Title { get; init; }
    public string Text { get; init; } = "";
    public IReadOnlyList<ToastButton> Buttons { get; init; } = [];
    /// <summary>A quiet text button under the others ("Don't show again").</summary>
    public ToastButton? Quiet { get; init; }
    /// <summary>How long it stays when left alone. Zero stays until something hides it (progress, an error).</summary>
    public TimeSpan Stays { get; init; } = TimeSpan.FromSeconds(5);
    /// <summary>What its x and Esc do before it hides ("Later"). Running out of time doesn't call it.</summary>
    public Action? Closed { get; init; }
    /// <summary>It waits while a dialog is open and shows once it closes, with its full time.</summary>
    public bool WaitsForDialogs { get; init; }

    private double? progress;
    /// <summary>0 to 1 while the toast shows a progress bar; null for none.</summary>
    public double? Progress
    {
        get => progress;
        set
        {
            progress = value;
            ProgressChanged?.Invoke();
        }
    }
    public event Action? ProgressChanged;
}

/// <summary>
/// The app's toasts: one shows at a time, and the next waits until it is gone.
/// </summary>
public sealed class ToastQueue
{
    private readonly List<Toast> waiting = [];

    public Toast? Current { get; private set; }
    public int Waiting => waiting.Count;
    public event Action? Changed;

    /// <summary>
    /// Shows a toast, after the ones already asked for. One with the id of a toast that shows or
    /// waits takes its place (an offer turning into progress, the same message asked for twice).
    /// </summary>
    public void Show(Toast toast)
    {
        if (Current is null || Current.Id == toast.Id) Current = toast;
        else if (waiting.FindIndex(other => other.Id == toast.Id) is >= 0 and var index) waiting[index] = toast;
        else waiting.Add(toast);
        Changed?.Invoke();
    }

    /// <summary>Hides the toast with this id, shown or waiting; the next one waiting shows.</summary>
    public void Dismiss(string id)
    {
        var removed = waiting.RemoveAll(toast => toast.Id == id) > 0;
        if (Current?.Id == id)
        {
            Current = waiting.Count > 0 ? waiting[0] : null;
            if (Current is not null) waiting.RemoveAt(0);
            removed = true;
        }
        if (removed) Changed?.Invoke();
    }

    /// <summary>What the window draws now: the current toast, unless it waits for an open dialog.</summary>
    public Toast? Visible(bool dialogOpen) => Current is { } toast && !(toast.WaitsForDialogs && dialogOpen) ? toast : null;
}

/// <summary>
/// When the app looks for an update by itself: a few seconds after it opens, then every hour while
/// it stays open, unless Settings turns that off. "Later" on a found update puts the next look an
/// hour away; "Don't show again" stops looking until the app is opened the next time. A check the
/// user asks for (Help) is never held back by any of this.
/// </summary>
public sealed class UpdateSchedule
{
    public static readonly TimeSpan AfterLaunch = TimeSpan.FromSeconds(5);
    private readonly AppSettings settings;
    private readonly bool isTest;
    private DateTime next;
    private bool hidden;

    public UpdateSchedule(AppSettings settings, bool isTest)
    {
        this.settings = settings;
        this.isTest = isTest;
        next = Day.Now() + AfterLaunch;
    }

    /// <summary>An hour, or the seconds a test run sets (<c>APP_SET=updateCheckSeconds=20</c>).</summary>
    public TimeSpan Every => settings.Double(SettingKey.UpdateCheckSeconds) is > 0 and var seconds
        ? TimeSpan.FromSeconds(seconds)
        : TimeSpan.FromHours(1);

    /// <summary>Whether the app looks by itself at all. A test run only does when it sets the interval.</summary>
    public bool IsAutomatic => settings.Bool(SettingKey.CheckForUpdates) && (!isTest || settings.Double(SettingKey.UpdateCheckSeconds) > 0);

    /// <summary>Whether to look now. Ask often (the window does every second); it is only a comparison.</summary>
    public bool IsDue => IsAutomatic && !hidden && Day.Now() >= next;

    /// <summary>
    /// A check just ran (whatever it found, or failed), or the user said Later: the next look is an
    /// interval from now.
    /// </summary>
    public void Wait() => next = Day.Now() + Every;

    /// <summary>"Don't show again": nothing more until the app is opened the next time. Nothing is stored.</summary>
    public void HideUntilRestart() => hidden = true;

    /// <summary>Whether a found update is shown: always when the user asked, otherwise unless hidden.</summary>
    public bool Shows(bool asked) => asked || !hidden;
}
