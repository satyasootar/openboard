using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;

namespace OpenBoard.App;

/// The Prototypes tab: the project's prototypes as cards, and one of them running in a web view
/// with its toolbar. The list never makes a web view; the page is built the first time a prototype
/// is opened and kept, so the web view in it is never moved from panel to panel.
public sealed partial class ProjectView
{
    private enum PrototypeMode { Page, Code }

    private PrototypeWeb? prototypeWeb;
    private Grid? prototypePage;
    private readonly Grid prototypeBar = new() { Padding = new Thickness(16, 8, 12, 8) };
    private readonly Border prototypeNotice = new();
    private readonly Grid prototypeBody = new();
    private readonly Border prototypeCodeHost = new();
    private readonly Border prototypeLoading = new();
    private int prototypeLoadedOpen = -1;
    private string? prototypeCodeKey;
    private Button? prototypeReload;
    private Button? prototypeMore;
    private int prototypeOpenSeen = -1;
    private string? prototypeLastId;
    private PrototypeMode prototypeMode;
    private PrototypeWidth prototypeWidth;
    private string? prototypeCodeFile;

    private FrameworkElement PrototypeList(Project project)
    {
        if (Model.Prototypes.Count == 0)
        {
            return Ui.Unavailable("\uEB41", "No Prototypes Yet",
                "A prototype is a small page you can click through, written by an agent, to agree on how something works before it is built. "
                + $"Ask your agent for one; it saves it here with `openboard prototype-add {project.Key}`.").Margin(0, 80, 0, 0).Id("prototypes-empty", "No prototypes yet");
        }
        return CardGrid(Model.Prototypes.Select(PrototypeCard).ToList(), 260).Id("prototypes-page", "Project prototypes");
    }

    private FrameworkElement PrototypeCard(Prototype prototype)
    {
        var id = Model.Identifier(prototype);
        var name = Ui.BodyStrong(prototype.Name);
        var facts = new List<string> { id, $"Version {prototype.Version}" };
        if (prototype.Variants.Count > 1) facts.Add($"{prototype.Variants.Count} variants");
        if (prototype.OpenComments > 0) facts.Add(prototype.OpenComments == 1 ? "1 comment" : $"{prototype.OpenComments} comments");
        var errors = prototype.ErrorMessages.Count;
        TextBlock? description = null;
        if (prototype.Description.Length > 0)
        {
            description = Ui.Text(prototype.Description, 13, null, Ui.TextSecondary, wrap: true);
            description.MaxLines = 2;
        }
        // The page as it looked when it was last opened; a prototype never opened has none yet.
        Border? picture = PrototypePictures.Of(shell.Launch, prototype.Id) is { } image
            ? new Border { Child = image, Height = 132, CornerRadius = new CornerRadius(4), Background = Ui.SubtleSecondary, BorderBrush = Ui.CardStroke, BorderThickness = new Thickness(1) }
            : null;
        var column = Ui.Column(8,
            picture,
            Ui.Columns("auto,*,auto", Ui.Icon(ProjectTab.Prototypes.Glyph(), 16, Ui.TextSecondary).Margin(0, 0, 8, 0), name, StateChip(prototype).Margin(8, 0, 0, 0)),
            description,
            Ui.Caption(string.Join(" \u00B7 ", facts)),
            errors > 0 ? Ui.Caption(errors == 1 ? "1 error in its last run" : $"{errors} errors in its last run", Ui.Critical) : null,
            // Who made it, as on a work item's card.
            Ui.Row(6, AgentMarks.Mark(Model, prototype.CreatedBy, 14, quiet: true), Ui.Caption($"Changed {Day.Timestamp(prototype.UpdatedAt)}", Ui.TextTertiary)));
        // A button, so Tab stops on it and Return opens it.
        var card = new Button
        {
            Content = column,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(16),
            CornerRadius = new CornerRadius(8),
            Background = Ui.CardBackground,
            BorderBrush = Ui.CardStroke,
        };
        card.Click += (_, _) => Model.ShowPrototype(prototype);
        card.ContextFlyout = Ui.LazyMenu(() => PrototypeMenu(prototype));
        return card.Id($"prototype-card-{prototype.Number}", $"{id} {prototype.Name}, {prototype.StateTitle}");
    }

    private static Border StateChip(Prototype prototype)
    {
        var ink = prototype.State switch
        {
            "approved" => Ui.Success,
            "review" => Ui.AccentText,
            _ => Ui.TextSecondary,
        };
        return new Border
        {
            Child = Ui.Text(prototype.StateTitle, 11.5, FontWeights.SemiBold, ink),
            Background = Ui.SubtleSecondary,
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(7, 1, 7, 2),
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private MenuFlyout PrototypeMenu(Prototype prototype)
    {
        var menu = Ui.Menu(Ui.Item("Open", () => Model.ShowPrototype(prototype), "\uE8A7", "prototype-menu-open"));
        if (Model.OpenPrototypeId == prototype.Id && prototypeWeb is { } web)
        {
            menu.Items.Add(Ui.Item("Clear the page's stored data", () => _ = web.ClearStoredData(prototype), "\uE74D", "prototype-menu-clear-data"));
            menu.Items.Add(Ui.Item("Link to a work item\u2026", () => LinkPrototype(prototype), "\uE71B", "prototype-menu-link"));
            if (prototype.TaskId is { } linked && Model.FindTaskById(linked) is { } task)
            {
                menu.Items.Add(Ui.Item($"Unlink {Model.Identifier(task)}", () => SetPrototypeTask(prototype, null), "\uE711", "prototype-menu-unlink"));
            }
            menu.Items.Add(Ui.Item("New work item from this\u2026", () => Model.BeginTaskFromPrototype(prototype), "\uE710", "prototype-menu-task"));
            // The brief for building it is the agent's to read; this is the command that gives it.
            menu.Items.Add(Ui.Item("Copy hand-off command", () => CopyHandOff(prototype), "\uE8C8", "prototype-menu-handoff", enabled: prototype.State == "approved"));
            menu.Items.Add(Ui.Separator());
            menu.Items.Add(Ui.Item("Save as zip\u2026", () => WithPrototypeFolder(prototype, folder => _ = DataTransfer.SaveZip(shell, $"{Model.Identifier(prototype)} {prototype.Name}", folder)), "\uE74E", "prototype-menu-zip"));
            menu.Items.Add(Ui.Item("Show folder", () => WithPrototypeFolder(prototype, folder => Explorer.Select(Path.Combine(folder, "index.html"))), "\uE838", "prototype-menu-folder"));
            // Outside the app nothing holds the page in: the browser lets it reach the network.
            menu.Items.Add(Ui.Item("Open in browser", () => WithPrototypeFolder(prototype, folder =>
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Path.Combine(folder, "index.html")) { UseShellExecute = true })), "\uE774", "prototype-menu-browser"));
        }
        menu.Items.Add(Ui.Separator());
        menu.Items.Add(Ui.Item("Archive", () => ArchivePrototype(prototype), "\uE7B8", "prototype-menu-archive"));
        return menu;
    }

    /// The folder of the version on screen, for the actions that leave the app with it.
    private void WithPrototypeFolder(Prototype prototype, Action<string> action)
    {
        var shown = ShownOf(prototype);
        if (Model.Attempt(() => Model.Store.PrototypeFolder(prototype.Id, shown.Version, shown.Variant)) is not { } folder) return;
        try
        {
            action(folder);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            shell.ShowError(error.Message);
        }
    }

    private void CopyHandOff(Prototype prototype)
    {
        var package = new Windows.ApplicationModel.DataTransfer.DataPackage();
        package.SetText($"openboard prototype-handoff {Model.Identifier(prototype)}");
        Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(package);
        Model.Toasts.Show(new Toast
        {
            Id = "prototype-handoff",
            Title = "Hand-off command copied",
            Text = "Give it to your agent: it answers with the approved version's files, the picked variant, the tweak values, the comments, and the work item.",
        });
    }

    /// Settings › Clear prototype data: what the pages stored, the web view's cache, and the cards' pictures.
    public async Task<string> ClearPrototypeData()
    {
        var launch = shell.Launch;
        try
        {
            if (prototypeWeb is null || !await prototypeWeb.ClearAllData())
            {
                PrototypeSite.Clear(PrototypeSite.DataFolder(launch.StorePath, launch.IsTest, Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)));
            }
            PrototypeSite.Clear(PrototypePictures.Folder(launch));
            Model.PrototypesChanged();
            return "Cleared.";
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException)
        {
            return "Some of it is in use right now. Try again in a moment.";
        }
    }

    /// Archiving hides it and keeps everything; the toast takes it back, and so does `openboard prototype-restore`.
    private void ArchivePrototype(Prototype prototype)
    {
        if (!Model.Attempt(() => { Model.Store.SetPrototypeArchived(prototype.Id, true); })) return;
        Model.Reload();
        Model.Toasts.Show(new Toast
        {
            Id = "prototype-archived",
            Title = "Prototype archived",
            Text = $"{Model.Identifier(prototype)} {prototype.Name}",
            Buttons =
            [
                new ToastButton("Undo", "prototype-archived-undo", () =>
                {
                    Model.Toasts.Dismiss("prototype-archived");
                    if (Model.Attempt(() => { Model.Store.SetPrototypeArchived(prototype.Id, false); })) Model.Reload();
                }),
            ],
        });
    }

    /// Shows a prototype's page. The page and its web view owner are made here, the first time.
    private void RenderPrototype(Prototype prototype)
    {
        if (prototypeWeb is null)
        {
            prototypeWeb = new PrototypeWeb(shell);
            prototypeWeb.Changed += () =>
            {
                if (Model.OpenPrototype is not { } open || !ReferenceEquals(content.Content, prototypePage)) return;
                RenderPrototypeNotice(open);
                RenderPrototypeLoading(open);
            };
            // Esc in the page gives the keyboard back to the toolbar.
            prototypeWeb.Escaped += () => prototypeReload?.Focus(FocusState.Keyboard);
            prototypeWeb.Picked += pick =>
            {
                // The box for the comment: the list opens with what was picked, and the keyboard is in its field.
                commentPick = pick;
                commentsShown = true;
                RedrawPrototype();
                commentBox.Focus(FocusState.Programmatic);
            };
            prototypeWeb.ErrorsSettled += SavePrototypeErrors;
            prototypeNotice.Id("prototype-notice", "About this page");
            prototypeBody.Id("prototype-body", "Prototype");
            prototypePage = Ui.Rows("auto,auto,*", prototypeBar, prototypeNotice, prototypeBody).Id("prototype-viewer", "Prototype");
        }
        var web = prototypeWeb;
        if (!ReferenceEquals(content.Content, prototypePage)) content.Content = prototypePage;
        // The newest version, in the variant that was picked of it.
        var variant = prototype.Variant.Length > 0 ? prototype.Variant : "A";
        // Each open loads the newest version from its first screen; a redraw of the open page loads nothing.
        if (prototypeOpenSeen != Model.PrototypeOpens || web.Shown?.Id != prototype.Id)
        {
            prototypeOpenSeen = Model.PrototypeOpens;
            prototypeMode = PrototypeMode.Page;
            prototypeCodeFile = null;
            // A comment being written stays through a reopen of the same prototype.
            if (prototypeLastId != prototype.Id)
            {
                prototypeLastId = prototype.Id;
                commentPick = null;
                commentBox.Text = "";
            }
            web.Commenting = false;
            web.SetWidth(prototypeWidth.Pixels());
            _ = web.Show(prototype, prototype.Version, variant, PrototypePictures.File(shell.Launch, prototype.Id));
        }
        RenderPrototypeBar(prototype);
        RenderPrototypeNotice(prototype);
        RenderPrototypeBody(prototype);
    }

    private void RenderPrototypeBar(Prototype prototype)
    {
        var web = prototypeWeb!;
        // The page is at the saved values, unless the Tweaks flyout is moving them right now.
        var knobs = KnobsOf(prototype);
        if (tweakValues is null) web.SetVariables(PrototypeTweaks.Variables(knobs, PrototypeTweaks.Saved(prototype.Tweaks)));
        // Rebuilt under the keyboard: the button that had it gets it back.
        var focused = root.XamlRoot is { } window && Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(window) is FrameworkElement element
            && IsIn(element, prototypeBar) ? AutomationProperties.GetAutomationId(element) : null;
        prototypeBar.Children.Clear();
        prototypeBar.ColumnDefinitions.Clear();
        prototypeBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        prototypeBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        prototypeBar.Background = Ui.Transparent;

        var name = Ui.BodyStrong(prototype.Name).Id("prototype-name");
        var shown = ShownOf(prototype);
        var crumbs = new CrumbPanel { Flexible = 1 };
        crumbs.Children.Add(Ui.IconButton("\uE72B", "Back to Prototypes", () => Model.OpenPrototypeId = null, 14).Id("prototype-back", "Back to Prototypes").Margin(0, 0, 6, 0));
        crumbs.Children.Add(name.Margin(0, 0, 8, 0));
        crumbs.Children.Add(Ui.Caption(Model.Identifier(prototype)).Id("prototype-id").Margin(0, 0, 8, 0));
        crumbs.Children.Add(VersionButton(prototype, shown).Margin(0, 0, 8, 0));
        crumbs.Children.Add(StateButton(prototype, shown));
        if (prototype.TaskId is { } linked && Model.FindTaskById(linked) is { } task)
        {
            var item = Ui.Subtle(Ui.Caption(Model.Identifier(task), Ui.AccentText), () => Model.Open(task)).Tip(task.Title)
                .Id("prototype-task", $"Linked work item {Model.Identifier(task)} {task.Title}");
            crumbs.Children.Add(item.Margin(8, 0, 0, 0));
        }
        crumbs.VerticalAlignment = VerticalAlignment.Center;
        prototypeBar.Children.Add(crumbs);

        prototypeReload = Ui.IconButton("\uE72C", "Reload: start the page again from its first screen", () => ReloadPrototype(prototype), 14).Id("prototype-reload", "Reload");
        var widths = Segments("prototype-width", "Page width", PrototypeWidths.All.Select(width => new Segment(
            $"prototype-width-{AppSettings.RawValue(width)}", width.Title(), width.Title(),
            Ui.Icon(width switch { PrototypeWidth.Tablet => "\uE70A", PrototypeWidth.Mobile => "\uE8EA", _ => "\uE7F4" }, 14,
                width == prototypeWidth ? Ui.TextPrimary : Ui.TextSecondary),
            width == prototypeWidth, () =>
            {
                prototypeWidth = width;
                web.SetWidth(width.Pixels());
                RedrawPrototype();
            })));
        var modes = Segments("prototype-mode", "Show", new[] { PrototypeMode.Page, PrototypeMode.Code }.Select(mode => new Segment(
            $"prototype-mode-{AppSettings.RawValue(mode)}", mode.ToString(), mode == PrototypeMode.Page ? "The running page" : "Its files",
            Ui.Text(mode.ToString(), 13, null, mode == prototypeMode ? Ui.TextPrimary : Ui.TextSecondary), mode == prototypeMode, () =>
            {
                prototypeMode = mode;
                // Code has nothing to point at.
                if (mode == PrototypeMode.Code) web.Commenting = false;
                RedrawPrototype();
            })));
        var more = Ui.IconButton("\uE712", "More", () => { }, 14).Id("prototype-more", "More");
        more.Flyout = Ui.LazyMenu(() => PrototypeMenu(prototype));
        prototypeMore = more;
        var actions = Ui.Row(8, ErrorsButton(prototype), VariantButtons(prototype, shown), prototypeReload, prototypeMode == PrototypeMode.Page ? widths : null, modes,
            prototypeMode == PrototypeMode.Page ? TweaksButton(prototype, knobs) : null,
            prototypeMode == PrototypeMode.Page ? CommentModeButton() : null, CommentsButton(prototype), more);
        actions.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(actions, 1);
        prototypeBar.Children.Add(actions);
        // Once it is laid out: an element that isn't yet can't take the keyboard.
        if (focused is { Length: > 0 })
        {
            root.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (Find(prototypeBar, focused) is Control again) again.Focus(FocusState.Keyboard);
            });
        }
    }

    /// The version and variant on screen: what the web view loaded, or before that what it is about to.
    private (string Id, long Version, string Variant) ShownOf(Prototype prototype) =>
        prototypeWeb?.Shown is { } loaded && loaded.Id == prototype.Id
            ? loaded
            : (prototype.Id, prototype.Version, prototype.Variant.Length > 0 ? prototype.Variant : "A");

    /// View › Reload Prototype (F5).
    public void ReloadPrototype()
    {
        if (Model.OpenPrototype is { } open && prototypeWeb is not null) ReloadPrototype(open);
    }

    /// The version and variant on screen again, from the first screen.
    private void ReloadPrototype(Prototype prototype)
    {
        var current = Model.OpenPrototype ?? prototype;
        var shown = ShownOf(current);
        // The card's picture is of the newest version only.
        _ = prototypeWeb!.Show(current, shown.Version, shown.Variant, shown.Version == current.Version ? PrototypePictures.File(shell.Launch, current.Id) : null);
        RedrawPrototype();
    }

    /// The newest version there is now, in the variant picked of it: what a new open shows.
    private void ShowNewestPrototype(Prototype prototype)
    {
        var current = Model.OpenPrototype ?? prototype;
        _ = prototypeWeb!.Show(current, current.Version, current.Variant.Length > 0 ? current.Variant : "A", PrototypePictures.File(shell.Launch, current.Id));
        prototypeCodeFile = null;
        RedrawPrototype();
    }

    /// The page's toolbar, notice, and body again, from the prototype as it is now.
    private void RedrawPrototype()
    {
        if (Model.OpenPrototype is not { } open || prototypeWeb is null) return;
        RenderPrototypeBar(open);
        RenderPrototypeNotice(open);
        RenderPrototypeBody(open);
    }

    /// One line under the toolbar when there is something to say: the page didn't load, a newer
    /// version was saved, or the page asked for something that was refused.
    private void RenderPrototypeNotice(Prototype prototype)
    {
        var web = prototypeWeb!;
        string? text = null;
        var ink = Ui.TextSecondary;
        Button? action = null;
        if (web.Problem is { } problem)
        {
            (text, ink) = (problem, Ui.Critical);
            action = Ui.Button("Reload", () => ReloadPrototype(prototype)).Id("prototype-notice-reload");
        }
        else if (web.Shown is { } shown && shown.Id == prototype.Id && shown.Version < prototype.Version)
        {
            text = $"Version {prototype.Version} was saved. This is version {shown.Version}.";
            action = Ui.Button($"Show version {prototype.Version}", () => ShowNewestPrototype(prototype), accent: true).Id("prototype-notice-newer");
        }
        else if (web.Refused > 0)
        {
            text = (web.Refused == 1 ? "The page asked for something outside its own files, which was refused: "
                : $"The page asked {web.Refused} times for something outside its own files, which was refused. The first: ") + web.FirstRefused;
            ink = Ui.Caution;
        }
        if (text is null)
        {
            prototypeNotice.Child = null;
            prototypeNotice.Visibility = Visibility.Collapsed;
            return;
        }
        var line = Ui.Text(text, 13, null, ink, wrap: true).Id("prototype-notice-text");
        prototypeNotice.Child = Ui.Columns("*,auto", line, action?.Margin(12, 0, 0, 0));
        prototypeNotice.Padding = new Thickness(16, 6, 12, 8);
        prototypeNotice.Background = Ui.SubtleTertiary;
        prototypeNotice.Visibility = Visibility.Visible;
        // Said once by a screen reader when it appears, without taking the keyboard.
        AutomationProperties.SetLiveSetting(prototypeNotice, Microsoft.UI.Xaml.Automation.Peers.AutomationLiveSetting.Polite);
        AutomationProperties.SetName(prototypeNotice, text);
    }

    private void RenderPrototypeBody(Prototype prototype)
    {
        var web = prototypeWeb!;
        prototypeBody.Background = Ui.SubtleSecondary;
        // The three parts stay in the page for good: the web view's panel, Code laid over it (the
        // page is hidden then and keeps running where it was), and the comments beside them.
        if (prototypeBody.Children.Count == 0)
        {
            prototypeBody.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            prototypeBody.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            prototypeBody.Children.Add(web.Element);
            prototypeBody.Children.Add(prototypeLoading);
            prototypeBody.Children.Add(prototypeCodeHost);
            prototypeBody.Children.Add(CommentsPane());
        }
        var code = prototypeMode == PrototypeMode.Code;
        web.Element.Visibility = code ? Visibility.Collapsed : Visibility.Visible;
        prototypeCodeHost.Visibility = code ? Visibility.Visible : Visibility.Collapsed;
        if (!code)
        {
            prototypeCodeHost.Child = null;
            prototypeCodeKey = null;
        }
        else
        {
            // Made again only when it would show something else, so its scroll place and selection stay.
            var shown = ShownOf(prototype);
            var key = $"{shown.Id}|{shown.Version}|{shown.Variant}|{prototypeCodeFile}|{Ui.IsDark}";
            if (key != prototypeCodeKey || prototypeCodeHost.Child is null) prototypeCodeHost.Child = PrototypeCode(prototype);
            prototypeCodeKey = key;
        }
        RenderPrototypeLoading(prototype);
        RenderComments(prototype);
    }

    /// Until the page is there (the first open also starts the web view), its place shows the
    /// card's picture under a moving bar, so a click on a card is answered at once.
    private void RenderPrototypeLoading(Prototype prototype)
    {
        var web = prototypeWeb!;
        // Only until an open's first screen is there: Reload and another version or variant swap
        // the page in a moment, and a picture between them would only flicker.
        if (web.IsLoaded) prototypeLoadedOpen = prototypeOpenSeen;
        var loading = prototypeMode == PrototypeMode.Page && !web.IsLoaded && web.Problem is null && prototypeLoadedOpen != prototypeOpenSeen;
        if (!loading)
        {
            prototypeLoading.Visibility = Visibility.Collapsed;
            prototypeLoading.Child = null;
            return;
        }
        prototypeLoading.Background = Ui.Layer;
        prototypeLoading.Visibility = Visibility.Visible;
        if (prototypeLoading.Child is not null && prototypeLoading.Tag as string == prototype.Id) return;
        prototypeLoading.Tag = prototype.Id;
        var picture = PrototypePictures.Of(shell.Launch, prototype.Id);
        if (picture is not null) picture.Stretch = Stretch.Uniform;
        var bar = new ProgressBar { IsIndeterminate = true, VerticalAlignment = VerticalAlignment.Top };
        AutomationProperties.SetName(bar, "Loading the page");
        var layers = new Grid();
        if (picture is not null) layers.Children.Add(picture);
        layers.Children.Add(bar);
        prototypeLoading.Child = layers;
    }

    /// The files of the version shown: their names on the left, the text of one on the right.
    private FrameworkElement PrototypeCode(Prototype prototype)
    {
        var shown = ShownOf(prototype);
        var files = (Model.Attempt(() => Model.Store.PrototypeVersions(prototype.Id)) ?? new List<PrototypeVersion>())
            .FirstOrDefault(version => version.Number == shown.Version && version.Variant == shown.Variant)?.Files ?? new List<PrototypeFile>();
        var current = files.FirstOrDefault(file => file.Path == prototypeCodeFile) ?? files.FirstOrDefault(file => file.Path == "index.html") ?? files.FirstOrDefault();
        var list = new StackPanel { Spacing = 2, Padding = new Thickness(8) };
        foreach (var file in files)
        {
            var row = Ui.Subtle(Ui.Columns("*,auto", Ui.Text(file.Path, 13), Ui.Caption(PrototypeSite.Size(file.Size), Ui.TextTertiary).Margin(8, 0, 0, 0)), () =>
            {
                prototypeCodeFile = file.Path;
                RedrawPrototype();
            }).Id($"prototype-file-{file.Path}", file.Path);
            if (file == current)
            {
                row.Background = Ui.SubtleSecondary;
                AutomationProperties.SetItemStatus(row, "Current");
            }
            list.Children.Add(row);
        }
        FrameworkElement text;
        if (current is null) text = Ui.Caption("This version has no files.").Center();
        else if (!PrototypeSite.IsText(current.Path)) text = Ui.Caption($"{current.Path} is not text ({PrototypeSite.Size(current.Size)}).").Center();
        else
        {
            string read;
            try
            {
                var folder = Model.Store.PrototypeFolder(prototype.Id, shown.Version, shown.Variant);
                read = PrototypeSite.FileIn(folder, current.Path) is { } path ? File.ReadAllText(path) : "";
            }
            catch (Exception error) when (error is CoreException or IOException or UnauthorizedAccessException)
            {
                read = error.Message;
            }
            text = CodeText(read, current.Path);
        }
        var names = Ui.Scroll(list).Id("prototype-files", "Files");
        var divider = new Border { Background = Ui.Divider, Width = 1 };
        var code = Ui.Columns("240,auto,*", names, divider, text);
        code.Background = Ui.Layer;
        return code.Id("prototype-code", "Files of this version");
    }

    /// A file's text in the description fields' syntax colors: read-only, it can be selected and
    /// copied, and it scrolls both ways without wrapping.
    private static FrameworkElement CodeText(string text, string path)
    {
        var language = Path.GetExtension(path).TrimStart('.').ToLowerInvariant();
        var brushes = new Dictionary<MdColor, Brush>();
        var paragraph = new Microsoft.UI.Xaml.Documents.Paragraph();
        var lines = text.Replace("\r\n", "\n").Split('\n');
        // ponytail: every line is laid out and colors stop after 2,000 lines; only the rows in view
        // (as the Spreadsheet does) if files this long are ever read here.
        for (var index = 0; index < lines.Length; index++)
        {
            // A control character is not text a run takes.
            var line = string.Create(lines[index].Length, lines[index], (span, from) =>
            {
                for (var at = 0; at < span.Length; at++) span[at] = char.IsControl(from[at]) && from[at] != '\t' ? ' ' : from[at];
            });
            if (index > 0) paragraph.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
            if (line.Length == 0) continue;
            if (index >= 2000 || line.Length > 2000)
            {
                paragraph.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = line });
                continue;
            }
            // A later color lies over an earlier one, as in the description fields.
            var colors = new MdColor?[line.Length];
            foreach (var (offset, length, color) in SyntaxHighlighter.Colors(line, language))
            {
                for (var at = Math.Max(0, offset); at < Math.Min(line.Length, offset + length); at++) colors[at] = color;
            }
            for (var start = 0; start < line.Length;)
            {
                var end = start + 1;
                while (end < line.Length && colors[end] == colors[start]) end++;
                var run = new Microsoft.UI.Xaml.Documents.Run { Text = line[start..end] };
                if (colors[start] is { } tint)
                {
                    if (!brushes.TryGetValue(tint, out var brush)) brushes[tint] = brush = MarkdownEditor.BrushOf(tint);
                    run.Foreground = brush;
                }
                paragraph.Inlines.Add(run);
                start = end;
            }
        }
        var block = new RichTextBlock
        {
            FontFamily = Ui.Mono,
            FontSize = 13,
            Foreground = Ui.TextPrimary,
            TextWrapping = TextWrapping.NoWrap,
            IsTextSelectionEnabled = true,
            Padding = new Thickness(16, 12, 16, 16),
        };
        block.Blocks.Add(paragraph);
        return new ScrollViewer
        {
            Content = block,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Auto,
            // The keyboard scrolls it: Tab stops here, then the arrows and Page Up and Down.
            IsTabStop = true,
        }.Id("prototype-code-text", path);
    }

    private static bool IsIn(DependencyObject element, DependencyObject ancestor)
    {
        for (var at = element; at is not null; at = VisualTreeHelper.GetParent(at))
        {
            if (ReferenceEquals(at, ancestor)) return true;
        }
        return false;
    }

    private static FrameworkElement? Find(DependencyObject under, string automationId)
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(under); index++)
        {
            var child = VisualTreeHelper.GetChild(under, index);
            if (child is FrameworkElement element && AutomationProperties.GetAutomationId(element) == automationId) return element;
            if (Find(child, automationId) is { } found) return found;
        }
        return null;
    }
}
