using System.Globalization;

namespace OpenBoard.Core;

/// How much time a column of the timeline holds: a day (Week), a week (Month), or a month (Quarter).
public enum GanttScale { Week, Month, Quarter }

/// A stretch of the timeline's header, counted in days from the chart's first day: its text, and
/// a note for its far end (the week number, the day of the month).
public sealed record GanttSpan(int Offset, int Days, string Text, string Note = "");

/// The two lines above the bars: the long stretches on top, a cell per column under them.
public sealed record GanttHeader(IReadOnlyList<GanttSpan> Top, IReadOnlyList<GanttSpan> Cells);

/// One work item on the timeline, from its first to its last day, both included.
public sealed record GanttBar(TaskItem Task, DateTime Start, DateTime End);

/// A module's dated work items; `Module` is null for the items without one.
public sealed record GanttGroup(Module? Module, IReadOnlyList<GanttBar> Bars);

/// What the Gantt layout draws: the days it spans, the bars by module, and the items without a date.
public sealed record GanttChart(DateTime From, DateTime To, IReadOnlyList<GanttGroup> Groups, IReadOnlyList<TaskItem> Unscheduled)
{
    public int Days => (To - From).Days + 1;

    /// The day's column, counted from `From`.
    public int Offset(DateTime day) => (day.Date - From).Days;
}

public static class Gantt
{
    /// The ISO week a day is in: weeks start on Monday and week 1 holds the year's first Thursday,
    /// so the last days of December can be in week 1 of the next year and the first days of
    /// January in week 52 or 53 of the last. Every week number the app shows comes from here.
    public static (int Year, int Week) Week(DateTime day) => (ISOWeek.GetYear(day), ISOWeek.GetWeekOfYear(day));

    /// The days from the start date to the due date, counting both: "1 day", "7 days". Empty
    /// unless the item has both dates in order.
    public static string Duration(TaskItem task)
    {
        if (Day.Date(task.StartDate) is not { } start || Day.Date(task.DueDate) is not { } due || due < start) return "";
        var days = (due - start).Days + 1;
        return days == 1 ? "1 day" : $"{days} days";
    }

    /// The header for `days` days from `from` at a scale.
    /// Week: a stretch per week ("Dec 2026", or "Dec 2026 - Jan 2027" when it crosses months, with "Week 53"), a cell per day.
    /// Month: a stretch per month, a cell per week ("W53" and the day it starts).
    /// Quarter: a stretch per quarter ("Q4 2026"), a cell per month.
    public static GanttHeader Header(GanttScale scale, DateTime from, int days, CultureInfo? culture = null)
    {
        culture ??= CultureInfo.CurrentCulture;
        from = from.Date;
        static DateTime Monday(DateTime day) => day.AddDays(-(((int)day.DayOfWeek + 6) % 7));
        static int Quarter(DateTime day) => (day.Month + 2) / 3;
        string Month(DateTime day) => day.ToString("MMM yyyy", culture);

        // Cuts the days into stretches that share a key; the text is made from a stretch's first day.
        List<GanttSpan> Spans<T>(Func<DateTime, T> key, Func<DateTime, (string Text, string Note)> text) where T : IEquatable<T>
        {
            var spans = new List<GanttSpan>();
            var start = 0;
            for (var day = 1; day <= days; day++)
            {
                if (day < days && key(from.AddDays(day)).Equals(key(from.AddDays(start)))) continue;
                var (title, note) = text(from.AddDays(start));
                spans.Add(new GanttSpan(start, day - start, title, note));
                start = day;
            }
            return spans;
        }

        return scale switch
        {
            GanttScale.Week => new GanttHeader(
                Spans(Week, day =>
                {
                    // Named for the whole week, also when the timeline starts or ends inside it.
                    var (first, last) = (Monday(day), Monday(day).AddDays(6));
                    return (first.Month == last.Month ? Month(first) : $"{Month(first)} - {Month(last)}", $"Week {Week(day).Week}");
                }),
                Spans(day => day, day => (culture.DateTimeFormat.GetShortestDayName(day.DayOfWeek), day.Day.ToString(culture)))),
            GanttScale.Month => new GanttHeader(
                Spans(day => (day.Year, day.Month), day => (day.ToString("MMMM yyyy", culture), "")),
                Spans(Week, day => ($"W{Week(day).Week}", Monday(day).Day.ToString(culture)))),
            _ => new GanttHeader(
                Spans(day => (day.Year, Quarter(day)), day => ($"Q{Quarter(day)} {day.Year}", "")),
                Spans(day => (day.Year, day.Month), day => (day.ToString("MMM", culture), ""))),
        };
    }

    /// How many days the timeline draws: the chart's own, and at least enough to fill `room` to the
    /// right of `left`, where its left edge is scrolled to. With that, the left edge can stay on
    /// its day however wide the page gets.
    public static int DaysToDraw(int chartDays, double left, double room, double dayWidth) =>
        Math.Max(chartDays, (int)Math.Ceiling((left + room) / dayWidth));

    /// Where a bar is against the part of the timeline in view: -1 off to the left, 1 off to the
    /// right, 0 when any of it shows. The arrow on a row points that way and goes at 0.
    public static int OutOfView(double left, double width, double offset, double viewport) =>
        left + width <= offset ? -1 : left >= offset + viewport ? 1 : 0;

    /// Lays out `tasks` (in board order, already filtered) on a timeline. A bar runs from the start
    /// date to the due date; an item with one of the two is a one-day mark on it; an item with
    /// neither is unscheduled. The timeline starts on a Monday at least a week before the first
    /// bar and today, and ends three weeks after the last.
    public static GanttChart Plan(IEnumerable<TaskItem> tasks, IReadOnlyList<Module> modules, DateTime today)
    {
        var bars = new List<GanttBar>();
        var unscheduled = new List<TaskItem>();
        foreach (var task in tasks)
        {
            var start = Day.Date(task.StartDate);
            var due = Day.Date(task.DueDate);
            if ((start ?? due) is not { } first)
            {
                unscheduled.Add(task);
                continue;
            }
            var last = due ?? first;
            // The store refuses a start after the due date, but edits from another device arrive
            // one field at a time; such an item shows on the day it is due.
            bars.Add(new GanttBar(task, last < first ? last : first, last));
        }
        today = today.Date;
        var from = bars.Select(bar => bar.Start).Append(today).Min().AddDays(-7);
        from = from.AddDays(-(((int)from.DayOfWeek + 6) % 7));
        var to = bars.Select(bar => bar.End).Append(today).Max().AddDays(21);
        var groups = modules
            .Select(module => new GanttGroup(module, bars.Where(bar => bar.Task.ModuleId == module.Id).ToList()))
            .Append(new GanttGroup(null, bars.Where(bar => modules.All(module => module.Id != bar.Task.ModuleId)).ToList()))
            .Where(group => group.Bars.Count > 0)
            .ToList();
        return new GanttChart(from, to, groups, unscheduled);
    }
}
