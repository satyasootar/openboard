using System.Globalization;

namespace OpenBoard.Core;

/// What the Calendar view shows at a time: a month, or one week.
public enum CalendarLayout { Month, Week }

/// One work item on one week of the calendar: from column `Column` for `Span` columns, on line
/// `Line` (0 is the top one). An item that runs over a week end has a bar in each week;
/// `StartsBefore` and `EndsAfter` say that it goes on beyond this one.
public sealed record CalendarBar(TaskItem Task, int Column, int Span, int Line, bool StartsBefore, bool EndsAfter);

/// A row of the calendar: its days (five without weekends) and the bars on them.
public sealed record CalendarWeek(IReadOnlyList<DateTime> Days, IReadOnlyList<CalendarBar> Bars)
{
    public int Lines => Bars.Count == 0 ? 0 : Bars.Max(bar => bar.Line) + 1;

    /// How many of a day's items sit below the first `limit` lines, for "+2 more".
    public int Hidden(int column, int limit) =>
        Bars.Count(bar => bar.Line >= limit && bar.Column <= column && column < bar.Column + bar.Span);

    /// A day's items from the top line down.
    public IEnumerable<TaskItem> On(int column) =>
        Bars.Where(bar => bar.Column <= column && column < bar.Column + bar.Span).OrderBy(bar => bar.Line).Select(bar => bar.Task);
}

/// What the Calendar view draws: the weeks from `From` to `To`, and the items without a due date.
public sealed record CalendarPlan(DateTime From, DateTime To, IReadOnlyList<CalendarWeek> Weeks, IReadOnlyList<TaskItem> Unscheduled);

public static class CalendarPlanner
{
    /// The first day of the week `day` is in, for a week that starts on `first`.
    public static DateTime WeekStart(DateTime day, DayOfWeek first) => day.Date.AddDays(-(((int)day.DayOfWeek - (int)first + 7) % 7));

    /// The first weekday from the setting ("monday", "sunday", "saturday"); anything else follows the region.
    public static DayOfWeek FirstDay(string setting, CultureInfo? culture = null) => setting switch
    {
        "monday" => DayOfWeek.Monday,
        "sunday" => DayOfWeek.Sunday,
        "saturday" => DayOfWeek.Saturday,
        _ => (culture ?? CultureInfo.CurrentCulture).DateTimeFormat.FirstDayOfWeek,
    };

    /// Lays out `tasks` (in board order, already filtered) on the month, or the week, that `anchor`
    /// is in. An item shows on its due date; with a start date before it, as one bar from the start
    /// to the due date, in every week it touches. An item without a due date is unscheduled. Without
    /// weekends, Saturday and Sunday have no column, and an item that is only on those has no bar.
    public static CalendarPlan Plan(IEnumerable<TaskItem> tasks, DateTime anchor, CalendarLayout layout, DayOfWeek firstDay, bool weekends)
    {
        anchor = anchor.Date;
        var from = layout == CalendarLayout.Week ? WeekStart(anchor, firstDay) : WeekStart(new DateTime(anchor.Year, anchor.Month, 1), firstDay);
        var to = layout == CalendarLayout.Week
            ? from.AddDays(6)
            : WeekStart(new DateTime(anchor.Year, anchor.Month, DateTime.DaysInMonth(anchor.Year, anchor.Month)), firstDay).AddDays(6);

        var spans = new List<(TaskItem Task, DateTime Start, DateTime End)>();
        var unscheduled = new List<TaskItem>();
        foreach (var task in tasks)
        {
            if (Day.Date(task.DueDate) is not { } due)
            {
                unscheduled.Add(task);
                continue;
            }
            // A start after the due date can arrive from another device, one field at a time: the due date counts.
            spans.Add((task, Day.Date(task.StartDate) is { } start && start < due ? start : due, due));
        }
        // Earlier and longer bars take the upper lines; the rest keep the board's order.
        var ordered = spans.OrderBy(span => span.Start).ThenByDescending(span => span.End).ToList();

        var weeks = new List<CalendarWeek>();
        for (var first = from; first <= to; first = first.AddDays(7))
        {
            var days = Enumerable.Range(0, 7).Select(offset => first.AddDays(offset))
                .Where(day => weekends || day.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday)).ToList();
            var bars = new List<CalendarBar>();
            foreach (var (task, start, end) in ordered)
            {
                var column = days.FindIndex(day => day >= start && day <= end);
                if (column < 0) continue;
                var span = days.Count(day => day >= start && day <= end);
                var line = 0;
                while (bars.Any(bar => bar.Line == line && bar.Column < column + span && column < bar.Column + bar.Span)) line++;
                bars.Add(new CalendarBar(task, column, span, line, start < first, end > first.AddDays(6)));
            }
            weeks.Add(new CalendarWeek(days, bars));
        }
        return new CalendarPlan(from, to, weeks, unscheduled);
    }

    /// The dates an item has after it is dropped on `day`. Dragged by `grabbed`, one of its days,
    /// it moves by the days between the two, the start date with the due date, so a bar keeps its
    /// length. An item without a due date (from the No date list) is due on `day`; a start date
    /// after that day moves to it, since a start can't be after the due date.
    public static (string? Start, string Due) Drop(TaskItem task, DateTime? grabbed, DateTime day)
    {
        day = day.Date;
        var start = Day.Date(task.StartDate);
        if (Day.Date(task.DueDate) is not { } due)
            return (start is { } alone ? Day.String(alone > day ? day : alone) : null, Day.String(day));
        var moved = (day - (grabbed ?? due).Date).Days;
        return (start is { } first ? Day.String(first.AddDays(moved)) : null, Day.String(due.AddDays(moved)));
    }

    /// The month, or the week, before (-1) or after (1) the one `anchor` is in.
    public static DateTime Step(DateTime anchor, CalendarLayout layout, int by) =>
        layout == CalendarLayout.Week ? anchor.Date.AddDays(7 * by) : new DateTime(anchor.Year, anchor.Month, 1).AddMonths(by);

    /// "December 2026" for a month, "Dec 28, 2026 - Jan 3, 2027" for a week.
    public static string Title(DateTime anchor, CalendarLayout layout, DayOfWeek firstDay, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        if (layout == CalendarLayout.Month) return anchor.ToString("MMMM yyyy", culture);
        var first = WeekStart(anchor, firstDay);
        return Day.Range(Day.String(first), Day.String(first.AddDays(6)), culture);
    }

    /// A day's number; the first of a month, and the calendar's first cell, carry the month too: "Dec 1".
    public static string DayLabel(DateTime day, bool first, CultureInfo? culture = null) =>
        day.Day == 1 || first ? day.ToString("MMM d", culture ?? CultureInfo.CurrentCulture) : day.Day.ToString(culture ?? CultureInfo.CurrentCulture);
}
