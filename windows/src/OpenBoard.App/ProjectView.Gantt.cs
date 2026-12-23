using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;

namespace OpenBoard.App;

/// The Gantt layout of the Board tab: one row per dated work item, a bar from its start date to its
/// due date on a day scale, grouped by module. `Gantt.Plan` (Core) decides what goes where; this draws it.
public sealed partial class ProjectView
{
    private enum GanttZoom { Days, Weeks, Months }

    private const double GanttRowHeight = 34;
    private const double GanttHeaderHeight = 46;
    /// The names column: 280 px where there is room, less on a narrow page so the timeline keeps some.
    private double GanttNamesWidth => Math.Clamp(Math.Floor(scroll.ActualWidth * 0.3), 140, 280);

    // ponytail: the zoom lasts until the app closes; make it a setting if it should be remembered.
    private GanttZoom ganttZoom = GanttZoom.Days;
    /// Where the timeline is scrolled to, kept while the page rebuilds under it. Null goes to today.
    private double? ganttOffset;
    private string? ganttProjectId;

    private FrameworkElement GanttLayout()
    {
        var today = Day.Now().Date;
        if (ganttProjectId != Model.SelectedProject?.Id) ganttOffset = null;
        ganttProjectId = Model.SelectedProject?.Id;
        var chart = Gantt.Plan(Model.Lanes.SelectMany(lane => Model.VisibleTasks(lane)), Model.Modules, today);

        var page = Ui.Column(16).Id("gantt", "Gantt chart");
        page.Padding = new Thickness(16, 12, 16, 24);
        if (chart.Groups.Count == 0)
        {
            page.Children.Add(Ui.Unavailable("\uE787", "No dates yet",
                "Give a work item a start date and a due date in its panel to see it on the timeline.").Margin(0, 48, 0, 24));
        }
        else
        {
            page.Children.Add(GanttToolbar());
            page.Children.Add(GanttTimeline(chart, today));
        }
        if (chart.Unscheduled.Count > 0)
        {
            const int limit = 30;
            var rows = Ui.Column(2, Ui.Text($"Without dates · {chart.Unscheduled.Count}", 13, FontWeights.SemiBold, Ui.TextSecondary).Margin(10, 0, 0, 6));
            foreach (var task in chart.Unscheduled.Take(limit)) rows.Children.Add(WorkItemRow(task));
            if (chart.Unscheduled.Count > limit)
                rows.Children.Add(Ui.Caption($"+{chart.Unscheduled.Count - limit} more on the board").Margin(10, 6, 0, 0));
            page.Children.Add(Ui.Card(rows, 12, 8).Id("gantt-unscheduled", "Work items without dates"));
        }
        return page;
    }

    private FrameworkElement GanttToolbar()
    {
        var zoom = new DropDownButton { Content = Ui.Text(ganttZoom.ToString()) }.Tip("Zoom").Id("gantt-zoom");
        zoom.Flyout = Ui.Menu(Enum.GetValues<GanttZoom>().Select(value => (MenuFlyoutItemBase)Ui.Radio(value.ToString(), "gantt-zoom", value == ganttZoom, () =>
        {
            ganttZoom = value;
            ganttOffset = null;
            Render();
        })).ToArray());
        var goToday = Ui.Button("Today", () =>
        {
            ganttOffset = null;
            Render();
        }).Id("gantt-today");
        return Ui.Row(8, zoom, goToday);
    }

    private FrameworkElement GanttTimeline(GanttChart chart, DateTime today)
    {
        var dayWidth = ganttZoom switch { GanttZoom.Days => 30.0, GanttZoom.Weeks => 12.0, _ => 4.0 };
        // At least as many days as fill the page, so a zoomed-out timeline isn't a strip in the middle.
        var room = Math.Max(scroll.ActualWidth - 32 - GanttNamesWidth, 0);
        var days = Math.Max(chart.Days, (int)Math.Ceiling(room / dayWidth));
        var width = days * dayWidth;
        var height = GanttHeaderHeight + chart.Groups.Sum(group => group.Bars.Count + 1) * GanttRowHeight;
        // Top aligned: the timeline's scroll bar makes its cell taller than the rows.
        var names = new Canvas { Width = GanttNamesWidth, Height = height, VerticalAlignment = VerticalAlignment.Top };
        var time = new Canvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };

        void Place(Canvas canvas, FrameworkElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            canvas.Children.Add(element);
        }
        Rectangle Fill(Microsoft.UI.Xaml.Media.Brush brush, double w, double h) => new() { Fill = brush, Width = w, Height = h };

        // The scale: months above, days below; weekends shaded where a day is wide enough to tell.
        for (var day = 0; day < days; day++)
        {
            var date = chart.From.AddDays(day);
            var x = day * dayWidth;
            if (ganttZoom != GanttZoom.Months && date.DayOfWeek == DayOfWeek.Saturday)
                Place(time, Fill(Ui.SubtleSecondary, Math.Min(2 * dayWidth, width - x), height - GanttHeaderHeight), x, GanttHeaderHeight);
            // Days are wide enough that a month's name scrolls out of sight; it shows again mid-month.
            if (day == 0 || date.Day == 1 || (ganttZoom == GanttZoom.Days && date.Day == 16))
            {
                Place(time, Ui.Text(date.ToString("MMMM yyyy", CultureInfo.CurrentCulture), 12, FontWeights.SemiBold, Ui.TextSecondary), x + 6, 5);
                if (day > 0 && date.Day == 1) Place(time, Fill(Ui.Divider, 1, height), x, 0);
            }
            var marksDay = ganttZoom == GanttZoom.Days || (ganttZoom == GanttZoom.Weeks && date.DayOfWeek == DayOfWeek.Monday);
            if (!marksDay) continue;
            Place(time, Fill(Ui.Divider, 1, height - GanttHeaderHeight + 6), x, GanttHeaderHeight - 6);
            var number = Ui.Text(date.Day.ToString(CultureInfo.CurrentCulture), 11, date == today ? FontWeights.SemiBold : null,
                date == today ? Ui.Accent : Ui.TextTertiary);
            if (ganttZoom == GanttZoom.Days)
            {
                number.Width = dayWidth;
                number.TextAlignment = TextAlignment.Center;
                Place(time, number, x, 25);
            }
            else Place(time, number, x + 4, 25);
        }
        Place(time, Fill(Ui.Divider, width, 1), 0, GanttHeaderHeight);
        Place(names, Fill(Ui.Divider, GanttNamesWidth, 1), 0, GanttHeaderHeight);

        var y = GanttHeaderHeight;
        foreach (var group in chart.Groups)
        {
            Place(names, Ui.Row(8, Ui.Icon("\uE7B8", 12, Ui.TextSecondary), Ui.Text(group.Module?.Name ?? "No module", 12, FontWeights.SemiBold, Ui.TextSecondary)),
                12, y + 9);
            Place(time, Fill(Ui.SubtleSecondary, width, GanttRowHeight), 0, y);
            y += GanttRowHeight;
            foreach (var bar in group.Bars)
            {
                var task = bar.Task;
                var id = Model.Identifier(task);
                var done = task.Status == TaskStatus.Done;
                var title = Ui.Text(task.Title, 13, null, done ? Ui.TextSecondary : Ui.TextPrimary);
                title.TextTrimming = TextTrimming.CharacterEllipsis;
                var name = OverviewLink(
                    Ui.Columns("auto,auto,*", Parts.KindIcon(task.Kind, 13).Margin(0, 0, 8, 0),
                        Ui.Text(id, 12, FontWeights.Medium, Ui.TextSecondary).Margin(0, 0, 8, 0), title),
                    $"gantt-row-{id}", $"{id} {task.Title}", () => Model.Open(task));
                name.Width = GanttNamesWidth - 8;
                name.Height = GanttRowHeight - 4;
                name.Padding = new Thickness(8, 0, 8, 0);
                if (Model.SelectedTaskId == task.Id) name.Background = Ui.SubtleSecondary;
                name.ContextFlyout = Parts.TaskMenu(shell, task);
                Place(names, name, 4, y + 2);

                var overdue = !done && task.DueDate is { } due && Day.IsOverdue(due);
                var length = (bar.End - bar.Start).Days + 1;
                var shape = new Border
                {
                    Width = Math.Max(length * dayWidth - 4, 8),
                    Height = 18,
                    CornerRadius = new CornerRadius(4),
                    Background = done ? Ui.Success : overdue ? Ui.Critical : task.Status == TaskStatus.Doing ? Ui.Accent : Ui.TextTertiary,
                    Opacity = done ? 0.6 : 1,
                }.Tip($"{id} {task.Title}\n{GanttDates(task)}");
                shape.Hand().Tapped += (_, _) => Model.Open(task);
                var left = chart.Offset(bar.Start) * dayWidth + 2;
                Place(time, shape, left, y + (GanttRowHeight - 18) / 2);
                Place(time, Ui.Text(task.Title, 12, null, Ui.TextSecondary), left + shape.Width + 8, y + 8);
                y += GanttRowHeight;
            }
        }
        // Today, over the rows.
        Place(time, Fill(Ui.Accent, 2, height - GanttHeaderHeight + 4), chart.Offset(today) * dayWidth + dayWidth / 2 - 1, GanttHeaderHeight - 4);

        var timeScroll = new ScrollViewer
        {
            Content = time,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 0, 14),
        }.Id("gantt-timeline", "Timeline");
        // Today sits three days in from the left unless the timeline was scrolled somewhere.
        var offset = ganttOffset ?? Math.Max(0, (chart.Offset(today) - 3) * dayWidth);
        timeScroll.Loaded += (_, _) => timeScroll.ChangeView(offset, null, null, true);
        timeScroll.ViewChanged += (_, args) =>
        {
            if (!args.IsIntermediate && timeScroll.IsLoaded) ganttOffset = timeScroll.HorizontalOffset;
        };

        var edge = Fill(Ui.Divider, 1, height);
        edge.VerticalAlignment = VerticalAlignment.Top;
        var grid = Ui.Columns($"{GanttNamesWidth.ToString(CultureInfo.InvariantCulture)},auto,*", names, edge, timeScroll);
        return Ui.Card(grid, 0, 8);
    }

    private static string GanttDates(TaskItem task) => (task.StartDate, task.DueDate) switch
    {
        ({ } start, { } due) => $"{Day.Label(start)} – {Day.Label(due)}",
        ({ } start, null) => $"Starts {Day.Label(start)}",
        (null, { } due) => $"Due {Day.Label(due)}",
        _ => "",
    };
}
