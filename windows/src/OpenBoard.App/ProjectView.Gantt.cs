using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Shapes;
using OpenBoard.Core;

namespace OpenBoard.App;

/// The Gantt view of Work Items: one row per dated work item, a bar from its start date to its
/// due date, grouped by module, at one of three scales. `Gantt` (Core) decides what goes where,
/// the week numbers, and the header's text; this draws it.
public sealed partial class ProjectView
{
    private const double GanttRowHeight = 34;
    private const double GanttHeaderHeight = 46;
    private const double GanttDurationWidth = 58;
    /// The left table: 340 px where there is room, less on a narrow page so the timeline keeps some.
    private double GanttNamesWidth => Math.Clamp(Math.Floor(scroll.ActualWidth * 0.34), 170, 340);

    /// The day (and the part of it) at the timeline's left edge, kept while the page rebuilds under
    /// it, at any width and scale. Null goes to today. A day, not a scroll offset: a wide window
    /// has less to scroll, and an offset it cut short used to come back as other dates (OB-22).
    private DateTime? ganttLeft;
    /// The timeline on the page now; a replaced one may still report a scroll and is not listened to.
    private ScrollViewer? ganttScroll;
    private string? ganttProjectId;

    private FrameworkElement GanttLayout()
    {
        var today = Day.Now().Date;
        if (ganttProjectId != Model.SelectedProject?.Id) ganttLeft = null;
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
            page.Children.Add(GanttToolbar(chart.Groups.Sum(group => group.Bars.Count)));
            page.Children.Add(GanttTimeline(chart, today));
        }
        if (chart.Unscheduled.Count > 0)
        {
            const int limit = 30;
            var rows = Ui.Column(2, Ui.Text($"Without dates · {chart.Unscheduled.Count}", 13, FontWeights.SemiBold, Ui.TextSecondary).Margin(10, 0, 0, 6));
            foreach (var task in chart.Unscheduled.Take(limit)) rows.Children.Add(WorkItemRow(task, byStatus: false));
            if (chart.Unscheduled.Count > limit)
                rows.Children.Add(Ui.Caption($"+{chart.Unscheduled.Count - limit} more in Work Items").Margin(10, 6, 0, 0));
            page.Children.Add(Ui.Card(rows, 12, 8).Id("gantt-unscheduled", "Work items without dates"));
        }
        return page;
    }

    /// The rows on the timeline as a number, the scale, and Today, at the right as in the other views' controls.
    private FrameworkElement GanttToolbar(int rows)
    {
        var scale = Settings.Choice(SettingKey.GanttScale, GanttScale.Week);
        var count = Ui.Text(rows == 1 ? "1 work item" : $"{rows} work items", 12, null, Ui.TextSecondary).Id("gantt-count");
        count.VerticalAlignment = VerticalAlignment.Center;
        var scales = Segments("gantt-scale", "Scale", Enum.GetValues<GanttScale>().Select(value => new Segment(
            $"gantt-scale-{AppSettings.RawValue(value)}", value.ToString(), value.Tip(),
            Ui.Text(value.ToString(), 13, value == scale ? FontWeights.SemiBold : null, value == scale ? Ui.TextPrimary : Ui.TextSecondary),
            value == scale, () => Settings.Set(SettingKey.GanttScale, value))));
        var goToday = Ui.Button("Today", () =>
        {
            ganttLeft = null;
            Render();
        }).Id("gantt-today");
        var bar = Ui.Row(10, count, scales, goToday);
        bar.HorizontalAlignment = HorizontalAlignment.Right;
        return bar;
    }

    private FrameworkElement GanttTimeline(GanttChart chart, DateTime today)
    {
        var scale = Settings.Choice(SettingKey.GanttScale, GanttScale.Week);
        var dayWidth = scale switch { GanttScale.Week => 44.0, GanttScale.Month => 8.0, _ => 3.0 };
        var namesWidth = GanttNamesWidth;
        var todayColumn = chart.Offset(today);
        // Where the left edge goes: the day it was on, or today a little in from the left, at the
        // start of a header cell so the cell's text isn't cut by the edge.
        var offset = ganttLeft is { } leftDay
            ? Math.Max(0, (leftDay - chart.From).TotalDays * dayWidth)
            : Gantt.CellStart(scale, chart.From, (int)Math.Floor(Math.Max(0, todayColumn * dayWidth - Math.Max(3 * dayWidth, 60)) / dayWidth)) * dayWidth;
        // At least as many days as fill the page from there, so a zoomed-out timeline isn't a strip
        // in the middle and the left edge can stay on its day however wide the window gets.
        var room = Math.Max(scroll.ActualWidth - 32 - namesWidth, 0);
        var days = Gantt.DaysToDraw(chart.Days, offset, room, dayWidth);
        var width = days * dayWidth;
        var height = GanttHeaderHeight + chart.Groups.Sum(group => group.Bars.Count + 1) * GanttRowHeight;
        // Top aligned: the timeline's scroll bar makes its cell taller than the rows.
        var names = new Canvas { Width = namesWidth, Height = height, VerticalAlignment = VerticalAlignment.Top };
        var time = new Canvas { Width = width, Height = height, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        // Over the timeline, not scrolled with it: the arrows of the rows whose bar is out of view.
        var arrows = new Canvas { Height = height, VerticalAlignment = VerticalAlignment.Top };
        var reveal = new List<(Button Arrow, double Left, double Width, TextBlock? Beside)>();
        // The titles inside bars: one follows the left edge while its bar is scrolled through, like a stretch's name in the header.
        var insideTitles = new List<(TextBlock Text, double Left, double Room)>();
        // A narrow page: the title in the left table gets the Duration column's room.
        var showsDuration = Gantt.ShowsDuration(namesWidth);

        void Place(Canvas canvas, FrameworkElement element, double x, double y)
        {
            Canvas.SetLeft(element, x);
            Canvas.SetTop(element, y);
            canvas.Children.Add(element);
        }
        Rectangle Fill(Microsoft.UI.Xaml.Media.Brush brush, double w, double h) => new() { Fill = brush, Width = w, Height = h };

        // Weekends a shade darker, where a day is wide enough to tell.
        if (scale != GanttScale.Quarter)
        {
            for (var day = (6 - (int)chart.From.DayOfWeek + 7) % 7; day < days; day += 7)
                Place(time, Fill(Ui.SubtleSecondary, Math.Min(2 * dayWidth, width - day * dayWidth), height - GanttHeaderHeight), day * dayWidth, GanttHeaderHeight);
        }
        // Today: one column from top to bottom, under the header's text and the bars.
        var todayMark = Fill(Ui.Accent, Math.Max(dayWidth, 3), height);
        todayMark.Opacity = 0.18;
        Place(time, todayMark, todayColumn * dayWidth, 0);

        // The scale: the long stretches on top (months, with the week number at the end of each week), a cell per column under them.
        // A stretch's name is drawn whole or not at all: it follows the left edge while its stretch
        // is scrolled through, and goes when what is left of the stretch is too narrow for it, so no
        // name is cut mid-word at the edge and two names never sit on each other (OB-14).
        var header = Gantt.Header(scale, chart.From, days);
        var labels = new List<(TextBlock Text, double From, double To, double Width, bool Follows)>();
        foreach (var span in header.Top)
        {
            var (x, w) = (span.Offset * dayWidth, span.Days * dayWidth);
            if (span.Offset > 0) Place(time, Fill(Ui.Divider, 1, height), x, 0);
            var right = x + w - 7;
            if (span.Note.Length > 0)
            {
                var note = Ui.Text(span.Note, 11, null, Ui.TextTertiary);
                note.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                var noteWidth = note.DesiredSize.Width;
                if (noteWidth <= w - 14)
                {
                    Place(time, note, right - noteWidth, 6);
                    labels.Add((note, right - noteWidth, right, noteWidth, false));
                    right -= noteWidth + 10;
                }
            }
            var title = Ui.Text(span.Text, 12, FontWeights.SemiBold, Ui.TextSecondary);
            title.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            Place(time, title, x + 7, 5);
            labels.Add((title, x + 7, right, title.DesiredSize.Width, true));
        }
        void PlaceLabels(double scrolledTo)
        {
            foreach (var (text, from, to, width, follows) in labels)
            {
                var at = follows ? Math.Max(from, scrolledTo + 7) : from;
                var whole = at >= scrolledTo && at + width <= to;
                text.Opacity = whole ? 1 : 0;
                if (whole && follows) Canvas.SetLeft(text, at);
            }
            // A title inside a bar follows the edge too, and goes when the part of its bar in view is too narrow for it.
            foreach (var (text, left, room) in insideTitles)
            {
                var shift = Gantt.TitleShift(left, room, scrolledTo);
                text.Opacity = shift is null ? 0 : 1;
                if (shift is { } by) text.Margin = new Thickness(by, 0, 0, 0);
            }
        }
        foreach (var cell in header.Cells)
        {
            var (x, w) = (cell.Offset * dayWidth, cell.Days * dayWidth);
            Place(time, Fill(Ui.Divider, 1, height - GanttHeaderHeight + 6), x, GanttHeaderHeight - 6);
            if (w < 28) continue;
            var isToday = scale == GanttScale.Week && cell.Offset == todayColumn;
            FrameworkElement note = isToday
                ? new Border
                {
                    Background = Ui.Accent,
                    CornerRadius = new CornerRadius(3),
                    Padding = new Thickness(4, 0, 4, 1),
                    Child = Ui.Text(cell.Note, 11, FontWeights.SemiBold, Ui.OnAccent),
                }
                : Ui.Text(cell.Note, 11, FontWeights.SemiBold, Ui.TextSecondary);
            // The cell's text whole or not at all: the last week of a Month timeline can be a few days wide.
            var text = Ui.Text(cell.Text, 11, null, Ui.TextTertiary);
            text.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            note.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
            if (note.DesiredSize.Width > w - 8) continue;
            var line = Ui.Columns("*,auto", Gantt.CellTextFits(text.DesiredSize.Width, note.DesiredSize.Width, w - 8) ? text : null, note);
            line.Width = w - 8;
            Place(time, line, x + 4, 24);
        }
        Place(time, Fill(Ui.Divider, width, 1), 0, GanttHeaderHeight);
        Place(names, Ui.Text("Work items", 12, FontWeights.SemiBold, Ui.TextSecondary), 12, 16);
        if (showsDuration)
        {
            var durationTitle = Ui.Text("Duration", 12, FontWeights.SemiBold, Ui.TextSecondary);
            durationTitle.Width = GanttDurationWidth;
            durationTitle.TextAlignment = TextAlignment.Right;
            Place(names, durationTitle, namesWidth - GanttDurationWidth - 12, 16);
        }
        Place(names, Fill(Ui.Divider, namesWidth, 1), 0, GanttHeaderHeight);

        ScrollViewer timeScroll = null!;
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
                TextBlock? duration = null;
                if (showsDuration)
                {
                    duration = Ui.Text(Gantt.Duration(task), 12, null, Ui.TextSecondary).Id($"gantt-duration-{id}");
                    duration.Width = GanttDurationWidth;
                    duration.TextAlignment = TextAlignment.Right;
                }
                var name = OverviewLink(
                    Ui.Columns("auto,auto,*,auto", Parts.KindIcon(task.Kind, 13).Margin(0, 0, 8, 0),
                        Ui.Text(id, 12, FontWeights.Medium, Ui.TextSecondary).Margin(0, 0, 8, 0), title, duration),
                    $"gantt-row-{id}", $"{id} {task.Title}", () => Model.Open(task));
                // The whole title, and the duration where its column is left out.
                ToolTipService.SetToolTip(name, string.Join("\n", new[] { $"{id} {task.Title}", GanttDates(task), Gantt.Duration(task) }.Where(line => line.Length > 0)));
                name.Width = namesWidth - 8;
                name.Height = GanttRowHeight - 4;
                name.Padding = new Thickness(8, 0, 8, 0);
                if (Model.SelectedTaskId == task.Id) name.Background = Ui.SubtleSecondary;
                name.ContextFlyout = Parts.TaskMenu(shell, task);
                Place(names, name, 4, y + 2);

                // The bar takes its lane's status color, redder as the due date of an open item comes
                // nearer and red once it is overdue (`Gantt.BarColor`), with the title inside when it
                // fits and beside it when it doesn't. The ink follows the fill, so it reads on every shade.
                var overdue = !done && task.DueDate is { } dueDay && Day.IsOverdue(dueDay);
                var color = Ui.Hex(Gantt.BarColor(task, today));
                var length = (bar.End - bar.Start).Days + 1;
                var barWidth = Math.Max(length * dayWidth - 4, 8);
                var inside = Ui.Text(task.Title, 12, FontWeights.Medium, Ui.Solid(Ui.ContrastInk(color)));
                inside.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                var titleRoom = Gantt.TitleRoom(inside.DesiredSize.Width, barWidth);
                var fits = titleRoom >= 0;
                var shape = new Border
                {
                    Width = barWidth,
                    Height = 22,
                    CornerRadius = new CornerRadius(4),
                    Background = Ui.Solid(color),
                    Padding = new Thickness(7, 0, 7, 1),
                    Child = fits ? inside.Align(HorizontalAlignment.Left, VerticalAlignment.Center) : null,
                }.Id($"gantt-bar-{id}", $"{id} {task.Title}, {GanttDates(task)}" + (overdue ? ", overdue" : ""));
                ToolTipService.SetToolTip(shape, $"{id} {task.Title}\n{GanttDates(task)}" + (overdue ? " (overdue)" : ""));
                shape.Hand().Tapped += (_, _) => Model.Open(task);
                var left = chart.Offset(bar.Start) * dayWidth + 2;
                Place(time, shape, left, y + (GanttRowHeight - 22) / 2);
                TextBlock? beside = null;
                if (fits) insideTitles.Add((inside, left, titleRoom));
                else Place(time, beside = Ui.Text(task.Title, 12, null, Ui.TextSecondary), left + barWidth + 8, y + 8);

                var arrow = new Button
                {
                    Content = Ui.Icon("\uE72A", 10),
                    Padding = new Thickness(6, 5, 6, 5),
                    MinWidth = 0,
                    MinHeight = 0,
                    Background = Ui.SolidLayer,
                    BorderBrush = Ui.CardStroke,
                    Visibility = Visibility.Collapsed,
                }.Id($"gantt-reveal-{id}", $"Scroll to the bar of {id}");
                ToolTipService.SetToolTip(arrow, "Scroll to this item's bar");
                // The bar lands a little in from the left edge.
                arrow.Click += (_, _) => timeScroll.ChangeView(Math.Max(0, left - 2 * dayWidth - 24), null, null);
                Place(arrows, arrow, 6, y + 5);
                reveal.Add((arrow, left, barWidth, beside));
                y += GanttRowHeight;
            }
        }

        PlaceLabels(offset);
        timeScroll = new ScrollViewer
        {
            Content = time,
            HorizontalScrollMode = ScrollMode.Enabled,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollMode = ScrollMode.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Padding = new Thickness(0, 0, 0, 14),
        }.Id("gantt-timeline", "Timeline");

        // An arrow shows on a row while its bar is out of view, at the edge the bar is past, pointing at it.
        void RefreshArrows()
        {
            var viewport = timeScroll.ViewportWidth;
            if (viewport <= 0) return;
            foreach (var (arrow, left, barWidth, beside) in reveal)
            {
                var side = Gantt.OutOfView(left, barWidth, timeScroll.HorizontalOffset, viewport);
                arrow.Visibility = side == 0 ? Visibility.Collapsed : Visibility.Visible;
                // The title beside a short bar goes with the bar: left alone at the edge, it sat under the arrow.
                if (beside is not null) beside.Opacity = side == 0 ? 1 : 0;
                if (side == 0) continue;
                ((FontIcon)arrow.Content).Glyph = side < 0 ? "\uE72B" : "\uE72A";
                Canvas.SetLeft(arrow, side < 0 ? 6 : Math.Max(6, viewport - 34));
            }
        }

        ganttScroll = timeScroll;
        // The width this timeline was drawn for. A resize changes it before the page is drawn again,
        // and the scroll position that resize cuts short must not be taken for where the user scrolled to.
        double drawnFor = 0;
        timeScroll.Loaded += (_, _) =>
        {
            timeScroll.ChangeView(offset, null, null, true);
            RefreshArrows();
        };
        timeScroll.SizeChanged += (_, _) =>
        {
            if (drawnFor <= 0) drawnFor = timeScroll.ViewportWidth;
            RefreshArrows();
        };
        timeScroll.ViewChanged += (_, args) =>
        {
            RefreshArrows();
            PlaceLabels(timeScroll.HorizontalOffset);
            if (args.IsIntermediate || !timeScroll.IsLoaded || !ReferenceEquals(ganttScroll, timeScroll)) return;
            if (drawnFor <= 0 || Math.Abs(timeScroll.ViewportWidth - drawnFor) > 1) return;
            ganttLeft = chart.From.AddDays(timeScroll.HorizontalOffset / dayWidth);
        };

        var edge = Fill(Ui.Divider, 1, height);
        edge.VerticalAlignment = VerticalAlignment.Top;
        var grid = Ui.Columns($"{namesWidth.ToString(CultureInfo.InvariantCulture)},auto,*", names, edge, timeScroll);
        Grid.SetColumn(arrows, 2);
        grid.Children.Add(arrows);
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
