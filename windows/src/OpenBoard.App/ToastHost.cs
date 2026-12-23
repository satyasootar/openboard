using System.Numerics;
using Microsoft.UI.Composition;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

/// <summary>
/// Draws the model's toasts (<see cref="ToastQueue"/>) in the bottom right corner of the window:
/// one card at a time, over the page and the task panel, that dims nothing and never takes the
/// keyboard focus. It slides away when its time runs out, unless the pointer or the focus is in it.
/// F6 moves the focus into it; Esc in it is its close button.
/// </summary>
internal sealed class ToastHost
{
    private const double Width = 360, Edge = 16, Corner = 8;
    private static readonly TimeSpan Step = TimeSpan.FromMilliseconds(100);

    private readonly MainWindow shell;
    private readonly Func<bool> dialogOpen;
    private readonly Grid layer = new()
    {
        HorizontalAlignment = HorizontalAlignment.Right,
        VerticalAlignment = VerticalAlignment.Bottom,
        Margin = new Thickness(Edge),
        Width = Width,
    };
    private readonly DispatcherTimer clock = new() { Interval = Step };
    private Toast? shown;
    private Border? card;
    private Border? timeLine;
    private TimeSpan left;
    private bool pointerOver;

    public FrameworkElement Element => layer;

    /// <param name="dialogOpen">Whether a dialog or the search bar is open: an update toast waits for it.</param>
    public ToastHost(MainWindow shell, Func<bool> dialogOpen)
    {
        this.shell = shell;
        this.dialogOpen = dialogOpen;
        shell.Model.Toasts.Changed += Sync;
        clock.Tick += (_, _) => Tick();
        shell.Root.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, e) =>
        {
            if (e.Key != VirtualKey.F6 || card is null) return;
            FirstButton(card)?.Focus(FocusState.Keyboard);
            e.Handled = true;
        }), true);
    }

    /// <summary>The colors follow the theme: draw the card again when it changes.</summary>
    public void Restyle()
    {
        if (shown is { } toast && card is not null) Fill(card, toast);
    }

    private void Sync()
    {
        var toasts = shell.Model.Toasts;
        // The clock runs only while there is something to show or to wait for.
        if (toasts.Current is null) clock.Stop();
        else if (!clock.IsEnabled) clock.Start();
        var toast = toasts.Visible(dialogOpen());
        if (ReferenceEquals(toast, shown)) return;
        var replaces = toast is not null && shown is not null && toast.Id == shown.Id && card is not null;
        if (shown is not null) shown.ProgressChanged -= OnProgress;
        shown = toast;
        if (toast is null)
        {
            Leave();
            return;
        }
        left = toast.Stays;
        toast.ProgressChanged += OnProgress;
        if (replaces)
        {
            // The same toast saying something new (an offer turning into progress): no slide.
            Fill(card!, toast);
            return;
        }
        Leave();
        card = new Border
        {
            CornerRadius = new CornerRadius(Corner),
            BorderThickness = new Thickness(1),
            Shadow = new ThemeShadow(),
            Translation = new Vector3(0, 0, 32),
        };
        card.PointerEntered += (_, _) => pointerOver = true;
        card.PointerExited += (_, _) => pointerOver = false;
        card.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Escape || shown is not { } open) return;
            Close(open);
            e.Handled = true;
        };
        Fill(card, toast);
        layer.Children.Add(card);
        Slide(card, entering: true, null);
        Announce(card);
    }

    private void Tick()
    {
        // A dialog may have opened or closed since the last look.
        Sync();
        if (shown is not { } toast || card is null || toast.Stays <= TimeSpan.Zero) return;
        if (pointerOver || FocusIsIn(card)) return;
        left -= Step;
        if (timeLine is not null) timeLine.Width = Math.Max(0, (Width - 2 * Corner) * (left / toast.Stays));
        // Out of time: it just goes. Only its x and Esc are an answer ("Later").
        if (left <= TimeSpan.Zero) shell.Model.Toasts.Dismiss(toast.Id);
    }

    private void Close(Toast toast)
    {
        if (toast.Closed is { } closed) closed();
        shell.Model.Toasts.Dismiss(toast.Id);
    }

    private void OnProgress()
    {
        if (shown?.Progress is { } value && card?.Tag is ProgressBar bar) bar.Value = value;
    }

    private void Fill(Border target, Toast toast)
    {
        pointerOver = false;
        var title = Ui.Text(toast.Title, 14, FontWeights.SemiBold, wrap: true);
        var words = Ui.Column(2, title);
        if (toast.Text.Length > 0) words.Children.Add(Ui.Text(toast.Text, 13, null, Ui.TextSecondary, wrap: true));
        var close = Ui.IconButton("\uE711", "Close", () => Close(toast), 10).Id("toast-close");
        close.VerticalAlignment = VerticalAlignment.Top;
        close.Margin = new Thickness(6, -4, -6, 0);
        var icon = new Image { Width = 28, Height = 28, Source = AppIcon.Source(shell.Settings, 64), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 2, 12, 0) };
        var column = Ui.Column(12, Ui.Columns("auto,*,auto", icon, words, close));
        target.Tag = null;
        if (toast.Progress is { } progress)
        {
            var bar = new ProgressBar { Minimum = 0, Maximum = 1, Value = progress }.Id("toast-progress");
            target.Tag = bar;
            column.Children.Add(bar);
        }
        if (toast.Buttons.Count > 0)
        {
            var buttons = Ui.Row(8);
            foreach (var button in toast.Buttons) buttons.Children.Add(Ui.Button(button.Title, button.Run, button.Accent).Id(button.Id));
            column.Children.Add(buttons);
        }
        if (toast.Quiet is { } quiet)
        {
            var link = new HyperlinkButton { Content = quiet.Title, Padding = new Thickness(0), FontSize = 13 }.Id(quiet.Id);
            link.Click += (_, _) => quiet.Run();
            column.Children.Add(link);
        }
        column.Margin = new Thickness(14, 12, 14, 14);
        // A thin line along the bottom edge runs down the time it stays.
        timeLine = toast.Stays > TimeSpan.Zero
            ? new Border
            {
                Height = 2,
                Width = Width - 2 * Corner,
                Background = Ui.Accent,
                // Inside the rounded corners, which a Border doesn't clip its content to.
                Margin = new Thickness(Corner, 0, Corner, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Bottom,
            }
            : null;
        var content = new Grid();
        content.Children.Add(column);
        if (timeLine is not null) content.Children.Add(timeLine);
        target.Child = content;
        target.Background = Ui.OverlayBackground();
        target.BorderBrush = Ui.SurfaceStroke;
        target.Id(toast.Id, toast.Text.Length > 0 ? $"{toast.Title}. {toast.Text}" : toast.Title);
        AutomationProperties.SetLiveSetting(target, AutomationLiveSetting.Polite);
    }

    /// <summary>Slides the card away and takes it out of the window.</summary>
    private void Leave()
    {
        if (card is not { } leaving) return;
        card = null;
        timeLine = null;
        leaving.IsHitTestVisible = false;
        Slide(leaving, entering: false, () => layer.Children.Remove(leaving));
    }

    /// <summary>200 ms up and in, or down and out; at once when Windows "Animation effects" is off.</summary>
    private static void Slide(FrameworkElement element, bool entering, Action? done)
    {
        if (!Motion.Enabled)
        {
            done?.Invoke();
            return;
        }
        var compositor = CompositionTarget.GetCompositorForCurrentThread();
        var duration = TimeSpan.FromMilliseconds(200);
        var easing = compositor.CreateCubicBezierEasingFunction(new Vector2(0.2f, 0.9f), new Vector2(0.3f, 1f));
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, entering ? 0 : 1);
        fade.InsertKeyFrame(1, entering ? 1 : 0, easing);
        fade.Duration = duration;
        fade.Target = "Opacity";
        var rest = element.Translation;
        var away = rest + new Vector3(0, 24, 0);
        var move = compositor.CreateVector3KeyFrameAnimation();
        move.InsertKeyFrame(0, entering ? away : rest);
        move.InsertKeyFrame(1, entering ? rest : away, easing);
        move.Duration = duration;
        move.Target = "Translation";
        // Where the animation ends is where the element stays, so a card that left doesn't flash back.
        if (!entering) element.Opacity = 0;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        if (done is not null) batch.Completed += (_, _) => done();
        element.StartAnimation(fade);
        element.StartAnimation(move);
        batch.End();
    }

    /// <summary>Narrator reads the toast when it appears, without the focus moving to it.</summary>
    private static void Announce(FrameworkElement element)
    {
        var peer = FrameworkElementAutomationPeer.FromElement(element) ?? FrameworkElementAutomationPeer.CreatePeerForElement(element);
        peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static bool FocusIsIn(FrameworkElement element)
    {
        if (element.XamlRoot is null) return false;
        for (var current = FocusManager.GetFocusedElement(element.XamlRoot) as DependencyObject; current is not null; current = VisualTreeHelper.GetParent(current))
        {
            if (ReferenceEquals(current, element)) return true;
        }
        return false;
    }

    private static Control? FirstButton(DependencyObject parent)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            // The close button comes first in the tree; the toast's own buttons are what F6 is for.
            if (child is Button button && AutomationProperties.GetAutomationId(button) != "toast-close") return button;
            if (FirstButton(child) is { } found) return found;
        }
        return null;
    }
}
