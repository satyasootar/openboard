using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using OpenBoard.Core;

namespace OpenBoard.App;

/// <summary>
/// Home: where everything stands across all projects. It draws what the core's one `home` call
/// returns (`Model.Home`) and decides nothing itself: numbers, Deadlines, In progress, Recent work
/// items, Recently done, Projects, Up next. From <see cref="Ui.WidePage"/> the lists sit in three
/// columns; narrower, down to the smallest window, every card is one column wide, so a row always
/// has room for its title.
/// </summary>
public sealed class HomeView
{
    /// How many rows a list shows before "Show all".
    private const int Shown = 8;

    private readonly MainWindow shell;
    private readonly ScrollViewer scroll = new() { HorizontalScrollMode = ScrollMode.Disabled };
    private readonly ContentControl host = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
    /// The lists that show all their rows.
    private readonly HashSet<string> expanded = new();

    public FrameworkElement Element => host;
    private AppModel Model => shell.Model;

    public HomeView(MainWindow shell)
    {
        this.shell = shell;
        host.Id("home");
    }

    public void Render()
    {
        if (Model.Projects.Count == 0)
        {
            host.Content = Ui.Unavailable("\uE8F1", "No Projects Yet", "Create a project to start planning, or import data with File › Import.",
                Ui.Button("New Project", Model.BeginNewProject, accent: true).Id("home-new-project"));
            return;
        }
        var home = Model.Home;
        var now = Day.Now();

        var deadlines = ListCard("home-deadlines", "\uE787", "Deadlines", home.Deadlines.Count, "Nothing due in the next 30 days.", DeadlineRows(home.Deadlines));
        var inProgress = ListCard("home-in-progress", TaskStatus.Doing.Glyph(), "In progress", home.InProgress.Count, "Nothing in progress.",
            limit => home.InProgress.Take(limit).Select(InProgressRow));
        var recent = ListCard("home-recent", "\uE81C", "Recent work items", home.Recent.Count, "No work items yet.",
            limit => home.Recent.Take(limit).Select(RecentRow));
        var done = ListCard("home-done", TaskStatus.Done.Glyph(), "Recently done", home.Done.Count, "Nothing finished yet.",
            limit => home.Done.Take(limit).Select(DoneRow));
        var next = home.Projects.Where(project => project.UpNext is not null).Select(project => project.UpNext!).ToList();
        var upNext = ListCard("home-up-next", "\uE768", "Up next", next.Count, "Nothing in To Do.",
            limit => next.Take(limit).Select(NextRow));
        var numbers = home.Projects.ToDictionary(project => project.ProjectId, StringComparer.Ordinal);
        var tiles = Model.Projects.Select(project => ProjectTile(project, numbers.GetValueOrDefault(project.Id) ?? new HomeProject())).ToList();
        // 96: the page's padding and the card's, left and right.
        var projects = Ui.Card(Ui.Column(12, CardTitle("\uE8F1", "Projects", tiles.Count), Parts.CardGrid(tiles, 240, scroll.ActualWidth - 96)), 16).Id("home-projects", "Projects");

        var header = Ui.Columns("*,auto",
            Ui.Column(4,
                Ui.Title(Day.Greeting(now)).Id("home-greeting"),
                Ui.Text(now.ToString("D", CultureInfo.CurrentCulture), 14, null, Ui.TextSecondary)),
            Ui.Row(8,
                Ui.Button("New work item", () => Model.BeginNewTask(), accent: true).Id("home-new-task"),
                Ui.Button("New project", Model.BeginNewProject).Id("home-new-project")).Align(HorizontalAlignment.Right, VerticalAlignment.Top));

        var counts = new Grid { ColumnSpacing = 8 };
        (string Id, int Value, string Caption, Brush? Brush, FrameworkElement Target)[] shownCounts =
        {
            ("home-count-open", home.Counts.Open, "Open", null, projects),
            ("home-count-in-progress", home.Counts.InProgress, "In progress", null, inProgress),
            ("home-count-due-week", home.Counts.DueThisWeek, "Due this week", null, deadlines),
            ("home-count-overdue", home.Counts.Overdue, "Overdue", home.Counts.Overdue > 0 ? Ui.Critical : null, deadlines),
            ("home-count-done-week", home.Counts.DoneThisWeek, "Done this week", null, done),
        };
        foreach (var count in shownCounts)
        {
            counts.ColumnDefinitions.Add(new ColumnDefinition());
            var tile = Number(count.Id, count.Value, count.Caption, count.Brush, count.Target);
            Grid.SetColumn(tile, counts.Children.Count);
            counts.Children.Add(tile);
        }

        // Three stacks side by side on a wide page, with Projects across the page under them;
        // narrower, the first stack holds every card in reading order.
        var lists = new Grid { ColumnSpacing = 16 };
        var stacks = new[] { Ui.Column(16), Ui.Column(16), Ui.Column(16) };
        for (var index = 0; index < stacks.Length; index++)
        {
            lists.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(stacks[index], index);
            lists.Children.Add(stacks[index]);
        }
        var across = new Border();
        bool? arranged = null;
        void Arrange(double page)
        {
            var wide = page >= Ui.WidePage;
            if (wide == arranged) return;
            arranged = wide;
            foreach (var stack in stacks) stack.Children.Clear();
            across.Child = null;
            FrameworkElement[][] placed = wide
                ? new[] { new FrameworkElement[] { deadlines, upNext }, new FrameworkElement[] { inProgress, done }, new FrameworkElement[] { recent } }
                : new[] { new FrameworkElement[] { deadlines, inProgress, recent, done, projects, upNext }, Array.Empty<FrameworkElement>(), Array.Empty<FrameworkElement>() };
            for (var index = 0; index < stacks.Length; index++)
            {
                foreach (var card in placed[index]) stacks[index].Children.Add(card);
                stacks[index].Visibility = placed[index].Length > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            Grid.SetColumnSpan(stacks[0], wide ? 1 : 3);
            if (wide) across.Child = projects;
        }
        // 64: the page's padding, left and right, which the lists' own width leaves out.
        Arrange(scroll.ActualWidth);
        lists.SizeChanged += (_, args) => Arrange(args.NewSize.Width + 64);

        var column = Ui.Column(16, header, counts, lists, across);
        column.Padding = new Thickness(32, 28, 32, 32);
        var offset = scroll.VerticalOffset;
        scroll.Content = column;
        host.Content = scroll;
        if (offset > 0) scroll.ChangeView(null, offset, null, true);
    }

    private static FrameworkElement CardTitle(string glyph, string title, int? count = null) =>
        Ui.Row(8, Ui.Icon(glyph, 14, Ui.TextSecondary), Ui.BodyStrong(title),
            count is { } value ? Ui.Caption(value.ToString(CultureInfo.InvariantCulture), Ui.TextTertiary) : null);

    /// One number of the row across all projects; a click brings its list into view.
    private static Button Number(string id, int value, string caption, Brush? brush, FrameworkElement target)
    {
        var button = new Button
        {
            Content = Ui.Column(2,
                Ui.Text(value.ToString(CultureInfo.CurrentCulture), 24, FontWeights.SemiBold, brush),
                Ui.Text(caption, 12, null, Ui.TextSecondary, wrap: true)),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(12, 10, 12, 10),
        }.Id(id, $"{caption}: {value}");
        button.Click += (_, _) => target.StartBringIntoView();
        return button;
    }

    /// A card with a list: its first rows, "Show all" when there are more, and one line when there
    /// are none, so the card stays and the page doesn't jump.
    private Border ListCard(string id, string glyph, string title, int count, string empty, Func<int, IEnumerable<FrameworkElement>> rows)
    {
        var column = Ui.Column(2, CardTitle(glyph, title, count).Margin(0, 0, 0, 8));
        if (count == 0) column.Children.Add(Ui.Text(empty, 13, null, Ui.TextTertiary).Margin(0, 4, 0, 4));
        var all = expanded.Contains(id);
        foreach (var row in rows(all ? count : Shown)) column.Children.Add(row);
        if (count > Shown)
        {
            column.Children.Add(Ui.Button(all ? "Show fewer" : $"Show all {count}", () =>
            {
                if (!expanded.Remove(id)) expanded.Add(id);
                shell.Invalidate();
            }).Id($"{id}-all").Margin(0, 8, 0, 0));
        }
        // A card is a plain border: only one with a name is there for UI automation.
        return Ui.Card(column, 16).Id(id, title);
    }

    /// Deadlines by date, with a heading where the group changes: Overdue, Today, Tomorrow, …
    private Func<int, IEnumerable<FrameworkElement>> DeadlineRows(List<HomeDeadline> deadlines) => limit =>
    {
        var rows = new List<FrameworkElement>();
        DeadlineGroup? group = null;
        foreach (var deadline in deadlines.Take(limit))
        {
            if (deadline.Group != group)
            {
                group = deadline.Group;
                var overdue = group == DeadlineGroup.Overdue;
                rows.Add(Ui.Text(GroupTitle(deadline.Group), 12, FontWeights.SemiBold, overdue ? Ui.Critical : Ui.TextSecondary)
                    .Margin(8, rows.Count == 0 ? 0 : 10, 0, 2));
            }
            var task = deadline.Task;
            rows.Add(Row("home-task", task, null, Ui.Row(8,
                task.Priority is Priority.Urgent or Priority.High ? Parts.PriorityIcon(task.Priority) : null,
                Parts.DueChip(task.DueDate ?? "", isDone: false))));
        }
        return rows;
    };

    private static string GroupTitle(DeadlineGroup group) => group switch
    {
        DeadlineGroup.Overdue => "Overdue",
        DeadlineGroup.Today => "Today",
        DeadlineGroup.Tomorrow => "Tomorrow",
        DeadlineGroup.ThisWeek => "This week",
        DeadlineGroup.NextWeek => "Next week",
        _ => "Later",
    };

    private FrameworkElement InProgressRow(HomeInProgress item)
    {
        var task = item.Task;
        // Who holds it, and whether it is working or stuck. The last text takes the room left and
        // shortens with an ellipsis; nothing is cut mid-word.
        var held = task.Agent.Length > 0 && task.AgentSession.Holds();
        var blocked = task.AgentSession == AgentSession.Blocked;
        var below = Ui.Columns("auto,auto,*",
            Ui.Text(item.Lane, 12, null, Ui.TextTertiary),
            held ? AgentMarks.Mark(Model, task.Agent, 13).Margin(8, 0, 5, 0) : null,
            held ? Ui.Text($"{task.Agent} · {task.AgentSession.Title().ToLowerInvariant()}", 12, null, blocked ? Ui.Caution : Ui.TextSecondary) : null);
        return Row("home-doing", task, below, null);
    }

    private FrameworkElement RecentRow(HomeRecent item)
    {
        var when = Day.Relative(item.At);
        var below = Ui.Columns("auto,*",
            AgentMarks.Mark(Model, item.Actor, 13, quiet: true).Tip(Model.ActorTitle(item.Actor)).Margin(0, 0, 6, 0),
            Ui.Text($"{item.Change} · {(when == "now" ? "just now" : when)}", 12, null, Ui.TextTertiary));
        return Row("home-recent", item.Task, below, null);
    }

    private FrameworkElement DoneRow(TaskItem task) =>
        Row("home-done", task, null,
            task.CompletedAt is { } at ? Ui.Text(Day.Label(Day.String(Day.FromMillis(at))), 12, null, Ui.TextSecondary) : null);

    private FrameworkElement NextRow(TaskItem task) =>
        Row("home-next", task, null, Ui.Row(8,
            task.Priority != Priority.None ? Parts.PriorityIcon(task.Priority) : null,
            task.DueDate is { } due ? Parts.DueChip(due, isDone: false) : null));

    /// A project's icon in the project's color (OB-35), a shade lighter in dark and darker in light
    /// as the type and status icons are, so it reads on the card. An emoji or a picture keeps its
    /// own colors; a project without a color keeps the text color.
    private static FrameworkElement ProjectIcon(Project? project, double size) =>
        Parts.ProjectIcon(project, size, foreground: project is { Color.Length: > 0 } ? Parts.SymbolColor(project.Color.StartsWith('#') ? project.Color : Palette.Hex(project.Color)) : null);

    /// A row of any list: the project's icon in its color, the id, the title, and what the list adds
    /// (a short chip at the end, or a second line under the title). The title takes the room that is left.
    /// The row is a button, as the List's is: Tab stops on it, Return and Space open the item, and a
    /// screen reader can press it (OB-35). It looks like the plain row it was.
    private Button Row(string prefix, TaskItem task, FrameworkElement? below, FrameworkElement? trailing)
    {
        var project = Model.ProjectOf(task);
        var id = Model.Identifier(task);
        var title = Ui.Text(task.Title, 14, null, task.Status == TaskStatus.Done ? Ui.TextSecondary : Ui.TextPrimary);
        var grid = Ui.Columns("auto,auto,*,auto",
            // One box for every kind of icon: an emoji is wider than a drawn icon, and set the id and title 4 px further right.
            new Border { Width = 20, Child = ProjectIcon(project, 14) }.Tip(project?.Name ?? "").Margin(0, 0, 8, 0),
            Ui.Text(id, 12, FontWeights.Medium, Ui.TextSecondary).Width(64),
            below is null ? title : Ui.Column(1, title, below),
            trailing?.Margin(8, 0, 0, 0));
        var row = new Button
        {
            Content = grid,
            Padding = new Thickness(8, 6, 8, 6),
            MinWidth = 0,
            MinHeight = 0,
            CornerRadius = new CornerRadius(4),
            Background = Ui.Transparent,
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
        }.Id($"{prefix}-{id}", $"{id} {task.Title}");
        row.Resources["ButtonBackgroundPointerOver"] = Ui.SubtleSecondary;
        row.Resources["ButtonBackgroundPressed"] = Ui.SubtleTertiary;
        row.Click += (_, _) => Model.Open(task);
        row.ContextFlyout = Parts.TaskMenu(shell, task);
        return row;
    }

    private FrameworkElement ProjectTile(Project project, HomeProject numbers)
    {
        var changed = Day.Relative(numbers.ChangedAt);
        var content = Ui.Column(10,
            Ui.Columns("auto,*,auto",
                ProjectIcon(project, 18).Margin(0, 0, 8, 0),
                Ui.Text(project.Name, 14, FontWeights.SemiBold),
                Ui.Text(project.Key, 11, FontWeights.SemiBold, Ui.TextTertiary).Margin(8, 0, 0, 0)),
            StatusBar(numbers),
            Ui.Columns("*,auto",
                Ui.Caption($"{numbers.Open} open"),
                numbers.NextDue is { } due
                    ? Ui.Text($"Next due {Day.Label(due)}", 12, null, Day.IsOverdue(due) ? Ui.Critical : Ui.TextSecondary)
                    : Ui.Text("No due dates", 12, null, Ui.TextTertiary)),
            numbers.ChangedAt > 0 ? Ui.Text(changed == "now" ? "Changed just now" : $"Changed {changed}", 12, null, Ui.TextTertiary) : null);
        var button = new Button
        {
            Content = content,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Stretch,
            VerticalContentAlignment = VerticalAlignment.Top,
            Padding = new Thickness(14, 12, 14, 12),
        }.Id($"home-project-{project.Key}", project.Name);
        button.Click += (_, _) =>
        {
            // Its Work Items, whichever tab was open there last.
            Model.ProjectTab = ProjectTab.WorkItems;
            Model.Pager.Show(project.Id, Model);
        };
        button.ContextFlyout = Parts.ProjectMenu(shell, project);
        return button;
    }

    /// One bar split by status: Backlog, To Do, In Progress, Done, each as wide as its share.
    private static FrameworkElement StatusBar(HomeProject numbers)
    {
        const double height = 6;
        var bar = new Grid { Height = height, ColumnSpacing = 2 };
        (TaskStatus Status, int Count)[] parts =
        {
            (TaskStatus.Backlog, numbers.Backlog), (TaskStatus.Todo, numbers.Todo),
            (TaskStatus.Doing, numbers.Doing), (TaskStatus.Done, numbers.Done),
        };
        foreach (var (status, count) in parts.Where(part => part.Count > 0))
        {
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(count, GridUnitType.Star) });
            var segment = new Border
            {
                CornerRadius = new CornerRadius(height / 2),
                Background = status.Color() is { } color ? Ui.Solid(Ui.Token(color))
                    : status == TaskStatus.Todo ? Ui.TextSecondary : Ui.TextTertiary,
            };
            Grid.SetColumn(segment, bar.Children.Count);
            bar.Children.Add(segment);
        }
        // A project with no items: an empty track.
        if (bar.Children.Count == 0) bar.Children.Add(new Border { CornerRadius = new CornerRadius(height / 2), Background = Ui.Divider });
        var says = string.Join(" · ", parts.Select(part => $"{part.Status.Title()} {part.Count}"));
        return bar.Tip(says);
    }
}
