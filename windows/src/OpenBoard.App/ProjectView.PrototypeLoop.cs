using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using OpenBoard.Core;
using Windows.System;
using Windows.UI.Core;

namespace OpenBoard.App;

/// The loop around a prototype's page: comments (comment mode and the list beside the page), its
/// state, its versions, the errors of its last run, and its work item.
public sealed partial class ProjectView
{
    private Grid? commentsPane;
    /// Kept, so what is typed survives every redraw of the list around it.
    private readonly TextBox commentBox = new()
    {
        AcceptsReturn = true,
        TextWrapping = TextWrapping.Wrap,
        MaxLength = 2000,
        MinHeight = 64,
        MaxHeight = 160,
        PlaceholderText = "Add a comment",
    };
    private readonly StackPanel commentTarget = new();
    private readonly StackPanel commentsList = new() { Spacing = 8, Padding = new Thickness(12, 4, 12, 12) };
    private Button? commentAdd;
    /// The element picked in the page for the comment being written; null is the whole prototype.
    private PageMessage? commentPick;
    private bool commentsShown;
    private bool resolvedShown;

    // MARK: Toolbar parts

    private Button VersionButton(Prototype prototype, (string Id, long Version, string Variant) shown)
    {
        var title = $"Version {shown.Version}" + (prototype.Variants.Count > 1 ? $" {shown.Variant}" : "");
        var button = new Button
        {
            Content = Ui.Row(4, Ui.Text(title, 12, null, Ui.TextSecondary), Ui.Icon("\uE70D", 8, Ui.TextSecondary)),
            Padding = new Thickness(8, 2, 8, 3),
            Flyout = Ui.LazyMenu(() => VersionsMenu(prototype)),
        };
        return button.Tip("Versions: the last 20 are kept").Id("prototype-version", title);
    }

    private MenuFlyout VersionsMenu(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        var menu = new MenuFlyout();
        var versions = Model.Attempt(() => Model.Store.PrototypeVersions(prototype.Id)) ?? new List<PrototypeVersion>();
        foreach (var group in versions.GroupBy(version => version.Number).OrderByDescending(group => group.Key))
        {
            var first = group.OrderBy(version => version.Variant, StringComparer.Ordinal).First();
            var text = $"Version {group.Key}" + (first.Note.Length > 0 ? $": {first.Note}" : "")
                + $"  \u00B7  {(first.Actor.Length > 0 ? first.Actor + ", " : "")}{Day.Timestamp(first.At)}";
            var number = group.Key;
            var variants = group.Select(version => version.Variant).ToList();
            menu.Items.Add(Ui.Radio(text, "prototype-versions", number == shown.Version, () =>
            {
                if (Model.OpenPrototype is not { } open) return;
                // In the variant that is on screen, where this version has it.
                var now = ShownOf(open);
                _ = prototypeWeb!.Show(open, number, variants.Contains(now.Variant) ? now.Variant : "A");
                prototypeCodeFile = null;
                RedrawPrototype();
            }).Id($"prototype-version-{number}"));
        }
        return menu;
    }

    private Button StateButton(Prototype prototype, (string Id, long Version, string Variant) shown)
    {
        var button = new Button
        {
            Content = StateChip(prototype),
            Padding = new Thickness(0),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        button.Flyout = Ui.LazyMenu(() =>
        {
            MenuFlyoutItemBase Choice(string state, string title, bool enabled = true)
            {
                var item = Ui.Radio(title, "prototype-state", prototype.State == state, () => SetPrototypeState(prototype, state)).Id($"prototype-state-{state}");
                item.IsEnabled = enabled;
                return item;
            }
            // Approving marks the newest version: it has to be the one on screen.
            var newest = shown.Version == prototype.Version;
            return Ui.Menu(
                Choice("draft", "Draft"),
                Choice("review", "In review"),
                Choice("approved", newest ? "Approved" : $"Approved (show version {prototype.Version} first)", newest || prototype.State == "approved"));
        });
        return button.Tip("State. Only you approve a prototype; agents can't.").Id("prototype-state", $"State: {prototype.StateTitle}");
    }

    private void SetPrototypeState(Prototype prototype, string state)
    {
        if (Model.Attempt(() => { Model.Store.SetPrototypeState(prototype.Id, state); })) Model.PrototypesChanged();
    }

    /// "1 error": the errors of the last run, which agents read too. Nothing while there are none.
    private Button? ErrorsButton(Prototype prototype)
    {
        var messages = prototype.ErrorMessages;
        if (messages.Count == 0) return null;
        var title = messages.Count == 1 ? "1 error" : $"{messages.Count} errors";
        var button = new Button { Content = Ui.Text(title, 12, null, Ui.Critical), Padding = new Thickness(8, 3, 8, 4) };
        button.Click += (_, _) =>
        {
            var list = Ui.Column(8, Ui.BodyStrong(messages.Count == 1 ? "An error in the page's last run" : "Errors in the page's last run"));
            foreach (var message in messages)
            {
                var line = Ui.Text(message, 13, null, Ui.TextPrimary, wrap: true);
                line.FontFamily = Ui.Mono;
                line.IsTextSelectionEnabled = true;
                list.Children.Add(line);
            }
            list.Children.Add(Ui.Caption("Your agent reads these with the prototype.", Ui.TextTertiary));
            list.Width = 420;
            Ui.Flyout(button, list.Id("prototype-errors-list", title));
        };
        return button.Tip("Errors in the page's last run").Id("prototype-errors", title);
    }

    /// Kept beside the prototype for agents, and only written when a run's errors differ from the last one's.
    private void SavePrototypeErrors(IReadOnlyList<string> messages)
    {
        if (Model.OpenPrototype is not { } open || prototypeWeb?.Shown is not { } shown || shown.Id != open.Id) return;
        if (messages.SequenceEqual(open.ErrorMessages)) return;
        if (Model.Attempt(() => { Model.Store.SetPrototypeErrors(open.Id, shown.Version, shown.Variant, messages); })) Model.PrototypesChanged();
    }

    private ToggleButton CommentModeButton()
    {
        var web = prototypeWeb!;
        var button = new ToggleButton { Content = Ui.Icon("\uE7C9", 14), IsChecked = web.Commenting, Padding = new Thickness(7, 5, 7, 5) };
        button.Click += (_, _) =>
        {
            web.Commenting = button.IsChecked == true;
            if (web.Commenting) commentsShown = true;
            RedrawPrototype();
        };
        return button.Tip("Comment mode: a click in the page marks what a comment is about, and presses nothing").Id("prototype-comment-mode", "Comment mode");
    }

    private ToggleButton CommentsButton(Prototype prototype)
    {
        var button = new ToggleButton
        {
            Content = Ui.Row(6, Ui.Icon("\uE90A", 14), prototype.OpenComments > 0 ? Ui.Text(prototype.OpenComments.ToString(), 12) : null),
            IsChecked = commentsShown,
            Padding = new Thickness(7, 5, 7, 5),
        };
        button.Click += (_, _) =>
        {
            commentsShown = button.IsChecked == true;
            RedrawPrototype();
        };
        return button.Tip("Comments").Id("prototype-comments", prototype.OpenComments == 1 ? "Comments, 1 open" : $"Comments, {prototype.OpenComments} open");
    }

    // MARK: Comments

    private Grid CommentsPane()
    {
        if (commentsPane is not null) return commentsPane;
        commentBox.Id("prototype-comment-text", "Comment");
        ScrollViewer.SetVerticalScrollBarVisibility(commentBox, ScrollBarVisibility.Auto);
        commentBox.TextChanged += (_, _) =>
        {
            if (commentAdd is not null) commentAdd.IsEnabled = commentBox.Text.Trim().Length > 0;
        };
        commentBox.KeyDown += (_, e) =>
        {
            if (e.Key != VirtualKey.Enter || !InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Control).HasFlag(CoreVirtualKeyStates.Down)) return;
            e.Handled = true;
            AddPrototypeComment();
        };
        commentAdd = Ui.Button("Add comment", AddPrototypeComment, accent: true).Tip("Add comment (Ctrl+Enter)").Id("prototype-comment-add");
        commentAdd.IsEnabled = false;
        commentAdd.HorizontalAlignment = HorizontalAlignment.Right;
        var composer = Ui.Column(8, commentTarget, commentBox, commentAdd);
        composer.Padding = new Thickness(12);
        var pane = Ui.Rows("auto,*", composer, Ui.Scroll(commentsList));
        pane.Width = 320;
        Grid.SetColumn(pane, 1);
        return commentsPane = pane.Id("prototype-comments-pane", "Comments");
    }

    private void RenderComments(Prototype prototype)
    {
        var pane = CommentsPane();
        pane.Visibility = commentsShown ? Visibility.Visible : Visibility.Collapsed;
        if (!commentsShown) return;
        // A kept panel takes the theme's colors on each render.
        pane.Background = Ui.Layer;
        pane.BorderBrush = Ui.Divider;
        pane.BorderThickness = new Thickness(1, 0, 0, 0);
        var web = prototypeWeb!;

        commentTarget.Children.Clear();
        if (commentPick is { } pick)
        {
            var about = Ui.Text("About " + (pick.ElementText.Length > 0 ? $"\u201C{pick.ElementText}\u201D" : pick.Selector), 13, null, Ui.TextSecondary, wrap: true);
            about.MaxLines = 2;
            commentTarget.Children.Add(Ui.Columns("*,auto", about.Id("prototype-comment-target"),
                Ui.IconButton("\uE711", "Comment on the whole prototype instead", () =>
                {
                    commentPick = null;
                    RedrawPrototype();
                }, 10).Id("prototype-comment-untarget")));
        }
        else
        {
            commentTarget.Children.Add(Ui.Text(web.Commenting
                ? "Click what the comment is about in the page, or write about the whole prototype."
                : "About the whole prototype. Turn on comment mode to point at something.", 13, null, Ui.TextSecondary, wrap: true).Id("prototype-comment-target"));
        }

        commentsList.Children.Clear();
        var comments = Model.Attempt(() => Model.Store.PrototypeComments(prototype.Id)) ?? new List<PrototypeComment>();
        if (comments.Count == 0) commentsList.Children.Add(Ui.Caption("No comments yet.", Ui.TextTertiary).Id("prototype-comments-empty"));
        foreach (var comment in comments.Where(comment => comment.State == "open").OrderByDescending(comment => comment.Number))
        {
            commentsList.Children.Add(CommentCard(prototype, comment));
        }
        var resolved = comments.Where(comment => comment.State != "open").OrderByDescending(comment => comment.Number).ToList();
        if (resolved.Count == 0) return;
        var fold = Ui.Subtle(Ui.Row(6, Ui.Icon(resolvedShown ? "\uE70D" : "\uE76C", 10, Ui.TextSecondary), Ui.Caption($"Resolved ({resolved.Count})")), () =>
        {
            resolvedShown = !resolvedShown;
            RedrawPrototype();
        }).Id("prototype-comments-resolved", $"Resolved comments, {resolved.Count}");
        AutomationProperties.SetItemStatus(fold, resolvedShown ? "Expanded" : "Collapsed");
        commentsList.Children.Add(fold);
        if (!resolvedShown) return;
        foreach (var comment in resolved) commentsList.Children.Add(CommentCard(prototype, comment));
    }

    private Border CommentCard(Prototype prototype, PrototypeComment comment)
    {
        var open = comment.State == "open";
        var action = Ui.Button(open ? "Resolve" : "Reopen", () =>
        {
            if (Model.Attempt(() => { Model.Store.ResolvePrototypeComment(prototype.Id, comment.Number, open, open ? "" : comment.Reply); })) Model.PrototypesChanged();
        }).Id($"prototype-comment-{(open ? "resolve" : "reopen")}-{comment.Number}");
        action.Padding = new Thickness(8, 2, 8, 3);
        action.FontSize = 12;
        var facts = $"#{comment.Number} \u00B7 Version {comment.Version}{(comment.Variant != "A" ? " " + comment.Variant : "")} \u00B7 {Day.Timestamp(comment.CreatedAt)}";
        var head = Ui.Columns("auto,*,auto", AgentMarks.Mark(Model, comment.Actor, 14, quiet: true).Margin(0, 0, 6, 0), Ui.Text(facts, 12, null, Ui.TextTertiary), action);
        var text = Ui.Text(comment.Text, 13, null, open ? Ui.TextPrimary : Ui.TextSecondary, wrap: true);
        text.IsTextSelectionEnabled = true;
        Button? about = null;
        if (comment.Selector.Length > 0)
        {
            var words = Ui.Text(comment.ElementText.Length > 0 ? $"\u201C{comment.ElementText}\u201D" : comment.Selector, 12, null, Ui.AccentText);
            words.TextTrimming = TextTrimming.CharacterEllipsis;
            about = Ui.Subtle(words, () => prototypeWeb?.Point(comment.Selector)).Tip("Show it in the page").Id($"prototype-comment-point-{comment.Number}");
            about.HorizontalAlignment = HorizontalAlignment.Left;
        }
        TextBlock? reply = null;
        if (comment.Reply.Length > 0)
        {
            reply = Ui.Text($"{(comment.ResolvedBy.Length > 0 ? comment.ResolvedBy : "Reply")}: {comment.Reply}", 13, null, Ui.TextSecondary, wrap: true);
            reply.IsTextSelectionEnabled = true;
        }
        return new Border
        {
            Child = Ui.Column(6, head, text, about, reply),
            Padding = new Thickness(10),
            CornerRadius = new CornerRadius(6),
            Background = Ui.CardBackground,
            BorderBrush = Ui.CardStroke,
            BorderThickness = new Thickness(1),
        }.Id($"prototype-comment-{comment.Number}", $"Comment {comment.Number}, {(open ? "open" : "resolved")}: {comment.Text}");
    }

    private void AddPrototypeComment()
    {
        var text = commentBox.Text.Trim();
        if (text.Length == 0 || Model.OpenPrototype is not { } open) return;
        var shown = ShownOf(open);
        var pick = commentPick;
        if (Model.Attempt(() => Model.Store.AddPrototypeComment(open.Id, text, shown.Version, shown.Variant,
                pick?.Selector ?? "", pick?.ElementText ?? "", pick?.Place ?? "")) is null) return;
        commentBox.Text = "";
        commentPick = null;
        Model.PrototypesChanged();
    }

    // MARK: Work item

    private void SetPrototypeTask(Prototype prototype, string? taskId)
    {
        if (Model.Attempt(() => { Model.Store.SetPrototypeTask(prototype.Id, taskId); })) Model.PrototypesChanged();
    }

    /// A small flyout under More: one of the project's work items, and Link.
    private void LinkPrototype(Prototype prototype)
    {
        if (prototypeMore is not { } anchor) return;
        var box = new ComboBox { Width = 340, PlaceholderText = "Choose a work item" }.Id("prototype-link-task", "Work item");
        foreach (var task in Model.TasksFor(prototype.ProjectId))
        {
            var item = new ComboBoxItem { Content = $"{Model.Identifier(task)} \u2014 {task.Title}", Tag = task.Id };
            box.Items.Add(item);
            if (task.Id == prototype.TaskId) box.SelectedItem = item;
        }
        var flyout = new Flyout();
        var link = Ui.Button("Link", () =>
        {
            if (box.SelectedItem is not ComboBoxItem { Tag: string taskId }) return;
            flyout.Hide();
            SetPrototypeTask(prototype, taskId);
        }, accent: true).Id("prototype-link-save");
        link.HorizontalAlignment = HorizontalAlignment.Right;
        var content = Ui.Column(10, Ui.BodyStrong("Link to a work item"),
            Ui.Text("The work item this prototype is for. Agents get it with the hand-off.", 13, null, Ui.TextSecondary, wrap: true), box, link).Width(340);
        flyout.Content = content;
        Cursors.Watch(content);
        // After the More menu has closed: two flyouts don't open from one button at once.
        root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => flyout.ShowAt(anchor));
    }
}
