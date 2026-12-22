namespace OpenBoard.Core;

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
