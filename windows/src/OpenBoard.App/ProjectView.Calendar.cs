using System.Globalization;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using OpenBoard.Core;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace OpenBoard.App;

/// The Calendar view of Work Items: a month (or one week) of days with each item on its due date,
/// or as a bar from its start date to its due date. `CalendarPlanner` (Core) decides the weeks,
/// which line a bar is on, and what a drop does to the dates; this draws it and handles the pointer.
public sealed partial class ProjectView
{
    /// The lines of items a week shows before "+2 more".
    private const int CalendarLines = 4;
    private const double CalendarLineHeight = 24;

    /// A day in the month, or week, on show. It lasts until the app closes and starts at today.
    private DateTime calendarAnchor = Day.Now().Date;
    private string? calendarProjectId;
    /// The weeks (by their first day) opened with "+2 more", which show every line.
    private readonly HashSet<DateTime> calendarOpenWeeks = new();
    /// The item being dragged, and the day of its bar it was taken by (none from the No date list).
    private (string TaskId, DateTime? Grabbed)? calendarDrag;
    /// The day that gets the keyboard once the page is drawn again (after the arrows left the grid).
    private DateTime? calendarFocus;

    private FrameworkElement CalendarPage()
    {
        var today = Day.Now().Date;
        if (calendarProjectId != Model.SelectedProject?.Id)
        {
            calendarAnchor = today;
            calendarOpenWeeks.Clear();
            calendarFocus = null;
        }
        calendarProjectId = Model.SelectedProject?.Id;
        var layout = Settings.Choice(SettingKey.CalendarLayout, CalendarLayout.Month);
        var firstDay = CalendarPlanner.FirstDay(Settings.String(SettingKey.CalendarFirstDay));
        var plan = CalendarPlanner.Plan(Model.Lanes.SelectMany(lane => Model.VisibleTasks(lane)), calendarAnchor, layout, firstDay);
        var culture = CultureInfo.CurrentCulture;

        var page = Ui.Column(12).Id("calendar", "Calendar");
        page.Padding = new Thickness(16, 12, 16, 24);
        page.Children.Add(CalendarToolbar(layout, today));

        // The week number, the ids on the bars, and the width of the week column follow the grid's
        // own width, each time it changes: the page is built before it has a width, and it is not
        // built again when the window is resized (OB-31).
        var gutters = new List<ColumnDefinition>();
        var weekNumbers = new List<(TextBlock Text, int Number)>();
        var ids = new List<TextBlock>();
        FrameworkElement WithWeekColumn(FrameworkElement? label, FrameworkElement days)
        {
            var row = new Grid();
            gutters.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(gutters[^1]);
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.Children.Add(new Border { Child = label, BorderBrush = Ui.Divider, BorderThickness = new Thickness(0, 0, 1, label is null ? 0 : 1) });
            Grid.SetColumn(days, 1);
            row.Children.Add(days);
            return row;
        }
        void Fit(double width)
        {
            var wide = CalendarPlanner.HasRoom(width);
            foreach (var gutter in gutters) gutter.Width = new GridLength(wide ? 64 : 36);
            foreach (var (text, number) in weekNumbers) text.Text = CalendarPlanner.WeekLabel(number, wide);
            foreach (var id in ids) id.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
        }

        var names = new Grid();
        foreach (var day in plan.Weeks[0].Days)
        {
            names.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var name = Ui.Text(culture.DateTimeFormat.GetAbbreviatedDayName(day.DayOfWeek), 12, FontWeights.SemiBold, Ui.TextSecondary).Margin(8, 6, 8, 6);
            name.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(name, names.ColumnDefinitions.Count - 1);
            names.Children.Add(name);
        }
        var weeks = Ui.Column(0);
        // One Tab stop for the grid; the arrow keys move between its days.
        weeks.TabFocusNavigation = KeyboardNavigationMode.Once;
        var cells = new Dictionary<DateTime, Control>();
        var named = new HashSet<string>();
        foreach (var week in plan.Weeks)
        {
            // Top right of its cell, on the line of the day numbers.
            var number = Ui.Text("", 11, FontWeights.Medium, Ui.TextTertiary).Margin(0, 8, 6, 0).Id($"calendar-week-{Day.String(week.Days[0])}", $"Week {week.Number}");
            number.HorizontalAlignment = HorizontalAlignment.Right;
            number.VerticalAlignment = VerticalAlignment.Top;
            weekNumbers.Add((number, week.Number));
            weeks.Children.Add(WithWeekColumn(number, CalendarWeekRow(week, plan, layout, today, cells, named, ids)));
        }
        if (calendarFocus is { } wanted && cells.TryGetValue(wanted, out var focused))
            focused.Loaded += (_, _) => focused.Focus(FocusState.Keyboard);
        calendarFocus = null;
        var grid = new Border
        {
            Child = Ui.Column(0, WithWeekColumn(null, names), weeks),
            BorderBrush = Ui.Divider,
            BorderThickness = new Thickness(1, 1, 0, 0),
        }.Id("calendar-grid", CalendarPlanner.Title(calendarAnchor, layout, firstDay));
        // The page's width until the grid has its own, so a redraw at the same width doesn't flicker.
        Fit(scroll.ActualWidth - 32);
        grid.SizeChanged += (_, e) => Fit(e.NewSize.Width);
        page.Children.Add(grid);

        if (plan.Weeks.All(week => week.Bars.Count == 0) && plan.Unscheduled.Count == 0)
            page.Children.Add(Ui.Caption(Model.HasActiveFilters ? "No work item passes the filters." : "Nothing here yet. Point at a day and press + to add a work item due that day.", Ui.TextTertiary).Id("calendar-empty"));
        if (plan.Unscheduled.Count > 0) page.Children.Add(CalendarNoDate(plan.Unscheduled));
        return page;
    }

    private void CalendarShow(DateTime day, bool focus = false)
    {
        calendarAnchor = day.Date;
        calendarFocus = focus ? day.Date : null;
        Render();
    }

    /// The arrows and the month in large type on the left; Today and Options on the right.
    private FrameworkElement CalendarToolbar(CalendarLayout layout, DateTime today)
    {
        var setting = Settings.String(SettingKey.CalendarFirstDay);
        if (setting is not ("monday" or "sunday" or "saturday")) setting = "";
        var firstDay = CalendarPlanner.FirstDay(setting);
        var span = layout == CalendarLayout.Month ? "month" : "week";
        var previous = Ui.IconButton("\uE76B", $"Previous {span} (Page Up)", () => CalendarShow(CalendarPlanner.Step(calendarAnchor, layout, -1)), 12).Id("calendar-previous", $"Previous {span}");
        var next = Ui.IconButton("\uE76C", $"Next {span} (Page Down)", () => CalendarShow(CalendarPlanner.Step(calendarAnchor, layout, 1)), 12).Id("calendar-next", $"Next {span}");
        var title = Ui.Text(CalendarPlanner.Title(calendarAnchor, layout, firstDay), 18, FontWeights.SemiBold).Id("calendar-title").Margin(8, 0, 0, 0);
        title.TextTrimming = TextTrimming.CharacterEllipsis;
        title.VerticalAlignment = VerticalAlignment.Center;
        var goToday = Ui.Button("Today", () => CalendarShow(today)).Id("calendar-today");
        var options = new DropDownButton { Content = Ui.Text("Options") }.Id("calendar-options", "Calendar options");
        options.Flyout = Ui.Menu(
            Ui.Radio("Month", "calendar-layout", layout == CalendarLayout.Month, () => Settings.Set(SettingKey.CalendarLayout, CalendarLayout.Month)).Id("calendar-layout-month"),
            Ui.Radio("Week", "calendar-layout", layout == CalendarLayout.Week, () => Settings.Set(SettingKey.CalendarLayout, CalendarLayout.Week)).Id("calendar-layout-week"),
            Ui.Separator(),
            Ui.Submenu("First day of the week", null, new[] { ("", "From the region"), ("monday", "Monday"), ("sunday", "Sunday"), ("saturday", "Saturday") }.Select(choice =>
                (MenuFlyoutItemBase)Ui.Radio(choice.Item2, "calendar-first-day", choice.Item1 == setting, () => Settings.Set(SettingKey.CalendarFirstDay, choice.Item1))
                    .Id($"calendar-first-{(choice.Item1.Length > 0 ? choice.Item1 : "region")}")).ToArray()).Id("calendar-first-day"));
        return Ui.Columns("auto,auto,*,auto,auto", previous, next, title, goToday.Margin(8, 0, 8, 0), options);
    }

    private FrameworkElement CalendarWeekRow(CalendarWeek week, CalendarPlan plan, CalendarLayout layout, DateTime today,
        Dictionary<DateTime, Control> cells, HashSet<string> named, List<TextBlock> ids)
    {
        var columns = week.Days.Count;
        var open = layout == CalendarLayout.Week || calendarOpenWeeks.Contains(week.Days[0]);
        var lines = open ? week.Lines : Math.Min(week.Lines, CalendarLines);
        var grid = new Grid { AllowDrop = true, Background = Ui.Transparent, MinHeight = layout == CalendarLayout.Week ? 300 : 0 };
        for (var column = 0; column < columns; column++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(30) });
        // Room for the first lines even when a week has fewer items, so the rows of a month are one height.
        for (var line = 0; line < Math.Max(lines, CalendarLines); line++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(CalendarLineHeight) });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = 28 });
        var borders = new Border[columns];
        int ColumnAt(double x) => Math.Clamp((int)(x / Math.Max(grid.ActualWidth, 1) * columns), 0, columns - 1);
        void Highlight(int? target)
        {
            for (var column = 0; column < columns; column++) borders[column].Background = column == target ? Ui.SubtleSecondary : Ui.Transparent;
        }

        for (var column = 0; column < columns; column++)
        {
            var (day, at) = (week.Days[column], column);
            var key = Day.String(day);
            var outside = layout == CalendarLayout.Month && day.Month != calendarAnchor.Month;
            var label = CalendarPlanner.DayLabel(day, ReferenceEquals(week, plan.Weeks[0]) && column == 0);
            FrameworkElement number = day == today
                ? new Border
                {
                    Background = Ui.Accent,
                    CornerRadius = new CornerRadius(11),
                    MinWidth = 22,
                    Height = 22,
                    Padding = new Thickness(6, 0, 6, 0),
                    Child = Ui.Text(label, 12, FontWeights.SemiBold, Ui.OnAccent).Center(),
                }.Id("calendar-today-mark", "Today")
                : Ui.Text(label, 12, null, outside ? Ui.TextTertiary : Ui.TextSecondary).Margin(0, 0, 4, 0);
            number.HorizontalAlignment = HorizontalAlignment.Right;
            number.VerticalAlignment = VerticalAlignment.Center;

            var add = Ui.IconButton("\uE710", "Add a work item due this day", () => { }, 10).Id($"calendar-add-{key}", $"Add a work item due {key}");
            add.Padding = new Thickness(5);
            add.HorizontalAlignment = HorizontalAlignment.Left;
            add.Flyout = CalendarQuickAdd(day);

            var hidden = week.Hidden(column, CalendarLines);
            Button? more = null;
            if (hidden > 0 && layout == CalendarLayout.Month)
            {
                more = new Button
                {
                    Content = Ui.Text(open ? "Show less" : $"+{hidden} more", 11, FontWeights.Medium, Ui.TextSecondary),
                    Padding = new Thickness(6, 1, 6, 2),
                    MinHeight = 0,
                    Background = Ui.Transparent,
                    BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    VerticalAlignment = VerticalAlignment.Bottom,
                    Margin = new Thickness(2, 0, 0, 3),
                }.Id($"calendar-more-{key}", open ? "Show fewer items this week" : $"{hidden} more on {key}");
                var first = week.Days[0];
                more.Click += (_, _) =>
                {
                    if (!calendarOpenWeeks.Remove(first)) calendarOpenWeeks.Add(first);
                    Render();
                };
            }
            var border = borders[column] = new Border
            {
                Child = Ui.Rows("30,*,auto", Ui.Columns("*,auto", add, number).Margin(2, 0, 4, 0), null, more),
                BorderBrush = Ui.Divider,
                BorderThickness = new Thickness(0, 0, 1, 1),
                Background = Ui.Transparent,
            };
            TaskChips.RevealOnHover(border, new[] { add });
            // The day itself takes the keyboard: arrows move between days, Return opens its first item.
            var cell = new ContentControl
            {
                Content = border,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                IsTabStop = true,
                UseSystemFocusVisuals = true,
            }.Id($"calendar-day-{key}", $"{day.ToString("D", CultureInfo.CurrentCulture)}, {week.On(column).Count()} work items");
            cell.KeyDown += (_, e) =>
            {
                var step = e.Key switch { VirtualKey.Left => -1, VirtualKey.Right => 1, VirtualKey.Up => -7, VirtualKey.Down => 7, _ => 0 };
                if (step != 0)
                {
                    var target = day.AddDays(step);
                    if (cells.TryGetValue(target, out var there)) there.Focus(FocusState.Keyboard);
                    else CalendarShow(target, focus: true);
                }
                else if (e.Key is VirtualKey.PageUp or VirtualKey.PageDown)
                {
                    var by = e.Key == VirtualKey.PageUp ? -1 : 1;
                    CalendarShow(layout == CalendarLayout.Week ? day.AddDays(7 * by) : day.AddMonths(by), focus: true);
                }
                else if (e.Key == VirtualKey.Enter && week.On(at).FirstOrDefault() is { } first) Model.SelectedTaskId = first.Id;
                else if (e.Key == VirtualKey.Space && layout == CalendarLayout.Month && week.Lines > CalendarLines)
                {
                    // What "+2 more" does, for the keyboard: the grid is one Tab stop.
                    if (!calendarOpenWeeks.Remove(week.Days[0])) calendarOpenWeeks.Add(week.Days[0]);
                    calendarFocus = day;
                    Render();
                }
                // A day without items: Return adds one. The + key does on any day.
                else if (e.Key is VirtualKey.Enter or VirtualKey.Add or (VirtualKey)187) add.Flyout.ShowAt(cell);
                else return;
                e.Handled = true;
            };
            cell.Tapped += (_, _) => cell.Focus(FocusState.Pointer);
            cells[day] = cell;
            Grid.SetColumn(cell, column);
            Grid.SetRowSpan(cell, grid.RowDefinitions.Count);
            grid.Children.Add(cell);
        }

        foreach (var bar in week.Bars.Where(bar => bar.Line < lines))
        {
            var task = bar.Task;
            var id = Model.Identifier(task);
            var done = task.Status == TaskStatus.Done;
            var overdue = !done && task.DueDate is { } due && Day.IsOverdue(due);
            var title = Ui.Text(task.Title, 12, null, Ui.TextPrimary).Margin(6, 0, 6, 0);
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            // The id gives way to the title when the days are narrow (the 800 px window): `Fit` in `CalendarPage`.
            TextBlock? idText = null;
            if (Settings.Bool(SettingKey.ShowTaskId))
            {
                idText = Ui.Text(id, 11, FontWeights.Medium, overdue ? Ui.Critical : Ui.TextTertiary).Margin(6, 0, 0, 0);
                ids.Add(idText);
            }
            // The edge is the lane's status color; a bar that goes on into the next week has a square end there.
            var element = new Border
            {
                Child = Ui.Columns("auto,auto,*",
                    new Border { Width = 3, Background = Ui.HexBrush(task.Status.Color() ?? Palette.Hex("gray")), CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 3, 0, 3) },
                    idText,
                    title),
                Height = CalendarLineHeight - 3,
                Margin = new Thickness(bar.StartsBefore ? 0 : 4, 0, bar.EndsAfter ? 1 : 5, 3),
                Padding = new Thickness(3, 0, 0, 0),
                CornerRadius = new CornerRadius(bar.StartsBefore ? 0 : 4, bar.EndsAfter ? 0 : 4, bar.EndsAfter ? 0 : 4, bar.StartsBefore ? 0 : 4),
                Background = Ui.SolidLayer,
                BorderBrush = Model.SelectedTaskId == task.Id ? Ui.Accent : Ui.CardStroke,
                BorderThickness = new Thickness(1),
                Opacity = done ? 0.55 : 1,
                CanDrag = true,
            }.Id(named.Add(task.Id) ? $"calendar-item-{id}" : $"calendar-item-{id}-{Day.String(week.Days[bar.Column])}", $"{id} {task.Title}, {Day.Range(task.StartDate, task.DueDate)}");
            ToolTipService.SetToolTip(element, $"{id} {task.Title}\n{Day.Range(task.StartDate, task.DueDate)}" + (overdue ? " (overdue)" : ""));
            element.Hand().Tapped += (_, e) =>
            {
                Model.SelectedTaskId = task.Id;
                e.Handled = true;
            };
            element.DoubleTapped += (_, e) =>
            {
                Model.OpenInSheet(task);
                e.Handled = true;
            };
            element.ContextFlyout = Parts.TaskMenu(shell, task);
            element.DragStarting += (_, args) =>
            {
                // The day of the bar under the pointer: the drop moves the item by the days from there.
                var part = Math.Clamp((int)(args.GetPosition(element).X / Math.Max(element.ActualWidth, 1) * bar.Span), 0, bar.Span - 1);
                calendarDrag = (task.Id, week.Days[bar.Column + part]);
                args.Data.SetText(id);
                args.Data.RequestedOperation = DataPackageOperation.Move;
            };
            Grid.SetColumn(element, bar.Column);
            Grid.SetColumnSpan(element, bar.Span);
            Grid.SetRow(element, 1 + bar.Line);
            grid.Children.Add(element);
        }

        grid.DragOver += (_, e) =>
        {
            if (calendarDrag is null) return;
            e.AcceptedOperation = DataPackageOperation.Move;
            Highlight(ColumnAt(e.GetPosition(grid).X));
        };
        grid.DragLeave += (_, _) => Highlight(null);
        grid.Drop += (_, e) =>
        {
            Highlight(null);
            if (calendarDrag is not { } dragged) return;
            calendarDrag = null;
            if (Model.Tasks.FirstOrDefault(item => item.Id == dragged.TaskId) is not { } task) return;
            var (start, due) = CalendarPlanner.Drop(task, dragged.Grabbed, week.Days[ColumnAt(e.GetPosition(grid).X)]);
            // One save, so one History entry for the due date (and one for the start date of a bar).
            if (start != task.StartDate || due != task.DueDate) Model.Save(task with { StartDate = start, DueDate = due });
        };
        return grid;
    }

    /// The quick add of a day's `+`: a title and Return adds a work item due that day to the first
    /// To Do lane; Shift+Return opens the full form with the title and the date.
    private Flyout CalendarQuickAdd(DateTime day)
    {
        var flyout = new Flyout { Placement = FlyoutPlacementMode.BottomEdgeAlignedLeft };
        if (Ui.UsesTintedOverlays) flyout.FlyoutPresenterStyle = Ui.OverlayStyle<FlyoutPresenter>();
        // A flyout's content isn't under the window's root, so its buttons ask for the hand here.
        flyout.Opened += (_, _) => { if (flyout.Content is UIElement content) Cursors.Watch(content); };
        flyout.Opening += (_, _) =>
        {
            var due = Day.String(day);
            var box = new TextBox { PlaceholderText = "Title, then Return", Width = 260 }.Id("calendar-add-field", $"New work item due {due}");
            box.KeyDown += (_, e) =>
            {
                if (e.Key != VirtualKey.Enter) return;
                e.Handled = true;
                var title = box.Text.Trim();
                var full = MainWindow.ShiftIsDown();
                flyout.Hide();
                if (Model.Lanes.FirstOrDefault(lane => lane.Status == TaskStatus.Todo) is not { } lane) return;
                if (full)
                {
                    Model.BeginNewTask(lane);
                    if (Model.TaskDraft is { EditingTaskId: null } draft) (draft.Title, draft.DueDate) = (title, due);
                }
                else if (title.Length > 0) Model.AddTask(title, lane, due);
            };
            box.Loaded += (_, _) => box.Focus(FocusState.Programmatic);
            flyout.Content = Ui.Column(8, Ui.Caption($"New work item due {day.ToString("MMM d", CultureInfo.CurrentCulture)}"), box,
                Ui.Text("Shift+Return opens the full form.", 11, null, Ui.TextTertiary));
        };
        return flyout;
    }

    /// The items without a due date, under the grid; each can be dragged onto a day.
    private FrameworkElement CalendarNoDate(IReadOnlyList<TaskItem> tasks)
    {
        // ponytail: the first 60 as chips; a virtualized list if projects keep hundreds undated.
        const int limit = 60;
        var items = new FlowPanel { Spacing = 6 };
        foreach (var task in tasks.Take(limit))
        {
            var id = Model.Identifier(task);
            var title = Ui.Text(task.Title, 12, null, task.Status == TaskStatus.Done ? Ui.TextSecondary : Ui.TextPrimary);
            title.MaxWidth = 220;
            title.TextTrimming = TextTrimming.CharacterEllipsis;
            var chip = new Border
            {
                Child = Ui.Row(6, Ui.Text(id, 11, FontWeights.Medium, Ui.TextTertiary), title),
                Padding = new Thickness(8, 3, 8, 4),
                CornerRadius = new CornerRadius(4),
                Background = Ui.SolidLayer,
                BorderBrush = Model.SelectedTaskId == task.Id ? Ui.Accent : Ui.CardStroke,
                BorderThickness = new Thickness(1),
                CanDrag = true,
            }.Id($"calendar-no-date-{id}", $"{id} {task.Title}, no due date");
            ToolTipService.SetToolTip(chip, "Drag onto a day to set the due date");
            chip.Hand().Tapped += (_, _) => Model.SelectedTaskId = task.Id;
            chip.DoubleTapped += (_, _) => Model.OpenInSheet(task);
            chip.ContextFlyout = Parts.TaskMenu(shell, task);
            chip.DragStarting += (_, args) =>
            {
                calendarDrag = (task.Id, null);
                args.Data.SetText(id);
                args.Data.RequestedOperation = DataPackageOperation.Move;
            };
            items.Children.Add(chip);
        }
        var rows = Ui.Column(8, Ui.Text($"No date \u00B7 {tasks.Count}", 13, FontWeights.SemiBold, Ui.TextSecondary).Id("calendar-no-date-count"), items);
        if (tasks.Count > limit) rows.Children.Add(Ui.Caption($"+{tasks.Count - limit} more in the List view"));
        return Ui.Card(rows, 12, 10).Id("calendar-no-date", "Work items without a due date");
    }
}
