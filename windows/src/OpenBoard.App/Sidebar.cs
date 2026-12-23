using Microsoft.UI.Input;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;
using Windows.System;

namespace OpenBoard.App;

public sealed class SidebarView
{
    private readonly MainWindow shell;
    private readonly Grid root = new();
    private readonly Grid pages = new();
    private readonly Grid spaceBar = new() { Height = 80 };
    /// The sidebar's outer padding, and a row's height.
    private const double Pad = 12;
    private const double RowHeight = 36;
    private readonly SolidColorBrush primaryInk = new();
    private readonly SolidColorBrush secondaryInk = new();
    private readonly SolidColorBrush tertiaryInk = new();
    private readonly SolidColorBrush subtleFill = new();
    /// The selected row's fill and, at half of it, the fill under the pointer.
    private readonly SolidColorBrush selectedFill = new();
    private readonly SolidColorBrush hoverFill = new();
    private readonly SolidColorBrush hairline = new();
    /// The New work item button: the text color as a fill, and the ink that reads on it.
    private readonly SolidColorBrush strongFill = new();
    private readonly SolidColorBrush strongHoverFill = new();
    private readonly SolidColorBrush onStrongInk = new();
    /// The Up next card: a little lighter than the sidebar it sits on.
    private readonly SolidColorBrush cardFill = new();
    private readonly SolidColorBrush cardHoverFill = new();
    private Flyout? openFlyout;
    private string? openFlyoutKey;
    private string? lastSidebarKey;

    public SidebarPager Pager { get; }
    public FrameworkElement Element => root;
    internal Brush PrimaryInk => primaryInk;
    internal Brush SecondaryInk => secondaryInk;
    private AppModel Model => shell.Model;

    public SidebarView(MainWindow shell)
    {
        this.shell = shell;
        Pager = new SidebarPager(shell, this);
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        pages.Clip = new RectangleGeometry();
        pages.SizeChanged += (_, e) =>
        {
            ((RectangleGeometry)pages.Clip).Rect = new Windows.Foundation.Rect(0, 0, e.NewSize.Width, e.NewSize.Height);
            Pager.Width = e.NewSize.Width;
        };
        pages.Background = Ui.Solid(Microsoft.UI.Colors.Transparent);
        pages.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, e) =>
        {
            if (!e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift)) Pager.OnWheel(e, pages);
        }), true);
        root.Children.Add(pages);
        // One of the sidebar's two thin lines: above the bottom bar.
        var line = new Border { Height = 1, Background = hairline, Margin = new Thickness(Pad, 0, Pad, 0) };
        Grid.SetRow(line, 1);
        root.Children.Add(line);
        Grid.SetRow(spaceBar, 2);
        root.Children.Add(spaceBar);
        root.Id("sidebar");
    }

    public void ShowAdjacent(int step) => Pager.ShowAdjacent(step);

    public void ApplyTheme()
    {
        var dark = shell.Backdrop.SidebarIsDark();
        root.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
        primaryInk.Color = dark ? Ui.Argb(0xFF, 0xFF, 0xFF, 0xFF) : Ui.Argb(0xE4, 0, 0, 0);
        secondaryInk.Color = dark ? Ui.Argb(0xC5, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x9E, 0, 0, 0);
        tertiaryInk.Color = dark ? Ui.Argb(0x87, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x72, 0, 0, 0);
        subtleFill.Color = dark ? Ui.Argb(0x0F, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x09, 0, 0, 0);
        selectedFill.Color = dark ? Ui.Argb(0x1A, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x12, 0, 0, 0);
        hoverFill.Color = dark ? Ui.Argb(0x0D, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x09, 0, 0, 0);
        hairline.Color = dark ? Ui.Argb(0x1F, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x17, 0, 0, 0);
        strongFill.Color = dark ? Ui.Argb(0xFF, 0xF2, 0xF2, 0xF2) : Ui.Argb(0xFF, 0x1F, 0x1F, 0x1F);
        strongHoverFill.Color = dark ? Ui.Argb(0xFF, 0xDD, 0xDD, 0xDD) : Ui.Argb(0xFF, 0x36, 0x36, 0x36);
        onStrongInk.Color = dark ? Ui.Argb(0xFF, 0x1F, 0x1F, 0x1F) : Ui.Argb(0xFF, 0xFF, 0xFF, 0xFF);
        cardFill.Color = dark ? Ui.Argb(0x12, 0xFF, 0xFF, 0xFF) : Ui.Argb(0x99, 0xFF, 0xFF, 0xFF);
        cardHoverFill.Color = dark ? Ui.Argb(0x1C, 0xFF, 0xFF, 0xFF) : Ui.Argb(0xD9, 0xFF, 0xFF, 0xFF);
        shell.UpdateChromeTheme();
    }

    public void Render()
    {
        var dark = shell.Backdrop.SidebarIsDark();
        var saved = Ui.IsDark;
        ApplyTheme();
        if (openFlyoutKey is not null && openFlyoutKey == RequestedFlyoutKey()) return;
        var sig = ComputeSignature(dark);
        if (sig is not null && sig == lastSidebarKey)
        {
            SyncFlyouts();
            return;
        }
        lastSidebarKey = sig;
        Ui.IsDark = dark;
        try
        {
            Pager.RenderPages(pages);
            RenderSpaceBar();
        }
        finally
        {
            Ui.IsDark = saved;
        }
        SyncFlyouts();
    }

    internal void RenderPagesOnly()
    {
        lastSidebarKey = null;
        var dark = shell.Backdrop.SidebarIsDark();
        var saved = Ui.IsDark;
        ApplyTheme();
        Ui.IsDark = dark;
        try
        {
            Pager.RenderPages(pages);
        }
        finally
        {
            Ui.IsDark = saved;
        }
    }

    private string? ComputeSignature(bool dark)
    {
        if (Model.ProjectDraft is not null) return null;
        var currentId = Pager.TargetId ?? Pager.CurrentId(Model);
        var folded = shell.Settings.String(SettingKey.FoldedSidebarSections);
        var showPlanning = shell.Settings.Bool(SettingKey.SidebarShowsPlanning);
        var parts = new System.Text.StringBuilder(256);
        parts.Append(dark).Append('|').Append(Ui.AccentColor).Append('|').Append(Model.Destination).Append('|').Append(Model.ProjectTab)
            .Append('|').Append(currentId).Append('|').Append(Pager.AnchorId).Append('|').Append(Pager.NeighborId).Append('|').Append(Pager.Direction)
            .Append('|').Append(Model.RenamingProjectId)
            .Append('|').Append(folded).Append('|').Append(showPlanning)
            .Append('|').Append(Model.ModuleFilter).Append('|').Append(Model.LaneFilter).Append('|');
        foreach (var lf in Model.LabelFilter.OrderBy(id => id, StringComparer.Ordinal)) parts.Append(lf).Append(',');
        parts.Append('|');
        foreach (var p in Model.Projects)
        {
            parts.Append(p.Id).Append(':').Append(p.Key).Append(':').Append(p.Name).Append(':').Append(p.Icon).Append(':').Append(p.Color).Append(';');
        }
        if (currentId is not null && currentId != AppModel.DraftId)
        {
            foreach (var item in Model.PinnedItems(currentId))
            {
                var selected = item.Task is { } pinnedTask && Model.SelectedTaskId == pinnedTask.Id;
                var title = item.Task?.Title ?? item.Module?.Name ?? "";
                var kind = item.Task?.Kind.ToString() ?? "";
                parts.Append("P").Append(item.Pin.Id).Append(':').Append(title).Append(':').Append(kind).Append(selected ? '*' : '.');
            }
            foreach (var m in Model.ModulesFor(currentId)) parts.Append("M").Append(m.Id).Append(':').Append(m.Name).Append(';');
            // What the modules' progress rings count: each module's items by lane, and the lanes' names and order.
            // Only from tasks already in memory: this runs on every render, and another project's tasks are a store read.
            var loaded = currentId == Model.SelectedProject?.Id || Model.Destination.IsHome;
            foreach (var group in (loaded ? Model.TasksFor(currentId) : Array.Empty<TaskItem>()).Where(task => task.ModuleId is not null)
                .GroupBy(task => (task.ModuleId, task.LaneId, task.Status)))
            {
                parts.Append("R").Append(group.Key.ModuleId).Append(':').Append(group.Key.LaneId).Append(':')
                    .Append((int)group.Key.Status).Append('=').Append(group.Count()).Append(';');
            }
            // What the rows count: every item by lane, the overdue ones, and the open ones of each label.
            var open = new Dictionary<string, int>(StringComparer.Ordinal);
            var overdue = 0;
            foreach (var group in (loaded ? Model.TasksFor(currentId) : Array.Empty<TaskItem>()).GroupBy(task => (task.LaneId, task.Status)))
            {
                parts.Append("T").Append(group.Key.LaneId).Append('=').Append(group.Count()).Append(';');
                if (group.Key.Status == TaskStatus.Done) continue;
                foreach (var task in group)
                {
                    if (task.DueDate is { } due && Day.IsOverdue(due)) overdue++;
                    foreach (var label in task.LabelIds) open[label] = open.GetValueOrDefault(label) + 1;
                }
            }
            parts.Append("O").Append(overdue).Append(';');
            if (loaded && NextFor(currentId, Model.TasksFor(currentId)) is { } next)
            {
                parts.Append("U").Append(next.Id).Append(':').Append(next.Title).Append(':').Append(next.DueDate).Append(':')
                    .Append(next.Agent).Append(':').Append((int)next.AgentSession).Append(';');
            }
            foreach (var (label, count) in open.OrderBy(pair => pair.Key, StringComparer.Ordinal)) parts.Append("C").Append(label).Append('=').Append(count).Append(';');
            foreach (var lane in Model.Lanes) parts.Append("N").Append(lane.Id).Append(':').Append(lane.Name).Append(':').Append(lane.SortOrder).Append(';');
            foreach (var l in Model.LabelsFor(currentId)) parts.Append("L").Append(l.Id).Append(':').Append(l.Name).Append(':').Append(l.Color).Append(';');
        }
        return parts.ToString();
    }

    /// One row of the sidebar: an icon, a name, and what sits at its right end (a count, a percentage).
    /// A button, so the keyboard and a screen reader reach it. The fill under the pointer comes from
    /// resources the page sets once for all its rows, not from each row.
    private Button Row(string id, string title, bool selected, Action click, FrameworkElement icon, UIElement? trailing = null, string? says = null,
        double height = RowHeight)
    {
        icon.Margin = new Thickness(0, 0, 12, 0);
        icon.VerticalAlignment = VerticalAlignment.Center;
        var content = Ui.Columns("auto,*,auto", icon,
            Ui.Text(title, 14, selected ? FontWeights.SemiBold : FontWeights.Normal, primaryInk), trailing);
        content.Margin = new Thickness(10, 0, 10, 0);
        var row = new Button
        {
            Content = content,
            Height = height,
            CornerRadius = new CornerRadius(8),
            Background = selected ? selectedFill : Ui.Transparent,
            Margin = new Thickness(0, 1, 0, 1),
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        };
        // Under the pointer a selected row keeps its fill: the lighter one would read as deselecting it.
        if (selected) row.Resources["ButtonBackgroundPointerOver"] = selectedFill;
        row.Click += (_, _) => click();
        row.Id(id, says ?? title);
        return row;
    }

    /// A number at a row's right end, in the mono font so the digits of the rows line up.
    private TextBlock Count(string text) => new()
    {
        Text = text,
        FontSize = 12,
        FontFamily = Ui.Mono,
        Foreground = secondaryInk,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(8, 0, 0, 0),
    };

    /// Work Items' right end: the open items, and before them the overdue ones in a filled chip when there are any.
    private UIElement OpenCount(int open, int overdue)
    {
        if (overdue == 0) return Count(open.ToString());
        var chip = new Border
        {
            Background = Ui.Critical,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, 1, 5, 2),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(8, 0, 0, 0),
            Child = new TextBlock
            {
                Text = overdue.ToString(),
                FontSize = 11,
                FontFamily = Ui.Mono,
                FontWeight = FontWeights.SemiBold,
                Foreground = Ui.Solid(Ui.ContrastInk(((SolidColorBrush)Ui.Critical).Color)),
            },
        }.Id("sidebar-overdue").Tip($"{overdue} overdue");
        return Ui.Row(0, chip, Count(open.ToString()));
    }

    public static void Hover(Border row, bool selected)
    {
        row.Hand();
        row.PointerEntered += (_, _) => row.Background = selected ? Ui.SubtleTertiary : Ui.SubtleSecondary;
        row.PointerExited += (_, _) => row.Background = selected ? Ui.SubtleSecondary : Ui.Transparent;
    }


    /// What a module's row shows, for the project of the page being built (`Page` sets it): the
    /// progress ring, the ring's numbers in words, and the share that is done.
    private Func<Module, (FrameworkElement Ring, string Summary, string Percent)> moduleLook = _ => (new Grid(), "", "");

    /// A module's row: its ring, its name, and the done share at the right end. The ring's numbers
    /// are the row's tooltip, and its help text for a screen reader, which can't see the ring.
    private Button ModuleRow(string id, Module module, bool selected, Action click)
    {
        var (ring, summary, percent) = moduleLook(module);
        var row = Row(id, module.Name, selected, click, ring, percent.Length == 0 ? null : Count(percent));
        row.Tip(summary);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(row, summary);
        return row;
    }

    public FrameworkElement Page(string? id)
    {
        if (id == AppModel.DraftId) return NewProjectPage.Build(shell);
        var project = id is null ? null : Model.ProjectWithId(id);
        if (project is null)
        {
            return Ui.Unavailable("\uE8F1", "No Projects", "Projects show here one at a time.",
                Ui.Button("New Project", Model.BeginNewProject, accent: true).Id("sidebar-new-project"));
        }
        var isCurrent = Model.Destination.ProjectId == project.Id;
        var tasks = Model.TasksFor(project.Id);
        var lanes = Model.LanesFor(project.Id);
        var modules = Model.ModulesFor(project.Id);
        var labels = Model.LabelsFor(project.Id);
        var openTasks = tasks.Where(task => task.Status != TaskStatus.Done).ToList();
        var overdue = openTasks.Count(task => task.DueDate is { } due && Day.IsOverdue(due));

        var column = new StackPanel { Margin = new Thickness(Pad, 0, Pad, Pad) };
        column.Resources["ButtonBackgroundPointerOver"] = hoverFill;
        column.Resources["ButtonBackgroundPressed"] = selectedFill;
        column.Children.Add(Row("sidebar-home", "Home", Model.Destination.IsHome, () => Model.Destination = Destination.Home,
            Ui.Icon("\uE80F", 16, primaryInk)));
        foreach (var tab in ProjectTabs.All)
        {
            var (trailing, says) = tab switch
            {
                ProjectTab.WorkItems => (OpenCount(openTasks.Count, overdue),
                    $"{tab.Title()}, {openTasks.Count} open" + (overdue > 0 ? $", {overdue} overdue" : "")),
                ProjectTab.Modules => (Count(modules.Count.ToString()), $"{tab.Title()}, {modules.Count}"),
                ProjectTab.Labels => (Count(labels.Count.ToString()), $"{tab.Title()}, {labels.Count}"),
                _ => ((UIElement?)null, tab.Title()),
            };
            column.Children.Add(Row($"sidebar-tab-{AppSettings.RawValue(tab)}", tab.Title(), isCurrent && Model.ProjectTab == tab, () =>
            {
                Model.Destination = Destination.Project(project.Id);
                Model.ProjectTab = tab;
            }, Ui.Icon(tab.Glyph(), 16, primaryInk), trailing, says));
        }
        column.Children.Add(Progress(project, tasks, lanes, isCurrent));
        moduleLook = module =>
        {
            var own = tasks.Where(task => task.ModuleId == module.Id).ToList();
            var (ringParts, total) = ModuleProgress.Of(own, lanes);
            return (Parts.ProgressRing(ringParts, total, primaryInk), ModuleProgress.Summary(ringParts, total),
                total == 0 ? "" : Parts.Progress(own).Percent);
        };
        var pinned = Model.PinnedItems(project.Id);
        if (pinned.Count > 0)
        {
            column.Children.Add(Section("pinned", "Pinned", pinned.Select(item => PinnedRow(project, item)).ToList()));
        }
        if (shell.Settings.Bool(SettingKey.SidebarShowsPlanning))
        {
            if (modules.Count > 0)
            {
                column.Children.Add(Section("modules", "Modules", modules.Select(module =>
                {
                    var selected = isCurrent && Model.ProjectTab == ProjectTab.WorkItems && Model.ModuleFilter == module.Id;
                    var row = ModuleRow($"sidebar-module-{module.Name}", module, selected, () =>
                    {
                        Model.Destination = Destination.Project(project.Id);
                        Model.ShowWorkItems(module: module);
                    });
                    row.ContextFlyout = Parts.ModuleMenu(shell, module);
                    return (FrameworkElement)row;
                }).ToList(), ("New module", "sidebar-add-module", () => Model.NewModule(project))));
            }
            if (labels.Count > 0)
            {
                column.Children.Add(Section("labels", "Labels", labels.Select(label =>
                {
                    var selected = isCurrent && Model.ProjectTab == ProjectTab.WorkItems && Model.LabelFilter.Count == 1 && Model.LabelFilter.Contains(label.Id);
                    var count = openTasks.Count(task => task.LabelIds.Contains(label.Id));
                    return (FrameworkElement)Row($"sidebar-label-{label.Name}", label.Name, selected, () =>
                    {
                        Model.Destination = Destination.Project(project.Id);
                        Model.ShowWorkItems(label: label);
                    }, new Grid { Width = 16, Children = { Ui.Dot(Ui.Token(label.Color), 9).Center() } }, Count(count.ToString()), $"{label.Name}, {count}");
                }).ToList(), ("Edit labels", "sidebar-edit-labels", () => Model.ProjectBeingEdited = project)));
            }
        }
        // The header and the button stay; what is under them scrolls.
        var page = Ui.Rows("auto,auto,*,auto", Header(project), NewItemButton(), Ui.Scroll(column), UpNext(project, tasks));
        page.Background = Ui.Transparent;
        page.ContextFlyout = Parts.ProjectMenu(shell, project);
        return page;
    }

    /// Where the project stands, in place of a look at the Overview: under a thin line, its work as
    /// one bar split by status, then a row per lane with its count. A lane opens Work Items showing only that lane.
    private FrameworkElement Progress(Project project, IReadOnlyList<TaskItem> tasks, IReadOnlyList<Lane> lanes, bool isCurrent)
    {
        // Done first: the bar reads from finished work on the left to what hasn't started on the right.
        static int Rank(TaskStatus status) => status switch { TaskStatus.Done => 0, TaskStatus.Doing => 1, TaskStatus.Todo => 2, _ => 3 };
        Brush Tint(TaskStatus status) =>
            status.Color() is { } color ? Ui.Solid(Ui.Token(color)) : status == TaskStatus.Todo ? secondaryInk : tertiaryInk;
        var counts = tasks.GroupBy(task => task.LaneId).ToDictionary(group => group.Key, group => group.Count());
        var ordered = lanes.OrderBy(lane => Rank(lane.Status)).ThenByDescending(lane => lane.SortOrder).ToList();

        const double height = 6;
        var bar = new Grid { Height = height, Margin = new Thickness(10, 0, 10, 7) };
        var says = new List<string>();
        foreach (var status in new[] { TaskStatus.Done, TaskStatus.Doing, TaskStatus.Todo, TaskStatus.Backlog })
        {
            var count = ordered.Where(lane => lane.Status == status).Sum(lane => counts.GetValueOrDefault(lane.Id));
            says.Add($"{status.Title()} {count}");
            // A status with a few items among hundreds still shows.
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star), MinWidth = count > 0 ? 5 : 0 });
            var segment = new Border
            {
                CornerRadius = new CornerRadius(height / 2),
                Background = Tint(status),
                Margin = new Thickness(0, 0, 2, 0),
                Visibility = count > 0 ? Visibility.Visible : Visibility.Collapsed,
            };
            Grid.SetColumn(segment, bar.Children.Count);
            bar.Children.Add(segment);
        }
        // A project with no items: an empty track.
        if (bar.Children.All(segment => segment.Visibility == Visibility.Collapsed))
        {
            var track = new Border { CornerRadius = new CornerRadius(height / 2), Background = hairline };
            Grid.SetColumnSpan(track, 4);
            bar.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
            bar.Children.Add(track);
        }
        var summary = string.Join(" \u00B7 ", says);
        bar.Id("sidebar-progress", summary).Tip(summary);

        var block = Ui.Column(0, new Border { Height = 1, Background = hairline, Margin = new Thickness(0, 11, 0, 16) }, bar);
        foreach (var lane in ordered)
        {
            var count = counts.GetValueOrDefault(lane.Id);
            var selected = isCurrent && Model.ProjectTab == ProjectTab.WorkItems && Model.LaneFilter == lane.Id;
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 8, Height = 8, Fill = Tint(lane.Status) }.Center();
            // Lower than a page's row: a legend under the bar, one line per lane.
            block.Children.Add(Row($"sidebar-lane-{lane.Name}", lane.Name, selected, () =>
            {
                Model.Destination = Destination.Project(project.Id);
                Model.ShowWorkItems(lane: lane);
            }, new Grid { Width = 16, Children = { dot } }, Count(count.ToString()), $"{lane.Name}, {count}", height: 30));
        }
        return block;
    }

    /// The item the Up next card shows for a project: the one an agent is working on, when there
    /// is one, else the top To Do item, which is what `openboard next` gives.
    // ponytail: the core's `home` call reads every project to give this one item, once per reload;
    // a `next` call for one project if reloads get slow on a store with thousands of items.
    private TaskItem? NextFor(string projectId, IReadOnlyList<TaskItem> tasks)
    {
        if (!shell.Settings.Bool(SettingKey.SidebarShowsUpNext)) return null;
        return tasks.FirstOrDefault(task => task.AgentSession == AgentSession.Working && task.Status != TaskStatus.Done)
            ?? Model.Home.Projects.FirstOrDefault(numbers => numbers.ProjectId == projectId)?.UpNext;
    }

    /// One small card above the bottom bar for the thing to look at next: its id, title, and due
    /// date, or the agent working on it. A click opens the item.
    private FrameworkElement? UpNext(Project project, IReadOnlyList<TaskItem> tasks)
    {
        if (NextFor(project.Id, tasks) is not { } task) return null;
        var working = task.AgentSession == AgentSession.Working;
        var id = $"{project.Key}-{task.Number}";
        var caption = new TextBlock
        {
            Text = working ? "WORKING NOW" : "UP NEXT",
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 80,
            Foreground = tertiaryInk,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var overdue = task.DueDate is { } day && Day.IsOverdue(day);
        FrameworkElement? detail = working
            ? AgentMarks.Named(Model, task.Agent, 14, "sidebar-up-next-agent")
            : task.DueDate is { } due ? Ui.Text((overdue ? "Overdue \u00B7 " : "Due ") + Day.Label(due), 12, null, overdue ? Ui.Critical : secondaryInk) : null;
        var content = Ui.Column(4,
            Ui.Columns("*,auto", caption, Ui.Icon("\uE8A7", 12, secondaryInk)),
            Ui.Text(task.Title, 14, FontWeights.SemiBold, primaryInk),
            Ui.Columns("auto,*", Count(id).Margin(0, 0, 10, 0), detail));
        var says = $"{(working ? "Working now" : "Up next")}: {id} {task.Title}"
            + (working ? $", {Model.ActorTitle(task.Agent)}" : task.DueDate is { } date ? $", due {Day.Label(date)}" : "");
        var card = new Button
        {
            Content = content,
            Background = cardFill,
            BorderBrush = hairline,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(12, 10, 12, 11),
            Margin = new Thickness(Pad, 8, Pad, Pad),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }.Id("sidebar-up-next", says).Tip($"Open {id}");
        card.Resources["ButtonBackgroundPointerOver"] = cardHoverFill;
        card.Resources["ButtonBackgroundPressed"] = cardHoverFill;
        card.Resources["ButtonBorderBrushPointerOver"] = hairline;
        card.Resources["ButtonBorderBrushPressed"] = hairline;
        card.Click += (_, _) => Model.Open(task);
        return card;
    }

    /// The project's icon and name; the name opens the list of all projects. At the right end,
    /// Search and Hide sidebar, and the project's menu while the pointer or the keyboard is on the header.
    private FrameworkElement Header(Project project)
    {
        var icon = new Button
        {
            Content = Parts.ProjectIcon(project, 18, foreground: primaryInk),
            Width = 32,
            Height = 32,
            Padding = new Thickness(0),
            Background = Ui.Transparent,
            BorderBrush = Ui.Transparent,
            CornerRadius = new CornerRadius(8),
        }.Tip("Change icon").Id("sidebar-project-icon");
        icon.Click += (_, _) => Model.ChangeIcon(project);
        iconAnchors[project.Id] = icon;

        FrameworkElement name;
        if (Model.RenamingProjectId == project.Id)
        {
            var box = new TextBox { Text = project.Name, FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center }.Id("sidebar-rename-project");
            var done = false;
            void Commit()
            {
                if (done) return;
                done = true;
                var text = box.Text.Trim();
                if (text.Length > 0 && text != project.Name) Model.RenameProject(project, text);
                else Model.RenamingProjectId = null;
            }
            box.KeyDown += (_, e) =>
            {
                if (e.Key == VirtualKey.Enter) { Commit(); e.Handled = true; }
                if (e.Key == VirtualKey.Escape) { done = true; Model.RenamingProjectId = null; e.Handled = true; }
            };
            box.LostFocus += (_, _) => Commit();
            box.Loaded += (_, _) =>
            {
                box.Focus(FocusState.Programmatic);
                box.SelectAll();
            };
            name = box;
        }
        else
        {
            var shown = project.Name.Length == 0 ? "Untitled" : project.Name;
            var switcher = new Button
            {
                Content = Ui.Columns("*,auto",
                    Ui.Text(shown, 15, FontWeights.SemiBold, primaryInk).Id("sidebar-project-name"),
                    Ui.Icon("\uE70D", 9, tertiaryInk).Margin(6, 1, 0, 0)),
                Height = 32,
                Padding = new Thickness(6, 0, 6, 0),
                Background = Ui.Transparent,
                BorderBrush = Ui.Transparent,
                CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
            }.Id("sidebar-project-switch", $"{shown}, all projects").Tip("All projects (Ctrl+P)");
            switcher.Click += (_, _) => Model.ShowProjectList();
            name = switcher;
        }
        listAnchors[project.Id] = name;
        var more = Quiet("\uE712", "Project menu", () => { }, "sidebar-project-menu");
        more.Flyout = Parts.ProjectMenu(shell, project);
        var header = Ui.Columns("auto,*,auto,auto,auto", icon, name.Margin(2, 0, 0, 0), more,
            Quiet("\uE721", "Search (Ctrl+K)", () => Model.IsSearching = true, "sidebar-search"),
            Quiet("\uE89F", "Hide sidebar (Ctrl+S)", Model.ToggleSidebar, "sidebar-hide"));
        header.Margin = new Thickness(Pad, 6, 8, 8);
        header.Background = Ui.Transparent;
        header.ContextFlyout = Parts.ProjectMenu(shell, project);
        TaskChips.RevealOnHover(header, new[] { more });
        headerAnchors[project.Id] = header;
        return header;
    }

    /// A small icon button in the secondary text color, for the header and the section titles.
    private Button Quiet(string glyph, string tip, Action click, string id)
    {
        var button = Ui.IconButton(glyph, tip, click, 14).Id(id);
        button.Padding = new Thickness(7, 6, 7, 6);
        button.CornerRadius = new CornerRadius(8);
        button.Foreground = secondaryInk;
        button.VerticalAlignment = VerticalAlignment.Center;
        return button;
    }

    /// The sidebar's one strong element: New work item, filled with the text color, its shortcut written on it.
    private Button NewItemButton()
    {
        var button = new Button
        {
            Content = Ui.Columns("auto,*,auto",
                Ui.Icon("\uE710", 12, onStrongInk).Margin(0, 0, 10, 0),
                Ui.Text("New work item", 14, FontWeights.SemiBold, onStrongInk),
                new TextBlock
                {
                    Text = "Ctrl N", FontSize = 12, FontFamily = Ui.Mono, Foreground = onStrongInk, Opacity = 0.7,
                    VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0),
                }),
            Height = RowHeight,
            CornerRadius = new CornerRadius(8),
            Background = strongFill,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(12, 0, 12, 0),
            Margin = new Thickness(Pad, 0, Pad, 12),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }.Id("sidebar-new-item", "New work item").Tip("New work item (Ctrl+N)");
        button.Resources["ButtonBackgroundPointerOver"] = strongHoverFill;
        button.Resources["ButtonBackgroundPressed"] = strongHoverFill;
        button.Click += (_, _) => Model.BeginNewTask();
        return button;
    }

    public void RegisterDraftAnchors(FrameworkElement icon, FrameworkElement form)
    {
        iconAnchors[AppModel.DraftId] = icon;
        headerAnchors[AppModel.DraftId] = form;
    }

    private readonly Dictionary<string, FrameworkElement> iconAnchors = new();
    private readonly Dictionary<string, FrameworkElement> headerAnchors = new();
    /// Where the list of all projects opens from: each page's project name.
    private readonly Dictionary<string, FrameworkElement> listAnchors = new();

    private FrameworkElement PinnedRow(Project project, PinnedItem item)
    {
        FrameworkElement row;
        if (item.Task is { } task)
        {
            var selected = Model.SelectedTaskId == task.Id;
            row = Row($"sidebar-pin-{Model.Identifier(task)}", task.Title, selected, () => Model.Open(task), Parts.KindIcon(task.Kind, 14).Width(16));
            row.ContextFlyout = Ui.Menu(
                Ui.Item("Open", () => Model.Open(task), ""),
                Ui.Item("Unpin from Sidebar", () => Model.Unpin(PinKind.Task, task.Id), ""),
                Ui.Separator(),
                Ui.Item("Move Up", () => Model.MovePin(item.Pin.Id, Index(project, item) - 1), ""),
                Ui.Item("Move Down", () => Model.MovePin(item.Pin.Id, Index(project, item) + 1), ""));
        }
        else
        {
            var module = item.Module!;
            row = ModuleRow($"sidebar-pin-module-{module.Name}", module, false, () =>
            {
                Model.Destination = Destination.Project(project.Id);
                Model.ShowWorkItems(module: module);
            });
            row.ContextFlyout = Ui.Menu(
                Ui.Item("View in Work Items", () =>
                {
                    Model.Destination = Destination.Project(project.Id);
                    Model.ShowWorkItems(module: module);
                }, ""),
                Ui.Item("Unpin from Sidebar", () => Model.Unpin(PinKind.Module, module.Id), ""),
                Ui.Separator(),
                Ui.Item("Move Up", () => Model.MovePin(item.Pin.Id, Index(project, item) - 1), ""),
                Ui.Item("Move Down", () => Model.MovePin(item.Pin.Id, Index(project, item) + 1), ""));
        }
        row.CanDrag = true;
        row.AllowDrop = true;
        row.DragStarting += (_, e) =>
        {
            e.Data.SetText("pin:" + item.Pin.Id);
            e.Data.RequestedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        };
        row.DragOver += (_, e) => e.AcceptedOperation = Windows.ApplicationModel.DataTransfer.DataPackageOperation.Move;
        row.Drop += async (_, e) =>
        {
            var text = await e.DataView.GetTextAsync();
            if (text.StartsWith("pin:", StringComparison.Ordinal)) Model.MovePin(text[4..], Index(project, item));
        };
        return row;
    }

    private int Index(Project project, PinnedItem item) =>
        Model.PinsFor(project.Id).ToList().FindIndex(pin => pin.Id == item.Pin.Id);

    /// A folding group of rows: its title in small spaced capitals with a chevron, an action that
    /// shows while the pointer or the keyboard is on the title, and the rows hanging from a thin line.
    private FrameworkElement Section(string key, string title, List<FrameworkElement> rows, (string Tip, string Id, Action Run)? add = null)
    {
        var folded = shell.Settings.String(SettingKey.FoldedSidebarSections).Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var isFolded = folded.Contains(key);
        var chevron = Ui.Icon("\uE70D", 8, tertiaryInk);
        chevron.RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.5);
        chevron.RenderTransform = new RotateTransform { Angle = isFolded ? -90 : 0 };
        var caption = new TextBlock
        {
            Text = title.ToUpperInvariant(),
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            CharacterSpacing = 80,
            Foreground = tertiaryInk,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var fold = new Button
        {
            Content = Ui.Row(6, caption, chevron),
            Height = 28,
            Padding = new Thickness(10, 0, 10, 0),
            CornerRadius = new CornerRadius(8),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
        }.Id($"sidebar-section-{key}", $"{title}, {(isFolded ? "collapsed" : "expanded")}");
        fold.Click += (_, _) =>
        {
            if (!folded.Remove(key)) folded.Add(key);
            shell.Settings.Set(SettingKey.FoldedSidebarSections, string.Join(",", folded));
        };
        Button? action = null;
        if (add is { } does)
        {
            action = Quiet("\uE710", does.Tip, does.Run, does.Id);
            ((FontIcon)action.Content).FontSize = 11;
        }
        var header = Ui.Columns("*,auto", fold, action);
        header.Margin = new Thickness(0, 19, 0, 1);
        header.Background = Ui.Transparent;
        if (action is not null) TaskChips.RevealOnHover(header, new[] { action });
        var column = Ui.Column(0, header);
        if (isFolded) return column;
        var list = new StackPanel();
        foreach (var row in rows) list.Children.Add(row);
        // The line the rows hang from sits under the icons of the pages above.
        column.Children.Add(new Border
        {
            Child = list,
            BorderBrush = hairline,
            BorderThickness = new Thickness(1, 0, 0, 0),
            Margin = new Thickness(17, 0, 0, 0),
            Padding = new Thickness(6, 0, 0, 0),
        });
        return column;
    }


    private void RenderSpaceBar()
    {
        spaceBar.Children.Clear();
        spaceBar.ColumnDefinitions.Clear();
        spaceBar.Padding = new Thickness(4, 2, 4, 6);
        spaceBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        spaceBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        spaceBar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var settings = Ui.IconButton("\uE713", "Settings (Ctrl+,)", () => shell.OpenSettings(), 15).Id("spacebar-settings");
        settings.Foreground = secondaryInk;
        settings.Margin = new Thickness(6, 0, 0, 0);
        settings.VerticalAlignment = VerticalAlignment.Center;
        spaceBar.Children.Add(settings);

        var tabs = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
        var current = Pager.TargetId ?? Pager.CurrentId(Model);
        Button? selectedTab = null;
        foreach (var project in Model.Projects)
        {
            var isCurrent = project.Id == current;
            var indicator = new Border
            {
                Height = 2,
                Width = 20,
                CornerRadius = new CornerRadius(1),
                Background = isCurrent ? primaryInk : Ui.Transparent,
            };
            var button = new Button
            {
                Content = Ui.Column(3,
                    Parts.ProjectIcon(project, 18, foreground: isCurrent ? primaryInk : secondaryInk),
                    Ui.Text(project.Key, 10, isCurrent ? FontWeights.SemiBold : FontWeights.Normal,
                        isCurrent ? primaryInk : secondaryInk).Center(),
                    indicator),
                MinWidth = 48,
                Height = 56,
                Padding = new Thickness(5, 4, 5, 2),
                Background = isCurrent ? subtleFill : Ui.Transparent,
                BorderBrush = Ui.Transparent,
                CornerRadius = new CornerRadius(8),
            }.Tip(project.Name).Id($"spacebar-project-{project.Key}", project.Name);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetItemStatus(button, isCurrent ? "Selected project" : "");
            if (isCurrent) selectedTab = button;
            var id = project.Id;
            button.Click += (_, _) => Pager.Show(id, Model);
            button.ContextFlyout = Parts.ProjectMenu(shell, project);
            tabs.Children.Add(button);
        }
        var scroller = new ScrollViewer
        {
            Content = tabs,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollMode = ScrollMode.Enabled,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            HorizontalAlignment = HorizontalAlignment.Stretch,
        }.Id("spacebar-project-tabs", "Project tabs");
        Grid.SetColumn(scroller, 1);
        spaceBar.Children.Add(scroller);
        var add = Ui.IconButton("", "New project (Ctrl+Shift+N)", Model.BeginNewProject, 15).Id("spacebar-new-project");
        add.Foreground = secondaryInk;
        add.Margin = new Thickness(0, 0, 6, 0);
        add.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(add, 2);
        spaceBar.Children.Add(add);
        scroller.Loaded += (_, _) => selectedTab?.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = false });
    }


    private string? RequestedFlyoutKey()
    {
        if (Model.ThemeEditorProjectId is { } themeId) return "theme:" + themeId;
        if (Model.IconEditorProjectId is { } iconId) return "icon:" + iconId;
        return Model.IsShowingProjectList ? "list" : null;
    }

    private void SyncFlyouts()
    {
        var key = RequestedFlyoutKey();
        Func<(FrameworkElement Anchor, UIElement Content, FlyoutPlacementMode Placement)?>? build = null;
        if (Model.ThemeEditorProjectId is { } themeId)
        {
            build = () => headerAnchors.TryGetValue(themeId, out var anchor) && Model.ProjectWithId(themeId) is { } project
                ? (anchor, ThemeEditor.Build(shell, project), FlyoutPlacementMode.RightEdgeAlignedTop)
                : null;
        }
        else if (Model.IconEditorProjectId is { } iconId)
        {
            build = () => iconAnchors.TryGetValue(iconId, out var anchor) && Model.ProjectWithId(iconId) is { } project
                ? (anchor, IconPicker.Build(shell, project, icon => ApplyIcon(project.Id, icon)), FlyoutPlacementMode.RightEdgeAlignedTop)
                : null;
        }
        else if (Model.IsShowingProjectList)
        {
            // Under the project's name; from the sidebar itself on a page without one (New Project, no projects).
            var shown = Pager.TargetId ?? Pager.CurrentId(Model);
            var anchor = shown is not null && listAnchors.TryGetValue(shown, out var name) && name.IsLoaded ? name : root;
            build = () => (anchor, ProjectList.Build(shell), ReferenceEquals(anchor, root) ? FlyoutPlacementMode.RightEdgeAlignedTop : FlyoutPlacementMode.BottomEdgeAlignedLeft);
        }
        if (key == openFlyoutKey) return;
        if (openFlyout is not null)
        {
            var closing = openFlyout;
            var closingKey = openFlyoutKey;
            openFlyout = null;
            openFlyoutKey = null;
            closing.Hide();
            if (closingKey?.StartsWith("theme:", StringComparison.Ordinal) == true)
                Model.SaveTheme(closingKey["theme:".Length..]);
        }
        if (key is null || build is null) return;
        var parts = build();
        if (parts is null) return;
        var (anchorElement, content, placement) = parts.Value;
        if (!anchorElement.IsLoaded)
        {
            anchorElement.Loaded += Retry;
            void Retry(object sender, RoutedEventArgs e)
            {
                anchorElement.Loaded -= Retry;
                SyncFlyouts();
            }
            return;
        }
        var flyout = new Flyout
        {
            Content = content, Placement = placement, ShowMode = FlyoutShowMode.Standard,
            ShouldConstrainToRootBounds = false,
        };
        Cursors.Watch(content);
        flyout.FlyoutPresenterStyle = FlyoutStyle();
        var flyoutKey = key;
        flyout.Closed += (_, _) =>
        {
            if (openFlyoutKey != flyoutKey) return;
            openFlyout = null;
            openFlyoutKey = null;
            Closed(flyoutKey);
        };
        openFlyout = flyout;
        openFlyoutKey = key;
        flyout.ShowAt(anchorElement);
    }

    private static Style FlyoutStyle()
    {
        var style = new Style(typeof(FlyoutPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MaxWidthProperty, 640.0));
        style.Setters.Add(new Setter(FrameworkElement.MaxHeightProperty, 720.0));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(8)));
        return style;
    }

    private void Closed(string key)
    {
        if (key.StartsWith("theme:", StringComparison.Ordinal))
        {
            var id = key["theme:".Length..];
            if (Model.ThemeEditorProjectId == id)
            {
                Model.SaveTheme(id);
                Model.ThemeEditorProjectId = null;
            }
        }
        else if (key.StartsWith("icon:", StringComparison.Ordinal))
        {
            if (Model.IconEditorProjectId == key["icon:".Length..]) Model.IconEditorProjectId = null;
        }
        else if (key == "list")
        {
            Model.IsShowingProjectList = false;
        }
    }

    private void ApplyIcon(string projectId, string icon)
    {
        if (projectId == AppModel.DraftId)
        {
            Model.EditDraft(draft => draft with { Icon = icon });
            return;
        }
        if (Model.ProjectWithId(projectId) is { } project) Model.UpdateProject(project with { Icon = icon });
    }
}

public sealed class SidebarPager : IPager
{
    private readonly MainWindow shell;
    private readonly SidebarView sidebar;
    private readonly TranslateTransform currentShift = new();
    private readonly TranslateTransform neighborShift = new();
    private string? anchorId;
    private string? neighborId;
    private double side = 1;
    private double offset;
    private string? pendingTarget;
    private bool landed;
    private readonly SpringAnimation slide = new();
    private bool committingSlide;
    private long lastShiftWheel;
    private int shiftDelta;
    private bool shiftCommitted;
    private double velocity;
    private long lastWheel;
    private DispatcherTimer? release;

    public double Width { get; set; } = 250;
    public int Direction => Math.Sign(side);
    public string? TargetId => pendingTarget;
    internal string? AnchorId => anchorId;
    internal string? NeighborId => neighborId;

    public SidebarPager(MainWindow shell, SidebarView sidebar)
    {
        this.shell = shell;
        this.sidebar = sidebar;
    }

    public string? CurrentId(AppModel model) => anchorId ?? (model.ProjectDraft is not null ? AppModel.DraftId : model.SpaceId);

    public void Hold(string? id) => anchorId = id;

    private static List<string> Ids(AppModel model, bool includeNewProject = false)
    {
        var ids = model.Projects.Select(project => project.Id).ToList();
        if (includeNewProject || model.ProjectDraft is not null) ids.Add(AppModel.DraftId);
        return ids;
    }

    public void Show(string id, AppModel model)
    {
        release?.Stop();
        FinishPending(model);
        var current = CurrentId(model);
        if (current is null || current == id)
        {
            model.LandPager(id);
            shell.Invalidate();
            return;
        }
        var ids = model.Projects.Select(project => project.Id).Append(AppModel.DraftId).ToList();
        var forward = ids.IndexOf(id) > ids.IndexOf(current);
        anchorId = current;
        neighborId = id;
        side = forward ? 1 : -1;
        offset = 0;
        pendingTarget = id;
        landed = true;
        model.LandPager(id);
        Animate(-side * Width, SpringParameters.Snappy);
        shell.Invalidate();
    }

    public void ShowAdjacent(int step)
    {
        var model = shell.Model;
        var ids = Ids(model);
        var current = pendingTarget ?? CurrentId(model);
        var index = current is null ? -1 : ids.IndexOf(current);
        if (index < 0 || index + step < 0 || index + step >= ids.Count) return;
        Show(ids[index + step], model);
    }

    public void FinishPending(AppModel model)
    {
        if (!slide.IsRunning && pendingTarget is null && anchorId is null) return;
        var target = pendingTarget;
        slide.Stop();
        if (target is not null && !landed) model.LandPager(target);
        Reset();
    }

    private void Reset()
    {
        anchorId = null;
        neighborId = null;
        pendingTarget = null;
        offset = 0;
        committingSlide = false;
        currentShift.X = 0;
        neighborShift.X = 0;
        shell.Backdrop.Blend = (null, 0);
    }

    public void RenderPages(Grid pages)
    {
        var model = shell.Model;
        var current = sidebar.Page(CurrentId(model));
        if (neighborId is null && pages.Children.Count == 1 && ReferenceEquals(pages.Children[0], current))
        {
            Apply();
            return;
        }
        pages.Children.Clear();
        current.RenderTransform = currentShift;
        pages.Children.Add(current);
        if (neighborId is not null)
        {
            var neighbor = sidebar.Page(neighborId);
            neighbor.RenderTransform = neighborShift;
            pages.Children.Add(neighbor);
        }
        Apply();
    }

    private void Apply()
    {
        currentShift.X = offset;
        neighborShift.X = offset + side * Width;
        var progress = Width > 0 ? Math.Min(1, Math.Abs(offset) / Width) : 0;
        var neighbor = neighborId is null ? null : shell.Model.ProjectWithId(neighborId);
        shell.Backdrop.Blend = (neighbor, neighborId is null ? 0 : progress);
        shell.Backdrop.Render();
        sidebar.ApplyTheme();
    }


    private void Animate(double target, SpringParameters spring, double? initialVelocity = null)
    {
        committingSlide = target != 0;
        slide.Snap(offset);
        slide.AnimateTo(target, spring, value =>
        {
            offset = value;
            Apply();
            if (!landed && pendingTarget is { } next && Width > 0 && Math.Abs(offset) >= Width * 0.85)
            {
                landed = true;
                shell.Model.LandPager(next);
            }
        }, () =>
        {
            var wasLanded = landed;
            Reset();
            if (wasLanded) sidebar.RenderPagesOnly();
            else shell.Invalidate();
        }, initialVelocity);
    }


    public void OnWheel(PointerRoutedEventArgs e, UIElement over)
    {
        var point = e.GetCurrentPoint(over);
        var shifted = e.KeyModifiers.HasFlag(VirtualKeyModifiers.Shift) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.LeftShift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down) ||
            InputKeyboardSource.GetKeyStateForCurrentThread(VirtualKey.RightShift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        var horizontal = point.Properties.IsHorizontalMouseWheel;
        if ((!shifted && !horizontal) || !shell.Settings.Bool(SettingKey.SwipeBetweenProjects)) return;
        var delta = horizontal ? point.Properties.MouseWheelDelta : -point.Properties.MouseWheelDelta;
        if (delta == 0) return;
        e.Handled = true;
        var now = Environment.TickCount64;
        if (shifted || !Motion.Enabled)
        {
            if (now - lastShiftWheel >= 140) EndShiftScroll();
            lastShiftWheel = now;
            if (shiftCommitted) return;
            shiftDelta += delta;
            if (Math.Abs(shiftDelta) < 24) return;
            CommitShiftScroll(Math.Sign(shiftDelta));
            return;
        }

        var model = shell.Model;
        if (slide.IsRunning && committingSlide) return;
        var nextOffset = offset - delta * 0.65;
        var step = nextOffset <= 0 ? 1 : -1;
        if (anchorId is null || side != step)
        {
            var ids = Ids(model, includeNewProject: true);
            var current = CurrentId(model);
            var index = current is null ? -1 : ids.IndexOf(current);
            if (index < 0) return;
            var next = index + step;
            anchorId = current;
            side = step;
            neighborId = next >= 0 && next < ids.Count ? ids[next] : null;
            shell.Invalidate();
        }
        slide.Stop();
        var elapsed = Math.Clamp(now - lastWheel, 12, 120);
        lastWheel = now;
        var move = -delta * 0.65;
        velocity = move / elapsed;
        var limit = neighborId is null ? Width * 0.12 : Width;
        offset = Math.Clamp(offset + (neighborId is null ? move * 0.4 : move), -limit, limit);
        if (neighborId is not null && Math.Sign(offset) == Math.Sign(side)) offset = 0;
        Apply();
        release ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(115) };
        release.Stop();
        release.Tick -= OnRelease;
        release.Tick += OnRelease;
        release.Start();
    }

    internal void EndShiftScroll()
    {
        shiftDelta = 0;
        shiftCommitted = false;
    }

    internal void CommitShiftScroll(int direction)
    {
        if (shiftCommitted) return;
        shiftCommitted = true;
        ShowAdjacent(direction);
    }

    private void OnRelease(object? sender, object e)
    {
        release?.Stop();
        var fraction = Width > 0 ? Math.Abs(offset) / Width : 0;
        var flick = Math.Abs(velocity) > 4 && Math.Sign(-velocity) == Math.Sign(side);
        var releaseVelocity = Math.Clamp(velocity * 1000, -3000, 3000);
        if (neighborId is not null && (fraction > 0.3 || flick))
        {
            pendingTarget = neighborId;
            landed = false;
            Animate(-side * Width, SpringParameters.Snappy, releaseVelocity);
        }
        else
        {
            pendingTarget = null;
            Animate(0, SpringParameters.Snappy, releaseVelocity);
        }
    }
}
